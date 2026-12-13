using Downseed.Engine;

namespace Downseed.Core;

/// <summary>
/// The whole queue as five numbers: what is still to come, how fast it is moving, how long that leaves, how much of
/// the known total is behind us, and how many rows are in each kind of state. The downloads screen shows them on one
/// line because Android does, and because "how long is this going to take" is the question a queue exists to answer.
/// </summary>
public sealed record QueueTotals(long RemainingBytes, long SpeedBytesPerSecond, TimeSpan? TimeLeft, double Percent,
                                  int Active, int Waiting, int Done)
{
    public bool HasWork => Active > 0 || Waiting > 0;
    public bool HasNumbers => RemainingBytes > 0 || Percent > 0;
}

public static class QueueMath
{
    /// <summary>
    /// Sums the rows the engine published. A row whose size is not known contributes its speed and its state but no
    /// bytes and no percent: a total invented for it would make the line say "almost done" about a file nobody can
    /// measure yet. Finished and cancelled rows count towards Done and nothing else.
    /// </summary>
    public static QueueTotals Of(IEnumerable<DownloadRow> rows)
    {
        long remaining = 0, speed = 0, doneBytes = 0, totalBytes = 0;
        int active = 0, waiting = 0, done = 0;
        foreach (var row in rows)
        {
            switch (row.State)
            {
                case DownloadState.Done:
                    done++;
                    continue;
                case DownloadState.Canceled:
                case DownloadState.Failed:
                    continue;
                case DownloadState.Running:
                case DownloadState.Retrying:
                case DownloadState.Verifying:
                    active++;
                    break;
                default:
                    waiting++;
                    break;
            }
            speed += row.State == DownloadState.Running ? Math.Max(0, (long)row.BytesPerSecond) : 0;
            if (!row.SizeKnown || row.TotalBytes <= 0) continue;
            totalBytes += row.TotalBytes;
            doneBytes += Math.Clamp(row.BytesDone, 0, row.TotalBytes);
            remaining += Math.Max(0, row.TotalBytes - row.BytesDone);
        }
        TimeSpan? left = speed > 0 && remaining > 0 ? TimeSpan.FromSeconds((double)remaining / speed) : null;
        var percent = totalBytes > 0 ? Math.Clamp((double)doneBytes / totalBytes, 0, 1) : 0;
        return new QueueTotals(remaining, speed, left, percent, active, waiting, done);
    }
}
