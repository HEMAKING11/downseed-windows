namespace Downseed.Site;

/// <summary>
/// One batch's answer to a site that refuses automated access. A challenge is not an episode's problem: it is the
/// site's answer to the whole batch, so the second one stops the batch instead of paying for it once per episode.
/// Measured 2026-12-15: eight episodes became sixty-eight page requests because nothing counted the refusals.
/// </summary>
public sealed class BatchGuard
{
    private readonly int _stopAfter;

    public BatchGuard(int stopAfter = 2) => _stopAfter = stopAfter < 1 ? 1 : stopAfter;

    /// <summary>How many answers in this batch were the site refusing a browser-less client.</summary>
    public int Challenges { get; private set; }

    /// <summary>True once the batch should stop asking: the site has refused it more than once.</summary>
    public bool Stop => Challenges >= _stopAfter;

    /// <summary>Count one answer, and say whether the batch should stop.</summary>
    public bool Register(ScanOutcome outcome)
    {
        if (outcome.Challenged) Challenges++;
        return Stop;
    }

    /// <summary>The same for an answer the site gave after the guard was already asked.</summary>
    public bool Register(bool challenged)
    {
        if (challenged) Challenges++;
        return Stop;
    }
}
