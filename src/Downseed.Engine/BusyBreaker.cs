namespace Downseed.Engine;

/// <summary>What a busy answer costs the row that took it.</summary>
internal enum BusyOutcome
{
    /// <summary>The row still has quick looks of its own: the busy ladder, counted in seconds.</summary>
    Quick,
    /// <summary>The quick looks are spent: one shared rung for every row on the host, and it climbs.</summary>
    SharedRung,
    /// <summary>The host has been told enough times by the queue: every row on it parks on the ceiling.</summary>
    Parked,
}

/// <summary>
/// The queue's count of busy stops, per host. Ported from the Python engine's `_host_stops`, `_host_rung_at`
/// and `_ceiling_probe_turn`, with their numbers.
///
/// A per-row budget cannot bound a queue: forty rows at six looks each is two hundred and forty requests at a
/// host that is simply down, which is how a site ends up banning the app. The count lives here, where the queue
/// is, so a host that has been told five times is left alone by every row on it - and while they are all parked,
/// exactly one row probes at a time, each probe one request, so a host that heals is noticed in seconds and a
/// host that is dead is asked a handful of times a minute rather than forty.
/// </summary>
internal sealed class BusyBreaker
{
    /// <summary>Busy stops, across every row on the host, before the whole host parks. The same five the app
    /// already calls a refusing site, so the row's park and the row's sentence agree about why.</summary>
    public const int ParkStops = 5;

    /// <summary>One probe per host per this many seconds, whichever row asks: a refused probe returns in
    /// milliseconds, so without the beat the turn cycles through every parked row in the same second.</summary>
    public const double ProbeWaitSeconds = 5.0;

    /// <summary>
    /// How long a turn may be held before it is treated as abandoned. A turn is one request, and a request has
    /// its own 45-second send bound, so a turn still held after a minute belongs to a row that is not coming
    /// back: it stopped, was removed, or the app lost it. Without this, one row that ends badly freezes every
    /// other row on the host for ever, even after the host recovers.
    /// </summary>
    public const double ProbeLeaseSeconds = 60.0;

    private readonly object _lock = new();
    private readonly Dictionary<string, int> _stops = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, (DateTimeOffset At, int Step)> _rung = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, string> _probe = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, DateTimeOffset> _probeAt = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>One more busy stop on this host. Returns the host's count since a byte last arrived.</summary>
    public int NoteStop(string host)
    {
        if (host.Length == 0) return 0;
        lock (_lock)
        {
            _stops.TryGetValue(host, out var count);
            _stops[host] = ++count;
            return count;
        }
    }

    public int StopsOn(string host)
    {
        lock (_lock) return _stops.TryGetValue(host, out var count) ? count : 0;
    }

    /// <summary>
    /// When the host's next short retry is due: one rung for every row on it, and it climbs. The first row to
    /// stop arms the host's rung; the rows that stop behind it wait for that same moment instead of each buying
    /// a retry of their own, and the next stop after that moves the host one step up. A wave is one wave.
    /// </summary>
    public DateTimeOffset RungAt(string host, DateTimeOffset now, double[] waits)
    {
        lock (_lock)
        {
            _rung.TryGetValue(host, out var rung);
            if (rung.At <= now)
            {
                int step = Math.Min(rung.Step, waits.Length - 1);
                rung = (now + TimeSpan.FromSeconds(waits[step]), Math.Min(rung.Step + 1, waits.Length - 1));
                _rung[host] = rung;
            }
            return rung.At;
        }
    }

    /// <summary>
    /// May this parked row probe its host now? One probe in flight per host, turn by turn, and one beat per host.
    /// A refused answer hands the turn on and the row goes to the back, so a row that never comes back cannot
    /// hold the only probe.
    /// </summary>
    public bool TryTakeProbe(string host, string jobId, DateTimeOffset now, out TimeSpan wait)
    {
        wait = TimeSpan.Zero;
        if (host.Length == 0) return true;
        lock (_lock)
        {
            if (_probe.TryGetValue(host, out var holder) && holder != jobId)
            {
                // Someone else holds the turn. If they took it long enough ago that no request could still be
                // running, they are not using it: the row stopped, was removed, or was lost with a restart.
                bool abandoned = !_probeAt.TryGetValue(host, out var heldAt)
                                 || (now - heldAt).TotalSeconds >= ProbeLeaseSeconds;
                if (!abandoned)
                {
                    // someone else is probing this host: wait a beat rather than queue up behind it
                    wait = TimeSpan.FromSeconds(ProbeWaitSeconds);
                    return false;
                }
                _probe.Remove(host);
            }
            if (_probeAt.TryGetValue(host, out var at))
            {
                double since = (now - at).TotalSeconds;
                if (since < ProbeWaitSeconds)
                {
                    wait = TimeSpan.FromSeconds(ProbeWaitSeconds - since);
                    return false;
                }
            }
            _probeAt[host] = now;
            _probe[host] = jobId;
            return true;
        }
    }

    /// <summary>The probe ended without an answer: the turn is free for the next row on this host.</summary>
    public void ReleaseProbe(string host)
    {
        if (host.Length == 0) return;
        lock (_lock) _probe.Remove(host);
    }

    /// <summary>
    /// The row that took the turn is no longer using it: it failed, stopped, was paused, restarted by a press or
    /// removed. Called from every one of those endings, because a turn that outlived its row pushed every other
    /// row on the host back for ever with no traffic at all - one bad row froze the rest of the show.
    /// </summary>
    public void ReleaseProbeIfHeld(string host, string jobId)
    {
        if (host.Length == 0 || jobId.Length == 0) return;
        lock (_lock)
        {
            if (_probe.TryGetValue(host, out var holder) && holder == jobId) _probe.Remove(host);
        }
    }

    /// <summary>A byte arrived: this host is answering, so its counts are history and every row on it may ask again.</summary>
    public void Healed(string host)
    {
        if (host.Length == 0) return;
        lock (_lock)
        {
            _stops.Remove(host);
            _rung.Remove(host);
            _probe.Remove(host);
            _probeAt.Remove(host);
        }
    }

    /// <summary>Test seam: is anything remembered about this host?</summary>
    public bool Knows(string host)
    {
        lock (_lock) return _stops.ContainsKey(host) || _rung.ContainsKey(host) || _probe.ContainsKey(host);
    }
}
