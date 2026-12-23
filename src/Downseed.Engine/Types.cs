namespace Downseed.Engine;

/// <summary>
/// The states a row can be in. These are the engine's, not the window's: a row is never derived from a
/// counter. <see cref="Pausing"/> exists because a press that landed on a running transfer has not stopped
/// it yet, and <see cref="Verifying"/> exists because the completion gate is a real phase: the bytes are
/// all on the disk, the file is being checked, and jumping straight to Done would hide the one moment a
/// copy can still be rejected.
/// </summary>
public enum DownloadState
{
    Queued,
    Running,
    Pausing,
    Paused,
    Retrying,
    Verifying,
    Done,
    Failed,
    Canceled,
}

/// <summary>
/// A file this app has finished and saved. Keyed by its saved path, and carrying what the shell needs to answer
/// "do I already have this episode" and "do I have it at another quality" without guessing from file names.
/// It survives a restart beside the queue.
/// </summary>
public sealed record CompletedFile
{
    /// <summary>The full path of the saved file, as the engine wrote it.</summary>
    public required string Path { get; init; }
    public string Title { get; init; } = "";
    public string Quality { get; init; } = "";
    /// <summary>The series this episode belongs to, or empty for a film.</summary>
    public string GroupKey { get; init; } = "";
    /// <summary>1 for S01E04; 0 when the row had no episode label.</summary>
    public int Season { get; init; }
    public int Episode { get; init; }
    /// <summary>The label the caller passed, e.g. "S01E04". Empty for a film.</summary>
    public string EpisodeLabel { get; init; } = "";
    /// <summary>
    /// The page this file came from, reduced to host and path. A film has no series and no episode, so this is
    /// what identifies it; a series episode carries it too, but the series path does not need it.
    /// </summary>
    public string PageKey { get; init; } = "";
    public DateTimeOffset CompletedAt { get; init; }
    public long Size { get; init; }
    /// <summary>What was proved about the file: size, structure, readback.</summary>
    public string Verified { get; init; } = "";
}

/// <summary>Why a running job stopped, which the row's state alone cannot say.</summary>
public enum StopCause
{
    None,
    /// <summary>The person pressed Pause.</summary>
    User,
    /// <summary>The stall guard ended a connection that had sent nothing for too long.</summary>
    Stall,
    /// <summary>The app is closing.</summary>
    Shutdown,
}

/// <summary>What the caller asks for. Everything the row needs to draw itself is here or on the page.</summary>
public sealed record DownloadRequest
{
    /// <summary>The direct file address. Required when there is no page to resolve from.</summary>
    public string Url { get; init; } = "";

    /// <summary>
    /// The page this file was read from. When it is set, an expired link is re-issued from here and the
    /// file address itself is never written to the queue file (it is signed and dies).
    /// </summary>
    public string? PageUrl { get; init; }

    public string Title { get; init; } = "";
    public string Quality { get; init; } = "";
    public string Referer { get; init; } = "";
    /// <summary>The size the page listed for this quality. 0 when it listed none.</summary>
    public long ExpectedSize { get; init; }
    public string Folder { get; init; } = "";

    public string PosterUrl { get; init; } = "";
    public string Synopsis { get; init; } = "";
    /// <summary>The series this episode belongs to, or empty for a film.</summary>
    public string GroupKey { get; init; } = "";
    /// <summary>A label the caller already knows, e.g. "S01E04". Empty when it has none.</summary>
    public string EpisodeLabel { get; init; } = "";
    /// <summary>The season, when the caller knows it. Null when it does not: a row never guesses one.</summary>
    public int? Season { get; init; }
    public int Episode { get; init; }
    /// <summary>How far the listing's own rounding can be off, in bytes.</summary>
    public long SizeTolerance { get; init; }

    /// <summary>
    /// When the press that made this row happened. The first-byte budget is measured from here and not from the row's
    /// creation, so the press and the row are one clock and not two (main, 2026-12-21). Default means "now".
    /// </summary>
    public DateTimeOffset FirstByteFrom { get; init; }
}

