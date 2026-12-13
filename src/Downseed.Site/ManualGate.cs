using AngleSharp.Dom;

namespace Downseed.Site;

/// <summary>
/// A server's page that asks a person to prove they are one, or to wait before the file appears.
///
/// Measured on real bodies (2026-12-13, six pages saved from the live hosts): the page's own server answers with HTML
/// the app can read to a file, while the other tiles answer with a page carrying a captcha widget or a wait control
/// and no media address at all. That is not a missing file and not a refusal: it is a server only the person can use,
/// and spending a download attempt on it gets a page of HTML where a video should be.
///
/// Nothing here names a host. The hosts rotate per request (measured: frdl.io, then frdl.hk and frdl.my for the same
/// link, up-4ever, usersdrive, nitroflare), so a host list would be wrong within a day; the shape is what is stable.
/// </summary>
public static class ManualGate
{
    /// <summary>A page larger than this is not a gate: every one measured is a small page with a form on it.</summary>
    private const int MaxBytes = 512 * 1024;

    /// <summary>A check meant for a human, as an element rather than a word.</summary>
    private static readonly string Widget =
        "[data-sitekey], .g-recaptcha, .h-captcha, .cf-turnstile, iframe[src*='recaptcha'], iframe[src*='hcaptcha'],"
        + " input[name*='captcha'], input[id*='captcha'], [id*='free-captcha']";

    /// <summary>A wait before the file appears, as an element rather than a word.</summary>
    private static readonly string WaitControl =
        "[id*='countdown'], [class*='countdown'], [class*='wait'], [id*='timer'], [class*='timer']";

    /// <summary>
    /// True when this page is a gate rather than a download. Positive evidence only, and the site's own download page
    /// is excluded first: measured, those pages carry a countdown panel of their own (<c>asCountdownPanel</c>), so a
    /// wait control alone would call our own page a gate. What marks the site's own page is its server tiles.
    /// </summary>
    /// <param name="site">
    /// The page's own site, when the caller knows it. A page on the site's own host is never a gate, whatever it
    /// carries: the site's download pages have a countdown panel of their own, and waiting for the site is not the
    /// same as asking the person to fetch the file themselves.
    /// </param>
    public static bool Matches(string? body, string url, string site = "")
    {
        if (string.IsNullOrWhiteSpace(body) || body.Length > MaxBytes) return false;
        if (site.Length > 0 && url.Length > 0 && UrlUtils.SameFamily(url, site)) return false;

        IDocument doc;
        try
        {
            doc = Html.Parse(body);
        }
        catch (Exception)
        {
            return false;
        }

        // A page that still offers a media address is a download, whatever else it carries.
        foreach (var a in doc.QuerySelectorAll("a[href]"))
        {
            var href = UrlUtils.Resolve(url, a.GetAttribute("href") ?? "");
            if (Discovery.FileExt.IsMatch(UrlUtils.Path(href))) return false;
        }

        // The site's own download page: its server tiles are what tell it apart from a host's gate.
        if (doc.QuerySelector("[data-quality]") is not null) return false;
        foreach (var a in doc.QuerySelectorAll("a[href]"))
            if (Discovery.DecodeWrapperDestination(UrlUtils.Resolve(url, a.GetAttribute("href") ?? "")).Length > 0) return false;

        if (doc.QuerySelector(Widget) is not null) return true;

        // A wait control is only a gate when there is something to submit once the wait is over: the site's own
        // countdown panel sits on a page with tiles, which the check above already excluded.
        var waits = doc.QuerySelector(WaitControl) is not null;
        var submits = doc.QuerySelector("form, button, input[type=submit]") is not null;
        return waits && submits;
    }
}
