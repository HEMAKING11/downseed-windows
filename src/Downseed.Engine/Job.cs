using System.Security.Cryptography;
using System.Text.Json.Serialization;

namespace Downseed.Engine;

public enum JobMode
{
    /// <summary>Not probed yet: nothing is known about how the file can be fetched.</summary>
    Pending,
    /// <summary>206 + a total + a strong ETag: several connections, pause and resume.</summary>
    Segmented,
    /// <summary>Anything else: one connection, no pause, a dropped connection restarts from zero.</summary>
    Single,
}

/// <summary>
/// One download. The Python engine's Job carries about 150 fields, one per failure the owner actually hit;
/// this is the port of the ones the ported behaviour needs, and each one says why it exists.
/// </summary>
internal sealed class Job
{
    public Job(DownloadRequest request, string folder)
    {
        Id = Guid.NewGuid().ToString("N")[..8];
        Url = OrigUrl = request.Url;
        PageUrl = string.IsNullOrWhiteSpace(request.PageUrl) ? null : request.PageUrl!.Trim();
        Quality = request.Quality ?? "";
        Title = string.IsNullOrWhiteSpace(request.Title) ? FileNames.FromUrl(request.Url) : request.Title;
        Name = FileNames.Sanitize(Title);
        DestDir = string.IsNullOrWhiteSpace(folder) ? request.Folder : folder;
        Referer = string.IsNullOrWhiteSpace(request.Referer) ? DefaultReferer : request.Referer;
        ExpectedSize = request.ExpectedSize;
        SizeTolerance = Math.Max(0, request.SizeTolerance);
        PosterUrl = request.PosterUrl ?? "";
        Synopsis = request.Synopsis ?? "";
        GroupKey = request.GroupKey ?? "";
        EpisodeLabel = request.EpisodeLabel ?? "";
        Episode = request.Episode;
        // The caller's own season wins. Failing that, a label it supplied ("S01E04") already states the
        // season, so read it out of the label. Nothing else is ever consulted: not the group name, not the
        // title. A row with neither has no season at all, and the shell shows the episode alone.
        Season = request.Season is > 0 ? request.Season : SeasonFromLabel(EpisodeLabel);
        // How many connections a transfer may use is the policy's to decide, from what the host has actually
        // done - never a number the person has to understand. This is only the divisor the plan starts from,
        // so a chunk is about a quarter of the file, and the 4 MB floor and the 512-chunk cap still rule it.
        Connections = ConnPolicy.Start;
        State = DownloadState.Queued;
        if (ExpectedSize > 0)
        {
            // The page listed this quality at this size, so the row can say what it is downloading and how
            // much is left from its first second. The server's own number replaces it the moment it arrives.
            Total = ExpectedSize;
            TotalEstimated = true;
            SizeKnown = false;
        }
    }

    public const string DefaultReferer = "https://arabseed.com/";
    /// <summary>
    /// The most connections a row can be given. It is the connection policy's own ceiling, not a larger
    /// number: a row that says 16 while the engine never asks for more than 8 is a row telling a lie.
    /// </summary>
    public const int MaxConnections = ConnPolicy.Max;

    public string Id { get; set; }
    public string Url { get; set; }
    public string OrigUrl { get; set; }
    public string? PageUrl { get; set; }
    public string Quality { get; set; }
    public string Title { get; set; }
    public string Name { get; set; }
    public string DestDir { get; set; }
    public string Referer { get; set; }

    public long? Total { get; set; }
    public bool TotalEstimated { get; set; }
    public bool SizeKnown { get; set; } = true;
    public string Etag { get; set; } = "";
    /// <summary>
    /// The server's date for the file, when it sent no strong ETag. A date is a weaker validator than a quoted
    /// ETag, but If-Range accepts one, and a server that has changed the file answers the range with the whole
    /// body - so a continuation guarded by a date cannot mix two versions. Empty means the host named neither.
    /// </summary>
    public string LastModified { get; set; } = "";
    /// <summary>
    /// The hosts this row has taken an address from, starting with the one the scan recommended. A mirror that
    /// answered "not here" goes in here so the walk never asks it again.
    /// </summary>
    public List<string> TriedHosts { get; set; } = new();
    /// <summary>
    /// The name the page gives the server this row is on, when it is not the recommended one. Empty means the
    /// recommended server, which is the row's state before any switch and after a restart that re-resolves it.
    /// </summary>
    public string OnServer { get; set; } = "";
    /// <summary>How many times this row has moved to another server for the same file.</summary>
    public int MirrorSwitches { get; set; }
    /// <summary>Which server of the page's list this row is on, 1-based. 0 when it is on the recommended one.</summary>
    public int MirrorIndex { get; set; }
    /// <summary>How many servers the page lists for this quality, 0 when nobody said.</summary>
    public int MirrorCount { get; set; }
    /// <summary>The page's own name for the server the row is on.</summary>
    public string MirrorLabel { get; set; } = "";
    /// <summary>The address a person has to open when the row stopped at a gate, and the page's name for it.</summary>
    public string ManualUrl { get; set; } = "";
    public string ManualLabel { get; set; } = "";
    /// <summary>The extension the file must land with, resolved from the address or the content type.</summary>
    public string Extension { get; set; } = "";
    /// <summary>What the server called the body. Only used to name the file when the address has no suffix.</summary>
    public string ContentType { get; set; } = "";
    public JobMode Mode { get; set; } = JobMode.Pending;
    public List<Chunk> Chunks { get; set; } = new();

