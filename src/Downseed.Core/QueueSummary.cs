using Downseed.Engine;

namespace Downseed.Core;

/// <summary>
/// The queue as counts: what is moving, how far the whole set has come, and what stopped for a reason the
/// person can act on. The line above the list used to describe only the case where nothing was wrong, so
/// three failures in a thirty-episode batch were invisible until somebody scrolled.
/// </summary>
public sealed record QueueSummary(
    int Active,
    int Waiting,
    int Stopped,
    int Failed,
    int Done,
    int ByPerson,
    int Total,
    long SpeedBytes,
    long BytesLeft,
    TimeSpan? TimeLeft)
{
    /// <summary>Something only a press clears: a failure, or a stop the app caused.</summary>
    public bool NeedsAPress => Failed > 0 || Stopped > 0;

    public static QueueSummary Of(IEnumerable<DownloadRow> rows)
    {
        var active = 0;
        var waiting = 0;
        var stopped = 0;
        var failed = 0;
        var done = 0;
        var byPerson = 0;
        var total = 0;
        double speed = 0;
        long bytesLeft = 0;

        foreach (var row in rows)
        {
            total++;
            switch (row.State)
            {
                case DownloadState.Done:
                    done++;
                    break;
                case DownloadState.Failed:
                    failed++;
                    break;
                case DownloadState.Canceled:
                    break;
                case DownloadState.Queued:
                    waiting++;
                    break;
                case DownloadState.Paused:
                case DownloadState.Pausing:
                    if (Attention.NeedsAPress(row)) stopped++;
                    else byPerson++;
                    break;
                default:
                    active++;
                    break;
            }

            if (row.State == DownloadState.Running && row.BytesPerSecond > 0) speed += row.BytesPerSecond;

            // A size of zero is not a known size: counting it would make the time left quietly short.
            if (row.State is not (DownloadState.Done or DownloadState.Canceled) && row.TotalBytes > 0)
            {
                var left = row.TotalBytes - row.BytesDone;
                if (left > 0) bytesLeft += left;
            }
        }

        var timeLeft = speed > 0 && bytesLeft > 0
            ? TimeSpan.FromSeconds((double)bytesLeft / speed)
            : (TimeSpan?)null;

        return new QueueSummary(active, waiting, stopped, failed, done, byPerson, total, (long)speed, bytesLeft, timeLeft);
    }
}

/// <summary>Which rows a single press on the queue's own line would touch, and which it must leave alone.</summary>
public static class Attention
{
    public const string PersonPause = "user_pause";

    public static bool IsPersonPause(DownloadRow row) =>
        string.Equals(row.ReasonCode, PersonPause, StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// A failure, or a pause the app caused (a blocked folder, a name with no room, a restart). A pause the
    /// person made is theirs and stays theirs: "continue everything" must not undo a decision he made.
    /// </summary>
    public static bool NeedsAPress(DownloadRow row) =>
        row.State == DownloadState.Failed
        || (row.State is DownloadState.Paused or DownloadState.Pausing && !IsPersonPause(row));
}
