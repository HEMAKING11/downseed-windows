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
        var domain = site[(site.IndexOf('.') + 1)..];
        return domain.Length > 0 && (host == domain || host.EndsWith("." + domain, StringComparison.Ordinal));
    }

    /// <summary>The sentence a refused address gets, as a catalogue key.</summary>
    public const string Refused = "link.unsupported";
}
