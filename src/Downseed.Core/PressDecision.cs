namespace Downseed.Core;

/// <summary>
/// What a press does when the engine already holds a row for the same file. The engine keeps that row and
/// continues it, which is right for a row that is downloading — but a row left over from an earlier session can
/// be unusable, and a press that changes the destination cannot be served by the old row at all.
/// </summary>
public enum PressOutcome
{
    /// <summary>The row is running or queued: nothing to do.</summary>
    Leave,

    /// <summary>The person paused it. It stays paused and the line says so; only resume brings it back.</summary>
    PausedByPerson,

    /// <summary>Retry in place: same destination, so the bytes and the record stay where they are.</summary>
    RetryInPlace,

    /// <summary>
    /// A different destination with nothing downloaded yet: the row holds a record and no bytes, so it is
    /// replaced and the request lands where the person asked. Nothing recoverable is discarded.
    /// </summary>
    ReplaceEmpty,

    /// <summary>
    /// A paused row stopped by its save path, with nothing downloaded: the engine can retarget it in place
    /// rather than the window removing and re-adding it. Reserved for the engine's own retarget call - until
    /// that exists the shell treats this as a retry in the old folder, which is the safe direction.
    /// </summary>
    Retarget,

    /// <summary>
    /// A different destination with bytes already on disk. The bytes are not moved and nothing is redirected:
    /// the row retries where its data is, and the window says which folder it is continuing in.
    /// </summary>
    KeepOldFolder,
}

public static class Press
{
    /// <summary>A folder written with a trailing separator is the same folder.</summary>
    private static string Normalise(string? folder)
        => (folder ?? "").TrimEnd('\\', '/');

    /// <summary>
    /// Whether two folder names are the same place. Public because the window has to ask this question before a
    /// press and must not carry its own answer: a second comparison is a second rule, and a second rule is how the
    /// same press got two verdicts.
    /// </summary>
    public static bool SameFolder(string? a, string? b)
        => string.Equals(Normalise(a), Normalise(b), StringComparison.OrdinalIgnoreCase);

    public static PressOutcome Decide(string rowFolder, string wantedFolder, long bytesDone, string reasonCode,
                                      bool canResume, bool canRetry)
    {
        var sameFolder = SameFolder(rowFolder, wantedFolder);
        // A row the person paused stays paused, and the line says so. The engine's two flags cannot carry this:
        // CanRetry is literally CanResume, so a test on them is dead code. The row already says it in its own
        // reason, which the engine sets wherever a pause comes from the person and nowhere else.
        if (canResume && string.Equals(reasonCode, "user_pause", StringComparison.OrdinalIgnoreCase))
            return PressOutcome.PausedByPerson;
        if (sameFolder) return PressOutcome.RetryInPlace;
        // Nothing was ever written when the folder itself was the problem: the engine sets no part path in that
        // case, so there are provably no bytes and no part file to recover - not merely a counter that reads 0.
        // Every other row is treated as if it holds data, because the window cannot prove otherwise.
        // Only one reason is provably empty. `save_path_blocked` is set in exactly two places in the engine - a
        // folder that could not be created when the row was added, and a restart whose part path is empty - and
        // in both the row has no part file at all. `name_no_room` is NOT that: it is also thrown when the final
        // name cannot be found at commit time, on a row whose bytes are all on disk. So a row carrying it keeps
        // its folder, whatever its counter says.
        var provablyEmpty = reasonCode == "save_path_blocked";
        if (bytesDone == 0 && provablyEmpty) return PressOutcome.Retarget;
        return PressOutcome.KeepOldFolder;
    }
}
