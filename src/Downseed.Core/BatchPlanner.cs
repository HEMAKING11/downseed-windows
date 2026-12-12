namespace Downseed.Core;

/// <summary>One episode that will download, and the link it will use.</summary>
public sealed record BatchPick(string PageUrl, int Episode, string Quality, long SizeBytes);

/// <summary>One episode that will not, and why — in the person's words, not the code's.</summary>
public sealed record BatchSkip(string PageUrl, int Episode, string Reason);

/// <summary>What a batch will actually do: the picks, the skips, and the total of the picks only.</summary>
public sealed record BatchPlan(IReadOnlyList<BatchPick> Picks, IReadOnlyList<BatchSkip> Skips, long TotalBytes)
{
    public int Count => Picks.Count;
}

/// <summary>
/// Turns what is ticked into what will be downloaded.
///
/// The rule this exists to hold: a batch that names a quality delivers that quality or leaves the episode
/// out and says why. It never quietly swaps in a different quality, because the button names one quality and
/// the total has to match what will land on the disk.
/// </summary>
public static class BatchPlanner
{
    /// <summary>One quality per batch; an episode that does not offer it is a skip, never a substitution.</summary>
    public static BatchPlan Plan(
        IEnumerable<(string PageUrl, int Episode, IReadOnlyList<(string Quality, long SizeBytes)> Links)> ticked,
        string quality)
    {
        var picks = new List<BatchPick>();
        var skips = new List<BatchSkip>();
        long total = 0;
        foreach (var (pageUrl, episode, links) in ticked)
        {
            var match = links.FirstOrDefault(l => string.Equals(l.Quality, quality, StringComparison.OrdinalIgnoreCase));
            if (match.Quality is null)
            {
                var why = links.Count == 0 ? "no_link" : "no_quality";
                skips.Add(new BatchSkip(pageUrl, episode, why));
                continue;
            }
            picks.Add(new BatchPick(pageUrl, episode, match.Quality, match.SizeBytes));
            total += match.SizeBytes;
        }
        return new BatchPlan(picks, skips, total);
    }
}
