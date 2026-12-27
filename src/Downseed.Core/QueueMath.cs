using Downseed.Engine;
using Downseed.Copy;

namespace Downseed.Core;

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
        int active = 0, waiting = 0, done = 0, paused = 0;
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
                // A running row that has not received a byte is not moving: it is waiting on the site, and counting it as
                // active told the person a transfer was happening while nothing was arriving.
                case DownloadState.Running when row.BytesDone == 0:
                    waiting++;
                    continue;
                case DownloadState.Running:
                case DownloadState.Retrying:
                case DownloadState.Verifying:
                    active++;
                    break;
                // A row the person stopped is its own state, not a kind of waiting. It used to fall into the waiting
                // bucket, and the line above the rows then said «3 في الانتظار» over three rows that each said
                // «أوقفته. سيكمل من مكانه.» - the same three rows described two ways, one of them wrong.
                case DownloadState.Paused:
                case DownloadState.Pausing:
                    paused++;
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
        return new QueueTotals(remaining, speed, left, percent, active, waiting, done, paused);
    }
}