    private long _bytesDone;
    public long BytesDone
    {
        get => _bytesDone;
        set
        {
            _bytesDone = value;
            if (value > HighWater) HighWater = value;
        }
    }

    /// <summary>
    /// The most this row has ever had done in its part. A statistic, not the number a person reads.
    ///
    /// It used to be the floor under the shown number, for a real reason: a row walked 196 MB, 200 MB, then 0% and 2%
    /// while the wire carried the file exactly once, because the plan was rebuilt and the row took its progress from
    /// the new plan instead of from the bytes it already had. But a number that can never come down is a number that
    /// keeps climbing while nothing is arriving - measured by QA three times (2.9, 15.0, 31.5 MB with the server
    /// dead) - and a person watching it cannot tell a slow download from a stopped one. The repair belongs where the
    /// wrong number came from (a re-plan must count what is on the disk, which <see cref="Recount"/> does), not in a
    /// floor over the answer.
    /// </summary>
    public long HighWater { get; private set; }

    /// <summary>
    /// The number this row shows: the bytes it actually holds, as of the last write or recount. It can go backwards
    /// only where the bytes did - a part cut short, restarted or deleted - and that is the truth, not a wobble.
    /// </summary>
    public long BytesShown => Stalled && StalledAt > 0 ? StalledAt : _bytesDone;

    /// <summary>The number the row held when the server went quiet, so a draining buffer cannot keep it climbing while
    /// the row says the connection is stopped. Zero when nothing is stalled.</summary>
    public long StalledAt { get; set; }

    /// <summary>
    /// Gives up the bytes this row claims, for the one kind of path that really does: the part is deleted, cut
    /// short, or started again from zero. The record's number goes with them, because a record that outlives its
    /// part promises a continuation from a file that is not there.
    /// </summary>
    public void ForgetBytes()
    {
        _bytesDone = 0;
        HighWater = 0;
        RecordedBytes = 0;
    }
    /// <summary>
    /// How far this download is known to have got, as the queue record remembers it. Separate from
    /// <see cref="BytesDone"/> on purpose: the record is the only memory of where a download got to, and a row
    /// that comes back from a restart has no chunk plan to rebuild its watermark from, so BytesDone comes back
    /// zero while the bytes are still sitting in the part file. Restoring must not write that zero over the
    /// record. It is lowered only where the bytes are really gone - the part was dropped, it was missing, or the
    /// download started its part again from zero - never merely because a row cannot be continued yet.
    /// </summary>
    private long _bytesFromServer;
    /// <summary>
    /// Body bytes this row has taken off the network, including any it threw away. The number a person pays for, and
    /// the one that makes "a resume asks only for what is left" something the row can show rather than something a
    /// report claims: a row that restarted from zero carries a number close to the file, a continued one carries the
    /// remainder. Counted where the bytes arrive, not where they are written.
    /// </summary>
    public long BytesFromServer
    {
        get => Interlocked.Read(ref _bytesFromServer);
        set => Interlocked.Exchange(ref _bytesFromServer, value);
    }

    /// <summary>Called from the read loop, from several chunks at once.</summary>
    public void CountFromServer(int bytes) => Interlocked.Add(ref _bytesFromServer, bytes);

    public long RecordedBytes { get; set; }
    public long ExpectedSize { get; set; }
    public long SizeTolerance { get; set; }

    /// <summary>
    /// One state change, as it happened: when, what the row became, the code it carried and the bytes on the disk at
    /// that instant. A test that polls for a state can miss one that lasts less than its own interval - measured on
    /// 2026-12-15, where a row finished a download inside a single advance of the test's clock and the test went on
    /// waiting for a pause it had already passed. A log is read after the fact, so nothing has to be observed live.
    /// </summary>
    public readonly record struct Transition(long Ms, DownloadState State, string Code, long Bytes);

