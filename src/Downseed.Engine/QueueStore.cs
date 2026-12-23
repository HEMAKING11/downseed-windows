using System.Text.Json;
using System.Text.Json.Serialization;

namespace Downseed.Engine;

/// <summary>
/// The queue file: what a restart needs to continue instead of starting over.
///
/// Ported from the Python engine's version-2 record, with the same rules that were learned the hard way:
///
/// - The offsets are read BEFORE the part file is flushed, and the state file is written after the flush
///   returns. Every byte the record claims is therefore on the disk, so a hard kill or a power cut costs
///   at most the bytes written since the last save (half a second), never the whole file.
/// - The file is written to a temp name, fsynced, then moved into place, so a crash never leaves a torn
///   queue. A queue written by a newer build is never overwritten: it is the only copy of the state.
/// - No file address is stored for a row that has a page: the address is signed and dies, and on resume it
///   is re-resolved from the page. Only a link the person pasted is kept.
/// </summary>
internal sealed class QueueStore
{
    public const int Version = 2;

    /// <summary>The bytes the record's own chunk array vouches for: the same instant as the positions it writes.</summary>
    private static long ChunkBytes(Job j)
    {
        if (j.Chunks.Count == 0) return j.BytesDone;
        long sum = 0;
        foreach (var c in j.Chunks) sum += c.Pos - c.Start;
        return sum;
    }


    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = false,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
    };

    public QueueStore(string path) => Path = path;

    public string Path { get; }

    /// <summary>
    /// One writer at a time. The temp name carries a counter as well, so two saves that overlap cannot share a temp
    /// file: the second used to open the first one's, write its own record over the top, and the first then moved
    /// whatever was on the disk into place - a torn queue produced with no kill at all.
    /// </summary>
    private readonly object _write = new();
    private int _saveSequence;

    public sealed class Record
    {
        public string? Id { get; set; }
        public string? Name { get; set; }
        public string? Title { get; set; }
        public string? Label { get; set; }
        public string? DestDir { get; set; }
        public string? FinalPath { get; set; }
        public string? Part { get; set; }
        public long? Total { get; set; }
        public string? Etag { get; set; }
        /// <summary>The file's date, for a host that sends no strong ETag. Absent in an older queue.</summary>
        public string? LastModified { get; set; }
        public string? Status { get; set; }
        /// <summary>
        /// True only when this record was written after the part file's bytes were flushed to the disk, and the
        /// record itself was flushed to the disk. It is the one thing a restore is allowed to trust: the numbers in
        /// an unmarked record may only have reached the operating system's cache, and a power cut takes those with
        /// it - leaving a queue that claims five megabytes over a disk that holds four, with a run of zeros in the
        /// middle that no later check can see. Absent (an older build) reads as false, and false costs a
        /// re-download, never a file with a hole in it.
        /// </summary>
        public bool Durable { get; set; }
        public long Bytes { get; set; }
        public long ExpectedSize { get; set; }
        public bool SizeKnown { get; set; } = true;
        public bool TotalEstimated { get; set; }
        public List<long[]>? Chunks { get; set; }
        public string? PageUrl { get; set; }
        public string? Quality { get; set; }
        public string? Url { get; set; }
        public string? Referer { get; set; }
        /// <summary>Written by older builds when the connection count was a setting. Read, ignored.</summary>
        public int? Connections { get; set; }
        public string? Mode { get; set; }
        public bool UserPaused { get; set; }
        public int RetryAttempt { get; set; }
        public int ChangesSeen { get; set; }
        public bool StaleTwice { get; set; }
        /// <summary>
        /// The budgets behind the give-up rules, written so closing and reopening the app does not hand them back.
        /// Absent in a queue written by an older build, and absent reads as zero, which is what it was before.
        /// </summary>
        public int Drops { get; set; }
        public int Refreshes { get; set; }
        public int LinkPasses { get; set; }
        public int RangeLostStops { get; set; }
        public int GateFails { get; set; }
        /// <summary>Readbacks that came back wrong. Absent in a queue written by an older build, and absent reads as zero.</summary>
        public int ReadbackFails { get; set; }
        public int BusyAttempt { get; set; }
        public int BusyStops { get; set; }
        public int ZeroByteAttempts { get; set; }
        public string? Integrity { get; set; }
        public string? NoteCode { get; set; }
        public string? NoteWhy { get; set; }
        /// <summary>The note's sentence and the values behind it, so a row restored after a restart says the same
        /// thing it said before it, with the same values to fill the window's own copy. Absent in a queue written by
        /// an older build, which reads back as a note with no sentence - rendered from its code.</summary>
        public string? NoteSentence { get; set; }
        public Dictionary<string, string>? NoteValues { get; set; }
        public string? PosterUrl { get; set; }
        public string? Synopsis { get; set; }
        public string? GroupKey { get; set; }
        public string? EpisodeLabel { get; set; }
        /// <summary>Absent in a queue written by an older build, and absent means no season - not season 0.</summary>
        public int? Season { get; set; }
        public int Episode { get; set; }
        public double LastSpeed { get; set; }
        public long SizeTolerance { get; set; }
        public DateTimeOffset? CompletedAt { get; set; }
        public bool RestoreFailed { get; set; }
    }

    /// <summary>
    /// The two numbers the person can set, kept in the queue file so they survive a restart. Absent in a queue
    /// written by an older build, and absent means "whatever the build shipped with" - not zero.
    /// </summary>
    public sealed class Settings
    {
        /// <summary>Connections for one file, 1..8. 0 means the policy chooses alone, which is what an untouched
        /// install does and what the window shows as 4.</summary>
        public int ConnectionsPerFile { get; set; }
        public int FilesAtOnce { get; set; }
        /// <summary>The folder new rows land in. Absent in an older queue, and then the app's own folder stands.</summary>
        public string? DefaultFolder { get; set; }
    }

    private sealed class FileShape
    {
        public int Version { get; set; }
        public Settings? Settings { get; set; }
        public List<Record> Jobs { get; set; } = new();
        /// <summary>
        /// Finished rows, kept so a restart does not show an empty list beside a folder full of saved files.
        /// Only what the row needs to draw itself is written: no bytes, no address.
        /// </summary>
        public List<Record> History { get; set; } = new();
        /// <summary>
        /// Hosts that asked for time (Retry-After), as Unix seconds. Kept apart from the rows: removing the last
        /// row for a host must not make the app forget what the host asked.
        /// </summary>
        public Dictionary<string, long>? HostNotBefore { get; set; }
    }

    public enum LoadOutcome
    {
        Ok,
        Missing,
        /// <summary>Written by a newer build: the file is left untouched and this session must not save over it.</summary>
        NewerVersion,
        /// <summary>Unreadable: moved aside as .broken-&lt;timestamp&gt; so the evidence survives.</summary>
        Broken,
    }

    public sealed record LoadResult(LoadOutcome Outcome, List<Record> Records, string Note = "", List<Record>? History = null, Dictionary<string, long>? HostNotBefore = null, Settings? Settings = null);

    public LoadResult Load()
    {
        if (string.IsNullOrEmpty(Path) || !File.Exists(Path)) return new LoadResult(LoadOutcome.Missing, new List<Record>());
        try
        {
            using var fs = new FileStream(Path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            var shape = JsonSerializer.Deserialize<FileShape>(fs, JsonOptions);
            if (shape is null) throw new JsonException("empty queue file");
            if (shape.Version > Version)
                return new LoadResult(LoadOutcome.NewerVersion, new List<Record>(), "newer_state");
            return new LoadResult(LoadOutcome.Ok, shape.Jobs ?? new List<Record>(), "", shape.History ?? new List<Record>(), shape.HostNotBefore, shape.Settings);
        }
        catch (Exception e) when (e is JsonException or IOException or NotSupportedException)
        {
            // The last good copy is tried before the list is given up on. A file that will not parse used to leave the
            // person with an empty list beside a folder full of downloaded files, and every row they had queued gone.
            var recovered = TryBackup();
            try
            {
                File.Move(Path, Path + ".broken-" + DateTimeOffset.UtcNow.ToUnixTimeSeconds(), overwrite: true);
            }
            catch (IOException)
            {
                // keeping the evidence aside failed; nothing else to do, and the queue stays on disk
            }
            if (recovered is not null)
                return new LoadResult(LoadOutcome.Ok, recovered.Jobs ?? new List<Record>(),
                    "the saved download list could not be read (" + e.GetType().Name + "); the last good copy was used",
                    recovered.History ?? new List<Record>(), recovered.HostNotBefore, recovered.Settings);
            return new LoadResult(LoadOutcome.Broken, new List<Record>(), "the saved download list could not be read (" + e.GetType().Name + "); kept aside");
        }
    }

    /// <summary>
    /// Write the resumable rows atomically and durably. A failure is returned, never thrown: a state write
    /// must not kill the worker that called it.
    /// </summary>
    public string? Save(IEnumerable<Job> jobs, IReadOnlyDictionary<string, long>? hostNotBefore = null,
                        Settings? settings = null)
    {
        if (string.IsNullOrEmpty(Path)) return null;
        try
        {
            var shape = new FileShape { Version = Version, Settings = settings };
            if (hostNotBefore is { Count: > 0 }) shape.HostNotBefore = new Dictionary<string, long>(hostNotBefore);
            foreach (var j in jobs)
            {
                // A finished row is a record, not a transfer - but only once the file it names is really there,
                // at the length it recorded. A row that says Done while its bytes are not on the disk would go
                // into the history, and a hard kill would then leave a restart with nothing to continue: the
                // bytes are on the disk and unreachable, which is the one thing this file must never do.
                bool published = j.State == DownloadState.Done && FileIsThere(j);
                // A row that is Done with no file on the disk is not finished, so it is written like a failed row
                // with bytes: kept in the jobs list, with its chunks, and restored paused.
                // A cancelled row that kept its bytes is a transfer that can still be continued: the part is on the
                // disk and the chunk map says which of its bytes are real. Writing it into the history instead is how a
                // cancelled row came back with no map at all - and a restart that had only the part's length to go on
                // would have called a preallocated 40 MB part a finished 40 MB file with 35 MB of zeros inside it.
                bool cancelledWithMap = j.State == DownloadState.Canceled && !j.DeleteBytesOnStop
                                        && j.Chunks.Count > 0 && j.PartPath.Length > 0;
                bool kept = cancelledWithMap
                            || (j.State == DownloadState.Failed && j.Chunks.Count > 0 && j.PartPath.Length > 0)
                            || (j.State == DownloadState.Done && !published && j.Chunks.Count > 0 && j.PartPath.Length > 0);
                if ((j.State == DownloadState.Canceled && !cancelledWithMap) || published)
                {
                    // The newest rows are the ones a person looks for; the oldest fall off the front.
                    shape.History.Add(HistoryRecord(j));
                    if (shape.History.Count > MaxHistory) shape.History.RemoveRange(0, shape.History.Count - MaxHistory);
                    continue;
                }
                if (j.IsTerminal && !kept) continue;
                shape.Jobs.Add(new Record
                {
                    Id = j.Id,
                    Name = j.Name,
                    Title = j.Title,
                    DestDir = j.DestDir,
                    FinalPath = j.FinalPath,
                    Part = j.PartPath,
                    Total = j.Total,
                    Etag = j.Etag,
                    LastModified = j.LastModified,
                    // A row that is Done but whose file is not on the disk is not finished: it is written as a
                    // paused transfer, with its chunks, so the next start can continue it.
                    // A cancelled row that kept its bytes stays cancelled across the restart: it did not pause, and a
                    // row that came back paused would be the queue telling the person something he never did. A Done row
                    // whose file is not on the disk is written as paused, because the file it names is not there.
                    // A queued row is written as queued, not as paused: it never started, so a restart must not turn
                    // the person's own press into a row waiting for another press (main, 2026-12-23).
                    Status = published || cancelledWithMap ? j.State.ToString().ToLowerInvariant()
                             : j.State == DownloadState.Queued ? "queued"
                             : "paused",
                    // The larger of where this run got to and where the record already said the download got to.
                    // A restored row cannot rebuild its watermark (no chunk plan), so writing BytesDone alone
                    // would erase the one number a restart cannot recover - and with it every future resume.
                    //
                    // Counted from the chunk positions written below, not from a separate reading of BytesDone: the
                    // record is built while the transfer runs, so the two numbers came from different instants and
                    // the record could claim (in its chunks) bytes its byte count had never seen. A restart trusts
                    // the chunks, so that disagreement was a resume past the bytes the record vouched for.
                    Bytes = Math.Max(ChunkBytes(j), j.RecordedBytes),
                    ExpectedSize = j.ExpectedSize,
                    SizeKnown = j.SizeKnown,
                    TotalEstimated = j.TotalEstimated,
                    Chunks = j.Chunks.Select(c => new[] { c.Start, c.End, c.Pos }).ToList(),
                    PageUrl = j.PageUrl,
                    Quality = j.Quality,
                    // only a URL the person pasted is stored; a scraped one never is
                    Url = string.IsNullOrEmpty(j.PageUrl) ? j.OrigUrl : "",
                    Referer = j.Referer,

                    Mode = j.Mode.ToString().ToLowerInvariant(),
                    UserPaused = kept || j.UserPaused,
                    RetryAttempt = j.Attempt,
                    ChangesSeen = j.ChangesSeen,
                    StaleTwice = j.StaleTwice,
                    Drops = j.Drops,
                    Refreshes = j.Refreshes,
                    LinkPasses = j.LinkPasses,
                    RangeLostStops = j.RangeLostStops,
                    GateFails = j.GateFails,
                    ReadbackFails = j.ReadbackFails,
                    BusyAttempt = j.BusyAttempt,
                    BusyStops = j.BusyStops,
                    ZeroByteAttempts = j.ZeroByteAttempts,
                    Integrity = j.Integrity,
                    NoteCode = j.NoteCode,
                    NoteWhy = j.NoteWhy,
                    NoteSentence = j.NoteSentence,
                    NoteValues = new Dictionary<string, string>(j.NoteValues, StringComparer.Ordinal),
                    PosterUrl = j.PosterUrl,
                    Synopsis = j.Synopsis,
                    GroupKey = j.GroupKey,
                    EpisodeLabel = j.EpisodeLabel,
                    Season = j.Season,
                    Episode = j.Episode,
                    LastSpeed = j.LastSpeed,
                    SizeTolerance = j.SizeTolerance,
                    CompletedAt = j.CompletedAt,
                    RestoreFailed = j.RestoreFailed,
                    // Last, and only true when the flush that covers these numbers already returned: the flag is a
                    // promise about the bytes above it, so it cannot be written before them.
                    Durable = j.PartDurable,
                });
            }

            var dir = System.IO.Path.GetDirectoryName(Path);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
            var tmp = Path + "." + Environment.ProcessId + "-" + Interlocked.Increment(ref _saveSequence) + ".tmp";
            var bytes = JsonSerializer.SerializeToUtf8Bytes(shape, JsonOptions);
            lock (_write)
            {
                try
                {
                    using (var fs = new FileStream(tmp, FileMode.Create, FileAccess.Write, FileShare.None))
                    {
                        fs.Write(bytes, 0, bytes.Length);
                        fs.Flush(true);   // the new content is on the disk before it replaces the old file
                    }
                    ReplaceKeepingTheOldOne(tmp, Path);
                    return null;
                }
                finally
                {
                    // A save that fails - a replace the OS refuses, a file another handle holds - used to leave the
                    // temp file behind in whatever folder the queue lives in, which for a portable install is the
                    // download folder. The temp file is the engine's, so the engine removes it either way.
                    try { if (File.Exists(tmp)) File.Delete(tmp); } catch (IOException) { } catch (UnauthorizedAccessException) { }
                }
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException)
        {
            return e.GetType().Name + ": " + e.Message;
        }
    }

    /// <summary>
    /// Put the new file in place and keep the one it replaces as <c>.bak</c>. A rename is atomic, so a kill cannot
    /// tear the queue - but it can leave a file that will not parse, and then the previous save is the only thing on
    /// the disk that can still answer for the person's list. <see cref="File.Replace(string,string,string)"/> does the
    /// swap and the backup in one step; where the filesystem refuses it the save still has to land, because the backup
    /// is a second chance and the save is the first one.
    /// </summary>
    private static void ReplaceKeepingTheOldOne(string tmp, string path)
    {
        if (!File.Exists(path))
        {
            File.Move(tmp, path, overwrite: true);
            return;
        }
        try
        {
            File.Replace(tmp, path, path + ".bak", ignoreMetadataErrors: true);
            return;
        }
        catch (Exception e) when (e is PlatformNotSupportedException or IOException or UnauthorizedAccessException)
        {
            // Same folder, same drive, and the OS still said no. The copy is taken by hand, because the backup is the
            // whole point of this method and a save that lands without one is the state this was written to end.
            try { File.Copy(path, path + ".bak", overwrite: true); }
            catch (Exception copy) when (copy is IOException or UnauthorizedAccessException) { }
        }
        File.Move(tmp, path, overwrite: true);
    }

    /// <summary>
    /// The last good copy, if there is one. Read before the unreadable file is moved aside, and never a copy written
    /// by a newer build: that copy is not this build's to interpret.
    /// </summary>
    private FileShape? TryBackup()
    {
        var bak = Path + ".bak";
        try
        {
            if (!File.Exists(bak)) return null;
            using var fs = new FileStream(bak, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            var shape = JsonSerializer.Deserialize<FileShape>(fs, JsonOptions);
            if (shape is null || shape.Version > Version) return null;
            return shape;
        }
        catch (Exception e) when (e is JsonException or IOException or NotSupportedException)
        {
            return null;
        }
    }

    /// <summary>Is the file this finished row claims really on the disk, at the length it recorded?</summary>
    private static bool FileIsThere(Job j)
    {
        if (j.FinalPath.Length == 0) return false;
        try
        {
            var info = new FileInfo(j.FinalPath);
            if (!info.Exists) return false;
            return j.Total is null or <= 0 || info.Length == j.Total.Value;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return false;
        }
    }

    public const int MaxHistory = 200;

    private static Record HistoryRecord(Job j) => new()
    {
        Id = j.Id,
        Name = j.Name,
        Title = j.Title,
        DestDir = j.DestDir,
        FinalPath = j.FinalPath,
        Total = j.Total,
        Bytes = j.Total ?? j.BytesDone,
        Status = j.State.ToString().ToLowerInvariant(),
        Quality = j.Quality,
        PageUrl = j.PageUrl,
        Url = string.IsNullOrEmpty(j.PageUrl) ? j.OrigUrl : "",
        Referer = j.Referer,

        Mode = j.Mode.ToString().ToLowerInvariant(),
        SizeKnown = j.SizeKnown,
        Integrity = j.Integrity,
        PosterUrl = j.PosterUrl,
        Synopsis = j.Synopsis,
        GroupKey = j.GroupKey,
        EpisodeLabel = j.EpisodeLabel,
        Season = j.Season,
        Episode = j.Episode,
        CompletedAt = j.CompletedAt,
        ExpectedSize = j.ExpectedSize,
        SizeTolerance = j.SizeTolerance,
    };

    /// <summary>The engine's own default: the user's local app data, never a temporary folder.</summary>
    public static string DefaultPath()
    {
        string root;
        if (OperatingSystem.IsWindows())
        {
            root = System.IO.Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Downseed");
        }
        else
        {
            var xdg = Environment.GetEnvironmentVariable("XDG_DATA_HOME");
            root = !string.IsNullOrEmpty(xdg)
                ? System.IO.Path.Combine(xdg!, "Downseed")
                : System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".local", "share", "Downseed");
        }
        return System.IO.Path.Combine(root, "queue.json");
    }
}