/// <summary>
/// Whether this job's bytes can be continued after a stop. A property of the job, not of the reason it stopped:
/// NoteCode carries the latest reason and a later stop overwrites it, which is how a window ended up offering
/// "keep the bytes" for a file the engine could only fetch again from zero.
/// </summary>
public enum ResumeState
{
    /// <summary>Nothing has been learned yet: no probe, no plan. Not an answer, so a window must not promise either way.</summary>
    Unknown,
    /// <summary>The bytes on disk can be continued: a chunk plan and a strong validator from the server.</summary>
    Possible,
    /// <summary>They cannot: a single-connection file, no chunk plan, the part is gone, or the row is finished.</summary>
    Impossible,
}

/// <summary>One diagnostic line: which download, which attempt, which host, what happened and why.</summary>
public sealed record EngineDiagnostic(string DownloadId, int Attempt, string Host, string Event, string Detail);

public sealed record EngineSettings
{
    public string Folder { get; init; } = "";
    public int FilesAtOnce { get; init; } = 2;
    /// <summary>
    /// How many connections one file may use, when the person has set a number. 0 (the default) lets the policy
    /// choose, which is what the engine did before there was a setting.
    ///
    /// A ceiling, never a promise: the value is clamped to 1..4, and the connection policy still comes down a
    /// step when a host refuses, so a file asked for four connections on a host that only takes two gets two.
    /// </summary>
    public int ConnectionsPerFile { get; init; }
    public long SpeedLimitBytesPerSecond { get; init; }

    /// <summary>
    /// The two clock times the queue runs between, as the person set them ("HH:mm"), and empty for no window. The engine
    /// refuses to start a download outside the window rather than starting one the schedule would stop a minute later.
    /// </summary>
    public string ScheduleStart { get; init; } = "";
    public string ScheduleStop { get; init; } = "";

    /// <summary>
    /// Where the queue file lives. Empty means the engine's own choice
    /// (%LOCALAPPDATA%\Downseed\queue.json on Windows, ~/.local/share/Downseed/queue.json elsewhere).
    /// Set it for tests, or for a portable install that keeps its queue beside the app.
    /// </summary>
    public string? QueueFile { get; init; }

    public static EngineSettings Default { get; } = new();
}

/// <summary>
/// One immutable snapshot of a row. The window binds to this and never reads engine state, so a
/// half-written job cannot be rendered, and it is safe to read from any thread.
/// </summary>
public sealed record DownloadRow
{
    public required string Id { get; init; }
    public required string Title { get; init; }
    public required string Quality { get; init; }
    public required DownloadState State { get; init; }

    /// <summary>
    /// A stable token for the state, for a caller with its own strings:
    /// queued, connecting, downloading, pausing, paused, retrying, verifying, done, failed, canceled.
    /// The engine never sends UI chrome text.
    /// </summary>
    public string StatusKey { get; init; } = "queued";

    public long TotalBytes { get; init; }
    public long BytesDone { get; init; }

    /// <summary>
    /// Body bytes this row took off the network, including any it threw away, so a person can see what a resume or a
    /// mirror switch cost them. Higher than the bytes on the disk means bytes were fetched twice.
    /// </summary>
    public long BytesFromServer { get; init; }
    /// <summary>False when no length was ever given: completeness cannot be proven, and no bar is drawn.</summary>
    public bool SizeKnown { get; init; } = true;

    public double BytesPerSecond { get; init; }
    public TimeSpan? TimeRemaining { get; init; }
    /// <summary>0..1, or NaN when the size is not known.</summary>
    public double Progress { get; init; }
    /// <summary>
    /// The server this row is downloading from, by the name the page gives it, when it is not the recommended one.
    /// Empty for the recommended server. A fact about the row, not a reason: the newest reason replaces the last
    /// one, and this has to outlive that.
    /// </summary>
    public string OnServer { get; init; } = "";