    /// <summary>The last 64 state changes, oldest first. Bounded on purpose: a queue that runs for a day must not grow
    /// a log, and nothing here touches the disk or the network.</summary>
    private readonly Transition[] _transitions = new Transition[64];
    private int _transitionCount;

    private DownloadState _state;

    public DownloadState State
    {
        get => _state;
        set
        {
            if (_state == value) { _state = value; return; }
            _state = value;
            // Written where the change happens and nowhere else, so a new call site cannot forget it. The code is the
            // one the row carries at this instant: every path that stops a row sets its note before its state.
            var at = Interlocked.Increment(ref _transitionCount) - 1;
            _transitions[at & 63] = new Transition(Environment.TickCount64, value, NoteCode, BytesDone);
        }
    }

    /// <summary>The state changes this row has been through, oldest first, at most the last 64.</summary>
    public IReadOnlyList<Transition> Transitions()
    {
        var count = Math.Min(Volatile.Read(ref _transitionCount), 64);
        var from = Math.Max(0, Volatile.Read(ref _transitionCount) - count);
        var list = new List<Transition>(count);
        for (var i = from; i < from + count; i++) list.Add(_transitions[i & 63]);
        return list;
    }
    public string NoteCode { get; set; } = "";
    /// <summary>
    /// The values behind this note, keyed by the placeholder names the catalogues use - folder, need, free, got,
    /// want, why, code, tries, hours, secs, path, from, to, reason. The engine renders its own Arabic, but the
    /// window has its own catalogue with the same names, and it can only fill them if the row carries the values.
    /// </summary>
    public Dictionary<string, string> NoteValues { get; } = new(StringComparer.Ordinal);

    /// <summary>
    /// Set a note's code, its sentence and the values behind it in one call, so the three cannot drift apart. Every
    /// call site that has values to give uses this; a site with none may still set the code alone.
    /// </summary>
    public void SetNote(string code, Arabic.Phrase phrase)
    {
        NoteCode = code;
        NoteSentence = phrase.Sentence;
        NoteValues.Clear();
        foreach (var (key, value) in phrase.Values) NoteValues[key] = value ?? "";
    }

    /// <summary>The same, for a note whose sentence the catalogue can render from the code alone.</summary>
    public void SetNote(string code)
    {
        NoteCode = code;
        NoteSentence = "";
        NoteValues.Clear();
    }

    /// <summary>Take the note off the row: no code, no sentence, and no stale cause left behind either.</summary>
    public void ClearNote()
    {
        NoteCode = "";
        NoteSentence = "";
        NoteWhy = "";
        NoteValues.Clear();
    }

    /// <summary>
    /// Put back the note a saved record carries, values and all. A record written before the row carried its values
    /// gets the stored cause as its only value: that is the detail the sentence was written with, and inventing the
    /// rest (a folder, an hour count, a status) would put a number on the row that nothing measured.
    /// </summary>
    public void RestoreNote(string code, string why, string sentence, IReadOnlyDictionary<string, string>? values)
    {
        NoteCode = code;
        NoteWhy = why;
        NoteSentence = sentence;
        NoteValues.Clear();
        if (values is not null)
            foreach (var pair in values) NoteValues[pair.Key] = pair.Value ?? "";
        if (NoteValues.Count == 0 && why.Length > 0)
        {
            NoteValues["why"] = why;
            NoteValues["reason"] = why;
        }
    }
    /// <summary>Arabic detail for a note's {why} placeholder: the cause, not the code.</summary>
    public string NoteWhy { get; set; } = "";
    /// <summary>
    /// A note whose Arabic sentence is already complete, values and all. Used where the sentence carries numbers
    /// the row cannot know (how much room was needed against how much there was); empty means the row renders
    /// the catalogue sentence for the code.
    /// </summary>
    public string NoteSentence { get; set; } = "";
    public string Integrity { get; set; } = "";
    /// <summary>The checks that passed before the row said done: size, structure, readback.</summary>
    public string Verified { get; set; } = "";
    /// <summary>How far the server's length was from the page's listing, when it was outside the tolerance.</summary>
    public long SizeGap { get; set; }
    public int GateFails { get; set; }
    /// <summary>
    /// Readbacks of this row that came back different from what was written. One is a bad write; two in a row is a
    /// place the app should stop writing to and say so, instead of offering the person the same press again.
    /// </summary>
    public int ReadbackFails { get; set; }

    public string PartPath { get; set; } = "";
    public string FinalPath { get; set; } = "";
    public string UnverifiedPath { get; set; } = "";

