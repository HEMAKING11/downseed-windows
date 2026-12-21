using System.Text;
using System.Text.RegularExpressions;
using AngleSharp.Dom;

namespace Downseed.Site;

/// <summary>
/// Discovery helpers ported from the mobile scraper. No site name, domain or path is hard-coded:
/// the scraper learns the site from the pages themselves.
/// </summary>
public static class Discovery
{
    public static readonly Regex FileExt = new(@"\.(mp4|mkv|avi|webm|mov|m4v|ts|zip|rar|7z)(?:$|[?#])", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    public static readonly Regex QualityRe = new(@"(?<!\d)(2160|1440|1080|720|576|480|360|240)\s*p?(?!\d)", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    public static readonly Regex GatewayRe = new("[?&][A-Za-z_][\\w-]*=\\d{5,}", RegexOptions.Compiled);
    public static readonly Regex SizeRe = new("[\\d.,]+\\s*(?:MB|GB|KB|ميجا\\s*بايت|جيجا\\s*بايت|كيلو\\s*بايت)", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    public static readonly Regex EpisodeWord = new("(حلقة|الحلقة|episode|\\bep\\.?\\s*\\d|\\be\\d{1,3}\\b|eps?\\d)", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    public static readonly Regex NoiseCtx = new("related|recommend|similar|suggest|popular|trending|more-?like|slider|carousel|widget|مشابه|اقتراح|ذات", RegexOptions.IgnoreCase | RegexOptions.Compiled);

    /// <summary>
    /// Steps one server's walk may take. Two is what a server behind a download page needs (the page, then the link);
    /// three leaves one hop for a redirect the page did not name.
    /// </summary>
    public const int MaxGatewaySteps = 3;

    /// <summary>
    /// How long one server may go without a step that lands, before it is abandoned for the next one. This is idle
    /// time, not total time: it is reset by every response that arrives, so a slow server that is working keeps its
    /// place. A two-step walk makes two requests, each of which may take a full <see cref="SiteHttp.TimeoutMs"/> of
    /// 12,000 ms and still succeed; a total-time budget of one timeout cut that walk and moved to another server
    /// while the first was still answering, which reads to a person as "it picked the wrong server".
    /// </summary>
    // Main's decision, 2026-12-21: six seconds per server and one twenty-five second budget for the whole press. The
    // server answers, so a long wait is ours and not its: four servers at thirty seconds each is where a press became
    // four minutes on the runner (run 50698510686).
    public const int ServerBudgetMs = 6000;

    /// <summary>
    /// Wall clock the whole mirror walk gets, across every server. The row names the server count at ten seconds and
    /// says the server is slow at twenty, so a server is never abandoned before the person has been told why.
    /// Before any clock existed the only bound was four steps per server, so three dead servers cost 144 s of wait.
    /// </summary>
    public const int WalkBudgetMs = 25000;

    /// <summary>Mirrors tried for one quality before the resolver gives up on it. Bounds every walk.</summary>
    public const int MaxMirrorsPerQuality = 8;
    public const int MaxExternalHops = 2;

    private static readonly string[] RankHints = { "recommended", "direct", "fast", "المباشر", "مباشر", "الأسرع", "سريع" };

    /// <summary>/l/&lt;base64url&gt; wrapper destination, or "" when the link is not a wrapper. Used only to learn the host.</summary>
    public static string DecodeWrapperDestination(string href)
    {
        try
        {
            var path = UrlUtils.Path(href);
            var marker = path.LastIndexOf("/l/", StringComparison.Ordinal);
            if (marker < 0) return "";
            var segment = path[(marker + 3)..].Trim('/');
            if (segment.Length == 0) return "";
            segment = segment.Replace('-', '+').Replace('_', '/');
            segment += new string('=', (4 - segment.Length % 4) % 4);
            var bytes = Convert.FromBase64String(segment);
            var destination = Encoding.UTF8.GetString(bytes);
            return destination.StartsWith("http://", StringComparison.OrdinalIgnoreCase) || destination.StartsWith("https://", StringComparison.OrdinalIgnoreCase)
                ? destination
                : "";
        }
        catch
        {
            return "";
        }
    }

    public static int RankHintScore(IElement a)
    {
        var blob = (Html.Text(a) + " " + Html.ClassBlob(a) + " " + (a.GetAttribute("title") ?? "") + " " + (a.ParentElement is { } p ? Html.ClassBlob(p) : ""))
            .ToLowerInvariant();
        return RankHints.Count(h => blob.Contains(h, StringComparison.Ordinal));
    }

    /// <summary>Quality group of a link: data-quality on an ancestor, else a quality number in the nearest small ancestor, else "Unknown".</summary>
    public static string QualityOf(IElement a)
    {
        var node = a.ParentElement;
        while (node is not null)
        {
            var attr = node.GetAttribute("data-quality");
            if (!string.IsNullOrWhiteSpace(attr)) return attr.Trim();
            node = node.ParentElement;
        }

        node = a.ParentElement;
        for (var i = 0; i < 5 && node is not null; i++)
        {
            var tag = node.LocalName.ToLowerInvariant();
            if (tag is "body" or "html") break;
            if (HasAtMostLinks(node, 8))
            {
                var match = QualityRe.Match(Html.Text(node));
                if (match.Success) return match.Groups[1].Value;
            }
            node = node.ParentElement;
        }
        return "Unknown";
    }

    private static bool HasAtMostLinks(IElement element, int max)
    {
        var links = element.QuerySelectorAll("a[href]");
        return links.Length <= max;
    }

    public static bool ButtonLike(IElement a)
    {
        var blob = ((a.Id ?? "") + " " + Html.ClassBlob(a)).ToLowerInvariant();
        return blob.Contains("btn", StringComparison.Ordinal) || blob.Contains("download", StringComparison.Ordinal);
    }

    /// <summary>True when the text states a size greater than zero. "0 MB" is the host saying there is no file.</summary>
    public static bool HasPositiveSize(string text)
        => SizeRe.Matches(text).Any(m => SizeValue(m.Value) > 0);

    public static double SizeValue(string size)
    {
        var m = Regex.Match(size, "[\\d.,]+");
        if (!m.Success) return 0;
        return double.TryParse(m.Value.Replace(",", "."), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var v) ? v : 0;
    }
}
