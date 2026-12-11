namespace Downseed.Site;

/// <summary>
/// A tiny "official site" page some file hosts serve instead of the real page when the request lacks the expected Referer.
/// It answers HTTP 200, so status says nothing; it is detected by shape.
/// </summary>
public static class PlaceholderPage
{
    private const int MaxBytes = 4096;
    private const int MaxText = 40;

    public static bool Matches(string body)
    {
        if (string.IsNullOrWhiteSpace(body) || body.Length > MaxBytes) return false;
        var doc = Html.Parse(body);
        var links = doc.QuerySelectorAll("a[href]");
        if (doc.QuerySelectorAll("form, script, iframe").Length > 0) return false;
        if (links.Length != 1) return false;
        var link = links[0];
        if (Html.Text(link).Length > 0) return false;
        if (link.QuerySelectorAll("img").Length != 1) return false;
        var text = Html.Collapse(doc.Body?.TextContent);
        return text.Length <= MaxText;
    }
}