    /// <summary>The plan's divisor for chunk size. Not a limit on live connections: the policy owns that.</summary>
    public int Connections { get; set; }
    /// <summary>Automatic attempts spent on the retry ladder.</summary>
    public int Attempt { get; set; }
    public int MaxAttempts { get; set; } = RetryLadder.MaxAutoRetries;
    public int BusyAttempt { get; set; }
    /// <summary>How many times a connection died on this job, over its whole life.</summary>
    public int Drops { get; set; }
    /// <summary>
    /// Why the last stop happened. The row's state alone cannot tell a press from a stall, and treating a
    /// stall as the person's own pause is how a download that could have come back waited for ever.
    /// </summary>
    public StopCause StopCause { get; set; }
    /// <summary>
    /// Which run of this job the current worker belongs to. A worker that is no longer the current run must
    /// not write the row's state: Pause then Resume within a second used to leave the row saying "paused".
    /// </summary>
    public int RunGeneration { get; set; }
    /// <summary>The press asked for the bytes to go: the worker deletes them once it has closed the file.</summary>
    public bool DeleteBytesOnStop { get; set; }
    public Ladder WaitingOn { get; set; } = Ladder.Retry;
    /// <summary>Wall-clock time the next attempt starts. 0 when no attempt is scheduled.</summary>
    public DateTimeOffset RetryAt { get; set; }
    public bool UserPaused { get; set; }
    /// <summary>Wall-clock time the engine brings a job it paused itself back (default: never).</summary>
    public DateTimeOffset AutoAt { get; set; }

    public double Speed { get; set; }
    public double LastSpeed { get; set; }
    public long LastBytes { get; set; }

    /// <summary>The bytes the row has already been told about. The tick compares against it so a running row is
    /// announced once per tick while its bytes move, not once per write and not once per chunk.</summary>
    public long LastNotifiedBytes { get; set; }
    public DateTimeOffset LastByteAt { get; set; }
    public DateTimeOffset LastProgressAt { get; set; }
    /// <summary>This attempt has delivered nothing yet: the row says "connecting", not "downloading".</summary>
    public bool WaitingFirstByte { get; set; } = true;
    public bool Stalled { get; set; }
    public bool Checking { get; set; }
    public bool Saving { get; set; }

    public int ActiveConnections { get; set; }

    /// <summary>When the integrity read started. A verifier that never returns is bounded by this, the same way a
    /// server that holds a connection open is bounded by <c>LastByteAt</c>.</summary>
    public DateTimeOffset CheckStartedAt { get; set; }
    public int PeakConnections { get; set; }

    /// <summary>Fresh links asked for in this pass; only the page can raise it.</summary>
    public int Refreshes { get; set; }
    public int LinkPasses { get; set; }
    public int ChangesSeen { get; set; }
    public bool StaleTwice { get; set; }
    /// <summary>
    /// Times the server said it cannot continue this file from where it stopped. The first one restarts on the
    /// range ladder; the second stops the row (see RetryLadder.MaxRangeLostStops).
    /// </summary>
    public int RangeLostStops { get; set; }
    [JsonIgnore] public string RetargetCode { get; set; } = "";
    [JsonIgnore] public string RetargetDetail { get; set; } = "";
    public int LastRefusalCode { get; set; }
    /// <summary>The address a 404/410 just came back for, and the status; a fresh link equal to it is not asked for again.</summary>
    public string LastGoneUrl { get; set; } = "";
    public int LastGoneStatus { get; set; }
    /// <summary>The object cannot range: take it whole, from zero, in one connection.</summary>
    public bool ForceSingle { get; set; }
    /// <summary>The folder itself is why this row stopped: a fresh link cannot help.</summary>
    public bool FolderBlocked { get; set; }
    public bool CancelMissed { get; set; }
    public bool Committing { get; set; }
    public bool RestoreFailed { get; set; }

    public string PosterUrl { get; set; } = "";
    public string Synopsis { get; set; } = "";
    public string GroupKey { get; set; } = "";
    public string EpisodeLabel { get; set; } = "";
    /// <summary>Null when no season was supplied. Persisted beside the episode, so a restart keeps it.</summary>
    public int? Season { get; set; }
    public int Episode { get; set; }
    public DateTimeOffset? CompletedAt { get; set; }

    /// <summary>Busy stops this row has taken with no byte between them: the row's own half of the breaker.</summary>
    [JsonIgnore] public int BusyStops { get; set; }
    /// <summary>This run is the host's one probe, so it is one connection and one request.</summary>
    [JsonIgnore] public bool ProbeTurn { get; set; }
    /// <summary>The host's refusal count has already been cleared by this run's first byte.</summary>
    [JsonIgnore] public bool BreakerCleared { get; set; }
    /// <summary>Attempts in a row that produced not one byte. Three of them end the row with the reason.</summary>
    [JsonIgnore] public int ZeroByteAttempts { get; set; }