    /// <summary>
    /// The server the row's own walk is on, as the page numbers it: 1-based index, the page's total for this quality
    /// (0 when it did not say), and the page's name for that server. 0/0/"" while the row is on the recommended
    /// server, which the scan already reported.
    /// </summary>
    public int MirrorIndex { get; init; }
    public int MirrorCount { get; init; }
    public string MirrorLabel { get; init; } = "";

    /// <summary>Arabic, ready to show: the state sentence, with the retry countdown when there is one.</summary>
    public string StatusLine { get; init; } = "";
    /// <summary>The catalogue code behind <see cref="ReasonArabic"/>, for a caller with its own strings.</summary>
    public string ReasonCode { get; init; } = "";
    /// <summary>
    /// The HTTP status behind a terminal "the file is gone" ending (404 or 410), 0 for every other row. Set only
    /// with ReasonCode file_gone_404 / file_gone_410, which the engine emits only for a row that has an episode
    /// page, after a real 404/410 answer and a refresh that was spent or returned the same dead address.
    /// </summary>
    public int HttpStatus { get; init; }
    /// <summary>
    /// The outcome of the last attempt to move this row to another folder (by AddAsync or RetargetAsync): empty when
    /// none was made, "retargeted" when it was moved and started, otherwise retarget_not_allowed,
    /// retarget_folder_unusable (the new folder could not be made or written) or retarget_not_saved (the queue file
    /// could not be written, so nothing changed). A start failure after "retargeted" shows up as the row's own reason.
    /// </summary>
    public string RetargetCode { get; init; } = "";
    /// <summary>Exception type and HResult (or the redacted queue-write error) behind RetargetCode. No paths.</summary>
    public string RetargetDetail { get; init; } = "";
    /// <summary>Arabic sentence naming the real cause. Empty when nothing went wrong.</summary>
    public string ReasonArabic { get; init; } = "";

    /// <summary>
    /// Where this row's bytes are while it runs: the .part file inside its own folder. Empty when there is no part
    /// file yet, which is itself an answer - a row that has never opened one has nothing to continue from.
    /// </summary>
    public string PartPath { get; init; } = "";

    /// <summary>
    /// Whether the bytes on disk can be continued. Computed from the job itself - the mode, the chunk plan and the
    /// validator - and never from NoteCode, so a later stop cannot erase the fact. A window that offers "keep the
    /// bytes that are there" asks this first.
    /// </summary>
    public ResumeState Resume { get; init; } = ResumeState.Unknown;
    /// <summary>The connection is held and has sent nothing: a state, not a stop.</summary>
    public bool Stalled { get; init; }
    /// <summary>
    /// The row is paused and the engine will bring it back by itself. A paused row that is NOT waiting on a
    /// clock waits for the person's press, and a window can say which without reading engine state.
    /// </summary>
    public bool WaitingOnClock { get; init; }
    /// <summary>What the container check established: structure_ok, structure_and_checksum_ok, not_checked, or empty.</summary>
    public string Integrity { get; init; } = "";

    /// <summary>
    /// The checks that actually passed before the row said done, comma separated: size (the bytes on the disk
    /// against the length the server gave), structure (the container is whole), readback (the assembled file
    /// matches what was written into it). Empty when nothing was proved.
    /// </summary>
    public string Verified { get; init; } = "";

    public bool CanPause { get; init; }
    public bool CanResume { get; init; }
    public bool CanRetry { get; init; }
    public bool CanCancel { get; init; }

    public int Attempt { get; init; }
    public int MaxAttempts { get; init; }

    /// <summary>
    /// Seconds until this row's next attempt, when it is waiting on one. Null means no countdown is known: the row
    /// is not retrying, or it is parked on a host's own time or on the person's press. A window must render null as
    /// no countdown - an up-clock or a plain wait - never as zero.
    /// </summary>
    public int? RetryInSeconds { get; init; }

