using AngleSharp.Dom;

namespace Downseed.Site;

/// <summary>The page's portrait poster (not the wide og:image backdrop). Only http(s) URLs; anything else gives "".</summary>
public static class Poster
{
    public static string Find(IDocument doc, string pageUrl)
    {
        var img = doc.QuerySelector(".poster__single img.poster-img") ?? doc.QuerySelector("img.poster-img");
        if (img is null) return "";

        var candidates = new List<string>();
        void Add(string? raw)
        {
            if (string.IsNullOrWhiteSpace(raw)) return;
            var resolved = UrlUtils.Resolve(pageUrl, raw.Trim());
            if (resolved.Length > 0) candidates.Add(resolved);
        }

        Add(img.GetAttribute("src"));
        Add(img.GetAttribute("data-src"));
        var srcset = img.GetAttribute("srcset");
        if (!string.IsNullOrWhiteSpace(srcset))
        {
            foreach (var part in srcset.Split(',').Select(p => p.Trim().Split(' ')[0]).Where(p => p.Length > 0).Reverse())
                Add(part);
        }

        return candidates.FirstOrDefault(c => c.StartsWith("http://", StringComparison.OrdinalIgnoreCase) || c.StartsWith("https://", StringComparison.OrdinalIgnoreCase)) ?? "";
    }
}
