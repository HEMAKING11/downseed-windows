using AngleSharp.Dom;

namespace Downseed.Site;

/// <summary>
/// A page that lists titles instead of being one. The site's own download category is the one that matters: every
/// download page hangs off <c>/category/dl/</c>, and a link that lands there has landed on a list.
///
/// Measured 2026-12-15 from the app's own wire log, verbatim:
/// <code>
/// path=(token)          status=302 len=0
/// path=/category/dl/    status=200 len=60020
/// path=/category/dl/    status=200 len=61451
/// </code>
/// A film link that answered with that page was read as a series of eight episodes, because the page carries the
/// site's numbered download buttons and its own title says "الأفلام والمسلسلات". The body was never the film.
/// </summary>
public static class Listing
{
    /// <summary>The paths that are a list by their own address, before anything is read.</summary>
    private static readonly string[] ListPaths = { "/category/dl", "/category/download", "/category/series", "/category/films" };

    /// <summary>True when the address itself is one of the site's list pages.</summary>
    public static bool IsListAddress(string url)
    {
        var path = UrlUtils.Path(url);
        if (path.Length == 0) return false;
        foreach (var known in ListPaths)
            if (path.Equals(known, StringComparison.OrdinalIgnoreCase)
                || path.Equals(known + "/", StringComparison.OrdinalIgnoreCase)
                || path.StartsWith(known + "/", StringComparison.OrdinalIgnoreCase))
                return true;
        return false;
    }

    /// <summary>
    /// True when the page in hand is a list of titles: its own address says so, or it links to many titles and
    /// carries none of the marks of one title's page. Six is the floor - a title page links to a handful of
    /// related titles at most, and a grid of them is not one film.
    /// </summary>
    public static bool LooksLikeListPage(IDocument doc, string pageUrl)
    {
        if (IsListAddress(pageUrl)) return true;
        if (doc.QuerySelector("ul.episodes__list") is not null) return false;
        if (doc.QuerySelector("#seasons__list") is not null) return false;
        if (doc.QuerySelector(".download__item") is not null) return false;
        var titleLinks = 0;
        foreach (var a in doc.QuerySelectorAll("a[href]"))
        {
            var href = a.GetAttribute("href") ?? "";
            if (href.Length == 0) continue;
            var path = UrlUtils.Path(UrlUtils.Resolve(pageUrl, href));
            if (path.Contains("/film/", StringComparison.OrdinalIgnoreCase)
                || path.Contains("/selary/", StringComparison.OrdinalIgnoreCase)
                || path.Contains("/movie/", StringComparison.OrdinalIgnoreCase))
                titleLinks++;
        }
        return titleLinks >= 6;
    }
}
