using System.Collections.Concurrent;
using System.Security.Cryptography;

namespace Downseed.Engine;

/// <summary>
/// The in-app download manager.
///
/// The design is the Python engine's, ported rather than reinvented, because every rule in it came out of a
/// real failure on the owner's machine:
///
/// - A probe request (<c>Range: bytes=0-0</c>) decides the mode. 206 + a total + a STRONG ETag means
///   several connections, pause and resume; anything else means one connection and no pause.
/// - All connections write into one preallocated <c>.part</c> file at their own offsets, so there is no
///   merge step and a kill costs only the bytes in flight. Success means every chunk is whole and the size
///   matches the total; a status code alone is never success.
/// - Never overwrite: the final name is reserved, and a taken name becomes " (1)".
/// - Every job ends in exactly one of done / failed / canceled; paused is resumable.
/// - A refused link triggers one fresh link from the page per pass, never a loop.
/// - The queue file is written every half second with a flush watermark, so a kill or a power cut costs
///   half a second of download, not the file.
/// </summary>
public sealed class DownloadManager : IDownloadEngine
{
    private const int GlobalConnectionCap = 16;
    private const int PerHostConnections = 8;
    /// <summary>The most connections one file may be asked for, whatever the setting says.</summary>
    /// <summary>The most connections the person may ask for one file. The policy still steps down on a refusal.</summary>
    /// <summary>
    /// The most connections one file may be asked for, whatever the setting says. Public for the same reason as
    /// <see cref="MaxFilesAtOnce"/>: a window that offers four while the engine does eight is a setting that lies to the
    /// person who set it, and nothing tells him. The parallel-8 work landed in the engine and the shell still clamped at
    /// four, so nobody could reach it.
    /// </summary>
    public const int MaxConnectionsPerFile = 8;
    /// <summary>
    /// The most files that may run at once, whatever the setting says. Public because the window's control has to offer
    /// the same range: a control that says six and an engine that does five is a setting that lies to the person who
    /// set it, and nothing tells him.
    /// </summary>
    public const int MaxFilesAtOnce = 5;

    /// <summary>
    /// Below this many bytes a served body is not the file a page was pointing at, whatever the page claimed. Fixed,
    /// and deliberately not a fraction of the page's claim: a number taken from the claim makes the check stricter the
    /// more the page lies.
    /// </summary>
    private const long AdvertisedSizeFloor = 256 * 1024;
    private const double StallVisible = 8.0;
    private const double StallTimeout = 120.0;
    /// <summary>How long an integrity read may run before it is treated as a stop rather than a check. A 4 GB file
    /// on a slow disk takes minutes, so this is generous; a locked volume never returns, and the row must not sit
    /// on «بيتأكد من الملف» for ever.</summary>
    private const double CheckTimeout = 600.0;
    private const double SaveInterval = 0.5;
    private const double SpeedWindow = 10.0;

    private readonly object _lock = new();
    private readonly List<Job> _jobs = new();
    private readonly QueueStore _store;
    private readonly RangeClient _client = new();
    private readonly RateLimiter _limiter = new();
    private readonly HostProfiles _hosts;
    private readonly SemaphoreSlim _globalConnections = new(GlobalConnectionCap);
    private readonly ConcurrentDictionary<string, SemaphoreSlim> _hostSlots = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, byte> _running = new();
    /// <summary>Saved files, keyed by their path, so "do I already have this" is a lookup and not a scan.</summary>
    private readonly Dictionary<string, CompletedFile> _completed = new(StringComparer.OrdinalIgnoreCase);

    private EngineSettings _settings;

    /// <summary>
    /// The person's settings, kept here rather than read from the settings object on every tick, because they can be
    /// changed while rows run. 0 connections means the policy chooses alone - what an untouched install does - and the
    /// window shows that as 4, the count the policy starts at.
    /// </summary>
    private int _connectionsSetting;
    private int _filesAtOnce = 2;

    /// <summary>The folder a row lands in when it does not name one. Changeable while rows run.</summary>
    private string _defaultFolder = "";
    private ILinkResolver? _resolver;
    private IMirrorSource? _mirrors;
    private CancellationTokenSource? _loopCts;
    private Task? _loop;
    private DateTimeOffset _lastSave = DateTimeOffset.MinValue;

    /// <summary>Set by the write path when a row is 4 MB past the record; waited on by the loop.</summary>
    private readonly AutoResetEvent _checkpointWake = new(false);

    /// <summary>
    /// How often the queue is saved while rows run. A test that drives the engine on a warped clock sets this in
    /// engine seconds, because the save now flushes the part to the disk: at 0.5 s of a clock that runs six hundred
    /// times faster than the wall, that is a flush every millisecond, and the transfer spends its time waiting for
    /// the disk instead of being the transfer the test is about.
    /// </summary>
    internal double SaveIntervalSeconds { get; set; } = SaveInterval;
    /// <summary>Where the save's own duration goes, when somebody is measuring it. The harness subscribes and prints.</summary>
    public Action<long, long>? SaveProbe { get; set; }

    /// <summary>
    /// One line per save: the furthest running row's map sum, the watermark it was compared against, and the byte count
    /// the record was written with - three numbers that must agree, printed side by side because on 2026-12-25 they did
    /// not: the log's last saves said the record was 1 MB behind while the file on the disk held 266 KB of a 69 MB
    /// transfer. (map, watermark, written, milliseconds)
    /// </summary>
    public Action<long, long, long, long>? SaveLine { get; set; }

    /// <summary>A tick that threw, and how many have. The loop swallows them so it survives; this says it happened.</summary>
    public Action<int, Exception>? TickProbe { get; set; }
    private string? _stateFromNewerVersion;

    public DownloadManager(EngineSettings? settings = null, string? queueFile = null, HostProfiles? hosts = null)
    {
        _settings = settings ?? EngineSettings.Default;
        var path = queueFile ?? _settings.QueueFile ?? QueueStore.DefaultPath();
        _store = new QueueStore(path);
        _hosts = hosts ?? new HostProfiles(System.IO.Path.Combine(System.IO.Path.GetDirectoryName(path) ?? ".", "hosts.json"));
        _limiter.SetLimit(_settings.SpeedLimitBytesPerSecond);
        _connectionsSetting = Math.Clamp(_settings.ConnectionsPerFile, 0, MaxConnectionsPerFile);
        _filesAtOnce = Math.Clamp(_settings.FilesAtOnce, 1, MaxFilesAtOnce);
        // A setting that arrives outside the range this engine runs is a disagreement between two screens, and it is
        // said out loud here rather than absorbed: a quiet clamp is a number the person set that never ran.
        if (_settings.FilesAtOnce != _filesAtOnce)
        {
            var handler = Diagnostic;
            try
            {
                handler?.Invoke(this, new EngineDiagnostic("", 0, "", "settings.filesAtOnce",
                    "asked=" + _settings.FilesAtOnce + " ran=" + _filesAtOnce));
            }
            catch { /* a subscriber's failure is not the engine's */ }
        }
        _defaultFolder = _settings.Folder ?? "";
    }

    public event EventHandler<DownloadRow>? RowChanged;
    public event EventHandler<DownloadRow>? RowAdded;
    public event EventHandler<string>? RowRemoved;
    public event EventHandler? RowsReloaded;
    public event EventHandler<CompletedFile>? FileCompleted;

    public EngineSettings Settings => _settings;

    /// <summary>The connections one file may use. 0 means the policy chooses alone, which is an internal value only.</summary>
    public int ConnectionsPerFile => _connectionsSetting;

    /// <summary>
    /// What the window shows in the connections field: never 0. An untouched install is the policy choosing, which
    /// starts at four, so the field opens at four - there is no "automatic" option in front of the person.
    /// </summary>
    public int ConnectionsPerFileForDisplay => _connectionsSetting <= 0 ? ConnPolicy.Start : _connectionsSetting;

    /// <summary>The folder new rows land in when they do not name one of their own.</summary>
    public string DownloadFolder => _defaultFolder;

    /// <summary>
    /// Change the folder new rows land in. Rows already running keep the folder they started in - nothing is moved
    /// under a transfer that is writing into it - and the value is written to the queue file like the other
    /// settings, so a reopen keeps it.
    /// </summary>
    public void SetDownloadFolder(string folder)
    {
        if (string.IsNullOrWhiteSpace(folder)) return;
        _defaultFolder = folder;
        SaveNow(flush: true);
    }

    /// <summary>How many files may run at once.</summary>
    public int FilesAtOnce => _filesAtOnce;

    /// <summary>
    /// Change the two numbers the person can set, while rows run. A row already transferring keeps its connections
    /// and its folder: the new connection count reaches a row at its next plan, and a lower file count stops new
    /// rows from starting rather than stopping a row that is already moving. The values are written to the queue
    /// file at once, through the same temp-write, flush and rename as every other save, so a settings file is never
    /// half written.
    /// </summary>
    public void ApplySettings(int connectionsPerFile, int filesAtOnce)
    {
        _connectionsSetting = Math.Clamp(connectionsPerFile, 0, MaxConnectionsPerFile);
        _filesAtOnce = Math.Clamp(filesAtOnce, 1, MaxFilesAtOnce);
        SaveNow(flush: true);
    }
    public string QueueFile => _store.Path;

    /// <summary>
    /// The window the engine holds right now, as the two times it compares against. The shell writes the schedule
    /// through ApplySettings, and a refusal that never happens has two causes that look identical from outside: the
    /// engine never got the window, or it got it and did not refuse. This says which.
    /// </summary>
    public string ScheduleForDisplay => (_settings.ScheduleStart ?? "") + "-" + (_settings.ScheduleStop ?? "");

    /// <summary>
    /// Test seam: called immediately before the finished part is moved into its final name, with the file
    /// already closed. A test uses it to prove that the handle really is closed at that moment, which is the
    /// difference between a rename that works on Windows and one that fails with a sharing violation.
    /// </summary>
    internal Action<Job>? BeforeCommitMove { get; set; }
    /// <summary>
    /// A test hook for the write-through before the rename. A disk that refuses the flush is not something a test can
    /// arrange on a CI machine, and the row's ending for it is the thing being proved: this runs where the flush runs.
    /// </summary>
    internal Action<Job>? BeforeFlush { get; set; }

    /// <summary>
    /// Test seam: asked before every block of bytes is written to the part file, and any exception it returns
    /// is thrown in the transfer's own place. It exists so a test can produce a failure a test machine cannot
    /// (a full disk, a write that fails under the engine) and prove the row's behaviour for it. Null in
    /// production, and it never changes a decision the engine makes on its own.
    /// </summary>
    internal Func<Job, Exception?>? WriteFault { get; set; }

    public event EventHandler<EngineDiagnostic>? Diagnostic;

    /// <summary>One diagnostic line. A subscriber's failure is not the engine's.</summary>
    private static readonly System.Text.RegularExpressions.Regex UrlLike =
        new(@"[A-Za-z][A-Za-z0-9+.\-]*://\S+", System.Text.RegularExpressions.RegexOptions.Compiled);
    private static readonly System.Text.RegularExpressions.Regex PathLike =
        new(@"([A-Za-z]:[\\/][^\s'""]*|(?<![A-Za-z0-9])/[^\s'""]+/[^\s'""]*|\\\\[^\s'""]+)", System.Text.RegularExpressions.RegexOptions.Compiled);

    /// <summary>
    /// Diagnostics leave the process (the app writes them to a log that can end up in a public CI artifact). An
    /// exception message can carry the signed address, a query string or a folder under the person's name, so
    /// every address and every path is replaced before the line is emitted; host and status are kept.
    ///
    /// An address is not flattened to one placeholder: the site signs its links in the path
    /// (<c>/dl/&lt;token&gt;/file.mp4</c>), not only in the query, and a log line that says nothing but "&lt;url&gt;"
    /// cannot be read by the next person to look. Each address keeps its host and its file name, loses its query
    /// whole, and turns every long segment - which is where a token sits - into a fingerprint of itself. Two lines
    /// about the same address still match, and no line can be replayed.
    /// </summary>
    internal static string Redact(string text)
    {
        if (string.IsNullOrEmpty(text)) return text;
        // Addresses are taken out before the path rule runs and put back after it: a redacted address still has
        // slashes in it, and the path rule would eat the host and the file name the log needs to keep.
        var kept = new List<string>();
        text = UrlLike.Replace(text, m =>
        {
            kept.Add(RedactAddress(m.Value));
            return "\u0001" + (kept.Count - 1) + "\u0001";
        });
        text = PathLike.Replace(text, "<path>");
        for (int i = 0; i < kept.Count; i++) text = text.Replace("\u0001" + i + "\u0001", kept[i]);
        return text;
    }

    /// <summary>
    /// One address with its secret gone and its identity kept: scheme, host and file name stay, the query goes
    /// whole (a signed link carries its permission there), and a long path segment becomes the first eight hex of
    /// its SHA-256. Sixteen characters is the line: a real path word ("dl", "watch", "season-2") is shorter, a
    /// signed token is longer, and over-redacting a segment costs a log line a word while under-redacting one
    /// costs the person their account.
    /// </summary>
    internal static string RedactAddress(string url)
    {
        int schemeAt = url.IndexOf("://", StringComparison.Ordinal);
        string scheme = schemeAt >= 0 ? url[..(schemeAt + 3)] : "";
        string rest = schemeAt >= 0 ? url[(schemeAt + 3)..] : url;
        string tail = "";
        int mark = rest.IndexOfAny(new[] { '?', '#' });
        if (mark >= 0)
        {
            tail = rest[mark] == '?' ? "?<query>" : "#<fragment>";
            rest = rest[..mark];
        }
        var parts = rest.Split('/');
        for (int i = 1; i < parts.Length; i++)
        {
            string part = parts[i];
            if (part.Length == 0) continue;
            bool last = i == parts.Length - 1;
            // A file name is what makes the row recognisable; a long last segment with no dot in it is a token
            // wearing the file name's place, and gets the same treatment as the rest.
            bool looksLikeName = last && part.Contains('.');
            if (!looksLikeName && part.Length >= 16) parts[i] = Fingerprint(part);
        }
        return scheme + string.Join('/', parts) + tail;
    }

