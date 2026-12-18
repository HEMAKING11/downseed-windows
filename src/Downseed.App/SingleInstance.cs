using System;
using System.Threading;

namespace Downseed.App;

/// <summary>
/// One copy of the app at a time, and a way for a second launch to reach the copy that is already there.
///
/// The mutex answers "is one running". It does not answer "where is it", and that is the case this app created for
/// itself: the running copy can be a tray icon with no window on screen, so a second launch that looks for a visible
/// window finds nothing, exits, and leaves the person clicking a shortcut that appears to do nothing. The named event
/// is the answer - the second launch sets it and leaves, the first one shows itself on the thread it owns.
///
/// The event is per session (Local\), like the mutex: a second person signed in on the same machine gets their own
/// copy, which is what a per-user download folder needs.
/// </summary>
internal static class SingleInstance
{
    private const string MutexName = @"Local\Downseed.SingleInstance";
    private const string ShowEventName = @"Local\Downseed.ShowWindow";

    private static Mutex? _held;

    /// <summary>
    /// Takes the mutex, or reports that somebody else holds it. Held for the life of the process: a mutex that is
    /// released early is a second window over the same queue file, which is the defect this exists to stop.
    /// </summary>
    public static bool Claim()
    {
        try
        {
            _held = new Mutex(initiallyOwned: true, MutexName, out var first);
            if (first) return true;
            _held.Dispose();
            _held = null;
            return false;
        }
        catch (Exception ex)
        {
            // A machine that refuses the named mutex (a policy, a session being torn down) must still run the app:
            // two windows is a worse outcome than one, but no app at all is the worst one.
            Diag.Log("instance: mutex failed " + ex.GetType().Name + ", running without it");
            return true;
        }
    }

    /// <summary>
    /// Asks the copy that is already running to come to the front. Returns true when something answered.
    /// </summary>
    public static bool Raise()
    {
        // The permission first: the copy that is running is not the foreground process, and Windows will not let it
        // take the foreground on its own.
        Native.AllowAnyForeground();
        try
        {
            if (EventWaitHandle.TryOpenExisting(ShowEventName, out var signal))
            {
                using (signal) signal.Set();
                Diag.Log("instance: the running copy was asked to show itself");
                return true;
            }
        }
        catch (Exception ex)
        {
            Diag.Log("instance: the show signal failed " + ex.GetType().Name);
        }
        // Nothing is listening: an older build of this app is the copy that is running. Raising it by its window title
        // still works while that window is on screen, and is the only thing that can work there.
        var raised = Native.ActivateExisting("Downseed");
        Diag.Log("instance: raised by window title=" + raised);
        return raised;
    }

    /// <summary>
    /// Waits for a second launch, on a thread of its own, and calls <paramref name="onShow"/> for each one. The
    /// callback marshals itself: this thread is not the UI thread.
    /// </summary>
    public static IDisposable? Listen(Action onShow)
    {
        EventWaitHandle signal;
        try
        {
            signal = new EventWaitHandle(false, EventResetMode.AutoReset, ShowEventName);
        }
        catch (Exception ex)
        {
            // Without the event a second launch falls back to the window title, which is the behaviour that existed
            // before this class. The app still runs; only the hidden case is lost.
            Diag.Log("instance: no show event " + ex.GetType().Name);
            return null;
        }
        var stop = new ManualResetEvent(false);
        var thread = new Thread(() =>
        {
            var handles = new WaitHandle[] { signal, stop };
            while (true)
            {
                var signalled = WaitHandle.WaitAny(handles);
                if (signalled != 0) return;
                try { onShow(); }
                catch (Exception ex) { Diag.Log("instance: show failed " + ex.GetType().Name); }
            }
        })
        {
            IsBackground = true,
            Name = "downseed-show",
        };
        thread.Start();
        Diag.Log("instance: listening for a second launch");
        return new Listener(signal, stop, thread);
    }

    private sealed class Listener : IDisposable
    {
        private readonly EventWaitHandle _signal;
        private readonly ManualResetEvent _stop;
        private readonly Thread _thread;

        public Listener(EventWaitHandle signal, ManualResetEvent stop, Thread thread)
        {
            _signal = signal;
            _stop = stop;
            _thread = thread;
        }

        public void Dispose()
        {
            try
            {
                _stop.Set();
                _thread.Join(200);
                _signal.Dispose();
                _stop.Dispose();
            }
            catch (Exception)
            {
                // A thread that will not stop is a background thread: the process is ending either way.
            }
        }
    }
}
