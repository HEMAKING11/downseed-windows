namespace Downseed.Core;

/// <summary>
/// The last few links he pasted, most recent first. It exists so going back to a film he was looking at a
/// minute ago does not mean going back to the site for its address.
/// </summary>
public static class RecentLinks
{
    public const int Limit = 5;

    /// <summary>
    /// The link at the front, the list cut to the limit. The same address pasted twice moves to the front
    /// instead of taking a second place, because a history that repeats itself is a history he cannot read.
    /// </summary>
    public static IReadOnlyList<string> Add(IReadOnlyList<string>? links, string link)
    {
        var trimmed = (link ?? "").Trim();
        var next = new List<string>(Limit);
        if (trimmed.Length > 0) next.Add(trimmed);
        if (links is not null)
        {
            foreach (var existing in links)
            {
                if (next.Count >= Limit) break;
                if (existing.Length == 0) continue;
                if (string.Equals(existing.Trim(), trimmed, StringComparison.OrdinalIgnoreCase)) continue;
                next.Add(existing.Trim());
            }
        }
        return next;
    }

    /// <summary>
    /// What a menu shows for a link: the host, then the tail of the path. A full address in a menu makes the
    /// menu as wide as the address, and the one part that tells two episodes apart is the end of it.
    /// </summary>
    public static string Label(string link)
    {
        var trimmed = (link ?? "").Trim();
        if (trimmed.Length == 0) return "";
        if (!Uri.TryCreate(trimmed, UriKind.Absolute, out var uri)) return trimmed;
        var tail = uri.AbsolutePath.TrimEnd('/');
        var last = tail.Length == 0 ? "" : tail[(tail.LastIndexOf('/') + 1)..];
        var host = uri.Host;
        return last.Length == 0 ? host : host + "/…/" + last;
    }
}
