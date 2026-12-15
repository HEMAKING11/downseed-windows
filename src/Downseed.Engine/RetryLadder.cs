namespace Downseed.Engine;

/// <summary>Which ladder a wait belongs to.</summary>
public enum Ladder
{
    /// <summary>A failure that needs a long rest: 30 s, then 2 min, then 10 min, then 10 min for ever.</summary>
    Retry,
    /// <summary>A busy edge, which heals in seconds: 1.5, 3, 5, 10, 15, 30.</summary>
    Busy,
    /// <summary>The link itself was refused and a fresh one is asked for from the page.</summary>
    Link,
    /// <summary>Every attempt ceiling walked: 5 min, 15 min, 30 min, then hourly.</summary>
    Ceiling,
}

/// <summary>
/// The waits the engine chooses, and the jitter that keeps rows that failed together from coming back
/// together. Ported from the Python engine with its numbers: they were chosen against a real CDN, and the
/// busy ladder in particular exists because three tries were not enough for a server throttling for five
/// seconds.
/// </summary>
public static class RetryLadder
{
    public static readonly double[] RetryDelays = { 30.0, 120.0, 600.0 };
    /// <summary>
    /// The wait after a page the site would not let us read: an empty 200, a challenge, a one-byte body. That is the site
    /// blocking the request, not the network having a bad minute, so the long retry ladder is wrong for it - a person
    /// watching a row wait two minutes to fail the same way has been told nothing and given nothing to press. These are
    /// short, and the row ends on its ceiling with the sentence that names the block.
    /// </summary>
    public static readonly double[] BlockedDelays = { 5.0, 15.0, 45.0 };
    public static readonly double[] BusyDelays = { 1.5, 3.0, 5.0, 10.0, 15.0, 30.0 };
    public static readonly double[] LinkDelays = { 120.0, 600.0, 1800.0, 3600.0 };
    public static readonly double[] CeilingDelays = { 300.0, 900.0, 1800.0, 3600.0 };
    public static readonly double[] RefreshSpacing = { 0.0, 5.0, 20.0 };

    public const double Jitter = 0.2;
    public const int MaxAutoRetries = 3;
    /// <summary>
    /// Fresh links asked of the page before a row that keeps being refused stops. Four, not three: a refusal is
    /// usually an expired signature or a mirror refusing this session, and a fresh link or another server can
    /// fix either - so it gets the room. A 404/410 does not spend this budget at all: it ends on its second
    /// answer (see DownloadManager's zero-byte block), because a file that is not there does not appear.
    /// </summary>
    public const int MaxRefreshes = 4;

    /// <summary>
    /// Fresh links a 403 is worth before the row stops, which is fewer than <see cref="MaxRefreshes"/>. A 429 or a 503
    /// is a busy edge and does pass, so it keeps the full budget; a 403 is a refusal, and the site this engine was
    /// built for answers 403 for an item it no longer holds as well as for a request it does not like. Two fresh links
    /// tell those apart from a page that keeps handing back a dead address, and four more requests on somebody else's
    /// server against a file that is probably gone is a cost with no chance behind it.
    /// </summary>
    public const int MaxRefreshesOnRefusal = 2;
    public const int MaxLinkPasses = 5;
    /// <summary>A job may drop this many times in total before it stops with its bytes kept.</summary>
    public const int MaxDropsPerJob = 40;
    /// <summary>
    /// A server that will not continue the file from where it stopped gets one restart on the range ladder, and
    /// the second one stops the row with its bytes kept. Ported from the Python engine, where the count is
    /// `range_lost_seen` and the second one stops the row and clears its restart time (_RangeLost). Without the
    /// bound the port re-armed every three seconds with nothing counting, so a server that refused ranges for
    /// ever was asked for ever.
    /// </summary>
    public const int MaxRangeLostStops = 2;
    /// <summary>
    /// How many times one row may move to another server for the same file. The page lists a handful; this is the
    /// ceiling that stops a page whose list keeps growing from turning one download into an evening of walking.
    /// </summary>
    public const int MaxMirrorSwitches = 8;
    /// <summary>No byte for this long and the job stops waiting by itself: paused with every byte kept, never failed.</summary>
    public const double GiveUpAfterSeconds = 72 * 3600;
    /// <summary>A connection that died before carrying a byte is not a file that needs a long rest.</summary>
    public const double DropBackoff = 1.5;

    /// <summary>
    /// The wait before the next attempt on this ladder. Past the last rung the last rung repeats: a
    /// failure that can heal is never the end of a job.
    /// </summary>
    public static TimeSpan Delay(Ladder ladder, int attempt, Random? random = null)
    {
        var table = ladder switch
        {
            Ladder.Busy => BusyDelays,
            Ladder.Link => LinkDelays,
            Ladder.Ceiling => CeilingDelays,
            _ => RetryDelays,
        };
        return Delay(table, attempt, random);
    }

    /// <summary>
    /// How long a row waits before its next try, by the reason it stopped. A page the site would not let us read is a
    /// block and waits on the short table; everything else climbs the retry ladder. One function, so the engine and its
    /// test cannot disagree about which reason takes which wait.
    /// </summary>
    public static TimeSpan ForReason(string noteCode, int attempt, Random? random = null) =>
        noteCode is "site_silent" or "page_unreadable"
            ? Delay(BlockedDelays, attempt, random)
            : Delay(Ladder.Retry, attempt, random);

    /// <summary>The same arithmetic over an explicit table, for the waits that are not one of the four ladders.</summary>
    public static TimeSpan Delay(double[] table, int attempt, Random? random = null)
    {
        int index = Math.Clamp(attempt, 0, table.Length - 1);
        double baseDelay = table[index];
        double spread = baseDelay * Jitter;
        double delta = ((random ?? Random.Shared).NextDouble() * 2 - 1) * spread;
        return TimeSpan.FromSeconds(Math.Max(0.0, baseDelay + delta));
    }
}