    /// <summary>
    /// The values behind the row's reason, keyed by the placeholder names both catalogues use. Empty when the reason
    /// carries none. A window with its own copy fills its placeholders from here instead of dropping them.
    /// </summary>
    public IReadOnlyDictionary<string, string> NoteValues { get; init; } = new Dictionary<string, string>();

    /// <summary>
    /// The address a person has to open, when the row stopped at a server only they can finish. Empty on every other
    /// row. Nothing renders it yet: a control for it is not decided, and the row says the sentence only.
    /// </summary>
    public string ManualUrl { get; init; } = "";

    /// <summary>The page's own name for that server, empty when the page did not name it.</summary>
    public string ManualLabel { get; init; } = "";

    public string FinalPath { get; init; } = "";
    /// <summary>
    /// The folder's own name, without the path: «Downseed» for C:\Users\me\Downloads\Downseed. A sentence names the
    /// folder, and a full path in a row eats the line it is written on - the path belongs in a tooltip and the button
    /// that opens it, both of which read <see cref="Folder"/>. Sent by the engine so the window derives nothing.
    /// </summary>
    public string FolderName { get; init; } = "";
    public string Folder { get; init; } = "";
    public string PosterUrl { get; init; } = "";
    public string PageUrl { get; init; } = "";
    public long ExpectedSize { get; init; }
    public int ActiveConnections { get; init; }

    /// <summary>The series this episode belongs to, or empty for a film.</summary>
    public string GroupKey { get; init; } = "";
    /// <summary>"S01E04" when the caller knows it; empty otherwise.</summary>
    public string EpisodeLabel { get; init; } = "";
    /// <summary>
    /// The season, so a row can show "S02E5". Null when nobody supplied one - it is never derived from the
    /// group name or the title, so a row that has only an episode number shows the episode alone.
    /// </summary>
    public int? Season { get; init; }
    public int Episode { get; init; }
    /// <summary>When the file finished, for a finished row. Null while it is not finished.</summary>
    public DateTimeOffset? CompletedAt { get; init; }
}

/// <summary>
/// The site side. The engine never scrapes: when a link is refused or has expired it asks this for a
/// fresh one, once per pass, and gives up the way the ladder says.
/// </summary>
public interface ILinkResolver
{
    /// <summary>
    /// A fresh direct link for <paramref name="quality"/> on <paramref name="pageUrl"/>. The answer says which of
    /// three things happened, because two of them used to share one value: the page was read and has no link for
    /// this quality, or the page could not be read at all. A caller that treats the second as the first tells the
    /// row the file is gone when the truth is that nobody looked. Throwing is allowed: the engine treats it as
    /// "no link this pass".
    /// </summary>
    Task<LinkLookup> FreshLinkAsync(string pageUrl, string quality, CancellationToken cancellationToken);
}

/// <summary>How a fresh-link lookup ended.</summary>
public enum LinkOutcome
{
    /// <summary>A link for the quality was found.</summary>
    Found,
    /// <summary>The page was read and carries no link for this quality: asking it again changes nothing.</summary>
    NoLink,
    /// <summary>
    /// The page lists no server for this quality at all. Different from <see cref="NoLink"/>: nothing was tried and
    /// there is nothing to try, so the sentence is about the quality being gone, not about a link that failed.
    /// </summary>
    QualityGone,
    /// <summary>
    /// The page lists servers for this quality and every one of them was walked without a file. Also not
    /// <see cref="NoLink"/>: the page does carry links, they were asked, and none of them served the file.
    /// </summary>
    MirrorsExhausted,
    /// <summary>The page could not be read: a refusal, a challenge, a timeout, or an answer that is not a page.</summary>
    PageUnreadable,
    /// <summary>
    /// The page carries no link the app can fetch, and it does carry one only a person can finish - a server that
    /// answers with a check meant for a human. Not a failure and not "no link": the file exists, one step past a
    /// gate, and the person is the only one who can take that step.
    /// </summary>
    NeedsThePerson,
}