    /// <summary>The first eight hex of a segment's SHA-256: stable for the log, useless to anyone reading it.</summary>
    private static string Fingerprint(string segment)
    {
        var hash = System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(segment));
        return "sha8-" + Convert.ToHexString(hash, 0, 4).ToLowerInvariant();
    }

    private void Diag(Job job, string what, string detail)
    {
        var handler = Diagnostic;
        if (handler is null) return;
        try { handler(this, new EngineDiagnostic(job.Id, job.Attempt, HostOf(job.Url), what, Redact(detail))); }
        catch { /* a subscriber's failure is not the engine's */ }
    }

    /// <summary>How many requests were re-sent on a fresh connection because the pooled one was already dead.</summary>
    internal int FreshConnectionsUsed => _client.FreshConnectionsUsed;

    /// <summary>
    /// Test seam: make the next N sends fail the way a write into an already-closed pooled socket fails, so the
    /// rule that such a failure costs no attempt can be proved without a platform that produces resets.
    /// </summary>
    internal void SimulateDeadPooledSockets(int count) =>
        _client.DeadSocketFault = attempt => attempt < count
            ? new HttpRequestException("The response ended prematurely. (simulated dead pooled socket)")
            : null;

    /// <summary>
    /// The engine's clock. Real time, except in a test that has to prove an hour-long behaviour without waiting
    /// an hour: every wait, every stall window and every give-up clock is read through here.
    /// </summary>
    internal Func<DateTimeOffset> Clock { get; set; } = () => DateTimeOffset.Now;

    private DateTimeOffset Now() => Clock();

    /// <summary>The queue's count of busy stops, per host. See <see cref="BusyBreaker"/>.</summary>
    private readonly BusyBreaker _breaker = new();

    /// <summary>
    /// How this platform reports a read that the press cancelled. Windows can surface the abort as an IO error
    /// on the socket instead of a clean cancellation, and that is how a pause turned into a "dropped
    /// connection" and a retry ladder. Off by default; a test switches it on to prove the stop path survives it.
    /// </summary>
    internal bool AbortReadSurfacesAsIoError { get; set; }

    /// <summary>The last failure to write the queue file, or null. A queue that cannot be saved is not silent.</summary>
    public string? QueueError { get; private set; }

    /// <summary>A note about the queue file that is not an error: a newer build's file, or one kept aside.</summary>
    public string QueueNote { get; private set; } = "";

    public void SetLinkResolver(ILinkResolver? resolver) => _resolver = resolver;
    public void SetMirrorSource(IMirrorSource? mirrors) => _mirrors = mirrors;

    /// <summary>
    /// The row's own walk mark, reported once as each server's turn starts - the same shape and the same rules as
    /// the scan's <c>ScanServer</c>: optional, silent once the caller has cancelled, one report per server and never
    /// one per request. The row also carries the same three numbers, so a window that only listens to RowChanged
    /// gets them without subscribing to this.
    /// </summary>
    public IProgress<MirrorWalk>? MirrorProgress { get; set; }

    public void ApplySettings(EngineSettings settings)
    {
        // A change applies to downloads that start after it: nothing already on its way is moved to another
        // folder, and no running transfer is re-shaped.
        _settings = settings;
        // The two numbers used to live in two places: this object held the settings and these two fields kept the
        // values from construction, so a window that changed the count at runtime had a plan cut with the old one.
        // One fact, one place, written in the same instant.
        _connectionsSetting = Math.Clamp(settings.ConnectionsPerFile, 0, MaxConnectionsPerFile);
        _filesAtOnce = Math.Clamp(settings.FilesAtOnce, 1, MaxFilesAtOnce);
        _limiter.SetLimit(settings.SpeedLimitBytesPerSecond);
    }

    public IReadOnlyList<DownloadRow> Rows
    {
        get
        {
            lock (_lock)
            {
                var now = Now();
                return _jobs.Select(j => j.Snapshot(now)).ToList();
            }
        }
    }

    public IReadOnlyList<CompletedFile> CompletedFiles
    {
        get { lock (_lock) return _completed.Values.OrderBy(c => c.CompletedAt).ToList(); }
    }

    public CompletedFile? CompletedAt(string savedPath)
    {
        if (string.IsNullOrWhiteSpace(savedPath)) return null;
        lock (_lock) return _completed.TryGetValue(NormalisePath(savedPath), out var record) ? record : null;
    }

    public CompletedFile? FindCompleted(string groupKey, int season, int episode, string quality = "")
    {
        // Without a series and an episode there is nothing to identify: answering "yes" here would tell the
        // shell a film is already downloaded because some record has an empty group.
        if (string.IsNullOrWhiteSpace(groupKey) || episode <= 0) return null;
        lock (_lock)
        {
            return _completed.Values
                .Where(c => string.Equals(c.GroupKey, groupKey ?? "", StringComparison.OrdinalIgnoreCase)
                            && c.Season == season && c.Episode == episode
                            && (string.IsNullOrEmpty(quality) || string.Equals(c.Quality, quality, StringComparison.OrdinalIgnoreCase))
                            && StillOnDisk(c))
                .OrderByDescending(c => c.CompletedAt)
                .FirstOrDefault();
        }
    }

    /// <summary>
    /// Is the file this record claims still the file that is there?
    ///
    /// A record is a claim about the disk, and a claim nobody checks goes stale: the person deletes the episode,
    /// or a placeholder takes its name, and the record still says "you have it" - which is how a series list
    /// labels a deleted episode as one he already has and skips it. The check lives here, in the lookup, so every
    /// caller gets the same honest answer instead of each remembering to stat the file itself. One FileInfo per
    /// candidate is cheap next to being wrong.
    /// </summary>
    private static bool StillOnDisk(CompletedFile record)
    {
        if (string.IsNullOrEmpty(record.Path)) return false;
        try
        {
            var info = new FileInfo(record.Path);
            if (!info.Exists) return false;
            // A record with no length is not a claim about any file: without one, a twelve-byte stub at the
            // recorded path would answer "you have it" for an episode that was never downloaded. And a length
            // that no longer matches is a different file wearing the name.
            return record.Size > 0 && info.Length == record.Size;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException
                                      or NotSupportedException or System.Security.SecurityException)
        {
            // A file that cannot be read is not a file to promise him.
            return false;
        }
    }

    public CompletedFile? FindCompletedByPage(string pageUrl, int episode = 0, string quality = "")
    {
        var key = FileNames.PageKeyOf(pageUrl);
        // No page in the question means there is nothing to match on. A record with no page is not a wildcard.
        if (key.Length == 0) return null;
        lock (_lock)
        {
            return _completed.Values
                .Where(c => string.Equals(c.PageKey, key, StringComparison.OrdinalIgnoreCase)
                            // The query string is deliberately not part of the key, so a site that addresses
                            // episodes by query gives one key to a whole show. The episode number is what tells
                            // those records apart; without it the first episode would answer for all of them.
                            && c.Episode == episode
                            && (string.IsNullOrEmpty(quality) || string.Equals(c.Quality, quality, StringComparison.OrdinalIgnoreCase))
                            && StillOnDisk(c))
                .OrderByDescending(c => c.CompletedAt)
                .FirstOrDefault();
        }
    }

    /// <summary>
    /// The part file's name. It belongs to the job, not to the title: two episodes of one show can carry the same
    /// title (a bare "الحلقة 4" template, or the same number from two seasons saved in one folder), and a part
    /// named after the title alone was one file that both rows preallocated and wrote at their own offsets. One
    /// of them then assembled half of the other episode and the gate refused it - a download lost to a name.
    /// </summary>
    private static string PartFileName(Job job)
    {
        var name = FileNames.FitToFolder(job.Name, job.DestDir);
        return System.IO.Path.Combine(job.DestDir, name + "." + job.Id + ".part");
    }

    /// <summary>The length of the file at this path, or null when it cannot be read.</summary>
    private static long? LengthOnDisk(string path)
    {
        try
        {
            var info = new FileInfo(path);
            return info.Exists ? info.Length : null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return null;
        }
    }

    private static string NormalisePath(string path)
    {
        try { return System.IO.Path.GetFullPath(path); } catch (ArgumentException) { return path; }
    }

    /// <summary>Turn a finished row into the record the shell reads, and keep it keyed by its path.</summary>
    /// <summary>
    /// A verdict read back from the queue is a claim about a file, and the file may have changed since. The record
    /// carries the length and the moment it was finished; if either disagrees with what is on the disk now, the claim
    /// goes - a row that says "checksum ok" about bytes nobody checked is worse than a row that says nothing.
    /// </summary>
    private static string VerifiedOnDisk(string integrity, string path, long? total, long bytes, DateTimeOffset? completedAt)
    {
        if (integrity.Length == 0) return integrity;
        if (path.Length == 0 || !File.Exists(path)) return "";
        var info = new FileInfo(path);
        long recorded = total is > 0 ? total.Value : bytes;
        if (recorded > 0 && info.Length != recorded) return "";
        if (completedAt is { } when && info.LastWriteTimeUtc > when.UtcDateTime.AddSeconds(2)) return "";
        return integrity;
    }

    private void RecordCompleted(Job job)
    {
        if (job.FinalPath.Length == 0) return;
        // A record is a claim that this file is on the disk. A file that is not there is not a record, and the
        // shell would use it to say "already downloaded" about an episode the person does not have.
        if (!File.Exists(job.FinalPath)) return;
        var record = new CompletedFile
        {
            Path = job.FinalPath,
            Title = job.Title,
            Quality = job.Quality,
            GroupKey = job.GroupKey,
            Season = job.Season ?? 0,
            Episode = job.Episode,
            EpisodeLabel = job.EpisodeLabel,
            PageKey = FileNames.PageKeyOf(job.PageUrl ?? job.OrigUrl),
            CompletedAt = job.CompletedAt ?? Now(),
            // The record's length is what it can be checked against later, so it is the length of the file that
            // was written - not "whatever the server said", and never zero when a file is there.
            Size = LengthOnDisk(job.FinalPath) is { } onDisk and > 0 ? onDisk : (job.Total ?? job.BytesDone),
            Verified = job.Verified,
        };
        lock (_lock) _completed[NormalisePath(job.FinalPath)] = record;
        try { FileCompleted?.Invoke(this, record); } catch { /* a subscriber's failure is not the engine's */ }
    }

    public DownloadRow? Get(string id)
    {
        lock (_lock)
        {
            var job = _jobs.FirstOrDefault(j => j.Id == id);
            return job?.Snapshot(Now());
        }
    }

    // ---- lifecycle -------------------------------------------------------------------------

    public Task StartAsync(CancellationToken cancellationToken = default)
    {
        var result = _store.Load();
        // The person's numbers come back with the rows. A queue from an older build carries none, and then the
        // values the app was started with stand - not zero.
        if (result.Settings is { } storedSettings)
        {
            // A queue written by an older build carries its own copy of the settings. It is not applied: the numbers
            // the engine runs are the ones it was constructed with, which are the ones the person set. The copy is
            // said out loud instead, so a disagreement is visible in the log rather than silently winning.
            if (storedSettings.ConnectionsPerFile != _connectionsSetting || storedSettings.FilesAtOnce != _filesAtOnce)
            {
                var handler = Diagnostic;
                try
                {
                    handler?.Invoke(this, new EngineDiagnostic("", 0, "", "settings.staleQueueCopy",
                        "queue=" + storedSettings.ConnectionsPerFile + "/" + storedSettings.FilesAtOnce
                        + " ran=" + _connectionsSetting + "/" + _filesAtOnce));
                }
                catch { /* a subscriber's failure is not the engine's */ }
            }
        }
        if (result.Outcome == QueueStore.LoadOutcome.NewerVersion)
        {
            // Left exactly where it is, and this session will not save over it. That has to be visible: the
            // window can then say why the list it shows will not be the list it keeps.
            _stateFromNewerVersion = _store.Path;
            QueueNote = Arabic.Sentence("newer_state");
        }
        else if (result.Outcome == QueueStore.LoadOutcome.Broken)
        {
            QueueNote = Arabic.Sentence("state_broken");
        }

        foreach (var kv in result.HostNotBefore ?? new Dictionary<string, long>())
        {
            try { NoteNotBefore(kv.Key, DateTimeOffset.FromUnixTimeSeconds(kv.Value)); }
            catch (ArgumentOutOfRangeException) { NoteNotBefore(kv.Key, DateTimeOffset.MaxValue); }
        }

        lock (_lock)
        {
            foreach (var record in result.Records)
                Restore(record);
            foreach (var record in result.History ?? new List<QueueStore.Record>())
                RestoreFinished(record);
        }

        foreach (var job in SnapshotJobs())
            RowAdded?.Invoke(this, job.Snapshot(Now()));
        RowsReloaded?.Invoke(this, EventArgs.Empty);

        _loopCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        _loop = Task.Run(() => LoopAsync(_loopCts.Token));
        return Task.CompletedTask;
    }

    /// <summary>
    /// Bring a saved record back as a row. A restart must never resume a download he did not click, so
    /// every restored row is paused; its bytes are re-checked against the filesystem first, and a part that
    /// is gone comes back as a row that says so instead of vanishing from the list.
    /// </summary>
    private void Restore(QueueStore.Record r)
    {
        if (string.IsNullOrWhiteSpace(r.Id) || string.IsNullOrWhiteSpace(r.Name)) return;
        if (_jobs.Any(j => j.Id == r.Id)) return;
        if (string.IsNullOrWhiteSpace(r.PageUrl) && string.IsNullOrWhiteSpace(r.Url)) return;

        var request = new DownloadRequest
        {
            Url = string.IsNullOrEmpty(r.PageUrl) ? (r.Url ?? "") : "",
            PageUrl = r.PageUrl,
            Title = r.Title ?? r.Name ?? "video.mp4",
            Quality = r.Quality ?? "",
            Referer = r.Referer ?? "",
            Folder = r.DestDir ?? "",
            PosterUrl = r.PosterUrl ?? "",
            Synopsis = r.Synopsis ?? "",
            GroupKey = r.GroupKey ?? "",
            EpisodeLabel = r.EpisodeLabel ?? "",
            Season = r.Season,
            Episode = r.Episode,
            ExpectedSize = r.ExpectedSize,
            SizeTolerance = r.SizeTolerance,
        };
        var job = new Job(request, r.DestDir ?? _settings.Folder) { Id = r.Id! };
        job.PosterUrl = r.PosterUrl ?? "";
        job.Synopsis = r.Synopsis ?? "";
        job.GroupKey = r.GroupKey ?? "";
        job.EpisodeLabel = r.EpisodeLabel ?? "";
        job.Season = r.Season ?? job.Season;
        job.Episode = r.Episode;
        job.Integrity = VerifiedOnDisk(r.Integrity ?? "", r.FinalPath ?? "", r.Total, r.Bytes, r.CompletedAt);
        job.RestoreNote(r.NoteCode ?? "", r.NoteWhy ?? "", r.NoteSentence ?? "", r.NoteValues);
        job.Attempt = r.RetryAttempt;
        job.ChangesSeen = r.ChangesSeen;
        job.StaleTwice = r.StaleTwice;
        // The budgets the give-up rules are made of survive the app being closed. A person who reopens the app
        // used to get every counter handed back, which made the caps advisory: a row could drop, be closed on,
        // and drop again for ever.
        job.Drops = r.Drops;
        job.Refreshes = r.Refreshes;
        job.LinkPasses = r.LinkPasses;
        job.RangeLostStops = r.RangeLostStops;
        job.GateFails = r.GateFails;
        job.BusyAttempt = r.BusyAttempt;
        job.BusyStops = r.BusyStops;
        job.ZeroByteAttempts = r.ZeroByteAttempts;
        job.LastSpeed = r.LastSpeed;
        job.CompletedAt = r.CompletedAt;
        job.PartPath = r.Part ?? "";
        job.LastModified = r.LastModified ?? "";
        // Where the record says this download got to. Kept apart from the row's watermark: the restore may not
        // be able to rebuild the watermark, but it must not lose the fact either.
        job.RecordedBytes = Math.Max(0, r.Bytes);
        // A record written by an older build named its part after the title alone, which two rows of the same
        // title shared. Bytes in a part that is not this job's own are not this file's bytes, so the path is
        // dropped and the row starts its part again under its own name instead of resuming someone else's.
        bool oldPartDropped = false;
        if (job.PartPath.Length > 0)
        {
            try
            {
                if (!string.Equals(NormalisePath(job.PartPath), NormalisePath(PartFileName(job)), StringComparison.OrdinalIgnoreCase))
                {
                    // Nothing to resume from: the recorded offsets describe bytes in a file this job does not own,
                    // so they go with the path. The row keeps its place in the list and starts its part again.
                    oldPartDropped = true;
                    var orphan = job.PartPath;
                    job.PartPath = "";
                    job.Chunks = new List<Chunk>();
                    job.ForgetBytes();
                    Diag(job, "bytes-given-up", "the recorded part belongs to another row's file");
                    // And the old file goes with it: a part nothing owns is a file that would sit in his folder
                    // for ever, holding the space of a download that will never continue.
                    TryDelete(orphan);
                }
            }
            catch (FileNames.NoRoomForNameException)
            {
                job.PartPath = "";
            }
        }
        job.FinalPath = r.FinalPath ?? "";

        // A part this job does not own is not a reason to call the row broken: the offsets it recorded are gone
        // with the file, and the download simply starts again. Saying "restore failed" here would tell him the
        // bytes are lost when nothing was lost that was his.
        bool resumable = !oldPartDropped && r.Mode == "segmented" && r.Total is > 0 && r.Chunks is { Count: > 0 }
                         && RangeClient.IsStrongEtag(r.Etag ?? "");

        if (oldPartDropped)
        {
            job.SetNote("part_from_older_build");
            job.NoteWhy = "";
        }

        if (resumable)
        {
            var chunks = r.Chunks!.Select(c => new Chunk(c[0], c[1], c[2])).ToList();
            bool partThere = job.PartPath.Length > 0 && File.Exists(job.PartPath)
                             && new FileInfo(job.PartPath).Length == r.Total!.Value;
            if (partThere && ChunkPlan.Tile(chunks, r.Total!.Value))
            {
                job.Mode = JobMode.Segmented;
                job.Total = r.Total;
                job.Etag = r.Etag ?? "";
                job.Chunks = chunks;
                job.SizeKnown = r.SizeKnown;
                job.TotalEstimated = r.TotalEstimated;
                job.Recount();
            }
            else
            {
                job.RestoreFailed = true;
            }
        }

        // A record that says this file was fetched on one connection is telling us something about the job that
        // must survive the reopen: a single-connection file cannot be continued, and a row that forgets that comes
        // back looking as if its bytes might be kept. Nothing else about a non-resumable record is restored.
        if (!resumable && string.Equals(r.Mode, "single", StringComparison.OrdinalIgnoreCase))
        {
            job.Mode = JobMode.Single;
            // A single-connection row could not be continued before, so its watermark was never rebuilt and the
            // row came back at zero. With a date from the server it can be: the bytes in the part are the file the
            // date describes, and If-Range makes a changed file answer with the whole body instead of a part. The
            // number only comes back when the part is really at least that long - the check below already zeroes
            // the record's number when it is not, so this is read after it.
            if (job.LastModified.Length > 0 && job.RecordedBytes > 0) job.BytesDone = job.RecordedBytes;
        }

        // The number is only kept while the bytes it names are really there. A single-connection record has no
        // chunk plan, so nothing above would notice a part that was deleted or cut short - and a record that
        // outlived its part is worse than the zero this fix removes, because a dialog would promise a
        // continuation from a file that is not on the disk.
        // The record's numbers are trusted only if the record was written after the part was flushed to the disk.
        // Without that flag the bytes it names may only have reached the operating system's cache, and a power cut
        // takes those: the queue would claim five megabytes over a disk holding four, and the length check below
        // cannot see it because a segmented part is preallocated to the whole file. So the numbers are given up and
        // the row starts over - a re-download, never a finished file with a run of zeros inside it.
        job.PartDurable = r.Durable;
        if (!r.Durable)
        {
            job.ForgetBytes();
            Diag(job, "bytes-given-up", "the record was not flushed to the disk, so its bytes are not trusted");
            job.Chunks = new List<Chunk>();
            job.LastGoneUrl = "";
            job.LastGoneStatus = 0;
        }

        if (job.RecordedBytes > 0)
        {
            long? onDisk = job.PartPath.Length > 0 ? LengthOnDisk(job.PartPath) : null;
            if (onDisk is null || onDisk.Value < job.RecordedBytes) job.RecordedBytes = 0;
        }

        // A cancelled row that kept its bytes was written as a transfer, not as history, so it comes back as a
        // transfer - and it comes back cancelled, because that is what the person did to it. It is not a pause he
        // never pressed, and it must not read as one.
        bool cancelledRecord = string.Equals(r.Status, "canceled", StringComparison.OrdinalIgnoreCase);

        if (job.RestoreFailed && !cancelledRecord)
        {
            job.State = DownloadState.Failed;
            job.SetNote("restore_missing", Arabic.Say("restore_missing", ("folder", job.DestDir)));
            job.NoteWhy = job.PartPath;
            // The part this row needs is not on the disk, so the number goes with it: a record that kept it
            // would let a later build promise a continuation from a file that is not there.
            job.RecordedBytes = 0;
        }
        else if (cancelledRecord)
        {
            job.State = DownloadState.Canceled;
            job.DeleteBytesOnStop = false;
            if (job.RestoreFailed)
            {
                // The part the record names is not on the disk. The row is still cancelled - nothing was lost that
                // was his - and the map goes with the bytes rather than outliving them.
                job.Chunks = new List<Chunk>();
                job.ForgetBytes();
            }
            if (job.NoteCode.Length == 0) job.SetNote("cancel_kept");
        }
        else if (string.Equals(r.Status, "queued", StringComparison.OrdinalIgnoreCase))
        {
            // A row the person made and the app had not read yet: it never started, so nothing was interrupted and
            // nothing has to be asked for again. It comes back queued and the queue moves it on its own rule
            // (main, 2026-12-23: «الشخص دسه فعلاً» - the rule that a restart starts nothing is for rows nobody
            // pressed, not for the one he did).
            job.State = DownloadState.Queued;
            job.UserPaused = false;
            // A queued record with no link and no byte is a press nothing has read yet: it waits for the app, and the
            // engine leaves it alone. A row that is merely behind others in the queue carries its link already, so it
            // is started by the queue as before.
            job.AwaitingAppRead = string.IsNullOrEmpty(job.Url) && job.BytesDone == 0;
            // No note: this row has not failed at anything, and a reason code with no sentence put a Latin word under an
            // Arabic line (main, 2026-12-23, P3). The status chip already says «ينتظر».
        }
        else
        {
            // A restart never starts anything on its own: the row comes back paused. But it comes back with
            // the reason it was stopped, so a row the person paused still waits for their press, and a row
            // the app was killed in the middle of may continue when the same download is asked for again.
            job.State = DownloadState.Paused;
            job.UserPaused = r.UserPaused;
            // FolderBlocked is not written to the queue file: it is read back from the reason the row was saved with.
            // Without this a reopened row that was blocked on its folder looked like any paused row, and the
            // person's press of a new folder was treated as an ordinary retry of the same blocked path.
            // Only save_path_blocked, and only with nothing written: name_no_room can also come after bytes exist.
            job.FolderBlocked = job.NoteCode == "save_path_blocked" && !job.UserPaused
                                && job.PartPath.Length == 0 && job.BytesDone == 0 && job.Chunks.Count == 0 && r.Bytes == 0 && (r.Chunks is null || r.Chunks.Count == 0);
            if (job.NoteCode.Length == 0 && job.UserPaused) job.SetNote("user_pause");
            // A row the app was killed in the middle of comes back with no note and no press behind it: it was
            // stopped by the machine, not by the person, and the row says which instead of leaving them to guess.
            if (job.NoteCode.Length == 0 && !job.UserPaused) job.SetNote("interrupted");
        }
        _jobs.Add(job);
    }

    /// <summary>
    /// A row that finished in an earlier session comes back as a finished row, not as a download. Its file is
    /// looked for: a file that is no longer there is a row that says so ("مفقود"), never a row that claims it.
    /// </summary>
    private void RestoreFinished(QueueStore.Record r)
    {
        if (string.IsNullOrWhiteSpace(r.Id) || string.IsNullOrWhiteSpace(r.Name)) return;
        if (_jobs.Any(j => j.Id == r.Id)) return;
        var request = new DownloadRequest
        {
            Url = string.IsNullOrEmpty(r.PageUrl) ? (r.Url ?? "") : "",
            PageUrl = r.PageUrl,
            Title = r.Title ?? r.Name ?? "video.mp4",
            Quality = r.Quality ?? "",
            Folder = r.DestDir ?? "",
            PosterUrl = r.PosterUrl ?? "",
            Synopsis = r.Synopsis ?? "",
            GroupKey = r.GroupKey ?? "",
            EpisodeLabel = r.EpisodeLabel ?? "",
            Season = r.Season,
            Episode = r.Episode,
            ExpectedSize = r.ExpectedSize,
        };
        var job = new Job(request, r.DestDir ?? _settings.Folder) { Id = r.Id! };
        job.FinalPath = r.FinalPath ?? "";
        job.Total = r.Total;
        job.BytesDone = r.Bytes > 0 ? r.Bytes : (r.Total ?? 0);
        job.SizeKnown = r.SizeKnown;
        job.Integrity = VerifiedOnDisk(r.Integrity ?? "", r.FinalPath ?? "", r.Total, r.Bytes, r.CompletedAt);
        job.CompletedAt = r.CompletedAt;
        job.State = string.Equals(r.Status, "canceled", StringComparison.OrdinalIgnoreCase)
            ? DownloadState.Canceled
            : DownloadState.Done;
        // A record needs a length to be checkable. A history row that carries none - an old or a damaged one -
        // is still a finished row in the list, but it is not a claim about whatever file sits at the path: the
        // twelve-byte stub case is exactly a record with no length and a file wearing the name.
        if (job.State == DownloadState.Done && File.Exists(job.FinalPath) && (r.Total is > 0 || r.Bytes > 0))
            RecordCompleted(job);
        if (job.State == DownloadState.Done && job.FinalPath.Length > 0 && !File.Exists(job.FinalPath))
        {
            job.SetNote("file_gone");
            job.NoteWhy = job.FinalPath;
        }
        _jobs.Add(job);
    }

    public async Task ShutdownAsync()
    {
        if (_loopCts is not null) _loopCts.Cancel();
        if (_loop is not null)
        {
            try { await _loop.ConfigureAwait(false); } catch (OperationCanceledException) { }
        }
        foreach (var job in SnapshotJobs())
        {
            // The app is closing, not the person pressing Pause: the row must not come back saying he stopped it.
            if (job.State is DownloadState.Running or DownloadState.Verifying or DownloadState.Pausing)
                job.StopCause = StopCause.Shutdown;
            job.Cts?.Cancel();
        }
        foreach (var job in SnapshotJobs())
        {
            if (job.Worker is not null)
            {
                try { await job.Worker.ConfigureAwait(false); } catch { /* stopping */ }
            }
        }
        SaveNow(flush: true);
        _hosts.Save(force: true);
    }

    public async ValueTask DisposeAsync()
    {
        await ShutdownAsync().ConfigureAwait(false);
        _client.Dispose();
        _loopCts?.Dispose();
    }

    // ---- the queue -------------------------------------------------------------------------

    public Task<DownloadRow> AddAsync(DownloadRequest request, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(request.Url) && string.IsNullOrWhiteSpace(request.PageUrl))
            throw new ArgumentException("a download needs a file address or a page to resolve one from", nameof(request));

        lock (_lock)
        {
            var key = DedupKey(request);
            var existing = _jobs.FirstOrDefault(j => j.IsLive && DedupKeyOf(j) == key);
            if (existing is not null)
            {
                // The row the app made at the press, before its read landed (item 14): this request is that read. It
                // takes the link, the quality and the size, keeps its id and its place, and starts.
                if (existing.State == DownloadState.Queued && string.IsNullOrEmpty(existing.Url)
                    && !string.IsNullOrWhiteSpace(request.Url))
                {
                    existing.Url = request.Url;
                    existing.OrigUrl = request.Url;
                    if (!string.IsNullOrWhiteSpace(request.Title)) { existing.Title = request.Title; existing.Name = FileNames.Sanitize(request.Title); }
                    if (!string.IsNullOrWhiteSpace(request.Quality)) existing.Quality = request.Quality;
                    if (!string.IsNullOrWhiteSpace(request.Referer)) existing.Referer = request.Referer;
                    if (!string.IsNullOrWhiteSpace(request.PosterUrl)) existing.PosterUrl = request.PosterUrl;
                    if (request.ExpectedSize > 0) { existing.ExpectedSize = request.ExpectedSize; existing.SizeKnown = true; }
                    SaveNow();
                    Restart(existing.Id, clearFailure: true);
                    return Task.FromResult(existing.Snapshot(Now()));
                }
                // The same download asked for again continues from the bytes already on the disk instead of
                // starting a second copy. A row the person paused stays paused: only their press brings it
                // back. A row the app was killed in the middle of continues, because the request in hand is
                // the person asking for that file again.
                // A row blocked on its folder, asked for again with a different folder, is the person choosing
                // where to save it: the same row (same identity) is retargeted, with the decision made before any
                // restart. If the retarget cannot be done and saved the row stays exactly as it was, and is not
                // restarted into the same failure.
                if (IsBlockedWithNothingWritten(existing) && !SamePath(ResolveFolder(request), existing.DestDir))
                {
                    var moved = RetargetCore(existing, ResolveFolder(request));
                    if (moved.Ok) Diag(existing, "retarget", "row retargeted to the requested folder; starting");
                    if (moved.Ok) Restart(existing.Id, clearFailure: false);
                    return Task.FromResult(existing.Snapshot(Now()));
                }
                if (existing.State is DownloadState.Paused or DownloadState.Failed
                    && !existing.UserPaused && !existing.RestoreFailed)
                {
                    Restart(existing.Id, clearFailure: true);
                }
                return Task.FromResult(existing.Snapshot(Now()));
            }

            var folder = string.IsNullOrWhiteSpace(request.Folder)
                ? (_defaultFolder.Length > 0 ? _defaultFolder : _settings.Folder)
                : request.Folder;
            if (string.IsNullOrWhiteSpace(folder)) folder = DefaultFolder();
            // The mobile app's shape, which he expects on the desktop too: a series saves into a folder named
            // after the series, one folder for the whole show and no season subfolders.
            if (!string.IsNullOrWhiteSpace(request.GroupKey))
                folder = System.IO.Path.Combine(folder, FileNames.Sanitize(request.GroupKey, "Series"));
            // A file sitting where the folder should be, a locked or read-only parent, a bad drive letter: the press
            // still gets its row, and the row names the folder and says what to change. Throwing out of AddAsync
            // lost the row and, in a batch, every valid row queued after it.
            string? folderProblem = null;
            try { Directory.CreateDirectory(folder); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException
                                      or NotSupportedException or System.Security.SecurityException)
            {
                folderProblem = e.GetType().Name;
            }

            var host = HostOf(request.Url);
            var hostCap = Math.Max(1, Math.Min(ConnPolicy.Max, _hosts.Cap(host)));
            // The policy's number, never above the fixed count: a host measured as fast does not get more than
            // every other transfer gets, and a host measured as slow gets fewer (2, or 1 when it cannot range).
            // The setting is a ceiling on what this file may ask for, clamped to 1..4; 0 means the policy
            // chooses alone, exactly as it did before the setting existed. The policy keeps the last word on the
            // way down: a refusal still lowers the count for the host and for this file.
            int asked = _connectionsSetting <= 0
                ? ConnPolicy.Start
                : Math.Clamp(_settings.ConnectionsPerFile, 1, MaxConnectionsPerFile);
            // A number the person set is the number the plan starts at, not a ceiling it creeps towards: choosing eight
            // and watching one connection is a setting that reads as broken. The policy still gives connections back
            // when two measured windows bring no gain, and a host that refused a count is never asked for it again -
            // hostCap carries that - so the ceiling is real from the first request without flooding a weak server.
            // An explicit number outranks the policy's preemptive caution: the plan starts at what the person asked for.
            // The caution stays, as a reaction - a host that answers 403/401/429 or a challenge still pins itself to two
            // through _hosts.Cap and the refusal path, and a host measured as slow still gets fewer. What is not allowed
            // is a guess made before the site has said anything capping a number the person chose.
            var startConnections = _connectionsSetting > 0
                ? Math.Max(1, asked)
                : Math.Max(1, Math.Min(Math.Min(asked, ConnPolicy.Start), Math.Min(hostCap, _hosts.PreferredConnections(host, hostCap))));
            var job = new Job(request, folder);
            // Only a row a press made carries a first-byte clock. A row restored from the queue file has no press
            // behind it, and giving it one would fail it for the app being closed.
            job.FirstByteFrom = request.FirstByteFrom;
            job.Policy = new ConnPolicy(startConnections,
                _connectionsSetting <= 0 ? hostCap : Math.Min(hostCap, asked));
            // The plan this row is about to make uses this number, and it used to be the policy's start whatever the
            // setting said: a person who asked for one connection still got four ranges. The setting is the count the
            // plan is cut with, and the policy only moves it afterwards.
            job.Connections = startConnections;
            if (folderProblem is not null)
            {
                job.PartPath = "";
                job.FolderBlocked = true;
                job.SetNote("save_path_blocked", Arabic.Say("save_path_blocked", ("folder", folder)));
                job.NoteWhy = folder;
                job.State = DownloadState.Paused;
                Diag(job, "save-path", folderProblem + " creating " + folder);
            }
            else try
            {
                job.PartPath = PartFileName(job);
            }
            catch (FileNames.NoRoomForNameException)
            {
                // The folder plus this title is longer than Windows allows. The press still gets its row, and
                // the row says what is wrong and what to change; throwing out of AddAsync lost both.
                job.PartPath = "";
                job.FolderBlocked = true;
                job.SetNote("name_no_room", Arabic.Say("name_no_room"));
                job.NoteWhy = folder;
                job.State = DownloadState.Paused;
            }
            _jobs.Add(job);
            var row = job.Snapshot(Now());
            RowAdded?.Invoke(this, row);
            return Task.FromResult(row);
        }
    }

    /// <summary>
    /// A press the app has not read yet, on the disk from the moment it is made (main, 2026-12-23, item 14). The row
    /// carries the title, the quality and the page; it has no link and no bytes yet. It is written to queue.json here
    /// rather than at the first byte, so a person who closes the app before the read lands gets the row back instead of
    /// losing the download he asked for.
    /// </summary>
    public Task<DownloadRow> AddPendingAsync(DownloadRequest request, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(request.PageUrl) && string.IsNullOrWhiteSpace(request.Url))
            throw new ArgumentException("a pending row needs a page or a file address", nameof(request));
        DownloadRow row;
        lock (_lock)
        {
            var key = DedupKey(request);
            var existing = _jobs.FirstOrDefault(j => j.IsLive && DedupKeyOf(j) == key);
            if (existing is not null) return Task.FromResult(existing.Snapshot(Now()));
            var folder = string.IsNullOrWhiteSpace(request.Folder)
                ? (_defaultFolder.Length > 0 ? _defaultFolder : _settings.Folder)
                : request.Folder;
            if (string.IsNullOrWhiteSpace(folder)) folder = DefaultFolder();
            if (!string.IsNullOrWhiteSpace(request.GroupKey))
                folder = System.IO.Path.Combine(folder, FileNames.Sanitize(request.GroupKey, "Series"));
            var job = new Job(request, folder) { State = DownloadState.Queued, Mode = JobMode.Pending };
            job.AwaitingAppRead = true;
            job.PartPath = "";
            _jobs.Add(job);
            SaveNow();
            row = job.Snapshot(Now());
        }
        try { RowAdded?.Invoke(this, row); } catch { /* a subscriber's failure is not the engine's */ }
        return Task.FromResult(row);
    }

    /// <summary>
    /// The read that landed: the same row takes the link, the quality and the size the page announced, and starts. The
    /// row keeps its id and its place, so the person sees one row from the press to the download.
    /// </summary>
    public async Task<DownloadRow?> PromoteAsync(string id, DownloadRequest request)
    {
        Job? job;
        lock (_lock)
        {
            job = _jobs.FirstOrDefault(j => j.Id == id);
            if (job is null) return null;
            if (!string.IsNullOrWhiteSpace(request.Url)) { job.Url = request.Url; job.OrigUrl = request.Url; }
            if (!string.IsNullOrWhiteSpace(request.Title)) { job.Title = request.Title; job.Name = FileNames.Sanitize(request.Title); }
            if (!string.IsNullOrWhiteSpace(request.Quality)) job.Quality = request.Quality;
            if (!string.IsNullOrWhiteSpace(request.Referer)) job.Referer = request.Referer;
            if (!string.IsNullOrWhiteSpace(request.PosterUrl)) job.PosterUrl = request.PosterUrl;
            if (request.ExpectedSize > 0) { job.ExpectedSize = request.ExpectedSize; job.SizeKnown = true; }
            job.AwaitingAppRead = false;
            job.State = DownloadState.Queued;
            SaveNow();
        }
        await Restart(id, clearFailure: true);
        lock (_lock) return _jobs.FirstOrDefault(j => j.Id == id)?.Snapshot(Now());
    }

    /// <summary>The engine's own queue file: %LOCALAPPDATA%\Downseed\queue.json on Windows.</summary>
    public static string DefaultQueueFile() => QueueStore.DefaultPath();

    public static string DefaultFolder()
    {
        string downloads = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var candidates = new[]
        {
            System.IO.Path.Combine(downloads, "Downloads", "Downseed"),
            System.IO.Path.Combine(downloads, "Downseed"),
        };
        foreach (var c in candidates)
        {
            try { Directory.CreateDirectory(c); return c; } catch { /* try the next */ }
        }
        return downloads;
    }

    private static string DedupKey(DownloadRequest request) =>
        (string.IsNullOrWhiteSpace(request.PageUrl) ? request.Url : request.PageUrl)!.Trim().TrimEnd('/').ToLowerInvariant()
        + "|" + (request.Quality ?? "").Trim().ToLowerInvariant();

    private static string DedupKeyOf(Job job) =>
        (string.IsNullOrWhiteSpace(job.PageUrl) ? job.OrigUrl : job.PageUrl)!.Trim().TrimEnd('/').ToLowerInvariant()
        + "|" + (job.Quality ?? "").Trim().ToLowerInvariant();

    public Task PauseAsync(string id)
    {
        Job? job;
        lock (_lock) job = _jobs.FirstOrDefault(j => j.Id == id);
        if (job is null) return Task.CompletedTask;
        if (job.State is DownloadState.Running or DownloadState.Verifying)
        {
            // The press landed and the worker has not stopped yet: saying "paused" now would be the row
            // claiming something the disk contradicts.
            job.StopCause = StopCause.User;
            job.State = DownloadState.Pausing;
            Notify(job);
            job.Cts?.Cancel();
        }
        else if (job.State == DownloadState.Pausing)
        {
            // A second press while the first is still winding down. If the worker is already gone, the row
            // would sit in Pausing for ever with nothing left to settle it, so settle it now.
            if (job.Worker is null || job.Worker.IsCompleted)
            {
                job.State = DownloadState.Paused;
                job.UserPaused = true;
                job.SetNote("user_pause");
                job.NoteWhy = "";
                job.RetryAt = default;
                Notify(job);
                SaveNow();
            }
        }
        else if (job.State is DownloadState.Queued or DownloadState.Retrying)
        {
            job.State = DownloadState.Paused;
            job.UserPaused = true;
                job.SetNote("user_pause");
            job.NoteWhy = "";
            job.RetryAt = default;
            Notify(job);
            SaveNow();
        }
        return Task.CompletedTask;
    }

    /// <summary>
    /// The person's explicit press to save a blocked row in a folder they chose. It is deliberately narrow: only a
    /// Paused row whose own folder could not be made, with no part file and no bytes, and not a row they paused.
    /// The new folder is proved usable first (made, a probe file written and removed); the new address is then
    /// written to the queue file, and only when that write succeeded does the row start. Any failure at any step
    /// leaves the row exactly as it was. Nothing is moved: there is nothing to move.
    /// </summary>
    private RetargetResult Refused(Job? job, string code, string arabic, string detail)
    {
        if (job is not null)
        {
            job.RetargetCode = code;
            job.RetargetDetail = Redact(detail);
            Diag(job, "retarget", "refused: " + code + (detail.Length > 0 ? " (" + Redact(detail) + ")" : ""));
            Notify(job);
        }
        return new RetargetResult(false, code, arabic, Redact(detail));
    }

    private RetargetResult RetargetCore(Job? job, string newFolder)
    {
        if (job is null || job.State != DownloadState.Paused || !job.FolderBlocked || job.UserPaused
            || job.PartPath.Length > 0 || job.BytesDone > 0 || job.Chunks.Count > 0
            || job.NoteCode is not ("save_path_blocked" or "name_no_room"))
            return Refused(job, "retarget_not_allowed", Arabic.Sentence("retarget_not_allowed"), "");

        string candidate, part;
        try
        {
            if (string.IsNullOrWhiteSpace(newFolder)) throw new ArgumentException("no folder");
            // A relative path is resolved against the process's working directory, which in the installed app is the
            // folder the exe sits in - not somewhere a person meant (main, 2026-12-23, P4). It is refused like any other
            // bad path rather than quietly becoming a place inside the program's own folder.
            var asked = newFolder.Trim();
            if (!System.IO.Path.IsPathFullyQualified(asked)) throw new ArgumentException("not an absolute path");
            candidate = System.IO.Path.GetFullPath(asked);
            // A trailing separator is the same folder: trimmed here so the record and the comparison see one path.
            candidate = candidate.Length > System.IO.Path.GetPathRoot(candidate)!.Length
                ? candidate.TrimEnd(System.IO.Path.DirectorySeparatorChar, System.IO.Path.AltDirectorySeparatorChar)
                : candidate;
            Directory.CreateDirectory(candidate);
            var probe = System.IO.Path.Combine(candidate, ".downseed-probe-" + Guid.NewGuid().ToString("N")[..8]);
            File.WriteAllText(probe, "x");
            File.Delete(probe);
            part = System.IO.Path.Combine(candidate, FileNames.FitToFolder(job.Name, candidate) + "." + job.Id + ".part");
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException
                                  or NotSupportedException or System.Security.SecurityException
                                  or FileNames.NoRoomForNameException)
        {
            return Refused(job, "retarget_folder_unusable",
                Arabic.Sentence("retarget_folder_unusable", ("folder", newFolder ?? "")),
                e.GetType().Name + " 0x" + e.HResult.ToString("X8"));
        }

        var old = (job.DestDir, job.PartPath, job.FolderBlocked, job.NoteCode, job.NoteWhy, job.NoteSentence, job.State, job.AutoAt);
        job.DestDir = candidate;
        job.PartPath = part;
        job.FolderBlocked = false;
        job.ClearNote();
        SaveNow(flush: true);
        var failedWrite = QueueError;
        if (_stateFromNewerVersion is not null || failedWrite is not null)
        {
            (job.DestDir, job.PartPath, job.FolderBlocked, job.NoteCode, job.NoteWhy, job.NoteSentence, job.State, job.AutoAt) = old;
            SaveNow(flush: true);   // best effort: the file on disk still has the old folder if this fails too
            Notify(job);
            return Refused(job, "retarget_not_saved", Arabic.Sentence("retarget_not_saved"),
                           _stateFromNewerVersion is not null ? "state file is from a newer version" : Redact(failedWrite ?? ""));
        }

        job.RetargetCode = "retargeted";
        job.RetargetDetail = "";
        return new RetargetResult(true, "", "");
    }

    public async Task<RetargetResult> RetargetAsync(string id, string newFolder)
    {
        Job? job;
        lock (_lock) job = _jobs.FirstOrDefault(j => j.Id == id);
        RetargetResult result;
        lock (_lock) result = RetargetCore(job, newFolder);
        if (result.Ok) await Restart(id, clearFailure: false).ConfigureAwait(false);
        return result;
    }

    /// <summary>
    /// Puts one row in a folder the person chose (main, 2026-12-23, item 8). The rule is the row's own bytes: a row that
    /// has written nothing can be sent anywhere, and a row with a part file or a chunk map cannot, because moving it
    /// would mean moving bytes that are already on the disk under another name. It does not start anything - a queued
    /// row stays queued in its new folder, and a paused row stays paused - so a press here is a decision about where,
    /// not a press that quietly starts a download.
    /// </summary>
    public Task<RetargetResult> SetFolderAsync(string id, string newFolder)
    {
        Job? job;
        lock (_lock) job = _jobs.FirstOrDefault(j => j.Id == id);
        if (job is null) return Task.FromResult(Refused(job, "folder_not_changeable", Arabic.Sentence("folder_not_changeable"), ""));
        // What counts is the bytes, not the address they would go to: the part's path is written down when the row is
        // made, so "it has a part path" would refuse every queued row. A part on the disk with a length, a chunk the row
        // has claimed, or a recorded offset are the three ways a row has something to lose by moving.
        if (job.State is DownloadState.Running or DownloadState.Verifying or DownloadState.Done
            or DownloadState.Canceled or DownloadState.Failed
            || job.BytesDone > 0 || job.Chunks.Count > 0 || PartHasBytes(job))
            return Task.FromResult(Refused(job, "folder_not_changeable", Arabic.Sentence("folder_not_changeable"), ""));

        string candidate, part;
        try
        {
            if (string.IsNullOrWhiteSpace(newFolder)) throw new ArgumentException("no folder");
            // A relative path is resolved against the process's working directory, which in the installed app is the
            // folder the exe sits in (main, 2026-12-23, P4). Refused like any other bad path.
            var asked = newFolder.Trim();
            if (!System.IO.Path.IsPathFullyQualified(asked)) throw new ArgumentException("not an absolute path");
            candidate = System.IO.Path.GetFullPath(asked);
            candidate = candidate.Length > System.IO.Path.GetPathRoot(candidate)!.Length
                ? candidate.TrimEnd(System.IO.Path.DirectorySeparatorChar, System.IO.Path.AltDirectorySeparatorChar)
                : candidate;
            Directory.CreateDirectory(candidate);
            var probe = System.IO.Path.Combine(candidate, ".downseed-probe-" + Guid.NewGuid().ToString("N")[..8]);
            File.WriteAllText(probe, "x");
            File.Delete(probe);
            part = System.IO.Path.Combine(candidate, FileNames.FitToFolder(job.Name, candidate) + "." + job.Id + ".part");
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException
                                  or NotSupportedException or System.Security.SecurityException
                                  or FileNames.NoRoomForNameException)
        {
            return Task.FromResult(Refused(job, "retarget_folder_unusable",
                Arabic.Sentence("retarget_folder_unusable", ("folder", newFolder ?? "")),
                e.GetType().Name + " 0x" + e.HResult.ToString("X8")));
        }

        // The same folder asked for again is not a change (main, 2026-12-23, P4): ok=True over a path that already was
        // the row's folder reads like a move that happened, and the window says nothing because it believes it did.
        if (SamePath(job.DestDir, candidate))
            return Task.FromResult(new RetargetResult(false, "folder_same", Arabic.Sentence("folder_same")));
        // The same folder asked for again is not a change (main, 2026-12-23, P4).
        if (SamePath(job.DestDir, candidate))
            return Task.FromResult(new RetargetResult(false, "folder_same", Arabic.Sentence("folder_same")));
        lock (_lock)
        {
            job.DestDir = candidate;
            job.PartPath = part;
            job.FolderBlocked = false;
            job.ClearNote();
        }
        SaveNow(flush: true);
        if (_stateFromNewerVersion is not null || QueueError is not null)
            return Task.FromResult(Refused(job, "retarget_not_saved", Arabic.Sentence("retarget_not_saved"), ""));
        Diag(job, "folder", "set by a press");
        Notify(job);
        return Task.FromResult(new RetargetResult(true, "", ""));
    }

    /// <summary>Whether the row's part file already holds a byte: the one thing a move cannot undo.</summary>
    private static bool PartHasBytes(Job job)
    {
        try
        {
            return job.PartPath.Length > 0 && File.Exists(job.PartPath) && new FileInfo(job.PartPath).Length > 0;
        }
        catch (IOException) { return true; }   // a part that cannot be read is not a part to move
    }

    private static bool IsBlockedWithNothingWritten(Job j) =>
        j.State == DownloadState.Paused && j.FolderBlocked && !j.UserPaused && j.PartPath.Length == 0
        && j.BytesDone == 0 && j.Chunks.Count == 0 && j.NoteCode is "save_path_blocked" or "name_no_room";

    private string ResolveFolder(DownloadRequest request)
    {
        var folder = string.IsNullOrWhiteSpace(request.Folder) ? _settings.Folder : request.Folder;
        if (string.IsNullOrWhiteSpace(folder)) folder = DefaultFolder();
        if (!string.IsNullOrWhiteSpace(request.GroupKey))
            folder = System.IO.Path.Combine(folder, FileNames.Sanitize(request.GroupKey, "Series"));
        return folder;
    }

    private static bool SamePath(string a, string b)
    {
        try
        {
            return string.Equals(System.IO.Path.GetFullPath(a).TrimEnd('/', '\\'), System.IO.Path.GetFullPath(b).TrimEnd('/', '\\'),
                                 OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);
        }
        catch (ArgumentException) { return string.Equals(a, b, StringComparison.Ordinal); }
    }

    /// <summary>What AddAsync would do with this request. Reads only: nothing is created, started or changed.</summary>
    public AddPlan PreflightAdd(DownloadRequest request)
    {
        lock (_lock)
        {
            var key = DedupKey(request);
            var existing = _jobs.FirstOrDefault(j => j.IsLive && DedupKeyOf(j) == key);
            if (existing is null) return new AddPlan(AddPlanKind.New, "", false);
            bool retarget = IsBlockedWithNothingWritten(existing) && !SamePath(ResolveFolder(request), existing.DestDir);
            return new AddPlan(retarget ? AddPlanKind.RetargetsBlockedRow : AddPlanKind.SameAsExisting, existing.Id, retarget);
        }
    }

    /// <summary>
    /// The person's answer to the restart prompt: keep the bytes already on the disk, or start the file over.
    ///
    /// Only the start-over side does anything new. Keep clears what stopped the row on ranges - the range-lost
    /// count, the single-connection verdict, the range-lost reason, the scheduled restart - and resumes, so the
    /// bytes and the row's identity are exactly as they were. Start over deletes the part file and the chunk plan
    /// and starts from zero, and the row keeps its id, its group key, its place in the queue, its title, its page
    /// link and its quality: that is the whole reason this is not CancelAsync plus AddAsync, which would lose the
    /// row and put a new one at the end of the queue.
    /// </summary>
    public async Task<RestartResult> RestartAsync(string id, bool keepBytes)
    {
        Job? job;
        lock (_lock) job = _jobs.FirstOrDefault(j => j.Id == id);
        if (job is null) return new RestartResult(false, "restart_not_allowed", Arabic.Sentence("restart_not_allowed"), keepBytes);
        if (job.State is not (DownloadState.Paused or DownloadState.Failed) || job.RestoreFailed)
            return new RestartResult(false, "restart_not_allowed", Arabic.Sentence("restart_not_allowed"), keepBytes);

        if (keepBytes)
        {
            // The bytes stay, and so does everything that points at them. Only the verdict that the file cannot be
            // continued is cleared, because that verdict is what the person was answering.
            job.RangeLostStops = 0;
            job.ForceSingle = false;
            if (job.NoteCode is "range_lost" or "range_restart_cost" or "range_lost_spent" or "file_changed")
            {
        job.ClearNote();
            }
            job.AutoAt = default;
            Diag(job, "retarget", "restart: the bytes are kept, " + job.BytesDone + " of them");
            Notify(job);
            SaveNow(flush: true);
        }
        else
        {
            // Start over: the part file goes and the plan goes with it. Nothing else about the row changes.
            string part = job.PartPath;
            DiscardChunks(job);
            job.ForceSingle = false;
            job.RangeLostStops = 0;
            job.ChangesSeen = 0;
            job.StaleTwice = false;
            job.Total = null;
            job.SizeKnown = false;
            job.Etag = "";
        job.ClearNote();
            job.AutoAt = default;
            try
            {
                if (part.Length > 0 && File.Exists(part)) File.Delete(part);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                // The bytes are still there, so say that the file could not be removed rather than pretending it
                // was: the next run overwrites it from the start anyway.
                job.SetNote("part_delete_failed", Arabic.Say("part_delete_failed", ("folder", job.DestDir)));
                job.NoteWhy = e.Message;
                Notify(job);
                return new RestartResult(false, "part_delete_failed",
                    Arabic.Sentence("part_delete_failed", ("folder", job.DestDir)), false, e.GetType().Name);
            }
            Diag(job, "retarget", "restart: started over, the bytes on the disk were removed");
            Notify(job);
            SaveNow(flush: true);
        }

        await Restart(id, clearFailure: true).ConfigureAwait(false);
        return new RestartResult(true, keepBytes ? "restart_kept" : "restart_started_over", "", keepBytes);
    }

    // ---- the three compositions ---------------------------------------------------------------------------
    //
    // These live here, not in the window, so the rule cannot drift between the menu, the tray and a keyboard
    // shortcut. Each returns its own numbers, because the awkward cases are the ones a person notices: a row that
    // was left alone has to be named, and a clear that leaves a partial file has to say how many.

    /// <summary>
    /// Pause everything. A row that is running or queued on a server known not to support resuming is left alone,
    /// because pausing it throws its progress away; the first one left is named and the rest are counted.
    /// <paramref name="system"/> is the machine's own pause - a shutdown, a sleep - and that one takes every row,
    /// including those: they come back as interrupted rather than as a pause the person made, so the window offers
    /// Continue instead of pretending he pressed something.
    /// </summary>
    public async Task<BulkResult> PauseAllAsync(bool system = false) => await PauseRowsAsync(null, system).ConfigureAwait(false);

    /// <summary>
    /// Pause the rows named, by the same rules the whole queue uses. A card that carries one control for a series asks
    /// for exactly this: the members it holds, the rule that already knows a verifying row cannot be paused, and the
    /// count of what was left alone. Two controls answering the same press differently was the defect; one rule scoped
    /// to a set of ids is the answer.
    /// </summary>
    public async Task<BulkResult> PauseRowsAsync(IReadOnlyCollection<string>? only, bool system = false)
    {
        int affected = 0, skipped = 0;
        string firstSkipped = "";
        foreach (var job in SnapshotJobs())
        {
            if (only is not null && !only.Contains(job.Id)) continue;
            if (job.State is DownloadState.Done or DownloadState.Canceled or DownloadState.Failed) continue;
            if (!system && (job.State is DownloadState.Running or DownloadState.Queued) && !Resumable(job))
            {
                // Its bytes would go with the pause: leave it running and say so once.
                skipped++;
                if (firstSkipped.Length == 0) firstSkipped = job.Id;
                continue;
            }
            await PauseCore(job.Id, userPause: !system).ConfigureAwait(false);
            affected++;
        }
        return new BulkResult(affected, skipped, firstSkipped);
    }

    /// <summary>
    /// Resume every row that is waiting for a press. A row parked on a clock keeps its place and is not forced: it
    /// is already on its way back, and dragging it forward would spend a request the host asked us not to make.
    /// </summary>
    public async Task<BulkResult> ResumeAllAsync() => await ResumeRowsAsync(null).ConfigureAwait(false);

    /// <summary>Resume the rows named, by the same rules the whole queue uses.</summary>
    public async Task<BulkResult> ResumeRowsAsync(IReadOnlyCollection<string>? only)
    {
        int affected = 0, skipped = 0;
        string firstSkipped = "";
        foreach (var job in SnapshotJobs())
        {
            if (only is not null && !only.Contains(job.Id)) continue;
            if (job.State != DownloadState.Paused) continue;
            // CanResume is what the window reads to hide the press, so the engine must not perform what the window
            // refuses to offer: a row waiting on a person would be walked into the same gate again and counted as
            // resumed, which is the one number a person uses to check that the button did something.
            if (job.AutoAt != default || job.RestoreFailed || !job.CanResume)
            {
                skipped++;
                if (firstSkipped.Length == 0) firstSkipped = job.Id;
                continue;
            }
            await Restart(job.Id, clearFailure: false).ConfigureAwait(false);
            affected++;
        }
        return new BulkResult(affected, skipped, firstSkipped);
    }

    /// <summary>
    /// Take the finished rows out of the list: done, cancelled and failed. No file is deleted - not the finished
    /// file and not a failed row's part file, because those bytes are the only thing a retry can use - and the
    /// count of parts left behind comes back in the result so the window can say it.
    /// </summary>
    public Task<BulkResult> ClearFinishedAsync()
    {
        var gone = new List<(int Index, Job Job)>();
        lock (_lock)
        {
            for (var i = _jobs.Count - 1; i >= 0; i--)
            {
                var job = _jobs[i];
                if (job.State is DownloadState.Done or DownloadState.Canceled or DownloadState.Failed)
                {
                    _jobs.RemoveAt(i);
                    gone.Add((i, job));
                }
            }
            gone.Reverse();
            // The rows the last clear took away, with the place each one held. A clear touches no file, so the one
            // press that removes several rows at once is the one action that can be given back whole.
            _clearedFinished = gone;
        }
        int parts = 0;
        foreach (var (_, job) in gone)
        {
            if (job.PartPath.Length > 0 && File.Exists(job.PartPath)) parts++;
            RowRemoved?.Invoke(this, job.Id);
        }
        if (gone.Count > 0) SaveNow(flush: true);
        return Task.FromResult(new BulkResult(gone.Count, PartsKept: parts));
    }

    /// <summary>The rows the last clear removed, in the order they held, for the one press that puts them back.</summary>
    private List<(int Index, Job Job)>? _clearedFinished;

    /// <summary>
    /// Puts back the rows the last «مسح المنتهية» removed, at the places they held. Only the most recent clear is
    /// undoable, and undoing it twice is nothing: the list is dropped the moment it is used, so a second press
    /// cannot duplicate a row.
    /// </summary>
    public Task<BulkResult> UndoClearFinishedAsync()
    {
        List<(int Index, Job Job)> back;
        lock (_lock)
        {
            back = _clearedFinished ?? new List<(int, Job)>();
            _clearedFinished = null;
            foreach (var (index, job) in back)
            {
                if (_jobs.Any(j => j.Id == job.Id)) continue;
                _jobs.Insert(Math.Clamp(index, 0, _jobs.Count), job);
            }
        }
        if (back.Count == 0) return Task.FromResult(new BulkResult(0));
        foreach (var (_, job) in back) RowAdded?.Invoke(this, job.Snapshot(Now()));
        SaveNow(flush: true);
        return Task.FromResult(new BulkResult(back.Count));
    }

    /// <summary>
    /// Moves a row to a new place in the queue (main, 2026-12-22). The list's order is the order the queue starts work
    /// in, so a move is a promise about which file starts next: the row takes the place it was asked for, the rows
    /// between it and where it came from shift by one, and the queue is written out, so a restart keeps the order the
    /// person set instead of the order the rows were added.
    ///
    /// The place is clamped to the list: a drag that ends past the last row means "at the end", which is what the
    /// person saw while dragging. A row that is not in the list, or a move to where it already is, changes nothing and
    /// says so - a press that reports a move that did not happen is worse than one that reports nothing.
    /// </summary>
    public Task<bool> MoveAsync(string id, int toIndex)
    {
        var moved = false;
        lock (_lock)
        {
            var from = _jobs.FindIndex(j => string.Equals(j.Id, id, StringComparison.Ordinal));
            if (from >= 0)
            {
                // A move stays inside the row's own group (main, 2026-12-23). The list is flat here and grouped on the
                // screen, so a move by one position swapped a season's first episode with the previous season's last one:
                // [S1E1, S1E2, S2E1, S2E2] with S2E1 moved up became [S1E1, S2, S1E2], two rows changed and the row the
                // person pressed was not one of them. The order is the start order, so this was not a cosmetic bug.
                var key = _jobs[from].GroupKey;
                var low = from;
                while (low > 0 && string.Equals(_jobs[low - 1].GroupKey, key, StringComparison.OrdinalIgnoreCase)) low--;
                var high = from;
                while (high < _jobs.Count - 1 && string.Equals(_jobs[high + 1].GroupKey, key, StringComparison.OrdinalIgnoreCase)) high++;
                var to = Math.Clamp(toIndex, low, high);
                if (to != from)
                {
                    var job = _jobs[from];
                    _jobs.RemoveAt(from);
                    _jobs.Insert(to, job);
                    moved = true;
                }
            }
        }
        if (moved) SaveNow(flush: true);
        return Task.FromResult(moved);
    }

    /// <summary>Whether this row's bytes survive a pause: a single-connection transfer starts again from zero.</summary>
    private static bool Resumable(Job job) => job.Mode != JobMode.Single && !job.ForceSingle;

    private Task PauseCore(string id, bool userPause)
    {
        if (userPause) return PauseAsync(id);
        // The machine is stopping, not the person: the row is paused and nothing marks it as his press, so it can
        // come back by itself and the window can offer Continue.
        Job? job;
        lock (_lock) job = _jobs.FirstOrDefault(j => j.Id == id);
        if (job is null) return Task.CompletedTask;
        if (job.State is DownloadState.Running or DownloadState.Verifying)
        {
            job.StopCause = StopCause.Shutdown;   // not User: the row must not come back saying he stopped it
            job.State = DownloadState.Pausing;
            job.SetNote("interrupted");
            Notify(job);
            job.Cts?.Cancel();
            return Task.CompletedTask;
        }
        if (job.State is DownloadState.Queued or DownloadState.Retrying or DownloadState.Paused)
        {
            job.State = DownloadState.Paused;
            job.UserPaused = false;
            job.SetNote("interrupted");
            job.RetryAt = default;
            job.AutoAt = default;
            Notify(job);
            SaveNow();
        }
        return Task.CompletedTask;
    }

    public Task ResumeAsync(string id) => Restart(id, clearFailure: false);

    public Task RetryAsync(string id) => Restart(id, clearFailure: true);

    private Task Restart(string id, bool clearFailure)
    {
        Job? job;
        lock (_lock) job = _jobs.FirstOrDefault(j => j.Id == id);
        if (job is null) return Task.CompletedTask;
        if (job.State == DownloadState.Done) return Task.CompletedTask;
        // A cancelled row is continued only where its own map says the bytes are there to continue from. A press on a
        // cancelled row that kept nothing is not a continuation: that is a new download, and AddAsync's job.
        if (job.State == DownloadState.Canceled && !job.CanContinueAfterCancel) return Task.CompletedTask;
        if (job.State == DownloadState.Running) return Task.CompletedTask;
        // A row that stopped at a gate is waiting on the site's page, not on this press: resuming it would walk the
        // same gates and end in the same sentence. The window hides the control; the engine refuses it as well, so
        // the two cannot disagree about what a press does. Narrow on purpose - a row whose part went missing is also
        // not resumable, and pressing that one must still start it again.
        if (job.NoteCode == "needs_the_person") return Task.CompletedTask;

        // The press restarts this row: any turn it was holding to probe its host goes back to the queue now,
        // not whenever the row happens to fail next.
        _breaker.ReleaseProbeIfHeld(HostOf(job.Url), job.Id);

        // A press is a new decision by the person, so every budget the last failure spent is given back: the
        // drop count, the fresh-link passes, the refusal code, the range-lost verdict. Without this the first
        // attempt after the press walked straight back into the exhausted ceiling and stopped again.
        job.UserPaused = false;
        job.Attempt = 0;
        job.BusyAttempt = 0;
        job.Drops = 0;
        job.LinkPasses = 0;
        job.Refreshes = 0;
        job.RangeLostStops = 0;
        job.ChangesSeen = 0;
        job.StaleTwice = false;
        job.LastRefusalCode = 0;
        job.LastGoneUrl = "";
        job.LastGoneStatus = 0;
        job.ForceSingle = false;
        job.RetryAt = default;
        job.AutoAt = default;
        job.StopCause = StopCause.None;
        job.ZeroByteAttempts = 0;
        job.ClearNote();
        job.FolderBlocked = false;
        job.Stalled = false;
        if (clearFailure)
        {
            job.GateFails = 0;
            job.RestoreFailed = false;
        }
        if (job.RestoreFailed) return Task.CompletedTask;   // nothing to resume: the bytes are gone
        if (job.PartPath.Length == 0)
        {
            // The row was added while its folder could not be made. The person has had a chance to fix that:
            // try again now, and if it still cannot be made the row says so again instead of running nowhere.
            try
            {
                Directory.CreateDirectory(job.DestDir);
                job.PartPath = PartFileName(job);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException
                                      or NotSupportedException or System.Security.SecurityException
                                      or FileNames.NoRoomForNameException)
            {
                job.PartPath = "";
                job.FolderBlocked = true;
                var blockedCode = e is FileNames.NoRoomForNameException ? "name_no_room" : "save_path_blocked";
                job.SetNote(blockedCode, Arabic.Say(blockedCode, ("folder", job.DestDir)));
                job.NoteWhy = job.DestDir;
                job.State = DownloadState.Paused;
                Notify(job);
                return Task.CompletedTask;
            }
        }
        job.RunGeneration++;                                // the old worker may not write this row any more
        job.State = DownloadState.Queued;
        job.Cts?.Dispose();
        job.Cts = new CancellationTokenSource();
        Notify(job);
        return Task.CompletedTask;
    }

    /// <summary>
    /// The network came back: rows waiting out a countdown because a connection died try again now, not in a minute.
    ///
    /// Measured 2026-12-15: after a cut the ladder waited 8 seconds, then 72, then 142. A person whose connection is
    /// back after two seconds watched a row sit for over a minute with a number that was not moving, and closed the
    /// app. The ladder is for a source that keeps failing while the machine is fine; when the machine's own network
    /// was the problem and it is fixed, the wait has nothing left to wait for.
    ///
    /// Only rows whose last stop was a connection are woken. A row parked because the site refused is not helped by
    /// a network that never left, and waking it would spend the refusal budget on a guess.
    /// </summary>
    /// <summary>What the last wake did, for a log line the caller writes. Read only.</summary>
    public string LastNetworkWake { get; private set; } = "";

    public int WakeWaitingOnNetwork()
    {
        var woken = 0;
        var left = 0;
        foreach (var job in SnapshotJobs())
        {
            if (job.State != DownloadState.Retrying || job.RetryAt == default) continue;
            if (!StoppedByConnection(job)) { left++; continue; }
            job.RetryAt = DateTimeOffset.UtcNow;
            woken++;
            Diag(job, "network", "the network came back: the countdown is dropped and this row tries now");
            Notify(job);
        }
        if (woken > 0) SaveNow(flush: true);
        LastNetworkWake = "rows=" + woken + " left-waiting=" + left;
        return woken;
    }

    /// <summary>Whether this row's last stop was the connection rather than the site.</summary>
    private static bool StoppedByConnection(Job job) => job.NoteCode switch
    {
        "network" or "no_connection" or "dropped" or "ceiling_connection_dropped" or "interrupted" => true,
        _ => false,
    };

    public async Task CancelAsync(string id, bool deleteBytes)
    {
        Job? job;
        lock (_lock) job = _jobs.FirstOrDefault(j => j.Id == id);
        if (job is null) return;
        // A cancelled row is not probing its host any more, whether it is stopping now or was already waiting.
        _breaker.ReleaseProbeIfHeld(HostOf(job.Url), job.Id);
        if (job.Committing)
        {
            // The bytes are whole and the rename is under way: deleting a finished file because the press
            // arrived late would be the app undoing its own work. The press is refused, not swallowed: the row
            // carries the answer, and the finished row keeps it (see the Done block below).
            job.CancelMissed = true;
            job.SetNote("cancel_missed", Arabic.Say("cancel_missed", ("folder", job.DestDir)));
            Notify(job);
            SaveNow();
            return;
        }
        job.State = DownloadState.Canceled;
        job.DeleteBytesOnStop = deleteBytes;
        // The reason a row carried when the person cancelled it is not the reason it is in now. Measured on a frame,
        // 2026-12-15: a row said "ملغى" and under it "النت قطع؛ بنحاول تاني لوحدنا" - a promise of another attempt on
        // a row that will never make one, because the note was written at the cut and the cancel left it there. A
        // cancelled row says one thing, and it is final.
        job.SetNote(deleteBytes ? "cancel_wipe" : "cancel_kept");
        job.NoteWhy = "";
        job.RetryAt = default;
        job.AutoAt = default;
        // And the attempt counter with them: a cancelled row is not on its third try of anything, and a number left
        // over from the cut is the same lie as the sentence was.
        job.Attempt = 0;
        job.Cts?.Cancel();
        Notify(job);

        // The worker holds the part file open. On Windows a delete attempted while it does is a sharing
        // violation, and swallowing that failure is how a cancelled 2 GB film sat on his disk holding 2 GB.
        // So: wait for the worker to let go, then delete, and if the delete still fails the row says so.
        var worker = job.Worker;
        if (worker is not null)
        {
            try { await Task.WhenAny(worker, Task.Delay(TimeSpan.FromSeconds(15))).ConfigureAwait(false); }
            catch { /* the worker's own failure is already on the row */ }
        }
        if (deleteBytes) DeletePartAndReport(job);
        else KeepPartOnDisk(job);
        SaveNow(flush: true);
    }

    /// <summary>
    /// A cancelled row that keeps its bytes has to leave the disk and the record in agreement before the record is
    /// written: the record names chunk positions, and a position that only reached the operating system's cache is a
    /// byte a power cut takes. The save that follows skips a row that is not running, so the flush happens here.
    /// A flush that fails is not hidden: the record then vouches for no bytes, and the row starts its part again.
    /// </summary>
    private void KeepPartOnDisk(Job job)
    {
        if (job.PartPath.Length == 0) return;
        try
        {
            job.Recount();
            FlushPartToDisk(job.PartPath);
            job.LastFlushedBytes = job.BytesDone;
            job.PartDurable = true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            job.PartDurable = false;
            job.NoteWhy = e.Message;
            Diag(job, "cancel", "the part a cancelled row kept would not flush to the disk; the record vouches for no bytes");
        }
    }

    /// <summary>Remove the bytes a cancelled row was holding, and put the failure on the row if it will not go.</summary>
    private void DeletePartAndReport(Job job)
    {
        if (string.IsNullOrEmpty(job.PartPath)) return;
        try
        {
            if (File.Exists(job.PartPath)) File.Delete(job.PartPath);
            job.DeleteBytesOnStop = false;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // Surfaced, not swallowed: the person can delete it, but only if he is told it is there.
                job.SetNote("part_delete_failed", Arabic.Say("part_delete_failed", ("folder", job.DestDir)));
                job.NoteWhy = e.Message;
            Notify(job);
        }
    }

    /// <summary>
    /// Takes a row away. A row that is still writing is refused and says so, because removing it would orphan its
    /// bytes. Every other row is stopped first and then dropped: the token is cancelled, the worker is awaited, and only
    /// then does the row leave the queue. Dropping first is how a deleted row used to keep downloading in the
    /// background and leave a part file behind with nothing pointing at it.
    /// </summary>
    public async Task RemoveAsync(string id, bool keepFile)
    {
        Job? job;
        lock (_lock)
        {
            job = _jobs.FirstOrDefault(j => j.Id == id);
            if (job is null || job.Removed) return;
            // Marked under the lock so the scheduler cannot start it while the removal is in flight, and so a second
            // press on the same row does nothing rather than racing the first.
            job.Removed = true;
        }
        try
        {
            // Removing a row ends any turn it was holding to probe its host: the row will never ask again.
            _breaker.ReleaseProbeIfHeld(HostOf(job.Url), job.Id);
            if (job.State is DownloadState.Running or DownloadState.Verifying or DownloadState.Pausing)
            {
                // Refused, and the row says why: removing a row that is still writing would orphan its bytes.
                job.Removed = false;
                job.SetNote("remove_while_running");
                Notify(job);
                return;
            }

            var worker = job.Worker;
            job.Cts?.Cancel();
            if (worker is not null)
            {
                try { await Task.WhenAny(worker, Task.Delay(TimeSpan.FromSeconds(15))).ConfigureAwait(false); }
                catch { /* already reported on the row */ }
            }

            // The worker can have started in the gap between the check above and the cancel. If it did and it is still
            // writing, the row stays and says why rather than being dropped under a live writer.
            if (job.State is DownloadState.Running or DownloadState.Verifying)
            {
                job.Removed = false;
                job.SetNote("remove_while_running");
                Notify(job);
                return;
            }

            if (!keepFile) DeletePartAndReport(job);
            lock (_lock) _jobs.Remove(job);
            RowRemoved?.Invoke(this, id);
            SaveNow();
        }
        finally
        {
            // A removal that could not finish puts the row back in the scheduler's view; one that finished has already
            // left the queue, so the flag costs nothing.
            lock (_lock)
            {
                if (_jobs.Contains(job)) job.Removed = false;
            }
        }
    }

    // ---- the tick loop ---------------------------------------------------------------------

    private async Task LoopAsync(CancellationToken ct)
    {
        // The tick runs on a thread of its own, not on the pool's. It used to be a PeriodicTimer awaited on the pool,
        // and the kill-resume run of 2026-12-23 measured what that costs: four connections writing left the timer's
        // continuation waiting for a thread, the record was written three times in a 2.7 second transfer, and a kill at
        // 41 MB came back with 1.5 MB recorded - 96% of the work thrown away on a machine where each save takes 2 ms.
        // A dedicated thread cannot be starved by the connections it is watching.
        var thread = new Thread(() =>
        {
            var failures = 0;
            while (!ct.IsCancellationRequested)
            {
                try
                {
                    Tick();
                }
                catch (Exception ex)
                {
                    // A tick must never kill the loop: the next one gets a chance. It must not fail in silence either.
                    // The 2026-12-25 kill-resume run on the real site recorded 134 KB of a 45 MB transfer, and every
                    // candidate for that had already been ruled out - the thread is dedicated, the probe says each save
                    // takes 1-26 ms - which leaves the tick itself: an exception here is caught and dropped, so a loop
                    // that threw on every tick during a transfer would look exactly like a loop with nothing to do.
                    failures++;
                    if (failures == 1 || failures % 200 == 0) TickProbe?.Invoke(failures, ex);
                }
                // Either the tick's clock or a row crossing the checkpoint's byte bound, whichever comes first: the
                // bound is what a kill costs, so it must not wait for the clock.
                var woke = WaitHandle.WaitAny(new[] { ct.WaitHandle, _checkpointWake }, TickMilliseconds);
                if (woke == 0) return;
            }
        })
        {
            IsBackground = true,
            Name = "downseed-tick",
        };
        thread.Start();
        try
        {
            await Task.Delay(Timeout.Infinite, ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            // the loop is being stopped, which is how it ends
        }
        finally
        {
            thread.Join(2000);
        }
    }

    /// <summary>How often the tick runs: four times a second, which is what the timer asked for and what the record's
    /// half-second cadence and the 4 MB rule both assume.</summary>
    private const int TickMilliseconds = 250;

    private void Tick()
    {
        var now = Now();
        foreach (var job in SnapshotJobs())
        {
            UpdateSpeed(job, now);
            WatchStall(job, now);
            WatchFirstByte(job, now);
            // THE BAR FOLLOWS THE DISK. Bytes are written to the part file continuously, but a row used to hear about
            // them only when a chunk finished - and the smallest chunk is 4 MB, so an 8 MB file is two chunks and the
            // row read 0% and then 100%. This announces a running row whose bytes moved, once per tick: the event is
            // throttled, the write path is not touched, and nothing about flushing or durability changes.
            if (job.State == DownloadState.Running && job.BytesDone != job.LastNotifiedBytes)
            {
                job.LastNotifiedBytes = job.BytesDone;
                Notify(job);
            }
        }

        // Fire the waits that are due, then start whatever fits in the slots.
        foreach (var job in SnapshotJobs())
        {
            if (job.State == DownloadState.Retrying && job.RetryAt != default && job.RetryAt <= now)
            {
                job.State = DownloadState.Queued;
                job.RetryAt = default;
                Notify(job);
            }
            if (job.State == DownloadState.Paused && job.AutoAt != default && job.AutoAt <= now && !job.UserPaused)
            {
                if (job.NoteCode == "host_busy_parked")
                {
                    // Every row on a refused host is parked at once. Exactly one of them asks at a time, one
                    // request per ask, and the turn moves on a refusal: forty parked rows are not forty probes.
                    if (!_breaker.TryTakeProbe(HostOf(job.Url), job.Id, now, out var wait))
                    {
                        job.AutoAt = now + wait;
                        continue;
                    }
                    job.ProbeTurn = true;
                }
                job.AutoAt = default;
                job.State = DownloadState.Queued;
                Notify(job);
            }
        }

        // The window, asked before anything starts: a download begun outside the schedule is one the stop would pause a
        // minute later, and the row would then say it stopped rather than that it never should have started. The row
        // carries the sentence, which replaces the queued one - a row waiting for its window is not waiting for a slot.
        var closed = !ScheduleWindow.Open(_settings.ScheduleStart, _settings.ScheduleStop, DateTimeOffset.Now);
        var windowStart = closed && ScheduleWindow.TryRead(_settings.ScheduleStart, out _) ? _settings.ScheduleStart : "";
        foreach (var job in SnapshotJobs())
        {
            if (job.State != DownloadState.Queued) continue;
            if (job.Removed) continue;
            if (_running.ContainsKey(job.Id)) continue;
            // Said once per queued row per tick, before the gate decides: a refusal that never appears can then be told
            // apart from a row the gate was never asked about, and the line carries the gate's own inputs.
            Diagnostic?.Invoke(this, new EngineDiagnostic(job.Id, 0, "", "schedule.gate",
                "closed=" + (closed ? "yes" : "no") + " window='" + _settings.ScheduleStart + "-" + _settings.ScheduleStop
                + "' now=" + DateTimeOffset.Now.ToString("HH:mm", System.Globalization.CultureInfo.InvariantCulture)
                + " state=" + job.State + " running=" + _running.Count + "/" + _filesAtOnce));
            if (closed)
            {
                // Set once per tick and only while the window is shut: the note is the row's own sentence, and it is
                // cleared the moment the window opens, so a row that is merely queued behind others says so instead.
                if (job.NoteCode != "schedule_closed")
                {
                    job.SetNote("schedule_closed", windowStart.Length > 0
                        ? Arabic.Say("schedule_closed", ("start", windowStart))
                        : Arabic.Say("schedule_closed_noStart"));
                    // The note is the row's own sentence, and nothing was telling the window it had changed: the gate
                    // set it on the job every tick and the row kept the sentence it was made with. A refusal the person
                    // cannot read is the same as no refusal at all.
                    Notify(job);
                }
                continue;
            }
            if (job.NoteCode == "schedule_closed")
            {
                job.ClearNote();
                Notify(job);
            }
            if (HoldForNotBefore(job, now)) continue;
            // A row the app has not read yet is not the engine's to start. It exists so the press survives a close, and
            // the app reads it, promotes it with the link it found, and starts it - PromoteAsync does that. Starting it
            // here meant the tick began a row whose page nobody had read: on 2026-12-25 the pending-row step on the
            // runner added a row, the tick picked it up inside the same second, the page could not be read, and the
            // record went back saying the person had paused a row they never saw (main, item 14).
            if (job.AwaitingAppRead) continue;
            if (_running.Count >= _filesAtOnce) break;
            _running[job.Id] = 1;
            job.Cts?.Dispose();
            job.Cts = new CancellationTokenSource();
            var token = job.Cts.Token;
            job.RunGeneration++;
            var generation = job.RunGeneration;
            job.Worker = Task.Run(async () =>
            {
                try
                {
                    await RunJobAsync(job, generation, token).ConfigureAwait(false);
                }
                finally
                {
                    _running.TryRemove(job.Id, out _);
                }
            }, CancellationToken.None);
        }

        // A row's first bytes are written down at once, not at the next tick of the cadence: a kill in the first
        // half second then costs nothing instead of costing everything that had been fetched.
        if (_jobs.Any(j => j.FirstBytesPending))
        {
            foreach (var j in _jobs)
            {
                j.FirstBytesPending = false;
                j.FirstBytesSaved = true;
            }
            SaveNow();
        }
        else if ((now - _lastSave).TotalSeconds >= SaveIntervalSeconds || AnyRowFourMegabytesAhead()) SaveNow();
        _hosts.FlushIfDue();
    }

    /// <summary>
    /// True when a running row has arrived 4 MB past what the saved record says. The cadence is a time rule, and a time
    /// rule at fifteen megabytes a second leaves a whole save interval on the floor when the process dies: the record
    /// is the only thing a restart can read, and the bytes the disk holds are not a map. Four megabytes is the most a
    /// sudden kill can now cost (main, 2026-12-23).
    /// </summary>
    /// <summary>The rule's own step: the most a sudden kill may cost, in bytes rather than in ticks.</summary>
    internal const long CheckpointStep = 4L * 1024 * 1024;

    /// <summary>
    /// Counted where the bytes are written, and the loop is woken the moment the rule's step is crossed. Nothing here
    /// takes a lock or touches the disk: the save itself still happens on the loop's own thread, which is what keeps a
    /// kill-time record equal to what the process wrote (proved 2026-12-25) and what keeps the write path at one add.
    /// </summary>
    private void NoteBytesWritten(Job job, int n)
    {
        if (n <= 0) return;
        var unsaved = Interlocked.Add(ref job.UnsavedBytes, n);
        if (unsaved >= CheckpointStep) _checkpointWake.Set();
    }

    internal bool AnyRowFourMegabytesAhead() => AnyRowFourMegabytesAhead(_jobs);

    /// <summary>The same rule, over any list of rows, so a test can put a map in front of it without a server.</summary>
    internal static bool AnyRowFourMegabytesAhead(IEnumerable<Job> rows)
    {
        const long Step = 4L * 1024 * 1024;
        foreach (var job in rows)
        {
            if (job.State != DownloadState.Running) continue;
            // The map's own sum, not BytesDone: the connections advance their chunk's position, and BytesDone is only
            // recomputed inside a save. Comparing BytesDone with the last saved number therefore compared two stale
            // numbers, the rule almost never fired, and the runner's kill at 73,088,997 bytes still came back with
            // 32,857,238 across four saves (main, 2026-12-23).
            if (job.ChunkBytes() - job.LastSavedBytes >= Step) return true;
        }
        return false;
    }

    private void UpdateSpeed(Job job, DateTimeOffset now)
    {
        if (job.State != DownloadState.Running) return;
        long bytes = job.Recount();
        lock (job.Sync)
        {
            job.Samples.Add((now, bytes));
            while (job.Samples.Count > 2 && (now - job.Samples[0].At).TotalSeconds > SpeedWindow) job.Samples.RemoveAt(0);
            var first = job.Samples[0];
            double span = (now - first.At).TotalSeconds;
            if (span >= 0.5)
            {
                double rate = Math.Max(0, (bytes - first.Bytes) / span);
                job.Speed = rate;
                if (rate > 0) job.LastSpeed = rate;
            }
        }
        if (bytes != job.LastBytes)
        {
            job.LastBytes = bytes;
            job.LastByteAt = now;
            job.LastProgressAt = now;
            if (job.WaitingFirstByte) job.WaitingFirstByte = false;
            if (job.Stalled)
            {
                // The word has to clear itself the moment a byte lands. A state the engine stops holding but never
                // republishes is a row that keeps saying «الاتصال واقف» after the connection came back, which is
                // worse than never saying it at all.
                job.Stalled = false;
                job.StalledAt = 0;
                Notify(job);
            }
        }
        else if ((now - job.LastByteAt).TotalSeconds >= StallVisible && !job.Stalled)
        {
            // The connection is held and has sent nothing: a state, not a stop. The moment a byte lands the
            // row goes back to downloading.
            job.Stalled = true;
            // The number stops where it was when the server went quiet. A buffer still draining keeps writing, and a
            // row that keeps climbing while its own sentence says the connection is stopped is two claims at once.
            job.StalledAt = job.BytesDone;
            Notify(job);
        }
    }

    private void WatchStall(Job job, DateTimeOffset now)
    {
        // Verifying is watched too: the integrity read is the one phase with no bytes moving, so without this the
        // stall guard is off exactly where a verifier that never returns would leave a row stuck for ever.
        if (job.State is not (DownloadState.Running or DownloadState.Verifying)) return;
        if (job.StopCause != StopCause.None) return;   // a stop is already under way: do not relabel it
        if (job.Saving) return;
        if (job.Checking)
        {
            if ((now - job.CheckStartedAt).TotalSeconds < CheckTimeout) return;
            job.StopCause = StopCause.Stall;
            job.Cts?.Cancel();
            return;
        }
        if (job.State != DownloadState.Running) return;
        if ((now - job.LastByteAt).TotalSeconds < StallTimeout) return;
        // The read loop has its own timeout, so this is the outer guard for a server that answers the headers
        // and then holds the connection open for ever. It is a stall, not a press: the row must be able to
        // come back by itself.
        job.StopCause = StopCause.Stall;
        job.Cts?.Cancel();
    }

    private void SaveNow(bool flush = false)
    {
        if (_stateFromNewerVersion is not null) return;
        var jobs = SnapshotJobs();
        // DURABLE WATERMARK: the offsets are read BEFORE the flush, so every byte they claim is on the disk
        // once the flush returns. A hard kill therefore costs at most the bytes written since the last save.
        //
        // The flush is a real one - to the disk, not to the operating system's cache. It used to be
        // `Flush(flush)` with the flag defaulting to false, so every periodic save flushed into the cache and the
        // record could claim bytes that a power cut would take with it: the queue said five megabytes, the disk
        // held four, the preallocated part hid the gap from the length check on restore, and the row finished with
        // a run of zeros inside it that nothing could see. A clean kill never showed it, because the cache
        // survives the process. The cost is a flush every SaveInterval instead of a write into memory.
        foreach (var job in jobs)
        {
            if (job.State != DownloadState.Running) continue;
            job.Recount();
            var handle = job.Part;
            if (handle is null) continue;
            try
            {
                // Flushed through a handle of its own, not the one the connections are writing through: a flush
                // forced on a handle that four workers are writing at the same time surfaced inside the write as an
                // I/O error, which the engine reads - correctly, from where it stands - as a dropped connection, and
                // the row asked for the same range twice. FlushFileBuffers on a second handle flushes the file.
                // Nothing written since the last flush means the record's offsets are already on the disk: the
                // flush would open a handle to write nothing. A terminal save (flush: true) still always flushes.
                // This is not a speed claim. It was measured on a loopback gigabyte and gained nothing there - a row
                // that keeps writing always has new bytes - and its job is the row that is waiting on a slow server:
                // it should not have a handle opened and flushed twice a second to put nothing on the disk.
                if (flush || job.BytesDone != job.LastFlushedBytes)
                {
                    FlushPartToDisk(job.PartPath);
                    job.LastFlushedBytes = job.BytesDone;
                }
                job.PartDurable = true;   // the bytes just named are on the disk; the record follows the flush
            }
            catch (IOException)
            {
                // a flush that fails is recorded by the next attempt; the offsets stay a lower bound
                job.PartDurable = false;
            }
            catch (ObjectDisposedException)
            {
                // the commit closed it between the read of the offsets and this flush: the bytes it wrote were
                // flushed by the commit itself, so the record is still a lower bound
                job.PartDurable = true;
            }
        }
        // What hosts asked for goes into the file on its own, apart from any row: closing and reopening the app, or
        // removing the last row of a host, does not make the app forget it.
        var nowSave = Now();
        var asked = new Dictionary<string, long>();
        foreach (var kv in _notBefore)
            if (kv.Value > nowSave && kv.Key.Length > 0)
                asked[kv.Key] = Math.Min(kv.Value.ToUnixTimeSeconds(), 253402300799L);
        // The queue is rows, and only rows. The two numbers and the folder belong to the person and live in the app's
        // own settings file; a second copy here is a copy that goes stale the moment one of them changes, and a stale
        // copy that is read back at startup is a setting the person changed and the downloader never obeyed.
        var saveClock = System.Diagnostics.Stopwatch.StartNew();
        QueueError = _store.Save(jobs, asked);
        // How long the record takes to write, and how much a running row had arrived since the previous one. The
        // kill-resume run on 2026-12-23 came back with 3.7 MB of a 66 MB transfer recorded, and the two candidates are
        // a slow flush and a tick that is starved of a thread while four connections write; this line is what tells
        // them apart on the next run.
        saveClock.Stop();
        // What the record now claims, per row: the next save is due when a row is 4 MB past this, whatever the clock
        // says. Set only after the save returned without an error, so a failed write does not pretend the bytes are
        // recorded.
        // How far the furthest running row was past the previous record when this save was made: read BEFORE the
        // watermark moves, or the answer is always zero.
        var behind = 0L;
        foreach (var job in jobs)
            if (job.State == DownloadState.Running) behind = Math.Max(behind, job.ChunkBytes() - job.LastSavedBytes);
        if (QueueError is null)
        {
            // The watermark is the map's own sum, which is the number this save just wrote into the record - not
            // BytesDone, which is recomputed on a different schedule and can stand ahead of the map. The rule compares
            // ChunkBytes with this, so a watermark taken from a different number makes the comparison meaningless: with
            // BytesDone ahead, `ChunkBytes - LastSavedBytes` is negative until the map overtakes it, the 4 MB rule never
            // fires, and the row after a kill carries whatever the last cadence save happened to catch (2026-12-25:
            // 134,038 bytes recorded out of 45,449,045 received).
            foreach (var job in jobs)
            {
                job.LastSavedBytes = job.ChunkBytes();
                Interlocked.Exchange(ref job.UnsavedBytes, 0);
            }
        }
        _lastSave = Now();
        SaveProbe?.Invoke(saveClock.ElapsedMilliseconds, behind);
        if (SaveLine is not null)
        {
            var map = 0L;
            var written = 0L;
            var watermark = 0L;
            foreach (var job in jobs)
            {
                if (job.State != DownloadState.Running) continue;
                var m = job.ChunkBytes();
                if (m <= map) continue;
                map = m;
                watermark = job.LastSavedBytes;
                written = job.BytesDone;
            }
            SaveLine(map, watermark, written, saveClock.ElapsedMilliseconds);
        }
    }

    private List<Job> SnapshotJobs()
    {
        lock (_lock) return _jobs.ToList();
    }

    private void Notify(Job job)
    {
        var row = job.Snapshot(Now());
        try { RowChanged?.Invoke(this, row); } catch { /* a subscriber's failure is not the engine's */ }
    }

    /// <summary>
    /// Is the save folder able to take a file right now? Asked before the network, because a folder that
    /// refuses writes, a full disk or a missing folder is a cause a fresh link cannot cure, and reporting it
    /// as a dropped connection sends the person to look at the wrong thing.
    /// </summary>
    private static void EnsureFolderWritable(Job job)
    {
        if (!Directory.Exists(job.DestDir))
            throw new FolderException("folder_missing", Arabic.Sentence("folder_missing", ("folder", job.DestDir)), ("folder", job.DestDir));
        var probe = System.IO.Path.Combine(job.DestDir, ".downseed-write-" + Guid.NewGuid().ToString("N")[..8]);
        try
        {
            using var fs = new FileStream(probe, FileMode.CreateNew, FileAccess.Write, FileShare.None, 1, FileOptions.DeleteOnClose);
            fs.WriteByte(0);
        }
        catch (UnauthorizedAccessException)
        {
            throw new FolderException("folder_readonly", Arabic.Sentence("folder_readonly", ("folder", job.DestDir)), ("folder", job.DestDir));
        }
        catch (DirectoryNotFoundException)
        {
            throw new FolderException("folder_missing", Arabic.Sentence("folder_missing", ("folder", job.DestDir)), ("folder", job.DestDir));
        }
        catch (PathTooLongException)
        {
            throw new FolderException("name_no_room", Arabic.Sentence("name_no_room", ("folder", job.DestDir)), ("folder", job.DestDir));
        }
        catch (IOException io) when (IsDiskFull(io))
        {
            throw new FolderException("no_space",
                Arabic.Sentence("no_space", ("folder", job.DestDir)),
                ("folder", job.DestDir), ("need", ""), ("free", "0B"));
        }
        catch (IOException)
        {
            // a folder that answers with something else is still a folder problem, not a network one
            throw new FolderException("folder_unchecked", Arabic.Sentence("folder_unchecked", ("folder", job.DestDir)),
                ("folder", job.DestDir));
        }
    }

    /// <summary>
    /// Every exception that reaches the worker turned into the engine's own kind, with the catalogue code that
    /// names the cause. An unclassified exception used to leave the row at "running" for ever.
    /// </summary>
    private static EngineException Classify(Exception e, Job job) => e switch
    {
        EngineException engine => engine,
        UnauthorizedAccessException => new FolderException("folder_readonly",
            Arabic.Sentence("folder_readonly", ("folder", job.DestDir)), ("folder", job.DestDir)),
        PathTooLongException => new FolderException("name_no_room",
            Arabic.Sentence("name_no_room", ("folder", job.DestDir)), ("folder", job.DestDir)),
        DirectoryNotFoundException => new FolderException("folder_missing",
            Arabic.Sentence("folder_missing", ("folder", job.DestDir)), ("folder", job.DestDir)),
        IOException io when IsDiskFull(io) => new FolderException("no_space",
            Arabic.Sentence("no_space", ("folder", job.DestDir)),
            ("folder", job.DestDir), ("need", FormatBytes(job.Total ?? 0)), ("free", "0B")),
        IOException io => new DroppedException(io.Message),
        HttpRequestException http => new DroppedException(http.Message),
        ObjectDisposedException => new DroppedException("the file handle was closed under the transfer"),
        ArgumentException => new FolderException("name_refused", Arabic.Sentence("name_refused")),
        _ => new DroppedException(e.Message),
    };

    /// <summary>
    /// Whether this I/O failure is the disk being full, on either platform. Windows raises it as an
    /// IOException carrying 0x80070070 (ERROR_DISK_FULL) or 0x80070027 (ERROR_HANDLE_DISK_FULL); the full
    /// HResult is checked as well as its low word, because the low word alone is what missed the real error
    /// on the runner and reported a full disk as a dropped connection.
    /// </summary>
    internal static bool IsDiskFull(IOException e)
    {
        const int ErrorDiskFull = 112;       // ERROR_DISK_FULL
        const int ErrorHandleDiskFull = 39;  // ERROR_HANDLE_DISK_FULL
        const int ErrorDiskQuota = 0x8005;   // ERROR_DISK_QUOTA_EXCEEDED
        const int Enospc = 28;               // Unix ENOSPC
        const int Edquot = 122;              // Unix EDQUOT

        int low = e.HResult & 0xFFFF;
        if (low is ErrorDiskFull or ErrorHandleDiskFull or ErrorDiskQuota) return true;
        if (e.HResult is unchecked((int)0x80070070) or unchecked((int)0x80070027)
            or unchecked((int)0x8007005D)) return true;
        if (low is Enospc or Edquot) return true;
        return e.Message.Contains("No space left", StringComparison.OrdinalIgnoreCase)
            || e.Message.Contains("not enough space", StringComparison.OrdinalIgnoreCase)
            || e.Message.Contains("Disk full", StringComparison.OrdinalIgnoreCase)
            || e.Message.Contains("disk quota", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// The room this file needs before a byte is written. Asking up front is what stops a 200 MB download on a
    /// volume with 68 MB free from filling the disk and then retrying the network for an hour: the disk is the
    /// cause, it is knowable before the transfer, and the row says so instead of downloading until it hurts.
    /// </summary>
    internal static long FreeSpace(string folder)
    {
        try
        {
            var root = System.IO.Path.GetPathRoot(System.IO.Path.GetFullPath(folder));
            if (string.IsNullOrEmpty(root)) return long.MaxValue;
            return new DriveInfo(root).AvailableFreeSpace;
        }
        catch (Exception e) when (e is IOException or ArgumentException or UnauthorizedAccessException)
        {
            return long.MaxValue;   // a folder whose free space cannot be read is not a folder to refuse
        }
    }

    /// <summary>Free space, as a test can override it: a test machine has no small volume to fill.</summary>
    internal Func<string, long>? FreeSpaceProbe { get; set; }

    /// <summary>Room kept free on the volume so the machine itself keeps working.</summary>
    internal const long DiskHeadroom = 64L * 1024 * 1024;

    /// <summary>
    /// Is there room on the volume for the bytes this attempt is about to write?
    ///
    /// `needed` is what this attempt must add, and it is not "the file minus what is on disk": a segmented
    /// resume needs nothing (the part file was preallocated to its whole length when it was created), while a
    /// single-connection restart truncates and starts at zero, so it needs the whole file again. Counting the
    /// bytes on disk as room in the second case is how an 8 MB download with 5 MB free filled the disk.
    /// </summary>
    private void EnsureRoomForFile(Job job, long needed)
    {
        if (needed <= 0) return;
        long free = (FreeSpaceProbe ?? FreeSpace)(job.DestDir);
        if (free == long.MaxValue) return;
        if (free >= needed + Math.Min(DiskHeadroom, Math.Max(0, needed / 100)))
            return;
        throw new FolderException("no_space",
            Arabic.Sentence("no_space", ("folder", job.DestDir)));
    }

    /// <summary>
    /// Put the part file's bytes on the disk through a handle of its own. The writer's handle is not touched: a
    /// flush forced on it while four connections write through it came back as an I/O error inside a write, and the
    /// row read that as a dropped connection and asked for the same range again.
    /// </summary>
    /// <summary>
    /// Flush the part to the disk through a handle of its own, opened and closed each time.
    ///
    /// It was cached on the job to save the open, and that cost more than it saved: the cached handle kept the part
    /// open with write access, so a reader on the runner hit "the process cannot access the file because it is being
    /// used by another process" in the forty-row test, and two kill-and-resume tests came back with a record that
    /// claimed bytes the disk did not hold - the flush had gone through a handle to a file that had since been
    /// replaced. Speed bought with a record that lies about what is on the disk is not speed. The open stays.
    /// </summary>
    private static void FlushPartToDisk(string path)
    {
        if (string.IsNullOrEmpty(path)) return;
        using var fs = new FileStream(path, FileMode.Open, FileAccess.ReadWrite,
            FileShare.ReadWrite | FileShare.Delete, 1, FileOptions.None);
        fs.Flush(true);
    }

    private static string FormatBytes(long bytes)
    {
        string[] units = { "B", "KB", "MB", "GB", "TB" };
        double value = Math.Max(0, bytes);
        int u = 0;
        while (value >= 1024 && u < units.Length - 1) { value /= 1024; u++; }
        return value.ToString("0.#") + units[u];
    }

    private static void TryDelete(string path)
    {
        if (string.IsNullOrEmpty(path)) return;
        try { if (File.Exists(path)) File.Delete(path); } catch (IOException) { } catch (UnauthorizedAccessException) { }
    }

    private static string HostOf(string url)
    {
        try { return new Uri(url, UriKind.Absolute).Host; } catch { return ""; }
    }

    // ---- one job's life --------------------------------------------------------------------

    private async Task RunJobAsync(Job job, int generation, CancellationToken ct)
    {
        FileStream? part = null;
        try
        {
            // A claim is a promise about bytes, and an interrupted write can break it: the bytes reach the disk and the
            // hash that was meant to cover them never gets them, because the pause lands between the write and the
            // append. The readback of 2026-12-21 14:47 caught exactly that - the chunk in flight at the pause, stable on
            // disk and disagreeing with its claim - so a chunk that is not finished has its claim dropped here and is
            // rebuilt from the file it is about to extend. A finished chunk keeps its claim: its last block was appended
            // before it was called done.
            DropUnfinishedClaims(job);
            job.State = DownloadState.Running;
            job.RunStartedAt = Now();
            job.RunBytes0 = job.BytesDone;
            job.WaitingFirstByte = true;
            job.Stalled = false;
        job.ClearNote();
            job.StopCause = StopCause.None;
            job.BreakerCleared = false;
            if (job.ProbeTurn)
            {
                // a probe is one request: it must not spend a wave of connections finding out the same thing
                job.Connections = 1;
                job.ProbeTurn = false;
                job.MeasuringIsProbe = true;   // and it is not a window: one connection is what a probe is
            }
            else
            {
                job.MeasuringIsProbe = false;
            }
            // Each attempt starts from the number the person set, not from whatever the last attempt's windows left
            // behind: a probe is one request and a bad window on it must not decide that the whole download runs on
            // one connection. Refusals are remembered by the host cap, which survives this.
            if (_connectionsSetting > 0)
            {
                int perAttempt = Math.Max(1, Math.Min(_connectionsSetting, Math.Min(PerHostConnections, _hosts.Cap(HostOf(job.Url)))));
                if (job.Policy.Target != perAttempt) job.Policy = new ConnPolicy(perAttempt, perAttempt);
                if (!job.ProbeTurn) job.Connections = perAttempt;
            }
            job.LastByteAt = Now();
            job.LastProgressAt = Now();
            // A row with no address is one whose link was cleared after a refusal, so the page it came from is the
            // only host there is. Saying so is not decoration: an empty host in this line reads like a corrupted
            // address, and it cost a night of looking for one.
            // A mark, not a name: this text lands in the shot log, which is uploaded as a public artifact.
            Diag(job, "attempt", "starting on "
                                 + (job.Url.Length > 0
                                        ? WireTrace.HostMark(HostOf(job.Url))
                                        : "the page " + WireTrace.HostMark(HostOf(job.PageUrl ?? "")) + " (no link yet)")
                                 + ", from " + job.BytesDone + " bytes");
            job.LastBytes = job.BytesDone;
            lock (job.Sync) job.Samples.Clear();
            Notify(job);

            // The folder is asked before the network: a folder that refuses writes is not a connection that
            // dropped, and retrying the network against it for hours names the wrong cause.
            EnsureFolderWritable(job);

            part = await ProbeAndPlanAsync(job, ct).ConfigureAwait(false);
            // The job holds the same handle the transfer writes through: SaveNow flushes it for the durable
            // watermark, and the commit closes it before the rename. Without this the flush is a no-op and the
            // queue records offsets that were never forced to the disk.
            job.Part = part;
            job.LastFlushedBytes = 0;   // a new part: nothing of it is on the disk yet
            // The row is durable the moment it has a part file: a kill in the first second must still leave a
            // record to continue, not just bytes on the disk that nothing points at.
            SaveNow();
            await TransferAsync(job, part, ct).ConfigureAwait(false);

            job.State = DownloadState.Verifying;
            job.Checking = true;
            job.CheckStartedAt = Now();
            Notify(job);
            // The gate reads the part file through its own handle, and the writer's handle still had bytes in its
            // buffer: a readback that disagrees with what was written can be the file's buffer and not the disk. Main's
            // call, 2026-12-21, after a 1.3 GB film came back readback_mismatch at 100%: flush before anything reads.
            try { part.Flush(false); }
            catch (IOException e) { Diag(job, "gate", "the flush before the readback failed " + e.GetType().Name); }
            await GateAsync(job, ct).ConfigureAwait(false);
            job.Checking = false;

            await CommitAsync(job, part, ct).ConfigureAwait(false);

            job.State = DownloadState.Done;
            job.CompletedAt = Now();
            Diag(job, "done", job.BytesDone + " bytes in " + (Now() - job.RunStartedAt).TotalSeconds.ToString("0.0") + "s");
            RecordCompleted(job);
            // A press that arrived while the bytes were already whole and the rename was under way changed nothing
            // and threw nothing away. The outcome stands and the row says what happened to the press rather than
            // finishing in silence. One code for it, not two: cancel_missed is the engine's own, and a second word
            // for the same event would have been a second message depending on which path reached the commit.
            if (job.CancelMissed) job.SetNote("cancel_missed", Arabic.Say("cancel_missed", ("folder", job.DestDir))); else job.ClearNote();
            job.CancelMissed = false;
            job.Speed = 0;
            Notify(job);
            // The host answered a whole file: whatever it refused before is history.
            _hosts.Succeeded(HostOf(job.Url));
            job.Policy.Recovered(HostOf(job.Url));
            SaveNow(flush: true);
        }
        catch (OperationCanceledException)
        {
            OnStopped(job, generation);
        }
        catch (PausedSignal)
        {
            OnStopped(job, generation);
        }
        catch (CanceledSignal)
        {
            if (generation == job.RunGeneration)
            {
                job.State = DownloadState.Canceled;
                Notify(job);
            }
        }
        catch (Exception e)
        {
            // Every failure is classified, and nothing is allowed to escape: an exception that leaves this
            // method used to strand the row at "running" for ever, with no way back but a restart. But an
            // exception that arrives while a press is stopping the row is the press: it settles in Paused,
            // it does not enter the ladder.
            if (generation == job.RunGeneration)
            {
                if (ct.IsCancellationRequested || job.State == DownloadState.Pausing)
                {
                    if (job.StopCause == StopCause.None) job.StopCause = StopCause.User;
                    OnStopped(job, generation);
                }
                else
                {
                    await HandleFailureAsync(job, Classify(e, job), ct).ConfigureAwait(false);
                }
            }
        }
        finally
        {
            try { part?.Dispose(); } catch (IOException) { } catch (ObjectDisposedException) { }
            // A cancelled row frees its bytes here, after the handle is closed: the worker is the only thing
            // that can close it, and on Windows a delete before that is a sharing violation.
            if (job.State == DownloadState.Canceled && job.DeleteBytesOnStop) DeletePartAndReport(job);
            if (generation == job.RunGeneration)
            {
                job.ActiveConnections = 0;
                job.Checking = false;
                job.Saving = false;
                job.Part = null;
                Notify(job);
                SaveNow();
            }
            // A worker that is no longer the current run leaves the new run's file handle alone.
        }
    }

    /// <summary>
    /// A running job stopped without failing. What the row says depends on why, and only the person's own
    /// press may set UserPaused: a stall the engine ended is a connection that died, not a pause he asked for,
    /// and it has to be able to come back by itself.
    /// </summary>
    private void OnStopped(Job job, int generation)
    {
        if (generation != job.RunGeneration) return;   // an older worker: the row belongs to a newer run now
        if (job.State == DownloadState.Canceled) return;
        // A stopped row is not probing its host: a press, a shutdown or the stall guard ends the turn with it.
        _breaker.ReleaseProbeIfHeld(HostOf(job.Url), job.Id);
        job.Recount();
        job.Speed = 0;
        job.ActiveConnections = 0;
        var cause = job.StopCause;
        job.StopCause = StopCause.None;

        switch (cause)
        {
            case StopCause.User:
                job.State = DownloadState.Paused;
                job.UserPaused = true;
                job.SetNote("user_pause");
                job.NoteWhy = "";
                job.RetryAt = default;
                Notify(job);
                break;
            case StopCause.Shutdown:
                // The app is closing, not the person pressing Pause: paused, and not his press, so the next
                // launch may continue it.
                job.State = DownloadState.Paused;
                job.UserPaused = false;
                job.ClearNote();
                job.RetryAt = default;
                Notify(job);
                break;
            default:
                // The connection died: the stall guard, a read timeout, a server that closed. It is the same
                // failure as a dropped connection and is counted the same way. This path used to increment the
                // attempt and nothing else, so a source that accepted the connection and then sent nothing was
                // retried every ten minutes for ever: no drop count, no ceiling, no give-up. In the Python engine
                // a stall raises out of the read loop as a transient failure and goes through the drop counter
                // (_check -> _Transient -> drops += 1 -> _drop_ceiling), so counting it here is the original rule.
                // A connection that is accepted and then goes silent with nothing on the disk is the same
                // evidence as a refused request, so it goes to the zero-byte rule that already exists: three
                // attempts with nothing and the row stops naming the cause. This path could not reach that rule
                // at all, which is why a silent server was retried every ten minutes for ever.
                if (job.BytesDone == 0)
                {
                    job.ZeroByteAttempts++;
                    Diag(job, "no-byte", "attempt " + job.ZeroByteAttempts + " produced nothing");
                    if (job.ZeroByteAttempts >= 3)
                    {
                        StopNoBytes(job, "انقطع الاتصال قبل أن يصل أي بايت");
                        break;
                    }
                }
                CountFailedAttempt(job, "network", "", Now());
                break;
        }
    }

    /// <summary>
    /// Decide how this file can be fetched, and either continue from the bytes already on the disk or plan
    /// the chunks for a fresh start.
    /// </summary>
    private async Task<FileStream> ProbeAndPlanAsync(Job job, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(job.Url))
            job.Url = await FreshLinkAsync(job, ct).ConfigureAwait(false);
        // The host this row starts on is the first one tried, so a walk never comes back to it.
        if (job.Url.Length > 0 && !job.TriedHosts.Contains(HostOf(job.Url), StringComparer.OrdinalIgnoreCase))
            job.TriedHosts.Add(HostOf(job.Url));
        // A fresh link can name a host that asked for time while the row waited for it: the start-of-run check had
        // no address to look at then, so it is made here, before the first request.
        if (_notBefore.TryGetValue(HostOf(job.Url), out var heldUntil) && heldUntil > Now())
            throw new NotBeforeException(heldUntil);

        var probe = await _client.ProbeAsync(job.Url, job.Referer, ct).ConfigureAwait(false);
        // This address answered with a file, so whatever gate the row once stopped at is behind it. Keeping that
        // address on a row that downloads fine is stale state waiting to be rendered.
        job.ManualUrl = "";
        job.ManualLabel = "";
        if (!string.IsNullOrWhiteSpace(probe.ContentType)) job.ContentType = probe.ContentType;
        if (job.Extension.Length == 0) job.Extension = FileNames.ResolveExtension(job.Url, job.ContentType);
        // What this host actually does is remembered, so the next download on it does not start by asking a
        // question this one already answered.
        _hosts.RecordProbe(HostOf(job.Url), probe.Ranged, probe.Total);
        CheckAdvertisedSize(job, probe.Total);

        if (probe.NotMediaCode is not null)
            throw new BadCopyException(probe.NotMediaCode, Sniff.ArabicCause(probe.NotMediaCode, ""));

        long? total = probe.Total;
        bool segmented = probe.Ranged && total is > 0 && RangeClient.IsStrongEtag(probe.Etag);

        // A row that was single-connection and now faces a server that honours ranges keeps what it has written: the
        // probe answered 200 once (a bad edge, or a server that came back) and the row switched to one connection;
        // the next probe answers 206 and the file is segmented again. The bytes on the disk are still the file, so the
        // plan starts at the byte the row holds. A mode change is not an occasion to forget the bytes - measured at
        // 1.75x the file on the wire when this discarded them, for a single 64 MB download cut at 48 MB.
        if (segmented && job.Mode != JobMode.Segmented && job.BytesDone > 0 && total is > 0
            && string.Equals(probe.Etag, job.Etag, StringComparison.Ordinal)
            && job.PartPath.Length > 0 && File.Exists(job.PartPath)
            && new FileInfo(job.PartPath).Length >= job.BytesDone)
        {
            long have = job.BytesDone;
            job.Mode = JobMode.Segmented;
            job.Total = total;
            job.SizeKnown = true;
            job.TotalEstimated = false;
            job.Chunks = ChunkPlan.PlanTail(total.Value, job.Connections, have);
            job.ChunkHashes.Clear();
            job.BytesDone = have;
            job.RecordedBytes = have;
            Diag(job, "range", "the server honours ranges again: continuing from " + have + " bytes already on the disk");
            Notify(job);
            return OpenPart(job, truncate: false);
        }

        // A file whose link was resolved from a page is only the same file while its validator matches.
        if (segmented && job.Mode == JobMode.Segmented && job.Chunks.Count > 0 && job.Total is > 0)
        {
            bool sameFile = total == job.Total && string.Equals(probe.Etag, job.Etag, StringComparison.Ordinal);
            bool partThere = job.PartPath.Length > 0 && File.Exists(job.PartPath)
                             && new FileInfo(job.PartPath).Length == job.Total.Value;
            if (!job.ForceSingle && sameFile && partThere && ChunkPlan.Tile(job.Chunks, job.Total.Value))
            {
                job.Etag = probe.Etag;
                job.SizeKnown = true;
                job.TotalEstimated = false;
                job.Recount();
                return OpenPart(job, truncate: false);   // continue from the recorded bytes
            }
            if (!sameFile)
            {
                job.ChangesSeen++;
                if (job.ChangesSeen >= 2)
                {
                    // Twice now the file under this row is a different file. The first change is thrown away and
                    // fetched again, because one change is a file that was replaced while he was away. Two is a
                    // file that keeps moving, and fetching it a third time spends his data on a decision he never
                    // saw: the row stops, keeps what it has, and the press is his. (Python: _ChangedAtEnd, which
                    // sets stale_twice, stops with changed_at_end_twice and clears auto_at.)
                    job.StaleTwice = true;
                    throw new StaleException();
                }
                // The bytes on the disk are a version the server no longer has: they cannot be continued,
                // and mixing them with the new file would produce a container that is wrong in a way no
                // check can see. This is the one honest restart, and the row says so: the sentence names what
                // happened and what starting over costs, so the person sees why his progress went back to zero.
                // Its own code, not range_lost: that sentence promises the bytes are kept, and this path discards
                // them and starts the part again from zero.
                job.SetNote("file_changed");
                job.NoteWhy = "the file changed on the server: length or validator no longer match";
                DiscardChunks(job);
            }
            else
            {
                DiscardChunks(job);
            }
        }

        if (!segmented || job.ForceSingle)
        {
            // One connection, no pause, a dropped connection restarts from zero - so it needs the whole file,
            // every time it starts. The served length decides when the server gave one; the page's listing is
            // only the fallback for a server that named no length at all.
            EnsureRoomForFile(job, total ?? job.ExpectedSize);
            // One connection, no pause, a dropped connection restarts from zero.
            job.Mode = JobMode.Single;
            // The validator is recorded even on this path. A 200 answer carries an entity tag like any other, and
            // without it the row cannot prove on the next attempt that the bytes on the disk are still this file -
            // which is exactly what a server that answers 200 once and then honours ranges needs (1.75x on the wire
            // before this line existed).
            if (RangeClient.IsStrongEtag(probe.Etag)) job.Etag = probe.Etag;
            // The row says what this mode costs before it costs it: a single connection cannot be continued, so
            // a drop means the file starts again from zero. The person should read that while it is downloading,
            // not discover it afterwards when the progress jumps back.
            // Can this row continue where it stopped? A single-connection host that honours ranges and dates its
            // file can be asked for the rest with If-Range carrying that date: a file that has not changed answers
            // 206 and the part is appended to, and a file that has changed answers 200 with the whole body, which
            // the transfer takes as a fresh start in the same request. Nothing is mixed, because the server is the
            // one deciding whether the bytes on the disk are still its file.
            // The validator does not have to be a date. If-Range takes a strong entity tag as readily, and a server
            // that sends one but no Last-Modified could never be continued at all: a connection cut at 48 MB of a
            // 64 MB file re-fetched the whole thing (1.75x on the wire, measured), because this gate asked for a date.
            bool dated = probe.LastModified.Length > 0;
            bool tagged = !dated && RangeClient.IsStrongEtag(probe.Etag);
            bool canContinue = !job.ForceSingle
                && probe.HonoursRanges
                && (dated || tagged)
                && (!dated || string.Equals(job.LastModified, probe.LastModified, StringComparison.Ordinal))
                && job.BytesDone > 0
                && job.PartPath.Length > 0 && File.Exists(job.PartPath)
                && new FileInfo(job.PartPath).Length >= job.BytesDone;
            if (!canContinue)
            {
                // The sentence says what this mode costs, and the person should read it while it downloads rather
                // than discover it when the progress jumps back. A row that is continuing does not need it.
                job.SetNote("single_no_resume");
                job.NoteWhy = "the server does not support resuming this file";
                // The part is about to be written from byte zero, so what the record remembered is no longer on the
                // disk. Dropping the number here, and only here on this path, is what keeps it from outliving the bytes.
                job.ForgetBytes();
                Diag(job, "bytes-given-up", "the server does not support resuming, so the part starts from zero");
            }
            job.LastModified = probe.LastModified;
            // The validator this row is now continuing on, recorded so a reopen can use the same one: a fix that lives
            // only in memory passes its test and fails the person who closes the app and comes back.
            if (canContinue && tagged) job.Etag = probe.Etag;
            Notify(job);
            job.Total = total;
            job.SizeKnown = total is > 0;
            job.TotalEstimated = false;
            job.Chunks = new List<Chunk>();
            if (job.PartPath.Length == 0) job.PartPath = PartFileName(job);
            return OpenPart(job, truncate: !canContinue);
        }

        // A fresh segmented part is preallocated to its whole length, so this is the one place that needs the
        // full file as new space. A resume returns above and asks for nothing.
        EnsureRoomForFile(job, total!.Value);

        job.Mode = JobMode.Segmented;
        job.Total = total;
        job.Etag = probe.Etag;
        job.SizeKnown = true;
        job.TotalEstimated = false;
        job.Chunks = ChunkPlan.Plan(total!.Value, job.Connections);
        job.ForgetBytes();   // a fresh preallocated part: the bytes the record remembered are gone with it
        Diag(job, "bytes-given-up", "a fresh segmented part: the old bytes are gone with it");
        if (job.PartPath.Length == 0) job.PartPath = PartFileName(job);
        return OpenPart(job, truncate: true, length: total.Value);
    }

    /// <summary>
    /// The size the page listed against the size the server names. A gap inside the listing's own rounding is
    /// silent; a gap outside it is recorded and the download goes on, because the completion gate is what
    /// decides whether a file is whole. Only a body too small to be the download at all is refused here: that
    /// is an error page wearing a file's address, not a file.
    /// </summary>
    private void CheckAdvertisedSize(Job job, long? served)
    {
        if (served is not > 0 || job.ExpectedSize <= 0) return;
        long gap = Math.Abs(served.Value - job.ExpectedSize);
        if (gap <= job.SizeTolerance) return;
        job.SizeGap = gap;
        // Main's rule 2026-12-20: the number the server serves is the file's size, and the page's claim is a hint for
        // the row's own arithmetic. A real page on the real site claimed 349,396,008 bytes for a file the host serves
        // at 349,398,380 - 2,372 bytes apart - and the app's job is to download the file, not to hold a page to its
        // word. The gap is recorded and said out loud; the row takes the server's number.
        job.Total = served;
        job.SizeKnown = true;
        job.TotalEstimated = false;
        Diag(job, "size", "the page claimed " + job.ExpectedSize + " bytes, the server serves " + served.Value
                          + "; the server's number is the row's");
        // The floor is absolute on purpose. It used to be derived from the page's own claim - min(1 MB, claim/100) -
        // so the bigger the lie the higher the floor, and a page claiming 1.2 GB for a 900 KB trailer set a 12 MB
        // floor that every real file under it failed. A page's number is a claim; this only catches a served length
        // so small that no file could be meant, and the container check after the download has the final word.
        if (served.Value < AdvertisedSizeFloor)
            throw new BadCopyException("wrong_file", Arabic.Sentence("wrong_file"));
    }

    private void DiscardChunks(Job job)
    {
        job.Chunks = new List<Chunk>();
        // Called only where the bytes themselves are being given up on - a part that belongs to a version the
        // server no longer has, or a person asking to start over. The record's number goes with them.
        job.ForgetBytes();
        Diag(job, "bytes-given-up", "the part is being discarded");
        job.ChunkHashes.Clear();
    }

    /// <summary>
    /// The part file, preallocated to its final length so a region never written still has the right size.
    ///
    /// A start that means to begin again really does begin again. This used to shorten the file only when a length
    /// was named, and the single-connection start names none - so a re-download wrote over the old part from byte
    /// zero without cutting it. If the file the server serves now is shorter than the part already was, the old
    /// tail stayed on the end: a finished file with the end of a previous download inside it, and nothing on the
    /// row saying so. A shorter file on a re-download is exactly the case that produces it.
    /// </summary>
    private static FileStream OpenPart(Job job, bool truncate, long length = -1)
    {
        try
        {
            // ReadWrite sharing, not Read: the durable save flushes the part through a handle of its own, and on
            // Windows a second handle that asks for write access is refused by a first one that shares only reads.
            // The refusal came back as a failed flush, which marks the record non-durable, and every restore then
            // started the download over - nine tests on the runner said "the row came back with no bytes" while
            // Linux, where sharing is advisory, passed all of them.
            var stream = new FileStream(job.PartPath, FileMode.OpenOrCreate, FileAccess.ReadWrite,
                FileShare.ReadWrite | FileShare.Delete,
                // Asynchronous stays, and the number that keeps it: with the flag the runner wrote one gigabyte in
                // 46.15 s of write time and read it in 0.36 s; without it, 115.72 s and 3.55 s. A handle without
                // FILE_FLAG_OVERLAPPED makes RandomAccess.WriteAsync fall back to blocking writes on the thread pool,
                // which serialises the workers. The flag was not the cost - it is what keeps the cost down.
                64 * 1024, FileOptions.Asynchronous | FileOptions.RandomAccess);
            long want = truncate ? Math.Max(0, length) : -1;
            if (want >= 0 && stream.Length != want) stream.SetLength(want);
            return stream;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or PathTooLongException
                                      or DirectoryNotFoundException or ArgumentException)
        {
            // A part file that cannot be opened is a folder problem, and the row says which one.
            throw Classify(e, job);
        }
    }

    // ---- the transfer ----------------------------------------------------------------------

    private async Task TransferAsync(Job job, FileStream part, CancellationToken ct)
    {
        if (job.Mode == JobMode.Single)
        {
            await TransferSingleAsync(job, part, ct).ConfigureAwait(false);
            return;
        }

        var host = HostOf(job.Url);
        var lastObserve = Now();
        long lastObserveBytes = job.Recount();

        while (true)
        {
            ct.ThrowIfCancellationRequested();
            job.Recount();
            var pending = job.Chunks.Where(c => !c.Done).ToList();
            if (pending.Count == 0) return;

            int ceiling = Math.Max(1, Math.Min(job.Policy.Target, Math.Min(PerHostConnections, _hosts.Cap(host))));
            int wanted = Math.Min(pending.Count, ceiling);
            int free = Math.Max(0, GlobalConnectionCap - (GlobalConnectionCap - _globalConnections.CurrentCount));
            wanted = Math.Max(1, Math.Min(wanted, Math.Max(1, free)));

            Diag(job, "plan", "target " + job.Policy.Target + ", ceiling " + ceiling + ", wanted " + wanted
                             + ", pending " + pending.Count + ", setting " + _connectionsSetting
                             + ", hostCap " + _hosts.Cap(host) + ", jobConnections " + job.Connections);
            var hostSlot = _hostSlots.GetOrAdd(host, _ => new SemaphoreSlim(PerHostConnections));
            // One wave is at most one chunk per worker, not the whole file: the count is decided by what a wave
            // measured, and handing every chunk to the first wave left the policy with nothing to measure until the
            // download was over - so a count that gained nothing could never come down.
            var queue = new ConcurrentQueue<Chunk>(pending.Take(wanted));
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct);
            var workers = new List<Task>();
            for (int i = 0; i < wanted; i++)
            {
                workers.Add(Task.Run(async () =>
                {
                    await _globalConnections.WaitAsync(linked.Token).ConfigureAwait(false);
                    await hostSlot.WaitAsync(linked.Token).ConfigureAwait(false);
                    try
                    {
                        while (queue.TryDequeue(out var chunk))
                        {
                            job.ActiveConnections++;
                            job.PeakConnections = Math.Max(job.PeakConnections, job.ActiveConnections);
                            try
                            {
                                await DownloadChunkAsync(job, chunk, part, linked.Token).ConfigureAwait(false);
                            }
                            finally
                            {
                                job.ActiveConnections--;
                            }
                        }
                    }
                    finally
                    {
                        hostSlot.Release();
                        _globalConnections.Release();
                    }
                }, CancellationToken.None));
            }

            try
            {
                await Task.WhenAll(workers).ConfigureAwait(false);
            }
            catch
            {
                linked.Cancel();
                try { await Task.WhenAll(workers).ConfigureAwait(false); } catch { /* the first failure is the one that counts */ }
                throw;
            }

            if (job.Chunks.All(c => c.Done))
            {
                double per = (double)System.Diagnostics.Stopwatch.Frequency;
                Diag(job, "phases", "read " + (job.ReadTicks / per).ToString("0.00") + "s,"
                                  + " write " + (job.WriteTicks / per).ToString("0.00") + "s,"
                                  + " hash " + (job.HashTicks / per).ToString("0.00") + "s");
            }

            // One measured window: the count is decided by what the wire did, not by a setting.
            var now = Now();
            double span = (now - lastObserve).TotalSeconds;
            if (!job.MeasuringIsProbe && span >= ConnPolicy.Window)
            {
                long bytes = job.Recount();
                double rate = Math.Max(0, (bytes - lastObserveBytes) / span);
                job.Policy.Observe(rate, host);
                _hosts.RecordRate(host, rate);
                lastObserve = now;
                lastObserveBytes = bytes;
            }
        }
    }

    /// <summary>
    /// Whether a whole-body answer is the file the row already holds. Two facts have to agree: the length, and the
    /// validator the row is continuing from. A strong ETag proves it when both sides name one; a host that sends no
    /// ETag but dates its file is proved by the same date; and when there is no validator at all nothing is proved,
    /// so the answer is treated as a different file and the row says the file changed. Guessing "same" from the
    /// length alone would mix two versions of a file on the disk, and guessing "different" throws away good bytes.
    /// </summary>
    private static bool SameFileAnsweredWhole(Job job, long? offered, HttpResponseMessage resp)
    {
        if (job.Total is not > 0 || offered != job.Total) return false;
        var etagNow = resp.Headers.ETag?.ToString() ?? "";
        if (RangeClient.IsStrongEtag(job.Etag))
            return etagNow.Length == 0 || string.Equals(etagNow, job.Etag, StringComparison.Ordinal);
        if (job.LastModified.Length > 0)
        {
            var dateNow = resp.Content.Headers.LastModified?.ToString("R") ?? "";
            return dateNow.Length > 0 && string.Equals(dateNow, job.LastModified, StringComparison.Ordinal);
        }
        return false;
    }

    /// <summary>
    /// One whole body, written over the whole file. A host that answers a range with 200 sends the file from byte
    /// zero every time, so a plan that asks per chunk pays for the file once per chunk. The body in hand already
    /// starts at zero, so the file is written from it in one pass: measured 2026-12-15 at 2.91x the file on the wire
    /// for a 4 MB download cut at 248 KB before this, and about 1.06x after - the bytes already served plus one body.
    /// Nothing on the disk is thrown away, and no sentence about the file changing is drawn, because it did not.
    /// </summary>
    private async Task FillFromOneBodyAsync(Job job, FileStream part, HttpResponseMessage resp, byte[] buffer, CancellationToken ct)
    {
        Volatile.Write(ref job.TakingOver, 1);
        try
        {
            // The other workers stop at their next block. What they wrote was the same file at their own offsets,
            // so nothing of it is wrong and this pass rewrites every byte anyway; waiting for them is what keeps the
            // per-chunk hashes single-writer, which the completion gate reads back and compares.
            var deadline = DateTime.UtcNow.AddSeconds(45);
            while (job.ActiveConnections > 1 && DateTime.UtcNow < deadline)
                await Task.Delay(20, ct).ConfigureAwait(false);

            lock (job.Sync) job.ChunkHashes.Clear();
            Diag(job, "range", "the host answered 200 with the whole file; finishing from that one body");

            await using var body = await resp.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
            long written = 0;
            foreach (var c in job.Chunks.OrderBy(x => x.Start))
            {
                c.Pos = c.Start;
                while (!c.Done)
                {
                    ct.ThrowIfCancellationRequested();
                    int want = (int)Math.Min(buffer.Length, c.Remaining);
                    int n = await ReadWithTimeoutAsync(body, buffer.AsMemory(0, want), ct).ConfigureAwait(false);
                    if (n <= 0) throw new DroppedException("the body ended before the file did");
                    job.CountFromServer(n);
                    var fault = WriteFault?.Invoke(job);
                    if (fault is not null) throw Classify(fault, job);
                    try
                    {
                        await RandomAccess.WriteAsync(part.SafeFileHandle, buffer.AsMemory(0, n), c.Pos, ct).ConfigureAwait(false);
                    }
                    catch (Exception e) when (e is IOException or UnauthorizedAccessException)
                    {
                        ct.ThrowIfCancellationRequested();
                        throw Classify(e, job);
                    }
                    lock (job.Sync)
                    {
                        if (!job.ChunkHashes.TryGetValue(c.Start, out var hash))
                        {
                            hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
                            job.ChunkHashes[c.Start] = hash;
                            // The same instrument as the range path: a claim made while one body rewrites the file says
                            // where it started, so a disagreement can be read as a claim that began mid-chunk.
                            Diag(job, "hash", "chunk start=" + c.Start + " claimed from pos=" + c.Pos + " (one body)");
                        }
                        hash.AppendData(buffer, 0, n);
                    }
                    c.Pos += n;
                    written += n;
                    NoteBytesWritten(job, n);
                    job.LastByteAt = Now();
                    job.WaitingFirstByte = false;
                    if (!job.FirstBytesSaved) job.FirstBytesPending = true;
                    MarkHealed(job);
                    await _limiter.TakeAsync(n, ct).ConfigureAwait(false);
                }
            }
            job.Recount();
            if (job.Total is > 0 && written < job.Total.Value)
                throw new DroppedException("the one body did not carry the whole file");
        }
        finally
        {
            Volatile.Write(ref job.TakingOver, 0);
            Interlocked.Exchange(ref job.WholeBodyClaim, 0);
        }
    }

    /// <summary>One read, bounded. A server that sends headers and then goes quiet is ended here.</summary>
    private static readonly TimeSpan ReadTimeout = TimeSpan.FromSeconds(30);

    private async Task<int> ReadWithTimeoutAsync(Stream body, Memory<byte> buffer, CancellationToken ct)
    {
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(ReadTimeout);
        try
        {
            return await body.ReadAsync(buffer, cts.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException e) when (AbortReadSurfacesAsIoError && ct.IsCancellationRequested)
        {
            // What the socket does on Windows when the press lands mid-read: an IO error, not a cancellation.
            throw new IOException("the response ended prematurely (the connection was aborted)", e);
        }
    }

    /// <summary>
    /// Drops the claim of every chunk that is not whole. What the file holds is the truth a claim has to describe, and a
    /// chunk that was interrupted has bytes on the disk the claim may not cover. The next attempt seeds those chunks from
    /// the file before it appends anything.
    /// </summary>
    internal static void DropUnfinishedClaims(Job job)
    {
        lock (job.Sync)
        {
            foreach (var chunk in job.Chunks)
                if (!chunk.Done) job.ChunkHashes.Remove(chunk.Start);
        }
    }

    private async Task DownloadChunkAsync(Job job, Chunk chunk, FileStream part, CancellationToken ct)
    {
        var buffer = new byte[64 * 1024];
        int stallRetries = 0;
        int passes = 0;
        long positionAtPassStart = -1;
        await SeedChunkHashAsync(job, chunk, part, ct).ConfigureAwait(false);

        while (!chunk.Done)
        {
            ct.ThrowIfCancellationRequested();
            // A server that answers the headers, hands over a little and closes cleanly looks like progress
            // for ever. A pass that moves the part not one byte is the end of this attempt, and so is the
            // fourth pass over one part: a connection that keeps dying is a fact to report, not to circle on.
            if (positionAtPassStart >= 0 && chunk.Pos == positionAtPassStart)
                throw new DroppedException("the connection ended before the part was whole");
            if (++passes > 4) throw new DroppedException("the part was answered and dropped four times");
            positionAtPassStart = chunk.Pos;
            long from = chunk.Pos, to = chunk.End;
            using var resp = await _client.SendAsync(() =>
            {
                var req = new HttpRequestMessage(HttpMethod.Get, job.Url);
                req.Headers.Range = new System.Net.Http.Headers.RangeHeaderValue(from, to);
                if (RangeClient.IsStrongEtag(job.Etag))
                    req.Headers.TryAddWithoutValidation("If-Range", job.Etag);
                req.Headers.TryAddWithoutValidation("Referer", job.Referer);
                req.Headers.TryAddWithoutValidation("Accept", "*/*");
                req.Headers.TryAddWithoutValidation("Accept-Encoding", "identity");
                return req;
            }, TimeSpan.FromSeconds(45), ct).ConfigureAwait(false);
            int status = (int)resp.StatusCode;

            if (status == 200)
            {
                // A 200 is the server saying "no ranges, here is the whole file", and that is real evidence only
                // when the answer actually carries the file. A host that goes away, a proxy that resets the
                // socket, a response cut off before its body: all of them arrive looking like a 200, and reading
                // one as "cannot continue" threw away a part that was still good - 294,912 bytes of it in the
                // outage this was measured on. No body means no evidence: the bytes stay and this is a drop.
                long? offered = resp.Content.Headers.ContentLength;
                if (offered is null or <= 0)
                    throw new DroppedException("the server answered a range with 200 and no body: the connection was cut");
                // Is this the same file answered whole, or a different file? The length alone is not proof. What
                // proves it is the length and the validator the row already holds: the strong ETag when there is one,
                // and otherwise the file's own date - a host that sends no ETag but dates its file is exactly the host
                // a single-connection row is continued from. With no validator at all nothing is proved, and the old
                // behaviour stands: ask again, and only then give up the bytes and say so.
                bool sameFile = SameFileAnsweredWhole(job, offered, resp);
                if (sameFile && Volatile.Read(ref job.TakingOver) == 0
                             && Interlocked.CompareExchange(ref job.WholeBodyClaim, 1, 0) == 0)
                {
                    // One body, the whole file, written from zero. Measured 2026-12-15 at 2.91x the file on the
                    // wire for a 4 MB download cut at 248 KB when every chunk asked again; one pass is about
                    // 1.06x, and nothing already on the disk is thrown away.
                    await FillFromOneBodyAsync(job, part, resp, buffer, ct).ConfigureAwait(false);
                    return;
                }
                if (sameFile)
                {
                    // Another connection is already filling the file from one body. Stopping without an error is
                    // the point: a throw here would fail a row that is working.
                    return;
                }
                // A 200 to a range request is the server saying it will not do ranges - but one such answer is not
                // proof. A server that answers 200 once and then serves ranges again is a bad answer from an edge,
                // and treating it as "this file cannot be continued" throws away every byte already written: measured
                // at 1.75x the file on the wire for a single 64 MB download cut at 48 MB. So the first answer is
                // retried with the bytes kept, and only a second one in a row takes the single-connection path.
                if (job.BytesDone > 0 && RangeClient.IsStrongEtag(job.Etag) && job.WholeFileAnswers == 0)
                {
                    job.WholeFileAnswers++;
                    Diag(job, "range", "answered 200 to a range request; asking again with the bytes kept ("
                                       + job.BytesDone + ")");
                    throw new DroppedException("the server answered the whole file to a range request");
                }
                throw new RangeLostException("the server answered a range request with the whole file");
            }
            if (RangeClient.IsChallenge(resp)) throw new ChallengeException(status);
            if (status == 206) job.WholeFileAnswers = 0;
            if (status is 429 or 503)
            {
                // A busy edge is a moment, not a measurement: it lowers this session's count and is not written
                // into the host's stored ceiling, which would then climb back one connection a day.
                job.Policy.Refused(HostOf(job.Url));
                throw new BusyException(status, RangeClient.RetryAfter(resp), RangeClient.RawRetryAfter(resp));
            }
            if (status is 403 or 404 or 410 or 400 or 401)
            {
                job.LastRefusalCode = status;
                throw new RefusedException(status, pasted: string.IsNullOrEmpty(job.PageUrl));
            }
            if (status == 416)
            {
                throw new RangeLostException("the server answered 416 for a part it had already named");
            }
            if (status != 206)
                throw new DroppedException($"unexpected status {status} for a range");

            if (resp.Content.Headers.ContentEncoding.Count > 0 && resp.Content.Headers.ContentEncoding.Any(x => !string.Equals(x, "identity", StringComparison.OrdinalIgnoreCase)))
                throw new EngineException("the part arrived compressed", "range_encoded", "السيرفر ضغط الجزء");

            var (start, end, total) = RangeClient.ParseContentRange(resp.Content.Headers.ContentRange?.ToString());
            if (start is null || total is null)
                throw new EngineException("no content-range", "range_no_header", "السيرفر لم يرسل نطاق المحتوى");
            if (start != chunk.Pos)
                throw new EngineException("wrong start", "range_start", "السيرفر أكمل من بايت خطأ");
            if (job.Total is > 0 && total != job.Total)
                throw new RangeLostException("the file's total changed under the transfer");
            if (end is > 0 && end > chunk.End)
                throw new EngineException("range ran long", "range_long", "جزء السيرفر تجاوز الحد");

            string respEtag = resp.Headers.ETag?.ToString() ?? "";
            if (RangeClient.IsStrongEtag(job.Etag) && respEtag.Length > 0 && !string.Equals(respEtag, job.Etag, StringComparison.Ordinal))
                throw new RangeLostException("the file changed under the transfer (the validator moved)");

            await using var body = await resp.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
            while (!chunk.Done)
            {
                // Another connection is writing the whole file from one body. Whatever this one has written is
                // already correct and is about to be rewritten, so it stops here instead of asking for a range
                // the host will answer from zero anyway.
                if (Volatile.Read(ref job.TakingOver) != 0) return;
                int n;
                try
                {
                    long readAt = System.Diagnostics.Stopwatch.GetTimestamp();
                    n = await ReadWithTimeoutAsync(body, buffer.AsMemory(0, buffer.Length), ct).ConfigureAwait(false);
                    Interlocked.Add(ref job.ReadTicks, System.Diagnostics.Stopwatch.GetTimestamp() - readAt);
                }
                catch (IOException e)
                {
                    // A stop that was asked for can arrive as an aborted socket rather than a clean
                    // cancellation. It is the press, not a dropped connection, so it goes to the stop path
                    // before the retry ladder can read it as a failure.
                    ct.ThrowIfCancellationRequested();
                    // Whatever arrived before the drop is already on the disk and the chunk's offset says so.
                    if (chunk.Have > 0 && stallRetries++ < 2) break;
                    throw new DroppedException(e.Message);
                }
                catch (HttpRequestException e)
                {
                    ct.ThrowIfCancellationRequested();
                    if (chunk.Have > 0 && stallRetries++ < 2) break;
                    throw new DroppedException(e.Message);
                }
                if (n <= 0) break;

                // What arrived, not what was kept: a byte that came over the wire and was thrown away was still paid
                // for, and that is exactly the number a person wants when they ask what a restart cost them.
                job.CountFromServer(n);
                int usable = (int)Math.Min(n, chunk.Remaining);
                var fault = WriteFault?.Invoke(job);
                if (fault is not null) throw Classify(fault, job);
                long writeAt = System.Diagnostics.Stopwatch.GetTimestamp();
                try
                {
                    await RandomAccess.WriteAsync(part.SafeFileHandle, buffer.AsMemory(0, usable), chunk.Pos, ct).ConfigureAwait(false);
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException)
                {
                    ct.ThrowIfCancellationRequested();
                    // The write itself is where a full disk surfaces. Classified here so the row names the disk
                    // and the folder instead of being handed to the network ladder.
                    throw Classify(e, job);
                }
                Interlocked.Add(ref job.WriteTicks, System.Diagnostics.Stopwatch.GetTimestamp() - writeAt);
                long hashAt = System.Diagnostics.Stopwatch.GetTimestamp();
                lock (job.Sync)
                {
                    if (!job.ChunkHashes.TryGetValue(chunk.Start, out var hash))
                    {
                        hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
                        job.ChunkHashes[chunk.Start] = hash;
                        Diag(job, "hash", "chunk start=" + chunk.Start + " claimed from pos=" + chunk.Pos);
                    }
                    hash.AppendData(buffer, 0, usable);
                }
                Interlocked.Add(ref job.HashTicks, System.Diagnostics.Stopwatch.GetTimestamp() - hashAt);
                chunk.Pos += usable;
                NoteBytesWritten(job, usable);
                MarkHealed(job);
                job.LastByteAt = Now();
                job.WaitingFirstByte = false;
                if (!job.FirstBytesSaved) job.FirstBytesPending = true;
                if (job.Stalled)
                {
                    job.Stalled = false;
                    Notify(job);
                }
                await _limiter.TakeAsync(usable, ct).ConfigureAwait(false);
            }

            if (!chunk.Done && chunk.Pos > chunk.Start)
            {
                // A connection that hands over a byte or two and dies has done no work; the chunk resumes at
                // its own offset instead of being counted as a finished attempt.
                continue;
            }
            if (!chunk.Done) throw new DroppedException("the connection ended before the part was whole");
        }
    }

    /// <summary>
    /// A chunk that already has bytes on the disk (a resume, or an attempt that died mid-part) is hashed from
    /// what is there before the rest arrives, so the read-back at the gate can still check the whole chunk
    /// instead of giving up on it. A chunk whose prefix cannot be read stays unclaimed rather than wrong.
    /// </summary>
    private async Task SeedChunkHashAsync(Job job, Chunk chunk, FileStream part, CancellationToken ct)
    {
        lock (job.Sync) { if (job.ChunkHashes.ContainsKey(chunk.Start)) return; }
        if (chunk.Pos <= chunk.Start) return;
        var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var buffer = new byte[1 << 20];
        long left = chunk.Pos - chunk.Start, pos = chunk.Start;
        while (left > 0)
        {
            int want = (int)Math.Min(left, buffer.Length);
            int n = await RandomAccess.ReadAsync(part.SafeFileHandle, buffer.AsMemory(0, want), pos, ct).ConfigureAwait(false);
            if (n <= 0) return;
            hash.AppendData(buffer, 0, n);
            pos += n;
            left -= n;
        }
        lock (job.Sync) job.ChunkHashes[chunk.Start] = hash;
        // The readback of 2026-12-21 14:47 found a chunk on disk whose bytes were stable and did not match what was
        // hashed on the way in, and the chunk was the one in flight when the row was paused. Whether the prefix was
        // seeded from the disk, and from which offset, is the fact that tells those two apart - so it is written down.
        Diag(job, "seed", "chunk start=" + chunk.Start + " pos=" + chunk.Pos + " seeded=" + (chunk.Pos - chunk.Start));
    }

    /// <summary>One connection, whole body, no resume. A dropped connection starts this file again from zero.</summary>
    private async Task TransferSingleAsync(Job job, FileStream part, CancellationToken ct)
    {
        // A row that already has bytes asks for the rest, with the file's date in If-Range. The date is what makes
        // this safe: a server whose file has changed answers 200 with the whole body rather than a part, so the
        // engine never glues two versions together - it starts the part again in the same request.
        long have = job.BytesDone;
        using var resp = await _client.SendAsync(() =>
        {
            var req = new HttpRequestMessage(HttpMethod.Get, job.Url);
            req.Headers.TryAddWithoutValidation("Referer", job.Referer);
            req.Headers.TryAddWithoutValidation("Accept", "*/*");
            req.Headers.TryAddWithoutValidation("Accept-Encoding", "identity");
            // The validator is the date when there is one, and the entity tag when there is not: either makes the
            // server answer a changed file with the whole body instead of a part, which is the whole safety of this
            // request. Requiring a date here meant a server that sends only a strong ETag could never be continued.
            string validator = job.LastModified.Length > 0
                ? job.LastModified
                : (RangeClient.IsStrongEtag(job.Etag) ? job.Etag : "");
            if (have > 0 && validator.Length > 0)
            {
                req.Headers.Range = new System.Net.Http.Headers.RangeHeaderValue(have, null);
                req.Headers.TryAddWithoutValidation("If-Range", validator);
            }
            return req;
        }, TimeSpan.FromSeconds(45), ct).ConfigureAwait(false);
        int status = (int)resp.StatusCode;
        if (RangeClient.IsChallenge(resp)) throw new ChallengeException(status);
        if (status is 429 or 503) throw new BusyException(status, RangeClient.RetryAfter(resp), RangeClient.RawRetryAfter(resp));
        if (status is 403 or 404 or 410 or 400 or 401) throw new RefusedException(status, pasted: string.IsNullOrEmpty(job.PageUrl));
        long startAt = have;
        long skipInBody = 0;
        if (have > 0 && status == 200)
        {
            // Two different facts arrive looking the same: a host that stopped honouring Range answers a
            // continuation with the whole file, and so does a host whose file changed under the row. The answer
            // itself says which: the same length and, when both name one, the same strong ETag is the same file.
            // Measured 2026-12-15: every one of these was read as "the file changed", the progress went back to
            // zero, and the row said so - a sentence that was false, because the file had not changed at all.
            long? offered = resp.Content.Headers.ContentLength;
            bool sameFile = SameFileAnsweredWhole(job, offered, resp);
            if (sameFile)
            {
                // The body starts at zero and the part already holds `have` bytes of the same file: skip them and
                // carry on. Nothing on the disk is thrown away and the progress does not go back.
                startAt = have;
                skipInBody = have;
                Diag(job, "range", "the host answered the whole file to a continuation; skipping the " + have
                                   + " bytes already on the disk instead of starting again");
            }
            else
            {
                // The file moved under the row: this is the whole body of a different file, not the rest of the old
                // one. The part starts again from zero, and the sentence names why the progress went back.
                job.ForgetBytes();
                Diag(job, "bytes-given-up", "the file changed on the server: a whole body replaced the part");
                startAt = 0;
                part.SetLength(0);
                // Its own code, not range_lost: that sentence promises the bytes are kept, and this path has just
                // thrown them away. A row that restarts from zero must not read a sentence saying nothing was lost.
                job.SetNote("file_changed");
                job.NoteWhy = "the file changed on the server: its date no longer matches";
                Notify(job);
            }
        }
        else if (have > 0)
        {
            if (status != 206) throw new DroppedException($"unexpected status {status} to a range request");
            var (rangeStart, _, rangeTotal) = RangeClient.ParseContentRange(resp.Content.Headers.ContentRange?.ToString());
            if (rangeStart is not null && rangeStart.Value != have)
                throw new DroppedException($"the server answered a part from {rangeStart} instead of {have}");
            if (rangeTotal is > 0) { job.Total = rangeTotal; job.SizeKnown = true; }
        }
        else if (status != 200) throw new DroppedException($"unexpected status {status}");

        var contentType = resp.Content.Headers.ContentType?.ToString() ?? "";
        if (contentType.Length > 0) job.ContentType = contentType;
        if (job.Extension.Length == 0) job.Extension = FileNames.ResolveExtension(job.Url, contentType);
        string? notMedia = Sniff.NotMedia(ReadOnlySpan<byte>.Empty, contentType);
        if (notMedia is not null) throw new BadCopyException(notMedia, Sniff.ArabicCause(notMedia, ""));

        long? declared = resp.Content.Headers.ContentLength;
        if (declared is > 0 && startAt == 0)
        {
            // A whole-body answer defines the file's length, including when it is the whole body of a file that
            // changed under the row: the length the probe named is the old file's, and keeping it would make the
            // completion gate reject a file that is exactly what the server just sent.
            job.Total = declared;
            job.SizeKnown = true;
        }

        var buffer = new byte[64 * 1024];
        await using var body = await resp.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
        long pos = startAt;
        long fromBody = 0;
        while (true)
        {
            int n;
            try
            {
                // The first `skipInBody` bytes of a whole-file answer are the part we already hold. When there is
                // nothing to skip the read is the whole buffer: a skip of zero that asks for one byte at a time is
                // the whole file read a byte per call, which is a download that looks hung.
                int want = skipInBody > 0 ? (int)Math.Min(buffer.Length, skipInBody) : buffer.Length;
                n = await ReadWithTimeoutAsync(body, buffer.AsMemory(0, want), ct).ConfigureAwait(false);
            }
            catch (IOException e)
            {
                ct.ThrowIfCancellationRequested();
                throw new DroppedException(e.Message);
            }
            if (n <= 0) break;
            fromBody += n;
            // What the server sent, counted where it arrives. The stall clock reads this and not the disk: a buffer
            // that keeps draining after the connection is cut still writes, and a clock that counted writes would
            // reset on every one of them - which is how a row showed a number climbing for thirty seconds over a
            // socket that had already gone.
            job.CountFromServer(n);
            job.LastByteAt = Now();
            if (skipInBody > 0)
            {
                long gone = Math.Min(skipInBody, n);
                skipInBody -= gone;
                if (gone == n) continue;
                await RandomAccess.WriteAsync(part.SafeFileHandle, buffer.AsMemory((int)gone, n - (int)gone), pos, ct).ConfigureAwait(false);
                pos += n - gone;
                job.BytesDone = pos;
                MarkHealed(job);
                job.WaitingFirstByte = false;
                await _limiter.TakeAsync(n - (int)gone, ct).ConfigureAwait(false);
                continue;
            }
            await RandomAccess.WriteAsync(part.SafeFileHandle, buffer.AsMemory(0, n), pos, ct).ConfigureAwait(false);
            pos += n;
            job.BytesDone = pos;
            MarkHealed(job);
            job.WaitingFirstByte = false;
            await _limiter.TakeAsync(n, ct).ConfigureAwait(false);
        }
        if (declared is > 0 && fromBody != declared)
            throw new DroppedException($"the body ended at {fromBody} of {declared} bytes");
        if (fromBody == 0) throw new BadCopyException("empty_file", Arabic.Sentence("empty_file"));
    }

    // ---- the completion gate ---------------------------------------------------------------

    /// <summary>
    /// The gate, on the assembled .part before it gets its final name: the container is walked (structure),
    /// and a multi-connection file is read back once and every chunk compared with the hash taken while it
    /// was written. Failing either is a rejection, never a green row.
    ///
    /// It rejects only on positive evidence: a provably short file, a container whose own boxes run past its
    /// end, or bytes that are not media at all. A container this check does not know is accepted silently,
    /// because a check that cannot read a file has learned nothing about it.
    /// </summary>
    private async Task GateAsync(Job job, CancellationToken ct)
    {
        string path = job.PartPath;
        if (string.IsNullOrEmpty(path) || !File.Exists(path))
            throw new FolderException("folder_missing", Arabic.Sentence("folder_missing", ("folder", job.DestDir)), ("folder", job.DestDir));

        long onDisk = new FileInfo(path).Length;
        var verified = new List<string>();

        // Check one: the bytes on the disk against the length the server gave. This is the check a "completed"
        // row may never skip, because a short file that says done is exactly what he finds out about later.
        if (job.SizeKnown && job.Total is > 0)
        {
            if (onDisk != job.Total.Value)
                throw new BadCopyException("size_mismatch",
                    Arabic.Sentence("size_mismatch", ("got", onDisk.ToString()), ("want", job.Total.Value.ToString())));
            verified.Add("size");
        }

        // Not media at all is positive evidence, and it is caught before the container walk.
        var head = new byte[Math.Min(4096, onDisk)];
        if (head.Length > 0)
        {
            await using (var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
                await fs.ReadAsync(head.AsMemory(), ct).ConfigureAwait(false);
            var notMedia = Sniff.NotMedia(head, null);
            if (notMedia is not null)
                throw new BadCopyException(notMedia, Sniff.ArabicCause(notMedia, ""));
        }

        var verdict = Integrity.CheckFile(path);
        if (verdict.Verdict == IntegrityVerdict.Bad && verdict.ReasonCode == "too_short"
            && (onDisk == 0 || (job.Total is > 0 && onDisk == job.Total)))
        {
            // A container check cannot judge a file too short to hold a container header. When the server
            // promised exactly these bytes and delivered them, the gate has nothing to say against it.
            verdict = new IntegrityResult(IntegrityVerdict.NotChecked, verdict.ReasonCode, verdict.Detail);
        }

        bool hashed = false;
        if (job.Mode == JobMode.Segmented && job.ChunkHashes.Count > 0 && verdict.Verdict != IntegrityVerdict.Bad)
        {
            var readback = await ReadbackAsync(job, ct).ConfigureAwait(false);
            if (readback == false)
                throw new BadCopyException("readback_mismatch", Sniff.ArabicCause("readback_mismatch", ""));
            hashed = readback == true;
        }

        if (verdict.Verdict == IntegrityVerdict.Bad)
            throw new BadCopyException(verdict.ReasonCode, Sniff.ArabicCause(verdict.ReasonCode, verdict.Detail));

        // An unknown container with every chunk's hash matched is not "not checked": the readback checked every byte
        // against what was written, and a row that says otherwise hides the only evidence it has.
        var overall = verdict.Verdict == IntegrityVerdict.StructureOk
            ? IntegrityVerdict.StructureOk
            : hashed ? IntegrityVerdict.ChecksumOk : IntegrityVerdict.NotChecked;
        job.Integrity = overall switch
        {
            IntegrityVerdict.StructureOk => hashed ? "structure_and_checksum_ok" : "structure_ok",
            IntegrityVerdict.ChecksumOk => "checksum_ok",
            _ => "not_checked",
        };

        // What the file looks like from its two ends, logged and never shown to the person: the site ships mp4, mkv,
        // avi and zip, and a signature that matches none of them is not a fault - the row stays Done and says nothing.
        Diag(job, "signature", "head " + SignatureAt(path, fromEnd: false) + ", tail " + SignatureAt(path, fromEnd: true));
        if (verdict.Verdict == IntegrityVerdict.StructureOk) verified.Add("structure");
        if (hashed) verified.Add("readback");
        job.Verified = string.Join(",", verified);
    }

    /// <summary>
    /// The container a file's first or last bytes look like, for the log only. Four families is what the site serves;
    /// anything else comes back as "unknown", which is an answer and not a problem.
    /// </summary>
    private static string SignatureAt(string path, bool fromEnd)
    {
        try
        {
            using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite, 16);
            var head = new byte[16];
            if (fromEnd)
            {
                if (fs.Length < head.Length) return "too_short";
                fs.Seek(-head.Length, SeekOrigin.End);
            }
            int n = fs.Read(head, 0, head.Length);
            if (n < 4) return "too_short";
            if (head[0] == 0x1A && head[1] == 0x45 && head[2] == 0xDF && head[3] == 0xA3) return "mkv";
            if (head[0] == 0x50 && head[1] == 0x4B && head[2] == 0x03 && head[3] == 0x04) return "zip";
            if (head[0] == 0x52 && head[1] == 0x49 && head[2] == 0x46 && head[3] == 0x46) return "avi";
            if (n >= 12 && head[4] == 0x66 && head[5] == 0x74 && head[6] == 0x79 && head[7] == 0x70) return "mp4";
            if (n >= 8 && head[4] == 0x6D && head[5] == 0x6F && head[6] == 0x6F && head[7] == 0x76) return "mp4";
            return "unknown";
        }
        catch (Exception)
        {
            return "unreadable";
        }
    }

    /// <summary>Read the assembled file once and compare each chunk with the hash kept while it was written.</summary>
    internal Func<Job, bool?>? BeforeReadbackSeam { get; set; }

    private async Task<bool?> ReadbackAsync(Job job, CancellationToken ct)
    {
        List<Chunk> chunks;
        lock (job.Sync) chunks = job.Chunks.ToList();
        if (BeforeReadbackSeam is { } seam) return seam(job);
        // No plan means nothing was compared. The loop below would not run once and the method would answer "true" - a
        // gate saying the bytes were checked when it looked at none of them. That is the worst thing this file can do,
        // so an empty plan is "not checked" and the row says so.
        if (chunks.Count == 0) return null;
        await using var fs = new FileStream(job.PartPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite, 1 << 20, FileOptions.Asynchronous);
        var buffer = new byte[1 << 20];
        // What the check actually covered, written down when it passes. Until now the only line the log had was the one
        // for a disagreement, so "the readback is fine" was an absence - and main's rule is that a thing is closed by
        // evidence, not by the absence of a complaint (2026-12-21).
        var checkedChunks = 0;
        long checkedBytes = 0;
        foreach (var chunk in chunks)
        {
            IncrementalHash? expected;
            lock (job.Sync) job.ChunkHashes.TryGetValue(chunk.Start, out expected);
            if (expected is null)
            {
                Diag(job, "readback", "nothing was claimed for the chunk at " + chunk.Start + ", so nothing was read back");
                return null;   // nothing was claimed for this chunk: not a failure, not a pass
            }
            using var actual = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            long left = chunk.End - chunk.Start + 1;
            long pos = chunk.Start;
            while (left > 0)
            {
                int want = (int)Math.Min(left, buffer.Length);
                int n = await RandomAccess.ReadAsync(fs.SafeFileHandle, buffer.AsMemory(0, want), pos, ct).ConfigureAwait(false);
                if (n <= 0) return false;
                actual.AppendData(buffer, 0, n);
                pos += n;
                left -= n;
            }
            var claimed = expected.GetHashAndReset();
            var got = actual.GetHashAndReset();
            if (!claimed.AsSpan().SequenceEqual(got))
            {
                // One number, as main asked (2026-12-21): where the disagreement is, and whether the disk gives the same
                // bytes twice. Same twice means the bytes on disk are stable and differ from what was hashed on the way
                // in (a write-path question); different twice means the read itself is not reliable.
                var again = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
                long left2 = chunk.End - chunk.Start + 1, pos2 = chunk.Start;
                while (left2 > 0)
                {
                    int want2 = (int)Math.Min(left2, buffer.Length);
                    int n2 = await RandomAccess.ReadAsync(fs.SafeFileHandle, buffer.AsMemory(0, want2), pos2, ct).ConfigureAwait(false);
                    if (n2 <= 0) break;
                    again.AppendData(buffer, 0, n2);
                    pos2 += n2;
                    left2 -= n2;
                }
                var second = again.GetHashAndReset();
                Diag(job, "readback", "mismatch at chunk start=" + chunk.Start + " end=" + chunk.End
                     + " claimed=" + Convert.ToHexString(claimed)[..16]
                     + " read=" + Convert.ToHexString(got)[..16]
                     + " secondRead=" + Convert.ToHexString(second)[..16]
                     + " stable=" + (second.AsSpan().SequenceEqual(got) ? "yes" : "no"));
                return false;
            }
            checkedChunks++;
            checkedBytes += chunk.End - chunk.Start + 1;
        }
        Diag(job, "readback", "every chunk matched chunks=" + checkedChunks + " bytes=" + checkedBytes);
        return true;
    }

    // ---- the commit ------------------------------------------------------------------------

    /// <summary>
    /// Move the finished part to its final name.
    ///
    /// The handle the worker wrote through is passed in and closed here, before the rename. Windows refuses to
    /// rename a file while a handle to it is open (ERROR_SHARING_VIOLATION), which is the commit failure the
    /// Windows runner saw at 100% on every download; Linux allows the rename over an open handle, which is why
    /// the suite was green while the app was red. One rule, both platforms: whoever wrote the bytes closes the
    /// file before it is moved.
    /// </summary>
    private async Task CommitAsync(Job job, FileStream part, CancellationToken ct)
    {
        if (!Directory.Exists(job.DestDir))
            throw new FolderException("folder_missing", Arabic.Sentence("folder_missing", ("folder", job.DestDir)), ("folder", job.DestDir));

        var open = job.Chunks.Where(c => !c.Done).ToList();
        if (open.Count > 0)
            throw new EngineException($"{open.Count} part(s) never fully written", "short_chunks", "أجزاء من الملف لم تصل كاملة");

        // fsync the bytes before the rename, so a crash cannot publish a short file.
        job.Saving = true;
        try
        {
            BeforeFlush?.Invoke(job);
            part.Flush(true);
        }
        catch (IOException e) when (IsDiskFull(e))
        {
            throw new FolderException("no_space",
                Arabic.Sentence("no_space", ("folder", job.DestDir)));
        }
        catch (IOException e)
        {
            throw new EngineException(e.Message, "flush_failed", Arabic.Sentence("flush_failed", ("folder", job.DestDir)));
        }

        // Close the file before it is renamed. Flushed above, so nothing is lost by letting go here.
        try
        {
            await part.DisposeAsync().ConfigureAwait(false);
        }
        catch (IOException e)
        {
            throw new EngineException(e.Message, "flush_failed", Arabic.Sentence("flush_failed", ("folder", job.DestDir)));
        }
        job.Part = null;

        string final;
        try
        {
            final = ReserveName(job);
            Diag(job, "commit", "target name " + System.IO.Path.GetFileName(final)
                                + (string.Equals(System.IO.Path.GetFileName(final), job.FinalFileName(), StringComparison.Ordinal)
                                    ? " (free)" : " (the plain name was occupied by a file, folder or link; sibling chosen)")
                                + "; destination is the row's own folder: "
                                + string.Equals(System.IO.Path.GetDirectoryName(final), job.DestDir.TrimEnd('/', '\\'), StringComparison.OrdinalIgnoreCase));
        }
        catch (FileNames.NoRoomForNameException)
        {
            throw new FolderException("name_no_room", Arabic.Sentence("name_no_room", ("folder", job.DestDir)), ("folder", job.DestDir));
        }

        // The last moment a press can still be obeyed: the bytes are whole and the file is closed, but it has
        // not been renamed yet. After this line the file is the app's work, not a download, and a late press is
        // recorded instead of obeyed.
        if (job.State == DownloadState.Canceled) throw new CanceledSignal();

        job.Committing = true;
        try
        {
            // A test hook, so the ordering above can be proved on both platforms rather than assumed: it runs
            // with the file closed and the move about to happen.
            BeforeCommitMove?.Invoke(job);
            File.Move(job.PartPath, final, overwrite: false);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or PathTooLongException)
        {
            job.Committing = false;
            if (e is UnauthorizedAccessException)
                throw new FolderException("folder_readonly", Arabic.Sentence("folder_readonly", ("folder", job.DestDir)), ("folder", job.DestDir));
            throw new FolderException("commit_failed", Arabic.Sentence("commit_failed", ("why", e.Message)), ("why", e.Message));
        }
        finally
        {
            job.Committing = false;
            job.Saving = false;
        }

        job.FinalPath = final;
        job.PartPath = "";

        // What actually landed on disk, not what the bar said.
        long landed = new FileInfo(final).Length;
        if (job.Total is > 0 && landed != job.Total.Value)
            throw new FolderException("size_mismatch",
                Arabic.Sentence("size_mismatch", ("got", landed.ToString()), ("want", job.Total.Value.ToString())));

        await Task.CompletedTask.ConfigureAwait(false);
    }

    /// <summary>
    /// Anything at this path, file or folder (or a link to either). File.Exists is false for a folder, and a move
    /// onto a folder's name goes inside the folder on Windows: the person's folder would then hold the download.
    /// </summary>
    private static bool Occupied(string path) => File.Exists(path) || Directory.Exists(path) || new FileInfo(path).LinkTarget is not null;

    private static string ReserveName(Job job)
    {
        // The name a saved file gets: series - episode - quality, with the suffix the address or the server's
        // content type names. Without the suffix Windows does not know what the file is.
        var baseName = job.FinalFileName();
        var candidate = System.IO.Path.Combine(job.DestDir, baseName);
        if (!Occupied(candidate)) return candidate;
        var (stem, ext) = (System.IO.Path.GetFileNameWithoutExtension(baseName), System.IO.Path.GetExtension(baseName));
        for (int i = 1; i <= 999; i++)
        {
            candidate = System.IO.Path.Combine(job.DestDir, $"{stem} ({i}){ext}");
            if (!Occupied(candidate)) return candidate;
        }
        throw new FolderException("name_no_room", Arabic.Sentence("name_no_room", ("folder", job.DestDir)), ("folder", job.DestDir));
    }

    // ---- failures --------------------------------------------------------------------------

    /// <summary>
    /// Three attempts with nothing on the disk: the link does not work, and the row says which answer came back
    /// instead of sitting in "retrying" all evening. One stop, used by a refused request and by a connection that
    /// went silent, so the two cannot drift apart in what they tell the person.
    /// </summary>
    /// <summary>
    /// Main's rule, 2026-12-21: one budget for the whole path, from the press to the first byte. The press, the row and
    /// the mirror walk share it; the download itself has none. A row that has not moved a byte in twenty-five seconds
    /// stops and says so, with the press that tries again under it, instead of sitting in "connecting" for minutes -
    /// which is what a person reads as a hang.
    /// </summary>
    private void WatchFirstByte(Job job, DateTimeOffset now)
    {
        if (job.FirstByteFrom == default || job.BytesDone > 0)
        {
            // The budget is spent the moment a byte lands, and it is never spent twice.
            if (job.BytesDone > 0) job.FirstByteFrom = default;
            return;
        }
        if (job.State is not (DownloadState.Queued or DownloadState.Retrying or DownloadState.Running)) return;
        var spent = now - job.FirstByteFrom;
        if (spent < TimeSpan.FromMilliseconds(FirstByteBudgetMs)) return;
        job.FirstByteFrom = default;
        Diag(job, "press-budget", "hit=yes where=first-byte total="
            + Math.Round(spent.TotalSeconds, 1).ToString(System.Globalization.CultureInfo.InvariantCulture)
            + "s cap=" + (FirstByteBudgetMs / 1000) + "s bytes=0");
        StopNoBytes(job, "the first byte did not arrive inside the press budget", "no_working_link", "no_working_link");
        Notify(job);
        SaveNow(flush: true);
    }

    /// <summary>The press, the row and the mirror walk: twenty-five seconds to the first byte, and no ceiling after.</summary>
    public const int FirstByteBudgetMs = 25000;

    private void StopNoBytes(Job job, string why, string code = "", string noteCode = "no_bytes")
    {
        job.State = DownloadState.Failed;
        job.NoteWhy = why;
        job.SetNote(noteCode, Arabic.Say(noteCode));
        job.UserPaused = false;
        job.AutoAt = default;
        job.RetryAt = default;
        // The sentence can name a host and cannot go in a public log; the code can. Until this token existed the only
        // structured word on a gave-up line was `access_challenge`, so a classifier reading the log had one string to
        // read and every other refusal in the same family looked like the app's own failure.
        Diag(job, "gave-up", "three attempts with no byte: " + why + (code.Length > 0 ? " code=" + code : " code=none"));
        Notify(job);
        SaveNow(flush: true);
    }

    /// <summary>
    /// One attempt that got nowhere, counted against the job's own budget: the drop counter that ends a source
    /// which keeps failing, the give-up clock, and the ladder step that follows. A dropped connection, a spent
    /// attempt ceiling and a connection that went silent all come through here, because from the person's side
    /// they are one thing, a source that is not delivering. Returns true when the row has stopped.
    /// </summary>
    /// <summary>
    /// Whether the failure that spent the ceiling was the site saying no, as opposed to a connection that stopped
    /// answering. Only the first is a link to go and replace.
    /// </summary>
    private static bool SpentByRefusal(string noteCode) => noteCode switch
    {
        "refused" or "refused_expired" or "refused_fresh" or "refused_after_refresh" => true,
        "link_passes_paused" or "link_passes_spent" => true,
        "access_challenge" or "needs_the_person" => true,
        "file_gone" or "file_gone_404" or "file_gone_410" => true,
        _ => false,
    };

    private bool CountFailedAttempt(Job job, string noteCode, string why, DateTimeOffset now)
    {
        // A drop that came after real bytes is a bad minute, not a row that keeps failing: the counter goes back to
        // the first rung. This is the Python engine's own line - `attempts = 0 if self._made_progress(job, got)
        // else attempts + 1` - and without it a row that dropped once an hour climbed the ladder all afternoon and
        // then sat for an hour after a single drop. The lifetime drop count below and the no-progress clock are
        // untouched: those are what end a row that really is getting nowhere.
        if (job.BytesDone > job.RunBytes0) job.Attempt = 0;
        job.Attempt++;
        job.Drops++;
        if (job.Drops >= RetryLadder.MaxDropsPerJob)
        {
            job.State = DownloadState.Paused;
            // Two different causes, two different sentences. A ceiling reached while the site was refusing is a link
            // that is not working; a ceiling reached because the connection died is a network. One sentence for both
            // told the person to go looking for a new link over a socket that closed, which is a fact about the row
            // that was never true.
            job.SetNote(SpentByRefusal(noteCode) ? "ceiling_spent" : "ceiling_connection_dropped");
            job.NoteWhy = why;
            job.UserPaused = false;
            job.AutoAt = default;
            Diag(job, "gave-up", "the drop ceiling was spent after " + job.Drops + " attempts");
            Notify(job);
            SaveNow(flush: true);
            return true;
        }
        if ((now - job.LastProgressAt).TotalSeconds >= RetryLadder.GiveUpAfterSeconds)
        {
            job.State = DownloadState.Paused;
            job.SetNote("give_up", Arabic.Say("give_up"));
            job.NoteWhy = why;
            job.UserPaused = false;
            job.AutoAt = default;
            Notify(job);
            SaveNow(flush: true);
            return true;
        }

        if (job.Attempt > job.MaxAttempts)
        {
            job.WaitingOn = Ladder.Ceiling;
            job.SetNote("ceiling_spent");
            Wait(job, now, RetryLadder.Delay(Ladder.Ceiling, job.Attempt - job.MaxAttempts - 1));
            return false;
        }

        job.WaitingOn = Ladder.Retry;
        // A site that answers with an empty page is blocking this request, and the answer to a block is not a longer
        // wait: it is a short wait and then the sentence that says what happened, so the person can act.
        var waitFor = RetryLadder.ForReason(noteCode, job.Attempt - 1);
        // The row says how long it is waiting, and the wait it says is the one the ladder just set: one number, read
        // once, so the sentence and the clock cannot disagree.
        job.SetNote(noteCode, Arabic.Say(noteCode,
            ("countdown", ((long)Math.Round(waitFor.TotalSeconds)).ToString(System.Globalization.CultureInfo.InvariantCulture))));
        job.NoteWhy = why;
        Wait(job, now, waitFor);
        return false;
    }

    private async Task HandleFailureAsync(Job job, EngineException e, CancellationToken ct)
    {
        // Whatever happens below, this row is not using the probe turn any more. Only a busy answer keeps it,
        // because the row that was told to wait is still the one that will ask next.
        if (e is not BusyException) _breaker.ReleaseProbeIfHeld(HostOf(job.Url), job.Id);
        // A refusal is remembered even when the walk it starts ends somewhere else. A page whose fresh links were
        // all refused and then had no link left to hand over ends on a no-link answer, and that answer must not
        // become "the link does not work": the site refused every address it gave, and the ending has to say so.
        if (e is RefusedException refusedHere) job.LastRefusalCode = refusedHere.Status;
        // A host that answers 403 or 429, or asks for a challenge, is refusing the number of connections rather than
        // having a slow window: the count comes down to two at once and stays there for this host. A 404 or a 410 is
        // the file being gone and says nothing about how many connections the host will take.
        if (e is RefusedException { Status: 403 or 401 } || e is BusyException { Status: 429 } || e is ChallengeException)
            job.Policy.RefusedHard(HostOf(job.Url));
        // A failure that lands while the person is stopping the row is the stop, not a failure: the bytes stay,
        // the row says paused, and nothing is put on the ladder.
        if (job.State == DownloadState.Pausing || job.StopCause == StopCause.User)
        {
            if (job.StopCause == StopCause.None) job.StopCause = StopCause.User;
            OnStopped(job, job.RunGeneration);
            return;
        }
        job.Recount();
        job.Speed = 0;
        job.ActiveConnections = 0;
        job.WaitingFirstByte = false;
        var now = Now();
        Diag(job, "failed", e.GetType().Name + " code=" + (e.Code.Length > 0 ? e.Code : "-")
                          + (e switch { RefusedException r => " status=" + r.Status, BusyException b => " status=" + b.Status,
                                        ChallengeException c => " status=" + c.Status, _ => "" })
                          // The message text is deliberately not logged: it can carry an address or a path, and
                          // the log may be public. Type, code and status are what the next run needs.
                          + " after " + job.BytesDone + " bytes");

        // The file changed under the row a second time. Nothing is retried and nothing is deleted: the bytes on
        // the disk are the old version, the sentence says the app will not fetch it a third time, and the press
        // that starts over is the person's.
        if (e is StaleException)
        {
            job.State = DownloadState.Paused;
            job.SetNote("changed_at_end_twice");
            job.NoteWhy = "the file changed on the server twice";
            job.AutoAt = default;
            job.UserPaused = false;
            Diag(job, "gave-up", "the file changed on the server twice; stopped with its bytes kept");
            Notify(job);
            SaveNow(flush: true);
            return;
        }

        if (e is NotBeforeException held)
        {
            ParkUntilNotBefore(job, held.Until, now, auto: held.Until - now <= AutoRestartLimit);
            return;
        }

        // An explicit access challenge ends the row at once: no second request, no change of identity, no counting
        // as a drop. Bytes already on disk stay where they are and the sentence says what the server asked for.
        if (e is ChallengeException challenge)
        {
            job.State = job.BytesDone > 0 ? DownloadState.Paused : DownloadState.Failed;
            /* the sentence below carries the status */
            job.NoteWhy = "HTTP " + challenge.Status;
            job.SetNote("access_challenge", Arabic.Say("access_challenge"));
            job.UserPaused = false;
            job.AutoAt = default;
            job.RetryAt = default;
            Diag(job, "gave-up", "the server answered with an access challenge (HTTP " + challenge.Status + "); not retried");
            Notify(job);
            SaveNow(flush: true);
            return;
        }

        // The page offers other servers for the same file, and this one says the file is not on it. That is not a
        // link having a bad minute and it is not a file that changed: it is a server to leave. It is decided here,
        // before the zero-byte budget below, because otherwise a mirror that answers 404 spends the row's three
        // attempts and the row ends saying no byte ever arrived while three servers still had the file.
        if (IsMirrorGone(e) && await TrySwitchMirrorAsync(job, now, ct).ConfigureAwait(false)) return;

        // A transfer that has never received a byte is not a link having a bad minute: it is a link that does not
        // work. Three attempts with nothing at all, and the row stops with the reason instead of sitting in
        // "retrying" for the rest of the evening. Bad copies and folder problems have their own ending below.
        // Main's rule 2026-12-20, and the defect that named it: a BadCopyException was excluded from this rule, so a
        // row whose very first answer was not a file at all - a host that answered with a page, an empty body - skipped
        // the three attempts that every other no-byte failure gets and landed on «الملف اللي نزل مش سليم، بس محفوظ»
        // with bytes=0, httpStatus=0 and no file on the disk. That sentence describes a file that does not exist and
        // hides the cause that does. A bad copy is a file that came down and is wrong; with nothing down there is no
        // file to be wrong, and the cause goes to the same rule as every other attempt that produced nothing.
        if (job.BytesDone == 0 && e is not (FolderException or RangeLostException or BusyException))
        {
            job.ZeroByteAttempts++;
            Diag(job, "no-byte", "attempt " + job.ZeroByteAttempts + " produced nothing");
            // The page's own list answered for this quality: it lists no server for it, or every server it lists was
            // walked. Neither answer can differ on a second attempt, so the row ends here with it instead of spending
            // three attempts and then telling the person the page carries no download link.
            if (e is NoLinkException spent && spent.Code is "quality_gone" or "mirrors_exhausted")
            {
                job.State = DownloadState.Failed;
                job.NoteWhy = spent.Why;
                // The sentence for "every server was tried" already exists and is the same news here.
                if (spent.Code == "mirrors_exhausted")
                {
                    // The page's count, not the hosts this row happened to open: the walk asked every one of them on
                    // the row's behalf, and a row that never downloaded from any still had three tried for it.
                    int walked = spent.Tried > 0 ? spent.Tried : job.TriedHosts.Count;
                    job.SetNote("all_mirrors_tried", Arabic.Say("all_mirrors_tried"));
                }
                else
                    job.SetNote("quality_gone");
                job.UserPaused = false;
                job.AutoAt = default;
                job.RetryAt = default;
                Diag(job, "gave-up", "the page's own list answered for this quality: " + spent.Why);
                Notify(job);
                SaveNow(flush: true);
                return;
            }
            // 404 and 410 say the object is not there: the file is missing at this quality, not late. One fresh
            // address is still worth asking the page for - it may have re-signed the link - and after that the answer
            // is the answer: the check below (LastGoneUrl) stops a second round on the same file, which is what made
            // the runner ask three times and wait 25 seconds on a file that was never going to appear. A pasted link
            // has nothing to refresh from at all. 403, 429, 5xx and drops are the other story: those can be a bad
            // minute, so they keep MaxRefreshes at 0s, 5s and 20s - and a 403 gets two of them.
            // 404 and 410 say the object is not there, and the status is read from this failure as well as from the
            // record: a first 404 that arrives with the refresh already spent left LastGoneStatus at zero, the page
            // test below then said no, and a file that really is gone ended as the generic "three attempts, no byte"
            // - which is also why the window never offered the other qualities.
            int goneStatus = e is RefusedException { Status: 404 or 410 } goneNow ? goneNow.Status : 0;
            // How many fresh links this answer is worth. A 403 is a refusal: the site answers it for an item it no
            // longer holds as well as for a request it dislikes, so two fresh links is what tells the two apart. A
            // 429 or a 503 is a busy edge and does pass, so it keeps the full budget.
            int refreshBudget = e is RefusedException { Status: 403 } ? RetryLadder.MaxRefreshesOnRefusal : RetryLadder.MaxRefreshes;
            bool pageRowWithResolver = !string.IsNullOrEmpty(job.PageUrl) && _resolver is not null;
            // Only a refusal can say the file is gone. A page that offers no link is no-link, not a gone file, even
            // when the address that got it there was a 404: the two are different answers and the window treats them
            // differently.
            // A 404/410 is the answer for this quality, whether or not the page has another link to offer: what the
            // person needs to hear is "the file is not there at this quality, try another one", not a generic failure.
            // A page that never had a link is a different thing and stays no-link: nothing said the file is gone.
            bool gone = (e is RefusedException || e is NoLinkException)
                        && (goneStatus != 0 || job.LastGoneStatus is 404 or 410)
                        && (!pageRowWithResolver || job.Refreshes >= RetryLadder.MaxRefreshes || job.LastGoneStatus != 0);
            // A refusal with a fresh link still available does not end the row here, so the refusal branch below can
            // spend its next refresh - but only while the page has not already handed back the address that failed. A
            // fresh link that is the same address must not be asked again, and letting the refresh happen before that
            // check turned "asked once" into "asked three times" on the runner.
            // Two rules, both kept: the branch's own budget (a 403 is worth two fresh links, not four) and the site
            // lane's guard (a quality the page no longer lists is not asking for a fresh link at all).
            bool spentQuality = e is NoLinkException { Code: "quality_gone" or "mirrors_exhausted" };
            bool canStillRefresh = pageRowWithResolver && job.Refreshes < refreshBudget
                                   && (e is RefusedException || e is NoLinkException) && !spentQuality
                                   && job.LastGoneUrl.Length == 0;
            if (!canStillRefresh && (gone || job.ZeroByteAttempts >= 3))
            {
                // The sentence names what the server actually said, not the engine's own vocabulary: "HTTP 403"
                // is something a person can act on, "refused_expired" is not.
                var why = e switch
                {
                    RefusedException r => "HTTP " + r.Status,
                    BusyException b => "HTTP " + b.Status,
                    // Never the bare code: an identifier inside a sentence is the engine talking to itself.
                    _ => Arabic.CauseOf(e.Code, e.Message),
                };
                // The terminal "file is gone" code is the shell's cue to offer another quality, so it is
                // narrow: a real 404/410 on a row that has an episode page and a resolver, after its one
                // same-quality refresh was spent or handed back the same dead address. Pasted links, no-link,
                // ordinary refusals, challenges and plain zero bytes never carry it.
                bool pageRow = pageRowWithResolver && (goneStatus != 0 || job.LastGoneStatus != 0);
                if (gone && pageRow)
                {
                    int finalStatus = goneStatus != 0 ? goneStatus : job.LastGoneStatus;
                    job.State = DownloadState.Failed;
                    job.NoteWhy = why;
                    job.SetNote("file_gone_" + finalStatus);
                    job.UserPaused = false;
                    job.AutoAt = default;
                    job.RetryAt = default;
                    Diag(job, "gave-up", "the file is gone at the server: " + why);
                    Notify(job);
                    SaveNow(flush: true);
                    return;
                }
                // A page-bound row whose fresh links were all refused is not a row that never got a byte: the
                // server is refusing this client, and the sentence has to say that rather than "no byte arrived".
                // It ends here only once the refresh budget is spent, so four fresh addresses were tried first.
                if (e is RefusedException refusedSpent && pageRowWithResolver
                    && job.Refreshes >= refreshBudget)
                {
                    job.State = DownloadState.Failed;
                    job.NoteWhy = why;
                    job.SetNote("refused_after_refresh", Arabic.Say("refused_after_refresh"));
                    job.UserPaused = false;
                    job.AutoAt = default;
                    job.RetryAt = default;
                    Diag(job, "gave-up", "the server refused every fresh link: " + why);
                    Notify(job);
                    SaveNow(flush: true);
                    return;
                }
                // A refusal is the site's answer about this address, and it is not "the link does not work". A
                // pasted link answered 403 sends the person to replace an address that is fine; a 404 is the site
                // saying the object is not there at all. Each one gets the sentence that is true, with the status
                // the server actually gave, so the next step matches what happened instead of blaming the link.
                int answeredStatus = e switch
                {
                    RefusedException answered => answered.Status,
                    // The page ran out of links after refusing the ones it gave: the refusal is still the cause.
                    NoLinkException when job.LastRefusalCode is 400 or 401 or 403 => job.LastRefusalCode,
                    _ => 0,
                };
                if (answeredStatus != 0)
                {
                    string answeredWhy = "HTTP " + answeredStatus.ToString(System.Globalization.CultureInfo.InvariantCulture);
                    string answeredCode = answeredStatus is 404 or 410
                        ? "no_file"
                        : string.IsNullOrEmpty(job.PageUrl) ? "refused_pasted" : "refused_fresh";
                    job.State = DownloadState.Failed;
                    job.NoteWhy = answeredWhy;
                    if (answeredCode == "no_file") job.SetNote(answeredCode);
                    else job.SetNote(answeredCode, Arabic.Say(answeredCode, ("code", answeredWhy)));
                    job.UserPaused = false;
                    job.AutoAt = default;
                    job.RetryAt = default;
                    Diag(job, "gave-up", "the server answered " + answeredWhy + "; the row stops with that answer, not as a dead link");
                    Notify(job);
                    SaveNow(flush: true);
                    return;
                }
                StopNoBytes(job, why, (e as EngineException)?.Code ?? "");
                return;
            }
        }

        // A copy that failed its check is never fetched again by the app: the bytes stay exactly where they
        // are, the row keeps its progress, and the way forward is the person's press.
        if (e is BadCopyException bad)
        {
            // Nothing came down, so there is no copy to check and nothing kept: the first answer was not a file, which
            // is the same evidence as any other attempt that produced no byte. It gets the same three attempts and the
            // sentence that names the cause, and only a row with bytes on the disk reaches the bad-copy ending below
            // (main, 2026-12-20). Without this the row skipped the three attempts entirely and told the person about a
            // file that was never written.
            if (job.BytesDone == 0)
            {
                job.ZeroByteAttempts++;
                Diag(job, "no-byte", "the first answer was not a file (code=" + bad.Code + "), attempt " + job.ZeroByteAttempts);
                if (job.ZeroByteAttempts >= 3)
                {
                    StopNoBytes(job, bad.Why, bad.Code);
                    return;
                }
                CountFailedAttempt(job, "not-a-file", bad.Why, Now());
                return;
            }
            job.GateFails++;
            // A readback that disagrees with what was written is not a copy the site sent wrong: it is the bytes as they
            // landed, and the same press that fixes a bad download cannot fix a disk that writes them back differently.
            // So it is counted. One is a bad write; the second says so and starts the file again without waiting for a
            // press; the third stops the row and points at the folder, because that is the thing left to change.
            if (bad.Code == "readback_mismatch")
            {
                job.ReadbackFails++;
                if (job.ReadbackFails >= 3)
                {
                    job.State = DownloadState.Paused;
                    job.FolderBlocked = true;
                    job.UserPaused = false;
                    job.AutoAt = default;
                    job.RetryAt = default;
                    job.SetNote("readback_failed_thrice", Arabic.Say("readback_failed_thrice"));
                    job.NoteWhy = e.Why;
                    Diag(job, "gave-up", "the readback disagreed with the bytes written three times; the folder is the suspect");
                    Notify(job);
                    SaveNow(flush: true);
                    return;
                }
                if (job.ReadbackFails == 2)
                {
                    // The second time, a press would fetch the same bytes onto the same disk and read back the same
                    // disagreement. So the file is fetched again from zero, by itself: the part and the plan go, and the
                    // queue's own timer starts the row. This is the one ending that does not wait for a press, because a
                    // press cannot change what the disk did.
                    DiscardChunks(job);
                    job.Total = null;
                    job.SizeKnown = false;
                    job.Etag = "";
                    try
                    {
                        if (job.PartPath.Length > 0 && File.Exists(job.PartPath)) File.Delete(job.PartPath);
                    }
                    catch (Exception deleteFailed) when (deleteFailed is IOException or UnauthorizedAccessException)
                    {
                        Diag(job, "gate", "the part a failed readback left behind would not go; the restart overwrites it");
                    }
                    job.State = DownloadState.Paused;
                    job.NoteWhy = e.Why;
                    job.SetNote("readback_failed_twice", Arabic.Say("readback_failed_twice"));
                    job.AutoAt = Now() + TimeSpan.FromSeconds(1);
                    job.UserPaused = false;
                    Diag(job, "gate", "readback disagreed twice; fetching the file again from zero without waiting for a press");
                    Notify(job);
                    SaveNow(flush: true);
                    return;
                }
                job.State = DownloadState.Paused;
                job.NoteWhy = e.Why;
                job.SetNote("readback_mismatch");
                // The sentence the person reads is «جزء من الملف اتكتب غلط. بنحمّله تاني.» - it promises the row comes back
                // by itself, and `default` here meant it never did: the run of 2026-12-21 14:47 paused at 100% with that
                // sentence and was still paused nine minutes later. The clock is armed, and the claim of the unfinished
                // chunk is dropped by the next attempt, so the part that is wrong is the part that is fetched again.
                job.AutoAt = Now() + TimeSpan.FromSeconds(1);
                job.UserPaused = false;
                Diag(job, "gate", "readback disagreed with the bytes written, " + job.ReadbackFails + " time(s); the row comes back in a second");
                Notify(job);
                SaveNow(flush: true);
                return;
            }
            job.State = DownloadState.Paused;
            // The approved text for this state names the cause and the folder, so the row publishes both: the sentence
            // and the values are set in the same call, which is what keeps a filled sentence from drifting from the
            // values the window would fill on its own. The cause is also kept on the job for the log.
            job.NoteWhy = e.Why;
            job.SetNote("bad_copy_kept", Arabic.Say("bad_copy_kept"));
            job.AutoAt = default;
            job.UserPaused = false;
            Notify(job);
            SaveNow(flush: true);
            return;
        }

        // The bytes could not be written through to the disk. Nothing about the host is wrong, so the drop ladder is
        // the wrong place for it: asking the same disk again on a rung it never climbs out of is a loop the person
        // cannot stop, and it ended with the row never showing the sentence the catalogue has for this case. One
        // attempt, then the row ends here, paused, bytes kept, with its own code and its own sentence; the press that
        // tries again is the person's, and the ladder is left for sources that are not delivering.
        if (e.Code == "flush_failed")
        {
            job.State = DownloadState.Paused;
            job.UserPaused = false;
            job.AutoAt = default;
            job.RetryAt = default;
            job.SetNote("flush_failed", Arabic.Say("flush_failed", ("folder", job.DestDir)));
            Diag(job, "gave-up", "the bytes could not be flushed to the disk; stopped with them kept");
            Notify(job);
            SaveNow(flush: true);
            return;
        }

        if (e is FolderException folderException)
        {
            job.State = DownloadState.Paused;
            job.FolderBlocked = true;
            // The folder codes are the ones that most need their values: "no room" without the folder, or without how
            // much is needed and how much is free, is a sentence with a hole in it. The exception carries both.
            job.SetNote(folderException.Code, new Arabic.Phrase(folderException.Why, folderException.Values));
            job.AutoAt = default;
            Notify(job);
            SaveNow(flush: true);
            return;
        }

        if (e is RangeLostException)
        {
            // The object cannot continue where it stopped. The first time the row keeps its bytes and looks again
            // on the range ladder, because a single connection can still fetch the whole file. The second time it
            // stops: a server that has refused ranges twice will not continue this file, and re-arming every three
            // seconds only asks it again for ever. This is the Python engine's rule (_RangeLost: range_lost_seen,
            // and at 2 the row is PAUSED with range_restart_cost and its restart time cleared).
            job.RangeLostStops++;
            job.NoteWhy = e.Why;
            long had = job.BytesDone;
            if (job.RangeLostStops >= RetryLadder.MaxRangeLostStops)
            {
                // Nothing is discarded here: the bytes on the disk are what the row is keeping, and the sentence
                // says what starting over costs. No auto restart: that press is the person's.
                job.State = DownloadState.Paused;
                var rangeCode = had > 0 ? "range_restart_cost" : "range_lost_spent";
                job.SetNote(rangeCode, had > 0
                ? Arabic.Say("range_restart_cost", ("have", FormatBytes(had)))
                : Arabic.Say("range_lost_spent"));
                job.AutoAt = default;
                job.UserPaused = false;
                Diag(job, "gave-up", "the server refused to continue the file twice; stopped with " + had + " bytes kept");
                Notify(job);
                SaveNow(flush: true);
                return;
            }
            // The chunks are kept: the bytes on the disk are still the file, and discarding them here was
            // throwing away every byte of progress on each pass of a loop that never ended. The next run clears
            // the plan itself when it takes the file whole on one connection.
            job.ForceSingle = true;
            job.SetNote("range_lost");
            job.State = DownloadState.Paused;
            job.AutoAt = now + TimeSpan.FromSeconds(3);
            job.UserPaused = false;
            Notify(job);
            SaveNow();
            return;
        }

        if (e is BusyException busy)
        {
            job.BusyAttempt++;
            job.BusyStops++;
            job.WaitingOn = Ladder.Busy;
            // The wait this row is about to take, read once: the sentence names it and the ladder uses the same
            // number, so what the row says and when it tries cannot disagree.
            var busyWait = busy.RetryAfter ?? RetryLadder.Delay(Ladder.Busy, job.BusyAttempt - 1);
            job.SetNote("busy", Arabic.Say("busy",
                ("countdown", ((long)Math.Round(busyWait.TotalSeconds)).ToString(System.Globalization.CultureInfo.InvariantCulture))));
            job.NoteWhy = e.Why;
            var host = HostOf(job.Url);
            if (busy.RetryAfter is { } statedWait)
            {
                // What the host actually said, next to what the engine read from it: a host that asks for a wait
                // the engine then shows as a different number is a defect either in the parse or in the host, and
                // the two numbers side by side is the only way to tell which. No address, no path.
                Diag(job, "wait", "host said Retry-After: " + (busy.RawRetryAfter.Length > 0 ? busy.RawRetryAfter : "-")
                                  + " -> " + (int)Math.Round(statedWait.TotalSeconds) + "s");
                NoteNotBefore(host, NotBeforeFor(now, statedWait));
            }
            // The queue's count comes first: forty rows each spending their own allowance is what bans an app
            // from a site, and no per-row budget can bound it. Five stops on this host, from whichever rows took
            // them, is the app's own definition of a site that is refusing.
            int hostStops = _breaker.NoteStop(host);
            if (hostStops >= BusyBreaker.ParkStops || job.BusyStops >= BusyBreaker.ParkStops)
            {
                _breaker.ReleaseProbe(host);   // the turn moves: this row is not the probe any more
                ParkHostOnCeiling(host, now);
                // The sweep leaves running rows alone, and this row is still marked running while it takes its own
                // answer: without this it was the one row nobody parked, and it sat as "downloading" at zero bytes.
                if (job.State is DownloadState.Running or DownloadState.Queued) { ParkOnCeiling(job, now); SaveNow(); }
                return;
            }
            if (job.BusyAttempt < RetryLadder.BusyDelays.Length)
            {
                var delay = busyWait;
                if (busy.RetryAfter is { } asked && asked > InteractiveWait)
                {
                    // The host said when it will take another request. Nothing from this app, for any row,
                    // goes to it before that time; a wait too long to sit through as "retrying" parks the row
                    // visibly, bytes kept. Up to a day it comes back by itself at the host's time; longer than
                    // that it waits for the person, and the press is still held until the host's time.
                    ParkUntilNotBefore(job, NotBeforeFor(now, asked), now, auto: asked <= AutoRestartLimit);
                    return;
                }
                Wait(job, now, delay);
                return;
            }
            // The row's own quick looks are spent. From here the wait is the host's shared rung, so a wave of
            // rows stopping together is one wave, and a host that keeps refusing is asked less and less often.
            var at = _breaker.RungAt(host, now, RetryLadder.BusyDelays);
            Wait(job, now, at > now ? at - now : TimeSpan.FromSeconds(RetryLadder.BusyDelays[^1]));
            return;
        }

        // A walk that stopped at a gate is not a failed download and not an exhausted list of servers: it is a file
        // one step past a check only a person can pass. The row stops here, keeps whatever it has, says the one
        // sentence that is true, and keeps the address it would hand over if the window ever offers one.
        if (e is NeedsThePersonException gate)
        {
            job.State = DownloadState.Paused;
            job.NoteWhy = e.Why;
            job.SetNote("needs_the_person");
            job.ManualUrl = gate.Url;
            job.ManualLabel = gate.Label;
            job.UserPaused = false;
            job.AutoAt = default;
            job.RetryAt = default;
            Diag(job, "manual-gate", "the walk stopped at a server only the person can finish");
            Notify(job);
            SaveNow(flush: true);
            return;
        }

        // A page that could not be read is not a page that has no link. On the link ladder this row would spend
        // its one refresh, then its link passes, and end saying the file is gone while the site never answered.
        if (e is PageUnreadableException)
        {
            // The code the exception carries, not a fixed one: "the site answered nothing" and "the page could not be
            // read" are two answers, and the row has a sentence for each.
            CountFailedAttempt(job, e.Code, e.Why, now);
            return;
        }

        if (e is RefusedException || e is NoLinkException)
        {
            if (!string.IsNullOrEmpty(job.PageUrl) && _resolver is not null && job.Refreshes < RetryLadder.MaxRefreshes)
            {
                // A fresh link, once per pass: the address in hand is signed and has expired, and retrying it
                // can only fail again. For a 404/410 this is also the last one - LastGoneUrl is recorded here, and
                // canStillRefresh refuses a second round on the same file.
                job.Refreshes++;
                job.State = DownloadState.Retrying;
                job.WaitingOn = Ladder.Link;
                var refusedCode = e.Code is "no_file" ? "no_file" : (job.LastRefusalCode > 0 ? "refused_expired" : "refused");
                job.SetNote(refusedCode, Arabic.Say(refusedCode, ("code", e.Why)));
                job.NoteWhy = e.Why;
                job.RetryAt = now + TimeSpan.FromSeconds(RetryLadder.RefreshSpacing[Math.Min(job.Refreshes, RetryLadder.RefreshSpacing.Length) - 1]);
                if (e is RefusedException { Status: 404 or 410 } gone404)
                {
                    job.LastGoneUrl = job.Url;
                    job.LastGoneStatus = gone404.Status;
                }
                job.Url = "";
                // The one line that would close the last open claim (main, 2026-12-25): a refusal in the middle of a
                // real transfer, and what followed it. The harness can expire a signature on demand and the real site
                // cannot, so the evidence for the real path can only be natural - a 403 that arrives while bytes are
                // moving, the resolver's answer, and the byte the next request starts at. Without this line that event
                // happens, the row recovers, and nobody can tell it from a row that never failed.
                Diag(job, "refused-mid", "status=" + e.Why + " have=" + job.BytesDone
                     + " refresh=" + job.Refreshes + " link=" + (e.Code is "no_file" ? "no_file" : refusedCode));
                Notify(job);
                SaveNow();
                return;
            }

            job.LinkPasses++;
            if (job.LinkPasses >= RetryLadder.MaxLinkPasses)
            {
                job.State = DownloadState.Paused;
                var passesCode = job.BytesDone > 0 ? "link_passes_paused" : "link_passes_spent";
                // The count comes from the ladder, not from the sentence: a sentence with a number typed into it
                // goes wrong the first time the ladder changes and nothing fails when it does.
                job.SetNote(passesCode, Arabic.Say(passesCode, ("times", RetryLadder.MaxLinkPasses.ToString(System.Globalization.CultureInfo.InvariantCulture))));
                job.NoteWhy = e.Why;
                job.UserPaused = false;
                job.AutoAt = default;
                Notify(job);
                SaveNow();
                return;
            }
            // A page-bound row is not automatically a missing file. 403 is the site refusing the request - a block,
            // a geo-refusal, a link that expired - and telling the person "there is no file at this link" sends them
            // to look for the wrong thing. Only 404 and 410 mean the object is not there.
            string finalCode;
            if (e is RefusedException refusedLast)
                finalCode = refusedLast.Status is 404 or 410
                    ? "no_file"
                    : string.IsNullOrEmpty(job.PageUrl)
                        ? "refused_pasted"
                        : job.LastRefusalCode > 0 ? "refused_expired" : "refused";
            else
                // Not every failure that reaches here carries a status. A 400, a 401, a 403, a connection that died
                // mid-answer: none of those means the file is missing, and the old line said "there is no file at this
                // link" for all of them, which sends the person looking for a wrong thing. The exception's own code is
                // used when it has one - a page that carries no link is still a no_file - and a refusal otherwise.
                finalCode = string.IsNullOrEmpty(job.PageUrl)
                    ? "refused_pasted"
                    : e.Code is { Length: > 0 } ? e.Code : "refused";
            job.SetNote(finalCode, Arabic.Say(finalCode, ("code", e.Why)));
            job.NoteWhy = e.Why;
            job.WaitingOn = Ladder.Link;
            // The long link ladder (2, 10, 30, 60 minutes) is for a file that was working. A link that has never
            // delivered a byte gets short looks, so three nothing-attempts end in a named failure in seconds, not hours.
            Wait(job, now, job.BytesDone == 0
                ? RetryLadder.Delay(Ladder.Busy, Math.Max(0, job.ZeroByteAttempts - 1))
                : RetryLadder.Delay(Ladder.Link, job.LinkPasses - 1));
            return;
        }

        // A dropped connection or a ceiling: the long ladder, which repeats its last rung for as long as the
        // job makes no progress, and only the give-up clock ends the wait.
        CountFailedAttempt(job, "dropped", e.Why, now);
    }

    /// <summary>
    /// Does this failure mean "this server does not have the file", as opposed to a bad minute or a changed file?
    ///
    /// Gone is a 404 or a 410 from the host, or a body that is plainly not the file - a web page, JSON, or text
    /// where a container should be. Those are the shapes a mirror gives when the object is not on it. Everything
    /// else keeps its own meaning: a timeout or a 5xx is transient and must never cost the row its place on this
    /// server, a challenge stops the row, and a compressed archive or a truncated body is a wrong file rather than
    /// an absent one, so it stays where it is.
    /// </summary>
    private static bool IsMirrorGone(EngineException e) => e switch
    {
        // 403 as well: a refusal is a reason to leave this server, and the page usually lists another one. It is
        // tried before any refresh is spent, because a different server may not refuse at all.
        RefusedException { Status: 403 or 404 or 410 } => true,
        BadCopyException { Code: "html_page" or "json" or "text" } => true,
        _ => false,
    };

    /// <summary>
    /// Move this row to the next server the page lists for the same file. Returns false when there is nowhere to
    /// go, and then the caller carries on with its own ending.
    ///
    /// The switch is deliberately not a retry: it spends no drop, no link pass and no refresh, the new server gets
    /// its own three attempts with no byte, and it happens at once rather than on a ladder rung. What it does not
    /// do is decide about the bytes - the start path does that, by comparing the new host's validator and length
    /// with what the record holds, so a mirror serving the same file with the same date continues where the old
    /// one stopped, and a mirror that does not match starts the part again.
    /// </summary>
    private async Task<bool> TrySwitchMirrorAsync(Job job, DateTimeOffset now, CancellationToken ct)
    {
        if (_mirrors is null || string.IsNullOrEmpty(job.PageUrl) || job.Url.Length == 0) return false;
        if (job.MirrorSwitches >= RetryLadder.MaxMirrorSwitches) return false;

        MirrorResult result;
        try
        {
            result = await _mirrors.NextMirrorAsync(job.PageUrl, job.Quality, job.TriedHosts, ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception)
        {
            // A source that throws has not said the servers were tried. The row keeps the reason it already has and
            // the caller ends it the ordinary way.
            return false;
        }

        if (result.Outcome == MirrorOutcome.PageUnreadable)
        {
            // Nobody knows whether the other servers hold the file, so the row must not claim they were tried. It
            // keeps the refusal it has, which is the truth about the server it was on.
            Diag(job, "retarget", "the page could not be read again; staying on this server's answer");
            return false;
        }

        if (result.Outcome == MirrorOutcome.NeedsThePerson)
        {
            // The next server is the person's to finish. The row does not move onto it - that would spend its
            // attempts fetching a page of HTML and end with a reason that is not the truth - and it does not end
            // saying the servers were tried, because nobody knows what is behind that page. It stops where the file
            // is one hand's work away, carrying the address a person would open, and it is not resumable: the press
            // it needs is on the site's own page, which this build does not offer.
            job.State = DownloadState.Paused;
            job.NoteWhy = result.Message;
            job.SetNote("needs_the_person");
            job.ManualUrl = result.ManualUrl;
            job.ManualLabel = result.ManualLabel;
            job.UserPaused = false;
            job.AutoAt = default;
            job.RetryAt = default;
            Diag(job, "manual-gate", "the next server needs the person; the row stops here with its address");
            Notify(job);
            SaveNow(flush: true);
            return true;
        }

        var next = result.Offer;
        if (result.Outcome != MirrorOutcome.Found || next is null || next.DirectUrl.Length == 0)
        {
            // Every server the page lists has been tried. The row says so with the count, keeps whatever bytes it
            // has, and does not pretend this was a network problem.
            job.State = DownloadState.Failed;
            job.NoteWhy = "";
            int walkedHere = result.Tried > 0 ? result.Tried : job.TriedHosts.Count;
            job.SetNote("all_mirrors_tried", Arabic.Say("all_mirrors_tried"));
            job.UserPaused = false;
            job.AutoAt = default;
            job.RetryAt = default;
            Diag(job, "gave-up", "every server the page lists has been tried: " + walkedHere);
            Notify(job);
            SaveNow(flush: true);
            return true;
        }

        // The server being left gives up any turn it held to probe its host, and the new one starts from its own
        // profile - it may not honour ranges, in which case the mode changes with the switch.
        _breaker.ReleaseProbeIfHeld(HostOf(job.Url), job.Id);
        string from = job.OnServer.Length > 0 ? job.OnServer : HostOf(job.Url);
        if (!job.TriedHosts.Contains(next.Host, StringComparer.OrdinalIgnoreCase)) job.TriedHosts.Add(next.Host);
        job.MirrorSwitches++;
        job.Url = next.DirectUrl;
        if (next.Referer.Length > 0) job.Referer = next.Referer;
        job.OnServer = next.DisplayName.Length > 0 ? next.DisplayName : next.Host;
        job.MirrorLabel = job.OnServer;
        // The page's own numbering when it came with the offer; otherwise the position this row has reached, and no
        // total at all, because the walk hands one mirror at a time and only says it is out at the end.
        job.MirrorIndex = next.Index > 0 ? next.Index : job.MirrorSwitches + 1;
        job.MirrorCount = next.Count;
        // A different server is not a different file: the change counters belong to one host's validator, and
        // leaving them would make the next attempt read as "the file changed twice" and stop the row.
        job.ChangesSeen = 0;
        job.StaleTwice = false;
        // The address that just said 404 must not make the new host's first 404 read as "gone twice".
        job.LastGoneUrl = "";
        job.LastGoneStatus = 0;
        job.ZeroByteAttempts = 0;
        job.NoteWhy = "";
        job.SetNote("mirror_moved", Arabic.Say("mirror_moved", ("from", from), ("to", job.OnServer)));
        job.State = DownloadState.Retrying;
        job.WaitingOn = Ladder.Retry;
        job.RetryAt = now;
        job.UserPaused = false;
        Diag(job, "retarget", "the server said the file is not there; moving to the next one the page lists");
        Notify(job);
        if (!ct.IsCancellationRequested)
            MirrorProgress?.Report(new MirrorWalk(job.MirrorIndex, job.MirrorCount, job.MirrorLabel));
        SaveNow();
        return true;
    }

    /// <summary>
    /// The host has been told five times: every row on it parks on the ceiling ladder instead of each spending a
    /// whole attempt of its own. One row at a time then probes it, one request per probe, so a host that heals is
    /// noticed in seconds and a host that is down is asked a handful of times a minute rather than forty.
    /// </summary>
    private void ParkHostOnCeiling(string host, DateTimeOffset now)
    {
        foreach (var other in SnapshotJobs())
        {
            if (!string.Equals(HostOf(other.Url), host, StringComparison.OrdinalIgnoreCase)) continue;
            if (other.UserPaused) continue;
            // A running row is left alone: it will take its own answer and park then, with the count already
            // where it is. Only the rows that are waiting are moved, so no worker is writing to a paused row.
            if (other.State is not (DownloadState.Queued or DownloadState.Retrying or DownloadState.Paused)) continue;
            ParkOnCeiling(other, now);
        }
        SaveNow();
    }

    /// <summary>The longest a row is shown as "retrying" for a host's Retry-After; beyond it the row is parked in view.</summary>
    internal static readonly TimeSpan InteractiveWait = TimeSpan.FromSeconds(30);

    private readonly ConcurrentDictionary<string, DateTimeOffset> _notBefore = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Longest wait that restarts by itself; a host asking for more is parked until the person presses.</summary>
    internal static readonly TimeSpan AutoRestartLimit = TimeSpan.FromHours(24);

    /// <summary>now + wait, or the latest representable time when the sum does not fit: never an earlier one.</summary>
    private static DateTimeOffset NotBeforeFor(DateTimeOffset now, TimeSpan wait)
    {
        try { return now + wait; }
        catch (ArgumentOutOfRangeException) { return DateTimeOffset.MaxValue; }
    }

    private void NoteNotBefore(string host, DateTimeOffset at) =>
        _notBefore.AddOrUpdate(host, at, (_, old) => old > at ? old : at);

    /// <summary>Park a row until the host's not-before time: visible, resumable, bytes untouched, automatic.</summary>
    private void ParkUntilNotBefore(Job job, DateTimeOffset until, DateTimeOffset now, bool auto = true)
    {
        var wait = until - now;
        // Seconds, as a bare number: the catalogue prints the duration in its own language. A finished Arabic string
        // here read as "wait 30 ثانية" in an English row, and the placeholder was filled, so nothing caught it.
        string span = ((long)Math.Round(wait.TotalSeconds)).ToString(System.Globalization.CultureInfo.InvariantCulture);
        job.State = DownloadState.Paused;
        job.UserPaused = false;
        job.RetryAt = default;
        job.WaitingOn = Ladder.Busy;
        var waitCode = auto ? "host_asked_wait" : "host_asked_long";
        job.NoteWhy = span;
        job.SetNote(waitCode, Arabic.Say(waitCode, ("wait", span)));
        job.AutoAt = auto ? until : default;
        Diag(job, "wait", auto ? "host asked for " + (int)Math.Round(wait.TotalSeconds) + "s; parked until then" : "host asked for a very long wait; parked, no automatic restart");
        Notify(job);
        SaveNow();
    }

    /// <summary>
    /// A row about to start on a host that asked for time is held until that time, whoever asked for the start:
    /// the queue, the row's own timer or the person's press. Returns true when the row was held.
    /// </summary>
    private bool HoldForNotBefore(Job job, DateTimeOffset now)
    {
        if (!_notBefore.TryGetValue(HostOf(job.Url), out var until) || until <= now) return false;
        ParkUntilNotBefore(job, until, now, auto: until - now <= AutoRestartLimit);
        return true;
    }

    private void ParkOnCeiling(Job job, DateTimeOffset now)
    {
        job.State = DownloadState.Paused;
        job.UserPaused = false;
        job.RetryAt = default;
        job.WaitingOn = Ladder.Ceiling;
        job.NoteWhy = "";
        job.SetNote("host_busy_parked");
        job.AutoAt = now + RetryLadder.Delay(Ladder.Ceiling, 0);
        Notify(job);
    }

    /// <summary>A byte arrived on this run: the host is answering, so the queue's count of its refusals is history.</summary>
    private void MarkHealed(Job job)
    {
        if (job.BreakerCleared) return;
        job.BreakerCleared = true;
        job.BusyStops = 0;
        job.ZeroByteAttempts = 0;
        _breaker.Healed(HostOf(job.Url));
        // The first byte of this run is a watermark worth writing down at once: a kill a moment later then has a
        // record that says how far it got, instead of waiting for the next interval and re-fetching from zero.
        SaveNow();
    }

    private void Wait(Job job, DateTimeOffset now, TimeSpan delay)
    {
        Diag(job, "wait", "next attempt in " + (int)Math.Round(delay.TotalSeconds) + "s");
        job.State = DownloadState.Retrying;
        job.RetryAt = now + delay;
        job.UserPaused = false;
        Notify(job);
        SaveNow();
    }

    private async Task<string> FreshLinkAsync(Job job, CancellationToken ct)
    {
        if (string.IsNullOrEmpty(job.PageUrl) || _resolver is null)
            throw new NoLinkException("no_file", "لا يوجد رابط");
        LinkLookup fresh;
        try
        {
            fresh = await _resolver.FreshLinkAsync(job.PageUrl, job.Quality, ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception e)
        {
            throw new NoLinkException("no_link", e.Message);
        }
        // The page could not be read at all: a refusal, a challenge, a timeout, or an answer that is not a page.
        // That is not the page saying it has no link, and the link ladder would spend the row's one refresh on it
        // and then end saying the file is gone. It takes the drop ladder instead, which retries and then stops with
        // the reason the site gave.
        if (fresh.Outcome == LinkOutcome.PageUnreadable)
        {
            // The cause, as a token, beside the code: the walk's sentence can name a host and cannot go in a public
            // log, and "the site refused us" and "the site never answered" read the same to the person but are not
            // the same problem to fix.
            Diag(job, "walk", "cause=" + (fresh.Cause.Length > 0 ? fresh.Cause : "none"));
            throw new PageUnreadableException(
                fresh.Message.Length > 0 ? fresh.Message : "the page could not be read",
                fresh.SiteSilent ? "site_silent" : "page_unreadable");
        }
        // The page was read and said something specific about this quality. Each answer carries its own code, so the
        // row can say it; the site's own words stay on the job for the log.
        if (fresh.Outcome == LinkOutcome.QualityGone)
            throw new NoLinkException("quality_gone", fresh.Message);
        if (fresh.Outcome == LinkOutcome.MirrorsExhausted)
            throw new NoLinkException("mirrors_exhausted", fresh.Message, fresh.Tried);
        // No link we can fetch, and one only a person can finish. Retrying the walk cannot change that, and calling it
        // a failure would tell the row the download went wrong when the file is one hand's work away.
        if (fresh.Outcome == LinkOutcome.NeedsThePerson)
            throw new NeedsThePersonException(fresh.ManualUrl, fresh.ManualLabel,
                fresh.Message.Length > 0 ? fresh.Message : "the server answers with a check meant for a person");
        var url = fresh.Outcome == LinkOutcome.Found ? fresh.Url : "";
        if (string.IsNullOrWhiteSpace(url))
            throw new NoLinkException("no_link", "الصفحة لا تحتوي رابط تحميل بعد");
        // The page handed back the very address that just said 404/410: asking it again cannot differ, so the
        // answer already in hand is the answer, with no second request to the host.
        if (job.LastGoneStatus != 0 && string.Equals(url, job.LastGoneUrl, StringComparison.Ordinal))
            throw new RefusedException(job.LastGoneStatus, pasted: false);
        job.Url = url;
        // Harness only: when the environment names a file, the address the engine is about to fetch is written there,
        // so a control request can be made to the very same address from outside the app. Nothing about the request
        // changes - this is the address it was already going to use - and the harness deletes the file before any
        // artifact is uploaded, because a resolved link can carry a token.
        var wirePath = Environment.GetEnvironmentVariable("DOWNSEED_WIRE_URL_FILE");
        if (!string.IsNullOrEmpty(wirePath))
        {
            try { File.WriteAllText(wirePath, url); }
            catch { /* a harness file that cannot be written must not fail a download */ }
        }
        return url;
    }
}
