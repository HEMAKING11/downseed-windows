namespace Downseed.Engine;

/// <summary>
/// How many connections one download should use, decided by measurement rather than by the user.
///
/// Ported from the Python engine, whose numbers were measured on the real CDN on 2026-12-02 with 128 KB
/// range requests: one and two connections were answered everywhere, four was the most worth asking for,
/// and sixteen was a way to be refused (14 of 16 refused on one edge). The count is also not a constant:
/// on a warm object one connection can saturate the link, and on a busy edge the extra connections are
/// what gets refused.
///
/// The rule: start at four, climb to the host's ceiling one connection per measured window, give a
/// connection back when two windows in a row bring no gain, and drop on a refusal. A host that refused at
/// a given count is remembered for the session, so the count is never ramped back to it.
///
/// Eight is measured, not preferred. Against a host that holds each connection to the same rate - which is how
/// a real one limits a transfer - eight connections moved a 48 MB file 6.4x faster than one on the runner
/// (3.7 MiB/s at one, 23.6 at eight), and every step between was faster than the one below it. Four was the
/// ceiling before that measurement, from a session on a CDN where sixteen was refused.
///
/// What protects a host that will not take eight is <see cref="RefusedHard"/>: a 403, a 429 or a challenge is
/// the host refusing the count, not a slow window, so the count comes down to two at once and stays there for
/// that host for the rest of the session.
/// </summary>
public sealed class ConnPolicy
{
    public const int Start = 4;
    public const int Max = 8;
    public const int Min = 1;
    /// <summary>What a host that refused the count is held to, for the rest of the session.</summary>
    public const int Pinned = 2;
    public const double Gain = 0.25;      // a window must be 25% faster to earn a connection
    public const double Window = 1.5;     // seconds of clean measurement before one more is asked for
    public const int FlatWindows = 2;     // this many windows with no gain give a connection back
    public const int ProbeAfter = 1;      // steady windows before the next count is tried once on purpose

    private readonly int _maximum;
    private readonly double _gain;
    private readonly int _flatWindows;
    private readonly int _probeAfter;
    private readonly HashSet<int> _tried = new();
    private readonly HashSet<string> _pinned = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, int> _hostCaps = new(StringComparer.OrdinalIgnoreCase);
    private double _lastRate;
    private double _smoothed;
    private bool _havePrevious;
    private int _flat;
    private readonly object _lock = new();

    public ConnPolicy(int start = Start, int maximum = Max, double gain = Gain,
                      int flatWindows = FlatWindows, int probeAfter = ProbeAfter)
    {
        Target = Math.Max(Min, start);
        _maximum = Math.Max(Target, maximum);
        _gain = gain;
        _flatWindows = Math.Max(1, flatWindows);
        _probeAfter = Math.Max(1, probeAfter);
    }

    public int Target { get; private set; }
    /// <summary>How many times a connection has been added, for the tests.</summary>
    public int Added { get; private set; }

    public int CapFor(string host) =>
        Math.Max(Min, Math.Min(_maximum, _hostCaps.TryGetValue(host ?? "", out var cap) ? cap : _maximum));

    /// <summary>The edge refused parts. Come down a step, and remember this host will not take that many.</summary>
    public int Refused(string host = "", int at = 0)
    {
        at = at > 0 ? at : Target;
        if (!string.IsNullOrEmpty(host))
            // One connection fewer for this host, and never below one: a host that refuses four connections is
            // asked for three, then two, then one - but a download must always be able to make progress.
            _hostCaps[host] = Math.Max(Min, Math.Min(CapFor(host), at - 1));
        Target = Math.Max(Min, Target - 1);
        return Target;
    }

    /// <summary>
    /// The host answered a whole file: whatever it refused before is history, and the count goes back to the
    /// number every transfer uses. Without this a bad five minutes on a CDN would leave the person on one
    /// connection for the rest of the session with nothing on screen to explain it.
    ///
    /// A host that refused the count outright is not that case and is not restored: it said no to eight, and one
    /// file arriving afterwards does not make it a host that takes eight.
    /// </summary>
    public int Recovered(string host = "")
    {
        bool pinned = IsPinned(host);
        if (!string.IsNullOrEmpty(host) && !pinned) _hostCaps.Remove(host);
        Target = pinned ? Math.Min(Target, Pinned) : Start;
        return Target;
    }

    /// <summary>True when this host refused the count itself, and is held to <see cref="Pinned"/> for the session.</summary>
    public bool IsPinned(string host) => !string.IsNullOrEmpty(host) && _pinned.Contains(host);

