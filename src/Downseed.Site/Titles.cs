using System.Text.RegularExpressions;
using AngleSharp.Dom;

namespace Downseed.Site;

/// <summary>Use the title the page shows, not the URL slug. No site or class names are hard-coded.</summary>
public static class Titles
{
    public enum Source { H1, OgTitle, Title, Url }

    public sealed record PageTitle(string Title, Source Source);

    private static readonly Regex Separators = new("\\s+(?:\\||-|–|—|»|«|::|•)\\s+", RegexOptions.Compiled);
    private static readonly Regex BadFileChars = new("[\\\\/:*?\"<>|\\x00-\\x1f]", RegexOptions.Compiled);
    private static readonly Regex Whitespace = new("\\s+", RegexOptions.Compiled);
    private const int MaxTitle = 160;
    private const string Edge = " -–—»«:•";
    private static readonly HashSet<string> Generic = new(StringComparer.OrdinalIgnoreCase)
    {
        "", "home", "just a moment...", "loading", "403", "404", "page not found", "الرئيسية",
    };

    private static string Clean(string? text)
    {
        var collapsed = Whitespace.Replace((text ?? "").Replace("\u200f", "").Replace("\u200e", ""), " ").Trim();
        return collapsed.Trim(Edge.ToCharArray());
    }

    private static HashSet<string> SiteWords(IDocument doc, string pageUrl)
    {
        var words = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var site = doc.QuerySelector("meta[property=\"og:site_name\"]")?.GetAttribute("content");
        if (!string.IsNullOrWhiteSpace(site)) words.Add(Clean(site).ToLowerInvariant());
        var host = UrlUtils.Host(pageUrl);
        if (host.Length > 0)
        {
            foreach (var part in host.Split('.').Where(p => p is not ("www" or "com" or "net" or "org" or "tv" or "co" or "io" or "cc")).Take(2))
                words.Add(part);
        }
        words.Remove("");
        return words;
    }

    private static string StripSiteSuffix(string title, HashSet<string> sites)
    {
        var parts = Separators.Split(title).ToList();
        var original = parts.Count;
        if (original < 2) return title;
        bool IsSite(string segment)
        {
            var s = Clean(segment).ToLowerInvariant();
            return s.Length > 0 && sites.Any(site => s == site || (site.Length > 3 && s.Replace(" ", "").Contains(site, StringComparison.Ordinal)));
        }
        while (parts.Count > 1 && IsSite(parts[^1])) parts.RemoveAt(parts.Count - 1);
        while (parts.Count > 1 && IsSite(parts[0])) parts.RemoveAt(0);
        return parts.Count == original ? title : string.Join(" - ", parts);
    }

    private static bool Usable(string text)
    {
        var t = Clean(text);
        return t.Length > 0 && !Generic.Contains(t) && t.Length <= MaxTitle && !t.StartsWith("http", StringComparison.OrdinalIgnoreCase);
    }

    public static PageTitle PageTitleOf(IDocument doc, string pageUrl)
    {
        foreach (var h in doc.QuerySelectorAll("h1"))
        {
            if (Html.Inside(h, "nav", "header", "footer", "aside")) continue;
            var t = Clean(h.TextContent);
            if (Usable(t)) return new PageTitle(t, Source.H1);
        }

        var sites = SiteWords(doc, pageUrl);
        var og = doc.QuerySelector("meta[property=\"og:title\"]")?.GetAttribute("content");
        if (!string.IsNullOrWhiteSpace(og))
        {
            var t = Clean(StripSiteSuffix(Clean(og), sites));
            if (Usable(t)) return new PageTitle(t, Source.OgTitle);
        }

        var title = doc.Title;
        if (!string.IsNullOrWhiteSpace(title))
        {
            var t = Clean(StripSiteSuffix(Clean(title), sites));
            if (Usable(t)) return new PageTitle(t, Source.Title);
        }

        return new PageTitle(UrlUtils.TitleFromUrl(pageUrl), Source.Url);
    }

    /// <summary>Make a title safe as a file-name label.</summary>
    public static string SafeLabel(string? text)
    {
        var cleaned = Whitespace.Replace(BadFileChars.Replace(text ?? "", " "), " ").Trim().Trim('.', ' ');
        if (cleaned.Length > 150) cleaned = cleaned[..150];
        return cleaned.TrimEnd('.', ' ');
    }
}
