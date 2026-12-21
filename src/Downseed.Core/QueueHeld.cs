using Downseed.Engine;

namespace Downseed.Core;

/// <summary>
/// Which queued rows are waiting for a slot rather than for their turn.
///
/// The engine runs a fixed number of files at once, so a queue longer than that has two kinds of waiting row: the
/// next ones, which will start as soon as a slot frees, and the rest, which are held by the limit itself. The row's
/// own state cannot tell them apart - both are queued - and a queue that says nothing makes a held row look stuck.
///
/// The order is the engine's order: the rows it was given, in the order it will start them.
/// </summary>
public static class QueueHeld
{
    /// <summary>The ids held by the limit. Everything that is not queued is never held.</summary>
    public static HashSet<string> Of(IEnumerable<(string Id, DownloadState State)> rows, int filesAtOnce)
    {
        var held = new HashSet<string>(StringComparer.Ordinal);
        var running = 0;
        var queued = new List<string>();
        foreach (var (id, state) in rows)
        {
            if (string.IsNullOrEmpty(id)) continue;
            if (state is DownloadState.Running or DownloadState.Verifying or DownloadState.Pausing) running++;
            else if (state is DownloadState.Queued) queued.Add(id);
        }
        var free = Math.Max(0, filesAtOnce - running);
        for (var i = free; i < queued.Count; i++) held.Add(queued[i]);
        return held;
    }
}