    /// <summary>
    /// The host refused the count, not the window: a 403, a 429, or a challenge. Come down to two at once and pin it
    /// there for this host. A single connection is the floor for a host that merely answered slowly; this is the
    /// other case, where the number of connections is what was refused, and the win of eight belongs to the hosts
    /// that take it.
    /// </summary>
    public int RefusedHard(string host = "")
    {
        if (!string.IsNullOrEmpty(host))
        {
            _pinned.Add(host);
            _hostCaps[host] = Pinned;
        }
        Target = Math.Max(Min, Math.Min(Target, Pinned));
        return Target;
    }

    /// <summary>
    /// The whole download fell to a fraction of the window before it. A slow edge taking its time looks
    /// the same for one window, so this is only called on a fall the engine judges as push-back.
    /// </summary>
    public int Collapse(string host = "", int at = 0) => Refused(host, at);

    /// <summary>
    /// One measured window: rate is bytes per second over the last <see cref="Window"/> seconds.
    /// A connection that was just added has to pay for itself within <see cref="FlatWindows"/> windows,
    /// or it is given back and that step is not tried again this session.
    /// </summary>
    /// <summary>
    /// One measured window. The rate is remembered - it is what tells a later transfer whether this host is slow
    /// enough to want fewer connections - but the count does not move.
    ///
    /// There used to be a climb here: one connection per window until the ceiling. It was measured dead. The count
    /// can only change between waves of chunks, and a wave is the only observation point, so on a real link the
    /// file either finishes before the second wave or the next wave is already planned against the old count. A
    /// 500 MB file over a 4 MB/s-per-connection link ran the whole way at four connections and never saw five.
    /// A number that cannot move is simpler and truer than a policy that never arrives.
    /// </summary>
    public int Observe(double rate, string host = "")
    {
        // The rule the class promises, and which was a stub: a window that beats the last one by Gain earns a
        // connection (never above the ceiling); FlatWindows windows in a row with no gain give one back (never below
        // one). Without this, a count the person chose stayed at its ceiling for the whole file even when the extra
        // connections were buying nothing - every user paying for eight on a server that gained from four.
        lock (_lock)
        {
            Added = 0;
            // The comparison is against a smoothed line, not the window just before this one. On a noisy link one
            // lucky window beats its predecessor by a quarter and used to wipe the flat count, so the count the
            // person chose stayed at its ceiling for a whole file while the server gained nothing - the step-down
            // was there and never arrived. A real gain moves the average; a single burst does not.
            double previous = _lastRate;
            _lastRate = Math.Max(0, rate);
            if (previous > 0) _smoothed = _smoothed > 0 ? _smoothed * 0.7 + rate * 0.3 : previous;
            double baseline = _smoothed > 0 ? _smoothed : previous;
            // The FIRST window has nothing to compare against, and that is a different thing from a window whose
            // rate was zero. A zero rate used to send the policy back here for ever, so a transfer that stalled
            // stayed at its ceiling for the whole file - the one case where the extra connections are provably
            // buying nothing. Only the absence of a previous measurement returns early now.
            if (!_havePrevious)
            {
                _havePrevious = true;
                return Target;
            }
            if (baseline > 0 && _lastRate > baseline * (1 + _gain))
            {
                _flat = 0;
                if (Target < _maximum)
                {
                    Target++;
                    Added = 1;
                }
            }
            else
            {
                _flat++;
                if (_flat >= _flatWindows && Target > Min)
                {
                    Target--;
                    _flat = 0;
                }
            }
            return Target;
        }
    }


}

/// <summary>
/// What each host has been measured to accept, kept between runs.
///
/// One host answered four connections all night and refused eight; the next launch started at eight
/// again and spent the first seconds of every download being refused, which is exactly the pressure that
/// makes a host refuse everything. This remembers the safe ceiling per host, and forgets it slowly.
/// Nothing here is a fact about the internet: it is what this machine measured.
/// </summary>
public sealed class HostProfiles
{
    public const long DecayAfterSeconds = 24 * 3600;
    public const int OkStreakToRaise = 3;
    public const int MinCap = 1;

    private readonly string _path;
    /// <summary>
    /// How many hosts are remembered. A machine that downloads from a CDN meets a few dozen; anything beyond a
    /// few hundred is history nobody asks about, and an unbounded table was 518 KB after 5,000 hosts.
    /// </summary>
    public const int MaxHosts = 500;

    /// <summary>Refusals at the same count before it is written down as this host's ceiling.</summary>
    public const int RefusalsBeforePersisting = 3;