/// <summary>One answer from <see cref="ILinkResolver"/>, with the reason when there is no link.</summary>
public sealed record LinkLookup(LinkOutcome Outcome, string Url, string Message)
{
    public static LinkLookup Found(string url) => new(LinkOutcome.Found, url, "");
    public static LinkLookup NoLink(string message) => new(LinkOutcome.NoLink, "", message);
    public static LinkLookup QualityGone(string message) => new(LinkOutcome.QualityGone, "", message);
    public static LinkLookup MirrorsExhausted(string message, int tried) =>
        new(LinkOutcome.MirrorsExhausted, "", message) { Tried = tried };

    /// <summary>Servers the page listed for the quality, for the sentence that counts them.</summary>
    public int Tried { get; init; }
    public static LinkLookup Unreadable(string message) => new(LinkOutcome.PageUnreadable, "", message);

    /// <summary>
    /// The site answered with nothing at all, so no server was reached. It shares <see cref="LinkOutcome.PageUnreadable"/>
    /// - the answer is a refusal and is worth asking again - and says so, because the row's sentence for a page it
    /// could not read would name a page that was never served.
    /// </summary>
    public bool SiteSilent { get; init; }

    /// <summary>
    /// Why the page could not be read, as one safe token - "refused", "timeout", "no_connection", "markup_changed".
    /// The walk's own sentence can carry a host, so it cannot go in a public log; this can, and it is the difference
    /// between a site that is down and a site that is refusing us.
    /// </summary>
    public string Cause { get; init; } = "";

    /// <summary>
    /// No link the app can fetch, and one that only a person can finish. <see cref="ManualUrl"/> is the address that
    /// lands on that page - the address itself, not the wrapper in front of it - and <see cref="ManualLabel"/> is the
    /// page's own name for the server, which is the only name we are allowed to print.
    /// </summary>
    public static LinkLookup Manual(string url, string label, string message) =>
        new(LinkOutcome.NeedsThePerson, "", message) { ManualUrl = url, ManualLabel = label };

    public string ManualUrl { get; init; } = "";
    public string ManualLabel { get; init; } = "";
}

public interface IDownloadEngine : IAsyncDisposable
{
    /// <summary>Fired on a worker thread when a row changed (coalesced). The consumer marshals to its own thread.</summary>
    event EventHandler<DownloadRow>? RowChanged;
    /// <summary>A row appeared: added by the caller, or restored from the queue file at start.</summary>
    event EventHandler<DownloadRow>? RowAdded;
    /// <summary>A row left the list. The argument is the row id.</summary>
    event EventHandler<string>? RowRemoved;
    /// <summary>Fired once after <see cref="StartAsync"/> finished restoring, so a window can rebind its list.</summary>
    event EventHandler? RowsReloaded;

    /// <summary>Restores the saved queue as paused and starts the tick loop. Nothing resumes on its own.</summary>
    Task StartAsync(CancellationToken cancellationToken = default);

    /// <summary>
    /// The machine's connection came back: rows waiting out a countdown because a connection died try again now.
    /// The ladder is for a source that keeps failing while the machine is fine; when the machine's own network was
    /// the problem and it is fixed, the wait has nothing left to wait for.
    /// </summary>
    /// <returns>How many rows were woken, so a caller can say it in a log line instead of assuming it.</returns>
    int WakeWaitingOnNetwork();

    Task<DownloadRow> AddAsync(DownloadRequest request, CancellationToken cancellationToken = default);

    /// <summary>
    /// A row the app has not read yet, written to the queue file the moment it is made (main, 2026-12-23, item 14):
    /// a press that has not been read is still a download the person asked for, and closing the app must not lose it.
    /// </summary>
    Task<DownloadRow> AddPendingAsync(DownloadRequest request, CancellationToken cancellationToken = default);

