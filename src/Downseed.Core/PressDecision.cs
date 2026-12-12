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

    public static PressOutcome Decide(string rowFolder, string wantedFolder, long bytesDone, string reasonCode,
                                      bool canResume, bool canRetry)
    {
        var sameFolder = string.Equals(Normalise(rowFolder), Normalise(wantedFolder), StringComparison.OrdinalIgnoreCase);
        if (canResume && !canRetry) return PressOutcome.PausedByPerson;
        if (sameFolder) return PressOutcome.RetryInPlace;
        // Nothing was ever written when the folder itself was the problem: the engine sets no part path in that
        // case, so there are provably no bytes and no part file to recover - not merely a counter that reads 0.
        // Every other row is treated as if it holds data, because the window cannot prove otherwise.
        var folderStop = reasonCode is "save_path_blocked" or "name_no_room";
        return bytesDone == 0 && folderStop ? PressOutcome.ReplaceEmpty : PressOutcome.KeepOldFolder;
    }
}