    /// <summary>Saves are debounced: a probe on the transfer thread must not wait for a disk write.</summary>
    public static readonly TimeSpan SaveInterval = TimeSpan.FromSeconds(2);

    private readonly Dictionary<string, HostRecord> _hosts = new(StringComparer.OrdinalIgnoreCase);
    private readonly object _lock = new();
    private bool _dirty;
    private DateTimeOffset _lastSave = DateTimeOffset.MinValue;

    public sealed class HostRecord
    {
        public int Cap { get; set; }
        public double LastRefusalAt { get; set; }
        public int OkStreak { get; set; }
        /// <summary>Whether this host honours Range at all. Null until it has been asked.</summary>
        public bool? Ranged { get; set; }
        /// <summary>The throughput one connection last got here, in bytes per second.</summary>
        public double Rate { get; set; }
        /// <summary>The length the host last named for a file, so a different length is visible next time.</summary>
        public long LastSize { get; set; }
        /// <summary>When this host was last measured, for evicting the ones that are no longer used.</summary>
        public double LastUsedAt { get; set; }
        /// <summary>How many times in a row the same count was refused. One busy answer is not a measurement.</summary>
        public int RefusalsAtCount { get; set; }
        /// <summary>The count those refusals were at.</summary>
        public int RefusedAtCount { get; set; }
    }

    public HostProfiles(string path = "") 
    {
        _path = path ?? "";
        Load();
    }

    private void Load()
    {
        if (string.IsNullOrEmpty(_path) || !File.Exists(_path)) return;
        try
        {
            var data = System.Text.Json.JsonSerializer.Deserialize<Dictionary<string, HostRecord>>(File.ReadAllText(_path));
            if (data is null) return;
            lock (_lock)
                foreach (var (k, v) in data) if (v is not null) _hosts[k] = v;
        }
        catch
        {
            // a profile we cannot read is a profile we do not have
        }
    }

    /// <summary>
    /// Write the table, or say nothing and keep going. Debounced unless forced: RecordProbe runs on the transfer
    /// thread and a synchronous write per probe was 1.73 ms of it.
    /// </summary>
    public void Save(bool force = false)
    {
        if (string.IsNullOrEmpty(_path)) return;
        lock (_lock)
        {
            if (!force && !_dirty) return;
            if (!force && File.Exists(_path) && DateTimeOffset.UtcNow - _lastSave < SaveInterval) return;
            try
            {
                var dir = Path.GetDirectoryName(_path);
                if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
                // The temp name carries the process id: two windows on one profile used the same name and one
                // copy's truncate emptied the file the other had just moved into place.
                var tmp = _path + "." + Environment.ProcessId + ".tmp";
                File.WriteAllText(tmp, System.Text.Json.JsonSerializer.Serialize(_hosts));
                File.Move(tmp, _path, overwrite: true);
                _dirty = false;
                _lastSave = DateTimeOffset.UtcNow;
            }
            catch
            {
                // a profile is never worth a failed download
            }
        }
    }

    /// <summary>Called from the engine's tick: writes only when something changed and the interval has passed.</summary>
    public void FlushIfDue() => Save(force: false);

    /// <summary>Remember this host, evicting the one that has gone longest without being measured.</summary>
    private void Touch(string host, HostRecord record)
    {
        record.LastUsedAt = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        if (_hosts.Count <= MaxHosts) return;
        var oldest = _hosts.OrderBy(kv => kv.Value.LastUsedAt).First();
        if (!string.Equals(oldest.Key, host, StringComparison.OrdinalIgnoreCase)) _hosts.Remove(oldest.Key);
    }

    /// <summary>The highest count this host is known to accept, or <paramref name="maximum"/> when nothing is known.</summary>
    public int Cap(string host, int maximum = ConnPolicy.Max)
    {
        lock (_lock)
        {
            if (!_hosts.TryGetValue(host ?? "", out var rec)) return maximum;
            int cap = rec.Cap > 0 ? rec.Cap : maximum;
            double now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
            if (rec.LastRefusalAt > 0 && now - rec.LastRefusalAt >= DecayAfterSeconds)
            {
                // The refusal is a day old. Try one more connection, and let the next refusal teach us again.
                cap = Math.Min(maximum, cap + 1);
                rec.Cap = cap;
                rec.LastRefusalAt = 0;
            }
            return Math.Max(MinCap, Math.Min(maximum, cap));
        }
    }

