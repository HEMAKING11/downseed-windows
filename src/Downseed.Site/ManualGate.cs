using System.Text.RegularExpressions;
using AngleSharp.Dom;

namespace Downseed.Site;

/// <summary>
/// A server's page that asks a person to prove they are one, or to wait before the file appears.
///
/// Measured on the live site (2026-12-13): the page's own server answers with HTML the app can read to a file, while
/// the other tiles answer with HTML carrying a captcha widget and a countdown and no media address at all. That is
/// not a missing file and not a refusal: it is a server only the person can use, and spending a download attempt on
/// it gets a page of HTML where a video should be.
///
/// Nothing here names a host. The hosts change from page to page (measured: frdl.io and up-4ever on one episode,
/// usersdrive and nitroflare on another), so a host list would be wrong within a week; the shape is what is stable.
/// </summary>
public static class ManualGate
{
    /// <summary>A page larger than this is not a gate: every one measured is a small page with a form on it.</summary>
    private const int MaxBytes = 512 * 1024;

    /// <summary>Words that name a check meant for a human.</summary>
    private static readonly Regex Check = new("g-recaptcha|h-captcha|cf-turnstile|recaptcha|hcaptcha|captcha",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    /// <summary>Words that name a wait before the file appears.</summary>
    private static readonly Regex Waiting = new("countdown|timer|انتظر|ثانية|please\\s+wait|waiting",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    /// <summary>
    /// True when this page is a gate rather than a download. Positive evidence only: a real captcha element, or both
    /// a check word and a wait word on a page that offers no media address. A page that still offers a file is never
    /// a gate, whatever else it carries.
    /// </summary>
    public static bool Matches(string? body, string url)
    {
        if (string.IsNullOrWhiteSpace(body) || body.Length > MaxBytes) return false;

        IDocument doc;
        try
        {
            doc = Html.Parse(body);
        }
        catch (Exception)
        {
            return false;
        }

        foreach (var a in doc.QuerySelectorAll("a[href]"))
        {
            var href = UrlUtils.Resolve(url, a.GetAttribute("href") ?? "");
            if (Discovery.FileExt.IsMatch(UrlUtils.Path(href))) return false;
        }

        if (doc.QuerySelector("[data-sitekey], .g-recaptcha, .h-captcha, .cf-turnstile, iframe[src*='recaptcha'], iframe[src*='hcaptcha']") is not null)
            return true;

        var text = Html.Collapse(doc.DocumentElement?.OuterHtml ?? body);
        return Check.IsMatch(text) && Waiting.IsMatch(text);
    }
}