    // ---- runtime only, never written to the queue file -------------------------------------
    [JsonIgnore] public CancellationTokenSource? Cts { get; set; }
    [JsonIgnore] public Task? Worker { get; set; }
    /// <summary>
    /// Set the moment a removal begins. The scheduler skips it, so a row being taken away can never be started again
    /// between the cancel and the drop - that is the window where a deleted row used to come back and write bytes
    /// nobody owns.
    /// </summary>
    [JsonIgnore] public bool Removed { get; set; }
    /// <summary>The open .part file for this attempt. Held open so the queue file can flush a durable watermark.</summary>
    [JsonIgnore] public FileStream? Part { get; set; }
    /// <summary>(time, bytes) readings over the speed window, so the row's rate is an average, not a burst.</summary>
    [JsonIgnore] public List<(DateTimeOffset At, long Bytes)> Samples { get; } = new();
    [JsonIgnore] public ConnPolicy Policy { get; set; } = new();
    [JsonIgnore] public Dictionary<long, IncrementalHash> ChunkHashes { get; } = new();

    /// <summary>
    /// Whether the bytes this row's part file holds have been flushed to the disk at least once since they were
    /// written, and the record naming them was written after that flush. Only a save that flushed successfully
    /// sets it; a flush that throws clears it. A restore that finds it false gives the bytes up.
    /// </summary>
    [JsonIgnore] public bool PartDurable;

    /// <summary>
    /// The byte count the part was last flushed to the disk at. The periodic save flushes only when this has moved:
    /// a row waiting on a slow server writes nothing, and opening a handle on its part twice a second to flush
    /// nothing is work with no promise behind it. Any byte written is still flushed within the same half second.
    /// </summary>
    [JsonIgnore] public long LastFlushedBytes;

    /// <summary>
    /// How many times in a row this attempt has been answered with the whole file to a range request. One such answer
    /// is retried: an edge that says 200 once and then serves ranges again is a bad answer, not a server that cannot
    /// continue a file, and starting over on it costs the person every byte already written. The second in a row is
    /// the server's real position, and the row takes the single-connection path it always took.
    /// </summary>
    [JsonIgnore] public int WholeFileAnswers;

    /// <summary>
    /// 1 once one connection has decided to finish the file from a single whole body. A host that answers a range
    /// with 200 starts every answer at byte zero, so a per-chunk plan pays for the file once per chunk; one body
    /// written from zero pays for it once. The claim is what keeps two connections from doing it at the same time.
    /// </summary>
    [JsonIgnore] public int WholeBodyClaim;

    /// <summary>Set while that connection is writing the file from one body; every other worker stops at its next block.</summary>
    [JsonIgnore] public int TakingOver;

    /// <summary>
    /// Set by a worker when a row's first bytes land, and cleared by the loop when it has saved them. A kill inside
    /// the first save interval used to leave a record with no bytes at all, so the person lost everything the first
    /// second had fetched; the first bytes are now written down as soon as they are on the disk.
    /// </summary>
    [JsonIgnore] public bool FirstBytesPending;

    /// <summary>Set by the loop once a row's first bytes have been written down, so the flag above is asked for
    /// exactly once per row and not on every block that lands.</summary>
    [JsonIgnore] public bool FirstBytesSaved;

    /// <summary>
    /// True while the attempt in flight is the one-request probe turn. A probe is not a measurement of what a count
    /// does: it runs on one connection by design, and counting it as a window made the policy step down to one
    /// before the transfer started, so a person who chose eight saw one.
    /// </summary>
    [JsonIgnore] public bool MeasuringIsProbe;

    /// <summary>
    /// Where a transfer's time actually goes, in Stopwatch ticks: reading the socket, writing the disk, hashing the
    /// chunk. Printed once when the last chunk lands. Measured rather than guessed - the first question about a slow
    /// download is which of the three is the cost, and the answer is not the same on a hosted runner as on a laptop.
    /// </summary>
    [JsonIgnore] public long ReadTicks;
    [JsonIgnore] public long WriteTicks;
    [JsonIgnore] public long HashTicks;
    [JsonIgnore] public object Sync { get; } = new();
    [JsonIgnore] public DateTimeOffset RunStartedAt { get; set; }

