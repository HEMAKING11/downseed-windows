using System.Text.RegularExpressions;

namespace Downseed.Site;

/// <summary>Pure string work on URLs. No network, no site names.</summary>
public static class UrlUtils
{
    private static readonly Regex QualityDigits = new("(\\d+)", RegexOptions.Compiled);

    public static string Resolve(string baseUrl, string reference)
    {
        if (string.IsNullOrWhiteSpace(reference)) return baseUrl;
        var href = reference.Trim();
        var baseIsHttp = Uri.TryCreate(baseUrl, UriKind.Absolute, out var b)
                         && (b.Scheme == Uri.UriSchemeHttp || b.Scheme == Uri.UriSchemeHttps);
        // A root-relative or protocol-relative href is a path on the page's own host, never a file URI:
        // Uri.TryCreate("/download/", Absolute) answers file:///download/, which is not this site.
        if (baseIsHttp && href.StartsWith("//", StringComparison.Ordinal)) return b!.Scheme + ":" + href;
        if (baseIsHttp && href.StartsWith('/')) return b!.Scheme + "://" + b.Authority + href;
        if (Uri.TryCreate(href, UriKind.Absolute, out var absolute)) return absolute.ToString();
        if (Uri.TryCreate(baseUrl, UriKind.Absolute, out var from) && Uri.TryCreate(from, href, out var combined)) return combined.ToString();
        return href;
    }

    public static string Host(string url)
        => Uri.TryCreate(url, UriKind.Absolute, out var u) ? u.Host.ToLowerInvariant() : "";

    public static string Path(string url)
        => Uri.TryCreate(url, UriKind.Absolute, out var u) ? u.AbsolutePath : "";

    public static string BaseUrl(string url)
        => Uri.TryCreate(url, UriKind.Absolute, out var u) ? u.Scheme + "://" + u.Authority : "";

    public static bool IsHttp(string url)
        => url.StartsWith("http://", StringComparison.OrdinalIgnoreCase) || url.StartsWith("https://", StringComparison.OrdinalIgnoreCase);

    public static int QualityRank(string quality)
        => int.TryParse(QualityDigits.Match(quality).Value, out var n) ? n : 0;

    /// <summary>Same site = identical host or one is a subdomain of the other.</summary>
    public static bool SameFamily(string a, string b)
    {
        var ha = Host(a);
        var hb = Host(b);
        if (ha.Length == 0 || hb.Length == 0) return false;
        return ha == hb || ha.EndsWith("." + hb, StringComparison.Ordinal) || hb.EndsWith("." + ha, StringComparison.Ordinal);
    }

    /// <summary>Title guessed from the URL slug. Fallback only, when the page gives no usable title.</summary>
    public static string TitleFromUrl(string url)
    {
        var path = Uri.TryCreate(url, UriKind.Absolute, out var u) ? u.AbsolutePath : url;
        var unquoted = Uri.UnescapeDataString(path).Trim('/');
        if (unquoted.Length == 0) return "";
        var parts = unquoted.Replace(".html", "").Split('-', StringSplitOptions.RemoveEmptyEntries);
        var words = parts.Select(TitleCase);
        var title = string.Join(" ", words);
        if (title.StartsWith("مسلسل", StringComparison.Ordinal))
        {
            var kept = new List<string>();
            foreach (var word in title.Split(' '))
            {
                kept.Add(word);
                if (word.Any(char.IsDigit)) break;
            }
            title = string.Join(" ", kept);
        }
        return title;
    }

    private static string TitleCase(string word)
    {
        var chars = word.ToCharArray();
        var upper = true;
        for (var i = 0; i < chars.Length; i++)
        {
            chars[i] = upper ? char.ToUpperInvariant(chars[i]) : char.ToLowerInvariant(chars[i]);
            upper = !char.IsLetter(chars[i]);
        }
        return new string(chars);
    }
}