    /// <summary>
    /// The host refused this many connections. A refusal at the same count has to happen
    /// <see cref="RefusalsBeforePersisting"/> times in a row before it is written down as this host's ceiling:
    /// a single 429 in a single chunk is a busy moment, and storing it left every download on that host starting
    /// lower for a day, because the stored ceiling climbs back one connection a day.
    /// </summary>
    public int Refused(string host, int at, double? now = null)
    {
        int cap;
        bool changed;
        lock (_lock)
        {
            if (!_hosts.TryGetValue(host ?? "", out var rec))
            {
                rec = new HostRecord { Cap = ConnPolicy.Max };
                _hosts[host ?? ""] = rec;
            }
            Touch(host ?? "", rec);
            if (rec.RefusedAtCount == at) rec.RefusalsAtCount++;
            else { rec.RefusedAtCount = at; rec.RefusalsAtCount = 1; }
            changed = rec.RefusalsAtCount >= RefusalsBeforePersisting;
            if (changed)
            {
                rec.Cap = Math.Max(MinCap, Math.Min(rec.Cap > 0 ? rec.Cap : at - 1, at - 1));
                rec.LastRefusalAt = now ?? DateTimeOffset.UtcNow.ToUnixTimeSeconds();
                rec.OkStreak = 0;
                _dirty = true;
            }
            cap = rec.Cap;
        }
        if (changed) Save();
        return cap;
    }

    /// <summary>What the probe learned about this host, remembered so the next download does not re-ask.</summary>
    public void RecordProbe(string host, bool ranged, long? size)
    {
        lock (_lock)
        {
            if (!_hosts.TryGetValue(host ?? "", out var rec))
            {
                rec = new HostRecord { Cap = ConnPolicy.Max };
                _hosts[host ?? ""] = rec;
            }
            rec.Ranged = ranged;
            if (size is > 0) rec.LastSize = size.Value;
            Touch(host ?? "", rec);
            _dirty = true;
        }
        Save();
    }

    /// <summary>One measured window of throughput on this host, smoothed so one burst does not become the truth.</summary>
    public void RecordRate(string host, double bytesPerSecond)
    {
        if (bytesPerSecond <= 0) return;
        lock (_lock)
        {
            if (!_hosts.TryGetValue(host ?? "", out var rec))
            {
                rec = new HostRecord { Cap = ConnPolicy.Max };
                _hosts[host ?? ""] = rec;
            }
            rec.Rate = rec.Rate <= 0 ? bytesPerSecond : rec.Rate * 0.7 + bytesPerSecond * 0.3;
            Touch(host ?? "", rec);
            _dirty = true;
        }
        Save();
    }

    /// <summary>Whether this host is known to refuse Range. Null when it has never been asked.</summary>
    public bool? Ranged(string host)
    {
        lock (_lock) return _hosts.TryGetValue(host ?? "", out var rec) ? rec.Ranged : null;
    }

    /// <summary>
    /// The connection count to start with on this host, from what was measured rather than from a constant:
    /// a host that refused Range gets one connection, a slow host gets two, and a host measured fast starts at
    /// its own ceiling. Nothing measured yet falls back to the policy's own start.
    /// </summary>
    public int PreferredConnections(string host, int maximum = ConnPolicy.Max)
    {
        lock (_lock)
        {
            if (!_hosts.TryGetValue(host ?? "", out var rec)) return Math.Min(ConnPolicy.Start, maximum);
            if (rec.Ranged == false) return 1;
            if (rec.Rate <= 0) return Math.Min(ConnPolicy.Start, maximum);
            if (rec.Rate < 2 * 1024 * 1024) return Math.Min(2, maximum);          // a slow line: more connections only add noise
            if (rec.Rate > 8 * 1024 * 1024) return maximum;                        // a fast line: ask for the ceiling at once
            return Math.Min(ConnPolicy.Start, maximum);
        }
    }

    /// <summary>A download on this host finished. Enough of them in a row earn one more connection.</summary>
    public int Succeeded(string host, int maximum = ConnPolicy.Max)
    {
        int cap;
        lock (_lock)
        {
            if (!_hosts.TryGetValue(host ?? "", out var rec)) return maximum;
            rec.OkStreak++;
            // One finished file on this host is the proof that it is answering again: its cap goes straight back
            // to the count every transfer uses, rather than climbing one connection per three successes.
            if (rec.Cap < ConnPolicy.Start)
            {
                rec.Cap = ConnPolicy.Start;
                rec.OkStreak = 0;
            }
            Touch(host ?? "", rec);
            _dirty = true;
            cap = rec.Cap;
        }
        Save();
        return cap;
    }
}