    /// <summary>
    /// The read that landed: the same row takes the link, the quality and the size it found, keeps its id and its
    /// place, and starts.
    /// </summary>
    Task<DownloadRow?> PromoteAsync(string id, DownloadRequest request);

    /// <summary>
    /// What AddAsync would do with this request, by the same rule AddAsync uses. Reads only: nothing is created,
    /// started or changed. It is on the interface because the window has to make a decision before it adds - a row
    /// the person paused, a row whose bytes are in its own folder - and it must not answer that question with its
    /// own copy of the comparison. A copy that agrees today is a copy that disagrees after the next change.
    /// </summary>
    AddPlan PreflightAdd(DownloadRequest request);
    Task PauseAsync(string id);
    Task ResumeAsync(string id);

    /// <summary>
    /// Move a row to a new place in the queue (main, 2026-12-22, the drag in the downloads list). The order is the
    /// order the queue starts work in, and it is written out, so a restart keeps what the person set. True when the row
    /// actually moved: a row that is not in the list, or a place it already holds, is not a move.
    /// </summary>
    Task<bool> MoveAsync(string id, int toIndex);

    /// <summary>
    /// Pause or resume a set of rows by id, or every row when the set is null. The window's group card has to act on one
    /// group and say which of its rows it left alone, and pressing members one at a time loses that answer: a refusal
    /// arrives as an exception per row and the person is told nothing.
    /// </summary>
    Task<BulkResult> PauseRowsAsync(IReadOnlyCollection<string>? only, bool system = false);
    Task<BulkResult> ResumeRowsAsync(IReadOnlyCollection<string>? only);
    Task RetryAsync(string id);
    Task CancelAsync(string id, bool deleteBytes);
    Task RemoveAsync(string id, bool keepFile);

    /// <summary>
    /// The person's answer to the restart prompt: keep the bytes already on the disk, or start the file over.
    /// Keeping resumes from what is there; starting over erases it and begins at zero, and the row keeps its id
    /// and its place in the queue either way.
    /// </summary>
    Task<RestartResult> RestartAsync(string id, bool keepBytes);

    /// <summary>
    /// Move a row the engine blocked on its own folder into another one. The engine has done this since the row could
    /// be blocked at all - AddAsync retargets the same row rather than creating a second - but the call was not on the
    /// interface, so the window could not make it and refused the press instead with a sentence saying the build could
    /// not move a download. That sentence was true only of the window.
    /// </summary>
    Task<RetargetResult> RetargetAsync(string id, string newFolder);

    /// <summary>
    /// Saves one row in a folder the person chose, while it has written nothing: no part file, no bytes, no chunk map.
    /// Nothing is started, moved or deleted - the row only changes where it will write (main, 2026-12-23, item 8).
    /// </summary>
    Task<RetargetResult> SetFolderAsync(string id, string newFolder);

    /// <summary>
    /// Pause everything a pause cannot hurt. A row running on a server that cannot resume is left alone, because
    /// pausing it throws its progress away; the first row left is named in the result. <paramref name="system"/>
    /// is the machine's own pause and takes every row, which come back as interrupted rather than as a pause.
    /// </summary>
    Task<BulkResult> PauseAllAsync(bool system = false);

    /// <summary>Resume every row waiting for a press. A row parked on a clock keeps its place and is not forced.</summary>
    Task<BulkResult> ResumeAllAsync();

    /// <summary>
    /// Take the finished rows out of the list. No file is deleted, and the parts left behind are counted so the
    /// window can say how many stayed.
    /// </summary>
    Task<BulkResult> ClearFinishedAsync();
    /// <summary>Puts back the rows the last clear removed. Undoable once, and only the last clear.</summary>
    Task<BulkResult> UndoClearFinishedAsync();

    /// <summary>Flush the queue, stop every worker, keep the part files.</summary>
    Task ShutdownAsync();

    /// <summary>A snapshot copy, safe to read from the UI thread.</summary>
    IReadOnlyList<DownloadRow> Rows { get; }