    /// <summary>
    /// When this row's first byte was due. Set when the row is made and again when a person presses retry; cleared the
    /// moment a byte lands. Main's rule, 2026-12-21: twenty-five seconds from the press to the first byte, one budget
    /// for the whole path, and no ceiling at all on the download itself.
    /// </summary>
    [JsonIgnore] public DateTimeOffset FirstByteFrom { get; set; }
    [JsonIgnore] public long RunBytes0 { get; set; }
    /// <summary>
    /// The bytes the row's own chunk map vouches for, read live. The connections advance each chunk's position as they
    /// write; <see cref="BytesDone"/> only moves when a save recomputes it, so a rule that compares BytesDone with the
    /// last saved number is comparing two numbers from the last save and can never see a transfer that is running.
    /// </summary>
    public long ChunkBytes()
    {
        if (Chunks.Count == 0) return BytesDone;
        long sum = 0;
        foreach (var c in Chunks) sum += c.Pos - c.Start;
        return sum;
    }

    /// <summary>
    /// The bytes the last saved record claimed for this row. A sudden kill costs whatever arrived since that save, so
    /// the record is written when this falls 4 MB behind, not only when the half-second cadence comes round: at fifteen
    /// megabytes a second the cadence alone left a whole interval unsaved, and a kill at 43 MB came back claiming
    /// 1.4 MB (main, 2026-12-23, the kill-resume run).
    /// </summary>
    [JsonIgnore] public long LastSavedBytes { get; set; }

    /// <summary>
    /// Bytes written since the last record, counted where they are written. The 4 MB rule was evaluated on the tick, so
    /// its real window was however long a tick took: measured 2026-12-25 at ~60 MB/s, the record stood 49 MB behind a
    /// kill while the rule had been "firing" every tick. This counter is one addition per write block and nothing else;
    /// when it crosses the rule's step the write path wakes the loop, which saves - the bound is then in bytes at any
    /// speed, and the cost is one Interlocked.Add on a path that already hashes every block.
    /// </summary>
    [JsonIgnore] public long UnsavedBytes;

    /// <summary>
    /// True while this row is a press the app has not read yet. It exists so the press survives a close, and the app
    /// reads it, gives it the link it found, and starts it - PromoteAsync does that and clears this. The engine must not
    /// start it in the meantime: on 2026-12-25 the tick began such a row inside the same second, the page it names could
    /// not be read, and the record went back saying the person had paused a row they never saw (main, item 14).
    /// Not the job's Mode: every row is Mode.Pending until it is planned, so Mode cannot tell these two apart - and a
    /// guard on it stopped the ordinary rows too (the link-renewal step on 4cbd6fa: state=Queued, fresh-requests=0).
    /// </summary>
    [JsonIgnore] public bool AwaitingAppRead { get; set; }
    [JsonIgnore] public DateTimeOffset LastSavedAt { get; set; }

    /// <summary>
    /// The name a saved file gets, without its suffix. The mobile app's shape is the reference: a series
    /// episode is "‹series› - S01E04 - 1080p", so two qualities of one episode are two files instead of
    /// "… (1)", and a film is "‹title› - 1080p" for the same reason. The quality is only added when the
    /// title does not already carry it.
    /// </summary>
    public string BaseName()
    {
        string stem = GroupKey.Length > 0 && EpisodeLabel.Length > 0 ? GroupKey + " - " + EpisodeLabel : Title;
        if (Quality.Length > 0 && !stem.Contains(Quality, StringComparison.OrdinalIgnoreCase))
            stem = stem + " - " + Quality;
        return stem;
    }

    /// <summary>
    /// The season number read out of an episode label ("S01E04" gives 1), or null when the label carries none -
    /// which is the truth for a film and for an episode the caller labelled differently.
    /// </summary>
    public static int? SeasonFromLabel(string? label)
    {
        if (string.IsNullOrEmpty(label) || label!.Length < 3) return null;
        var text = label.ToUpperInvariant();
        int s = text.IndexOf('S');
        int e = text.IndexOf('E');
        if (s < 0 || e <= s + 1) return null;
        return int.TryParse(text.AsSpan(s + 1, e - s - 1), out var season) && season > 0 ? season : null;
    }

    /// <summary>The whole file name a finished download lands under, with the suffix it earned.</summary>
    public string FinalFileName()
    {
        var stem = FileNames.Sanitize(BaseName());
        // A name that already carries a media suffix keeps it: a caller that passes "movie.mp4" must not end
        // up with "movie.mp4.mp4".
        if (FileNames.HasMediaExtension(stem)) return FileNames.FitToFolder(stem, DestDir);
        var ext = Extension.Length > 0 ? Extension : FileNames.ResolveExtension(Url, ContentType);
        return FileNames.FitToFolder(stem + ext, DestDir);
    }

    public bool IsTerminal => State is DownloadState.Done or DownloadState.Failed or DownloadState.Canceled;
    public bool IsLive => State is DownloadState.Queued or DownloadState.Running or DownloadState.Retrying
        or DownloadState.Paused or DownloadState.Pausing or DownloadState.Verifying;

