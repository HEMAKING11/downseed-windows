using System.Globalization;

namespace Downseed.Core;

/// <summary>
/// The series picker's link scan, as a thing with no window and no network in it: the episodes it has to price, one at a
/// time, and the two answers the dialog paints from it - how far it has got, and which rows came back with nothing.
///
/// It is here rather than inside the dialog because the dialog cannot be built without a window, and a rule nobody can
/// test is a rule that gets its first test in front of a person. The row's retry press is the rule that matters: it
/// belongs to the row whose page came back empty, and to no other row.
/// </summary>
public sealed class EpisodePricing
{
    private readonly Queue<string> _queue = new();
    private readonly HashSet<string> _queued = new(StringComparer.Ordinal);
    private readonly HashSet<string> _failed = new(StringComparer.Ordinal);
    private readonly HashSet<string> _priced = new(StringComparer.Ordinal);
    /// <summary>Every episode ever asked about, so a retry does not make the season one episode longer.</summary>
    private readonly HashSet<string> _known = new(StringComparer.Ordinal);

    /// <summary>How many episodes were asked for, and how many have answered. The bar is these two numbers.</summary>
    public int Total => _known.Count;
    public int Done { get; private set; }

    /// <summary>The one lock the queue and the worker's flag share. Two pieces of state that decide one question - is
    /// there work and is somebody doing it - are a race when they are read and written apart (main, 2026-12-23, P1).</summary>
    private readonly object _gate = new();
    private bool _busy;

    /// <summary>True while a worker is draining the queue. One worker, so a late answer cannot run inside the next.</summary>
    public bool Busy
    {
        get { lock (_gate) return _busy; }
        set { lock (_gate) _busy = value; }
    }

    /// <summary>
    /// Takes the worker for this caller, or says one is already running. The enqueue and this decision used to be two
    /// separate reads of <see cref="Busy"/>: an episode that arrived between the worker's last empty take and its
    /// "I am done" stayed in the queue with no price, no retry press, and a bar that never finished.
    /// </summary>
    public bool TryStartWorker()
    {
        lock (_gate)
        {
            if (_busy) return false;
            _busy = true;
            return true;
        }
    }

    /// <summary>
    /// The worker found nothing to take. True means something arrived while it looked, so it keeps going; false means
    /// the worker is released and nothing was left behind. One lock, so "empty" and "released" cannot disagree.
    /// </summary>
    public bool KeepWorkingOrRelease()
    {
        lock (_gate)
        {
            if (!Stopped && _queue.Count > 0) return true;
            _busy = false;
            return false;
        }
    }

    /// <summary>The person pressed the bar's stop: what came back is kept and nothing new is asked for.</summary>
    public bool Stopped { get; private set; }

    /// <summary>Whether the bar belongs on the screen: there is more to ask for and nobody has stopped it.</summary>
    public bool Working => Total > Done && !Stopped;

    /// <summary>
    /// Queues one episode. False when it is already waiting, already priced, or the person stopped the scan - so a second
    /// tick of the same row cannot count twice, and a retry of a failed row can.
    /// </summary>
    public bool Enqueue(string url)
    {
        if (Stopped || string.IsNullOrEmpty(url)) return false;
        if (_queued.Contains(url) || _priced.Contains(url)) return false;
        lock (_gate)
        {
            _known.Add(url);
            _queued.Add(url);
            _queue.Enqueue(url);
        }
        return true;
    }

    /// <summary>The next episode to ask about, or null when the queue is empty or the person stopped it.</summary>
    public string? Take()
    {
        lock (_gate)
        {
            if (Stopped || _queue.Count == 0) return null;
            var url = _queue.Dequeue();
            _queued.Remove(url);
            return url;
        }
    }

    /// <summary>
    /// One answer: <paramref name="priced"/> says the page came back with something the dialog can use. A page that came
    /// back with nothing is the row that carries the retry press.
    /// </summary>
    public void Arrived(string url, bool priced)
    {
        Done++;
        if (string.IsNullOrEmpty(url)) return;
        _queued.Remove(url);
        _known.Add(url);
        if (priced) { _priced.Add(url); _failed.Remove(url); }
        else _failed.Add(url);
    }

    /// <summary>The person's stop. What is in flight still lands, and its answer still counts.</summary>
    public void Stop()
    {
        Stopped = true;
        lock (_queue) { _queue.Clear(); _queued.Clear(); }
    }

    /// <summary>Whether this row shows the retry press: its page came back empty and nothing has priced it since.</summary>
    public bool ShowsRetry(string url) => !string.IsNullOrEmpty(url) && _failed.Contains(url);

    /// <summary>
    /// The person pressed the row's retry: the failed answer is withdrawn - the row stops showing the press and the count
    /// goes back one - and the episode can be asked for again. Asking is the caller's next step, because it is the same
    /// call that asked the first time.
    /// </summary>
    public bool WithdrawFailure(string url)
    {
        if (string.IsNullOrEmpty(url) || !_failed.Remove(url)) return false;
        Done = Math.Max(0, Done - 1);
        return true;
    }

    /// <summary>The bar's own line, in the catalogue's words: how many have answered out of how many were asked.</summary>
    public string Line(string format) => string.Format(CultureInfo.InvariantCulture, format, Done, Total);
}
