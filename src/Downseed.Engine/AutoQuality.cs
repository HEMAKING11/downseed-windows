namespace Downseed.Engine;

/// <summary>How a row's quality is chosen: by the person, or by the engine taking the highest or the lowest.</summary>
public enum QualityMode
{
    /// <summary>The person picks. Nothing is chosen for them.</summary>
    Manual,
    /// <summary>The highest resolution this row actually offers.</summary>
    Highest,
    /// <summary>The lowest resolution this row actually offers.</summary>
    Lowest,
}

/// <summary>
/// What the engine decided for one row: the quality to fetch, the one that was asked for, and whether the two
/// differ. The window draws <see cref="Chosen"/> and marks the row when <see cref="Substituted"/> is true, so a
/// row is never silently given a different quality from the one the person asked for.
/// </summary>
public sealed record QualityPick(
    string Chosen,
    QualityMode Mode,
    bool Manual,
    string Requested = "",
    string Nearest = "",
    bool Substituted = false);

/// <summary>
/// Which quality a row is fetched at. The ranking is the Python engine's, and it is the only place a resolution
/// has a defined order: the eight values in scraper.py's QUALITY_RE, highest first. Nothing here invents a rank.
///
/// Rank is the NUMBER in the label, never its spelling. An exact label comparison once declared a stored 1080p
/// row unavailable on a page that plainly offered 1080 (measured 2026-12-09, from the user's own console:
/// "1080p is not offered any more; the page offers 1080, 480, 720"). So "1080p", "1080", "1080 p" and
/// "Full HD 1080p" are the same quality, and a label with no resolution in it has no rank at all - which forces
/// the row to an explicit choice instead of a silent pick, the same place Android's Manual mode lands.
/// </summary>
public static class AutoQuality
{
    /// <summary>Highest first. The eight resolutions the Python engine knows, in its own order.</summary>
    public static readonly int[] Order = { 2160, 1440, 1080, 720, 576, 480, 360, 240 };

    /// <summary>
    /// The resolution a label names, or null when it names none. "1080p", "1080" and "Full HD 1080p" are all
    /// 1080; "4K", "WEB-DL" and "" have no rank, because a rank invented for them would be a guess.
    /// </summary>
    public static int? Rank(string? label)
    {
        string text = (label ?? "").Trim();
        if (text.Length == 0) return null;
        int i = 0;
        while (i < text.Length && !char.IsDigit(text[i])) i++;
        if (i >= text.Length) return null;
        int start = i;
        while (i < text.Length && char.IsDigit(text[i])) i++;
        if (!int.TryParse(text.AsSpan(start, i - start), out int value)) return null;
        return Array.IndexOf(Order, value) >= 0 ? value : null;
    }

    /// <summary>The ranked labels this row offers, highest first. Unranked labels are not in this list.</summary>
    public static List<string> Ranked(IEnumerable<string>? offered)
    {
        var ranked = new List<(int Rank, string Label)>();
        foreach (var label in offered ?? Array.Empty<string>())
        {
            if (Rank(label) is int rank) ranked.Add((rank, label));
        }
        ranked.Sort((a, b) => a.Rank != b.Rank ? b.Rank.CompareTo(a.Rank) : string.CompareOrdinal(a.Label, b.Label));
        return ranked.Select(r => r.Label).ToList();
    }

    /// <summary>
    /// The quality to fetch for a row. Manual picks nothing: the person does. Highest and Lowest take the head or
    /// the tail of what the row actually offers, and a row whose labels carry no resolution is Manual, always -
    /// there is no sensible bottom rank for a label the engine cannot read.
    /// </summary>
    public static QualityPick Pick(IEnumerable<string>? offered, QualityMode mode)
    {
        var ranked = Ranked(offered);
        if (mode == QualityMode.Manual || ranked.Count == 0)
            return new QualityPick("", QualityMode.Manual, true);
        string chosen = mode == QualityMode.Lowest ? ranked[^1] : ranked[0];
        return new QualityPick(chosen, mode, false, chosen);
    }

    /// <summary>
    /// The nearest quality to the one asked for, when this row does not offer it: the next one down, and only if
    /// there is nothing below, the next one up. This is the Python bulk engine's rule (bulk_engine.py nearest()),
    /// and it marks the row rather than pretending the quality was there.
    /// </summary>
    public static QualityPick Nearest(IEnumerable<string>? offered, string requested)
    {
        var labels = (offered ?? Array.Empty<string>()).ToList();
        if (requested.Length > 0)
        {
            // Same quality, whatever the spelling: this is the 2026-12-09 rule, and it is why the comparison is
            // by rank rather than by text.
            int? want = Rank(requested);
            foreach (var label in labels)
            {
                if (string.Equals(label, requested, StringComparison.Ordinal))
                    return new QualityPick(label, QualityMode.Manual, false, requested);
                if (want is int w && Rank(label) == w)
                    return new QualityPick(label, QualityMode.Manual, false, requested);
            }
        }

        int? asked = Rank(requested);
        var ranked = Ranked(labels);
        if (asked is not int value || ranked.Count == 0)
            return new QualityPick("", QualityMode.Manual, true, requested);

        string? below = null, above = null;
        foreach (var label in ranked)
        {
            int r = Rank(label)!.Value;
            if (r < value) { below = label; break; }          // ranked is highest first: the first below is nearest
        }
        for (int i = ranked.Count - 1; i >= 0; i--)
        {
            int r = Rank(ranked[i])!.Value;
            if (r > value) { above = ranked[i]; break; }       // the last above is nearest
        }
        string chosen = below ?? above ?? "";
        if (chosen.Length == 0) return new QualityPick("", QualityMode.Manual, true, requested);
        return new QualityPick(chosen, QualityMode.Manual, false, requested, chosen, true);
    }
}