    /// <summary>The bytes the engine can honestly claim: recorded chunk positions, or the single-mode counter.</summary>
    public long Recount()
    {
        if (Chunks.Count > 0)
        {
            long sum = 0;
            foreach (var c in Chunks) sum += c.Have;
            BytesDone = sum;
        }
        return BytesDone;
    }

    public string StatusKey => State switch
    {
        DownloadState.Queued => "queued",
        DownloadState.Running => WaitingFirstByte && BytesDone == 0 ? "connecting" : "downloading",
        DownloadState.Pausing => "pausing",
        DownloadState.Paused => "paused",
        DownloadState.Retrying => "retrying",
        DownloadState.Verifying => "verifying",
        DownloadState.Done => "done",
        DownloadState.Failed => "failed",
        _ => "canceled",
    };

    public bool CanPause => State is DownloadState.Queued or DownloadState.Running or DownloadState.Retrying
        && !Saving && !ForceSingle;
    // A row waiting on a person is not waiting on a press: the press it needs is on the site's own page, which this
    // build does not offer, so resuming it would only walk the same gates again and end in the same sentence.
    public bool CanResume => State is DownloadState.Paused or DownloadState.Failed && !RestoreFailed
                             && NoteCode != "needs_the_person";

    /// <summary>
    /// Whether this row can go on from bytes it already has after the person cancelled it. Separate from
    /// <see cref="CanResume"/> on purpose: what the window offers on a cancelled row is a copy decision, and the engine
    /// fact it will need is this one. A cancelled row qualifies only when it kept its bytes and its own map says every
    /// byte between the first and the last is one this row wrote - a preallocated part is the whole file's length
    /// from the first second, so its length proves nothing.
    /// </summary>
    public bool CanContinueAfterCancel => State == DownloadState.Canceled && !DeleteBytesOnStop
                                          && ResumeStateOf() == ResumeState.Possible;

    /// <summary>
    /// Whether the bytes already on the disk can be continued, as opposed to whether the row can be started again.
    /// A single-connection file has no plan to continue from: the next run writes it from zero. That is a rule of
    /// the engine - without a strong validator there is no way to know the file did not change underneath us - and
    /// this is the fact a dialog has to see before it offers to keep anything.
    /// </summary>
    public ResumeState ResumeStateOf()
    {
        if (RestoreFailed) return ResumeState.Impossible;
        if (State == DownloadState.Done) return ResumeState.Impossible;
        // A cancelled row that kept its bytes is continued from its own chunk map, and from nothing else: the map
        // tiling the file is the only proof that the bytes between the first and the last are this row's. Trusting the
        // part's length instead is exactly the mistake this gate exists to stop - a segmented part is preallocated to
        // the whole file, so a cancelled row at 11.8% of 40 MB has a 40 MB file on the disk and 4.7 MB of real bytes.
        if (State == DownloadState.Canceled)
        {
            if (DeleteBytesOnStop) return ResumeState.Impossible;
            if (Mode == JobMode.Segmented && Chunks.Count > 0 && RangeClient.IsStrongEtag(Etag)
                && Total is > 0 && ChunkPlan.Tile(Chunks, Total.Value))
                return ResumeState.Possible;
            return ResumeState.Impossible;
        }
        if (Mode == JobMode.Segmented && Chunks.Count > 0 && RangeClient.IsStrongEtag(Etag)) return ResumeState.Possible;
        // A single-connection row with a date from the server can be continued: If-Range carries the date and a
        // changed file comes back whole. Without a date there is nothing to guard the join, so it stays impossible.
        // A strong validator is enough, and it does not have to be a date. If-Range takes an entity tag as readily as
        // it takes a date, and a server that sends a strong ETag but no Last-Modified is common: without this a row
        // on such a server could not continue at all, and a connection cut at 48 MB of 64 re-fetched the whole file
        // (1.75x on the wire, measured).
        if (Mode == JobMode.Single && (LastModified.Length > 0 || RangeClient.IsStrongEtag(Etag)) && BytesDone > 0)
            return ResumeState.Possible;
        if (Mode == JobMode.Single) return ResumeState.Impossible;
        if (BytesDone > 0 && Chunks.Count == 0) return ResumeState.Impossible;
        return ResumeState.Unknown;
    }
    public bool CanRetry => CanResume;
    public bool CanCancel => !IsTerminal;

    /// <summary>The last segment of a folder path, which is the name a sentence says. Empty when there is no path.</summary>
    private static string FolderLeaf(string path)
    {
        if (string.IsNullOrWhiteSpace(path)) return "";
        var trimmed = path.TrimEnd('\\', '/');
        var at = trimmed.LastIndexOfAny(new[] { '\\', '/' });
        return at >= 0 ? trimmed[(at + 1)..] : trimmed;
    }

