using Downseed.Site;

namespace Downseed.Core;

/// <summary>
/// What the press accepts. A page from a site this app does not read is turned away before anything is created for
/// it: no row, no pending scan, no window that follows the person to the next screen. A file address from anywhere is
/// still a download - the engine fetches it directly - so only a page from an unknown site is refused.
/// </summary>
public static class Door
{
    /// <summary>True when the address is something the press can act on.</summary>
    public static bool Allowed(string url) =>
        url.Length > 0 && (Gateway.IsFileAddress(url) || OnTheSite(url));

    /// <summary>
    /// The site's own pages, including its subdomains: the address the app is built against is one host, and the site
    /// serves the same pages from its other hosts, so the check is the domain under them rather than the host itself.
    /// </summary>
    private static bool OnTheSite(string url)
    {
        var host = UrlUtils.Host(url);
        var site = UrlUtils.Host(SearchClient.DefaultSite);
        if (host.Length == 0 || site.Length == 0) return false;
        if (host == site) return true;
        // The last two labels, not "everything after the first dot". The old line took m.myseed.tv apart into
        // «myseed.tv», which was right by luck: the app reads arabseed.com now, and the same arithmetic turned it into
        // «com», which let every .com address in the world through the door. The gate caught it on the first run after
        // the address changed, which is what it is for.
        var labels = site.Split('.');
        var domain = labels.Length >= 2 ? labels[^2] + "." + labels[^1] : site;
        return domain.Length > 0 && (host == domain || host.EndsWith("." + domain, StringComparison.Ordinal));
    }

    /// <summary>
    /// The address the app actually reads, when a person pastes one of the site's old mirrors. Main's decision
    /// 2026-12-20: myseed.tv is written in rows and text on the site itself and people will paste what they have, so a
    /// known mirror is turned into the address the app reads instead of being refused. Anything else is left alone.
    /// </summary>
    public static string Normalize(string url)
    {
        var trimmed = url.Trim();
        if (trimmed.Length == 0) return trimmed;
        if (!Uri.TryCreate(trimmed, UriKind.Absolute, out var parsed)) return trimmed;
        var host = parsed.Host.ToLowerInvariant();
        if (!IsMirror(host)) return trimmed;
        var builder = new UriBuilder(parsed) { Host = "arabseed.com", Scheme = "https", Port = -1 };
        return builder.Uri.ToString();
    }

    /// <summary>
    /// The hosts the site serves its own pages from besides the address the app reads. myseed.sbs was found on the
    /// site itself: every card on arabseed.com/main links to it, so without this the press on a real card from the
    /// feed was refused at the door and made no row at all (the window's own walk, 2026-12-20).
    /// </summary>
    private static bool IsMirror(string host) =>
        host.Equals("myseed.tv", StringComparison.Ordinal) || host.EndsWith(".myseed.tv", StringComparison.Ordinal)
        || host.Equals("myseed.sbs", StringComparison.Ordinal) || host.EndsWith(".myseed.sbs", StringComparison.Ordinal);

    /// <summary>The sentence a refused address gets, as a catalogue key.</summary>
    public const string Refused = "link.unsupported";
}
