using Downseed.Engine;

namespace Downseed.Core;

/// <summary>What closing the last window should do.</summary>
public enum CloseAction
{
    /// <summary>Let the window close. The process ends and whatever was transferring stops with it.</summary>
    Exit,

    /// <summary>Keep the process running with the window hidden, so the transfers finish.</summary>
    KeepRunning,

    /// <summary>
    /// Nothing is hidden: the window stays open and says why. This is what happens when work is running and the
    /// notification-area icon is not available - the alternative is a close that stops downloads with no warning.
    /// </summary>
    KeepWindow,
}

/// <summary>The decision, and whether this close is the first one this session that keeps the app alive.</summary>
public sealed record CloseDecision(CloseAction Action, bool Announce)
{
    public static readonly CloseDecision Exit = new(CloseAction.Exit, false);
}

/// <summary>
/// Closing the window while something is transferring. Each rule here is one way to lose a download or to strand
/// the app with no window and no way back to it, so each is stated rather than left to the caller:
/// a person who turned the behaviour off gets a plain close; a queue with nothing running gets a plain close,
/// because there is nothing to keep alive; an app with no notification-area icon never hides, because a hidden
/// app with no icon cannot be reopened; and the notice is said once per session, not on every close.
/// </summary>
public static class CloseBehaviour
{
    /// <summary>The states that mean the engine is doing work right now. The shell's own "moving" set, in one place.</summary>
    public static bool IsActive(DownloadState state)
        => state is DownloadState.Running or DownloadState.Queued or DownloadState.Retrying or DownloadState.Verifying;

    public static int ActiveCount(IEnumerable<DownloadState> states)
    {
        var n = 0;
        foreach (var s in states) if (IsActive(s)) n++;
        return n;
    }

    public static CloseDecision Decide(
        bool keepDownloadingWhenClosed,
        int activeTransfers,
        bool trayReady,
        bool keepAnnounced,
        bool noIconAnnounced)
    {
        if (!keepDownloadingWhenClosed) return CloseDecision.Exit;
        if (activeTransfers <= 0) return CloseDecision.Exit;
        if (trayReady) return new CloseDecision(CloseAction.KeepRunning, !keepAnnounced);
        // Work is running and there is no icon to come back through. The window stays, and says why.
        return new CloseDecision(CloseAction.KeepWindow, !noIconAnnounced);
    }
}

/// <summary>
/// A durability check that changes nothing. Before a quit stops a single worker, it asks whether the queue could be
/// written where it lives: a small file is written beside it and removed, and an existing queue is opened for
/// writing and closed. Nothing of the queue is read, replaced or deleted, so a check that fails leaves the app and
/// the downloads exactly as they were.
/// </summary>
public static class QueuePreflight
{
    public const string SaveFailed = "save_failed";

    public static string? Check(string? queuePath)
    {
        if (string.IsNullOrEmpty(queuePath)) return null;   // no queue file of its own: nothing to check here
        try
        {
            var dir = Path.GetDirectoryName(queuePath);
            if (string.IsNullOrEmpty(dir)) return SaveFailed;
            Directory.CreateDirectory(dir);

            var probe = Path.Combine(dir, ".downseed-write-probe-" + Environment.ProcessId);
            File.WriteAllText(probe, "probe");
            File.Delete(probe);

            if (File.Exists(queuePath))
            {
                // The queue has to be replaceable in place, not only creatable beside itself.
                using var stream = new FileStream(queuePath, FileMode.Open, FileAccess.ReadWrite, FileShare.Read);
            }
            return null;
        }
        catch (Exception)
        {
            return SaveFailed;
        }
    }
}

/// <summary>How a deliberate quit ended.</summary>
public enum QuitOutcome
{
    /// <summary>The queue was saved, the icon went, the app is exiting.</summary>
    Done,

    /// <summary>The queue could not be saved. Nothing was removed and nothing exited: the app stays recoverable.</summary>
    Failed,

    /// <summary>The person confirmed quitting anyway after being told the queue could not be saved.</summary>
    Forced,

    /// <summary>An attempt is already running, so this press did nothing.</summary>
    Busy,
}

/// <summary>
/// Quitting on purpose: flush the queue, then take the icon away, then exit - in that order, and once.
///
/// The flush reports a fixed reason code, never an exception's text: the engine answers with
/// <see cref="Downseed.Engine.IDownloadEngine.QueueError"/> after it saves, and <see cref="FailureCodeFor"/> turns
/// that into the one code the window and the log may show. A code that is not null does not exit: nothing is
/// removed, the engine and the queue stay exactly as they were, and the window says what happened. Quitting
/// anyway is a separate, explicit choice (<c>force</c>), made behind a confirmation, and only that removes the
/// icon and exits without a saved queue.
/// </summary>
public sealed class QuitSequence
{
    /// <summary>The one code a failed save is reported as. No path, no exception text, nothing machine-specific.</summary>
    public const string SaveFailed = "save_failed";

    private readonly Func<string?> _preflight;
    private readonly Func<Task<string?>> _flush;
    private readonly Action _removeIcon;
    private readonly Action _exit;
    private bool _running;

    public QuitSequence(Func<string?> preflight, Func<Task<string?>> flush, Action removeIcon, Action exit)
    {
        _preflight = preflight ?? throw new ArgumentNullException(nameof(preflight));
        _flush = flush ?? throw new ArgumentNullException(nameof(flush));
        _removeIcon = removeIcon ?? throw new ArgumentNullException(nameof(removeIcon));
        _exit = exit ?? throw new ArgumentNullException(nameof(exit));
    }

    /// <summary>True once a quit completed, so a second press cannot flush twice.</summary>
    public bool Done { get; private set; }

    /// <summary>The fixed code the last attempt failed with, or null when it saved.</summary>
    public string? FailureCode { get; private set; }

    /// <summary>The engine reports its own error text; the shell may only ever show a code.</summary>
    public static string? FailureCodeFor(string? engineError)
        => string.IsNullOrEmpty(engineError) ? null : SaveFailed;

    public async Task<QuitOutcome> RunAsync(bool force = false)
    {
        if (Done) return QuitOutcome.Done;
        if (_running) return QuitOutcome.Busy;
        _running = true;
        try
        {
            if (!force)
            {
                // The check comes first, so a queue that cannot be written stops nothing: no worker is cancelled,
                // no loop is stopped, and the downloads carry on while the person is told.
                var blocked = _preflight();
                if (!string.IsNullOrEmpty(blocked))
                {
                    FailureCode = blocked;
                    return QuitOutcome.Failed;
                }

                string? code;
                try
                {
                    code = await _flush().ConfigureAwait(false);
                }
                catch (Exception)
                {
                    // The API answers with a code; a throw is still a save that did not happen.
                    code = SaveFailed;
                }

                if (!string.IsNullOrEmpty(code))
                {
                    // Nothing is removed and nothing exits: the app stays exactly as recoverable as it was.
                    FailureCode = code;
                    return QuitOutcome.Failed;
                }

                FailureCode = null;
            }

            _removeIcon();
            _exit();
            Done = true;
            return force ? QuitOutcome.Forced : QuitOutcome.Done;
        }
        finally
        {
            _running = false;
        }
    }
}