    public DownloadRow Snapshot(DateTimeOffset now)
    {
        string statusLine;
        if (State == DownloadState.Retrying && RetryAt != default)
        {
            var left = RetryAt - now;
            if (left < TimeSpan.Zero) left = TimeSpan.Zero;
            statusLine = Arabic.RetryCountdown(left, Attempt, MaxAttempts, WaitingOn == Ladder.Busy, BusyAttempt, RetryLadder.BusyDelays.Length);
        }
        else
        {
            statusLine = Arabic.StateLine(State);
        }

        // A row carries a reason whenever it has one to give: a stop, a failure, a refused press on a row
        // that is still writing ("stop it first, then remove it"), or a finished row whose file has gone.
        string reasonCode = NoteCode;
        // The sentence comes from the note's own values, the same ones the row publishes, so what the window fills
        // and what the row says cannot disagree. Nothing is filled in from the row's other fields: a folder, an hour
        // count or a status that no site measured is a number the person would read as fact.
        string reasonArabic = reasonCode.Length == 0
            ? ""
            : NoteSentence.Length > 0
                ? NoteSentence
                : Arabic.Sentence(reasonCode, NoteValues.Select(pair => (pair.Key, pair.Value)).ToArray());

        // The retry row's own numbers, published rather than left to a sentence: how long until the next attempt and
        // which attempt this is. Null when there is no next attempt scheduled - a parked row waits for a host's time
        // or for the person's press, and a countdown to a time nothing will happen at is worse than no countdown.
        int? retryInSeconds = null;
        if (State == DownloadState.Retrying && RetryAt != default)
        {
            double leftSeconds = (RetryAt - now).TotalSeconds;
            retryInSeconds = leftSeconds <= 0 ? 0 : (int)Math.Ceiling(leftSeconds);
        }

        double progress = Total is > 0 ? Math.Clamp((double)BytesShown / Total.Value, 0, 1) : double.NaN;
        TimeSpan? eta = null;
        if (State == DownloadState.Running && Speed > 0 && Total is > 0)
        {
            long left = Math.Max(0, Total.Value - BytesShown);
            eta = TimeSpan.FromSeconds(left / Speed);
        }

        return new DownloadRow
        {
            Id = Id,
            Title = Title,
            Quality = Quality,
            State = State,
            StatusKey = StatusKey,
            TotalBytes = Total ?? 0,
            BytesDone = BytesShown,
            BytesFromServer = BytesFromServer,
            SizeKnown = SizeKnown && Total is not null,
            BytesPerSecond = State == DownloadState.Running ? Speed : 0,
            TimeRemaining = eta,
            Progress = progress,
            StatusLine = statusLine,
            ReasonCode = reasonCode,
            NoteValues = new Dictionary<string, string>(NoteValues, StringComparer.Ordinal),
            RetargetCode = RetargetCode,
            RetargetDetail = RetargetDetail,
            HttpStatus = reasonCode == "file_gone_404" ? 404 : reasonCode == "file_gone_410" ? 410 : 0,
            ReasonArabic = reasonArabic,
            PartPath = PartPath,
            Resume = ResumeStateOf(),
            OnServer = OnServer,
            MirrorIndex = MirrorIndex,
            MirrorCount = MirrorCount,
            MirrorLabel = MirrorLabel,
            Stalled = Stalled,
            WaitingOnClock = State == DownloadState.Paused && AutoAt != default,
            RetryInSeconds = retryInSeconds,
            ManualUrl = ManualUrl,
            ManualLabel = ManualLabel,
            Integrity = Integrity,
            Verified = Verified,
            CanPause = CanPause,
            // The window reads this to decide whether the press exists, so the engine's own answer about a cancelled
            // row's map belongs here: a cancelled row whose map tiles the file is a row the press can continue, and a
            // cancelled row whose map does not is a row with no press at all.
            CanResume = CanResume || CanContinueAfterCancel,
            CanRetry = CanRetry,
            CanCancel = CanCancel,
            Attempt = Attempt,
            MaxAttempts = MaxAttempts,
            FinalPath = FinalPath,
            Folder = DestDir,
            FolderName = FolderLeaf(DestDir),
            PosterUrl = PosterUrl,
            PageUrl = PageUrl ?? "",
            ExpectedSize = ExpectedSize,
            ActiveConnections = ActiveConnections,
            GroupKey = GroupKey,
            EpisodeLabel = EpisodeLabel,
            Season = Season,
            Episode = Episode,
            CompletedAt = CompletedAt,
        };
    }
}