    /// <summary>
    /// Every file this app has saved, newest last, restored from the queue file at start. The shell reads this
    /// instead of keeping a second list of its own.
    /// </summary>
    IReadOnlyList<CompletedFile> CompletedFiles { get; }

    /// <summary>The record for a saved path, or null when this app did not save that file.</summary>
    CompletedFile? CompletedAt(string savedPath);

    /// <summary>
    /// The record for this episode at this quality, when it has already been saved. Empty quality matches any
    /// quality, which is how "do I have this episode at all" and "do I have it at 1080p" are the same call.
    /// </summary>
    CompletedFile? FindCompleted(string groupKey, int season, int episode, string quality = "");

    /// <summary>
    /// The record for a page and an episode. A film has no series and no episode, so its page identifies it; a
    /// site that addresses episodes by query string gives every episode of a show the same page, so the episode
    /// number is required as well - the page key alone would call a whole show "already downloaded" after one
    /// episode. The page address may be spelled with http or https, with or without "www.", a trailing slash or
    /// a query string. Returns null only when the query itself carries no page address.
    ///
    /// A record is only returned while the file it names is still there at the length it recorded: a deleted
    /// episode, or a placeholder that took its name, is not a file the person has.
    /// </summary>
    CompletedFile? FindCompletedByPage(string pageUrl, int episode = 0, string quality = "");

    /// <summary>Fired when a file finishes and is recorded.</summary>
    event EventHandler<CompletedFile>? FileCompleted;

    /// <summary>
    /// One line per thing the engine did to a transfer: an attempt starting, a failure and its cause, a finish.
    /// A row that says "retrying" and nothing else is unreadable in a log, and that is how a row sat in Retrying
    /// for a whole evening with nobody able to say why.
    /// </summary>
    event EventHandler<EngineDiagnostic>? Diagnostic;
    DownloadRow? Get(string id);

    /// <summary>
    /// The last failure to write the queue file, or null. A queue that cannot be saved is not silent: the
    /// window can say so, because the list it shows will not come back after a restart.
    /// </summary>
    string? QueueError { get; }

    /// <summary>
    /// A note about the queue file that is not an error: today, that the file was written by a newer version
    /// of the app, so this session leaves it alone and will not save over it. Empty when there is nothing.
    /// </summary>
    string QueueNote { get; }

    EngineSettings Settings { get; }
    /// <summary>A change applies to downloads that start after it; nothing already moving is re-shaped.</summary>
    void ApplySettings(EngineSettings settings);

    void SetLinkResolver(ILinkResolver? resolver);

    /// <summary>
    /// The page's other servers, walked when a mirror says the file is not there. Null means no mirror walking:
    /// a refused link is then a refused link, as before.
    /// </summary>
    void SetMirrorSource(IMirrorSource? mirrors);
}

/// <summary>The answer to a request to save a blocked row somewhere else. Ok false means nothing changed.</summary>
public sealed record RetargetResult(bool Ok, string Code, string ReasonArabic, string Detail = "");

/// <summary>
/// What a restart did. <c>Kept</c> says whether the bytes already on the disk were kept, so the window can tell
/// the person which of the two presses it performed without reading the row afterwards.
/// </summary>
public sealed record RestartResult(bool Ok, string Code, string ReasonArabic, bool Kept, string Detail = "");

/// <summary>
/// What a bulk action did, in numbers the window can say out loud: how many rows it touched, how many it left
/// alone, the first row it left, and how many partial files a clear left on the disk.
/// </summary>
public sealed record BulkResult(int Affected, int Skipped = 0, string FirstSkippedId = "", int PartsKept = 0);

public enum AddPlanKind { New, SameAsExisting, RetargetsBlockedRow }

/// <summary>What an add would do, decided without changing anything: a new row, the existing row, or the existing blocked row moved to the requested folder.</summary>
public sealed record AddPlan(AddPlanKind Kind, string ExistingId, bool WouldRetarget);
