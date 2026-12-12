using System.Globalization;
using System.Text.RegularExpressions;

namespace Downseed.Site;

public sealed record QualityLink(string Quality, string DirectUrl, string Referer, string SizeText, long SizeBytes);

public sealed record ScanResult(
    string Title,
    string Poster,
    string PageUrl,
    IReadOnlyList<QualityLink> Links,
    IReadOnlyList<string> Unresolved);

public sealed record ScanOutcome(bool Ok, ScanResult? Result, string Message, SiteFailureKind Kind, bool Transient)
{
    public static ScanOutcome Success(ScanResult result) => new(true, result, "", SiteFailureKind.None, false);
    public static ScanOutcome Fail(string message, SiteFailureKind kind, bool transient = false) => new(false, null, message, kind, transient);
}

/// <summary>
/// One page to its quality links: fetch, find the download page, group the server links, walk each quality's
/// gateway chain to a direct file address. Ported from the mobile scraper, same rules.
/// </summary>
public sealed class Scraper
{
    private readonly ISiteHttp _http;
    private readonly Fetcher _fetch;
    private readonly Gateway _gateway;

    public Scraper(ISiteHttp http)
    {
        _http = http;
        _fetch = new Fetcher(http);
        _gateway = new Gateway(_fetch, http);
    }

    public string LastFailure => _gateway.LastFailure;

    /// <summary>The last page the gateway walk read and would not advance on, and its address, so a caller can save
    /// exactly the page instead of describing it.</summary>
    public string LastFailurePage => _gateway.LastFailurePage;

    /// <summary>The address of <see cref="LastFailurePage"/> after redirects.</summary>
    public string LastFailureUrl => _gateway.LastFailureUrl;

    public async Task<ScanOutcome> ScanEpisodeAsync(string startUrl, CancellationToken ct)
    {
        try
        {
            var url = startUrl;
            var wrapper = Discovery.DecodeWrapperDestination(url);
            if (wrapper.Length > 0)
            {
                var (next, _) = await _fetch.HopAsync(url, ct).ConfigureAwait(false);
                url = next ?? url;
            }

            SiteResponse response;
            try
            {
                response = await _fetch.BoundedGetAsync(url, true, ct).ConfigureAwait(false);
            }
            catch (SiteHttpException ex) when (ex.Kind is SiteFailureKind.Timeout or SiteFailureKind.NoConnection)
            {
                return ScanOutcome.Fail("connection error", ex.Kind, transient: true);
            }

            if (response.Truncated) return ScanOutcome.Fail("the page did not arrive whole", SiteFailureKind.MarkupChanged);
            if (Fetcher.LooksLikeChallenge(response)) return ScanOutcome.Fail("blocked by the site's anti-bot challenge", SiteFailureKind.Refused);
            if (response.Status == 404) return ScanOutcome.Fail("page not found (404)", SiteFailureKind.NotFound);
            if (response.Status != 200) return ScanOutcome.Fail("server returned status " + response.Status, KindOf(response.Status));

            var pageUrl = response.Url.Length > 0 ? response.Url : url;
            // A 301 to another host that lands on the page is just a moved site, and the scan carries on. A redirect
            // that lands on the site root instead of the page is a moved page, and says so: it is not a dead link.
            if (MovedToHome(url, pageUrl))
                return ScanOutcome.Fail("the page moved: " + UrlUtils.Host(url) + " answered with its home page instead of the page", SiteFailureKind.Moved);

            var doc = Html.Parse(response.Body);
            _gateway.Observe(url, pageUrl);

            var downloadPage = _gateway.FindDownloadPage(doc, pageUrl);
            if (downloadPage.Url is null)
                return ScanOutcome.Fail("could not find the download page link: " + downloadPage.Why, SiteFailureKind.MarkupChanged);

            var qualityPage = downloadPage.Url;
            _http.SetReferer(UrlUtils.BaseUrl(pageUrl) + "/");
            var qualityResponse = await _fetch.BoundedGetAsync(qualityPage, true, ct).ConfigureAwait(false);
            if (qualityResponse.Truncated) return ScanOutcome.Fail("the quality page did not arrive whole", SiteFailureKind.MarkupChanged);
            if (Fetcher.LooksLikeChallenge(qualityResponse)) return ScanOutcome.Fail("blocked by the site's anti-bot challenge on the quality page", SiteFailureKind.Refused);

            qualityPage = qualityResponse.Url.Length > 0 ? qualityResponse.Url : qualityPage;
            var qualityDoc = Html.Parse(qualityResponse.Body);
            _gateway.AddObserved(qualityPage);

            var groups = _gateway.ServerCandidates(qualityDoc, qualityPage);
            if (groups.Count == 0)
                return ScanOutcome.Fail("unsupported quality-page shape: no link sits in a quality block and none is a wrapper", SiteFailureKind.MarkupChanged);

            var qualities = groups.Keys.OrderByDescending(UrlUtils.QualityRank).ToList();
            var referer = UrlUtils.BaseUrl(qualityPage) + "/";
            var links = new List<QualityLink>();
            var unresolved = new List<string>();
            _gateway.ResetHostVerdicts();

            foreach (var quality in qualities)
            {
                ct.ThrowIfCancellationRequested();
                var info = await _gateway.DownloadInfoAsync(groups[quality], referer, qualityPage, ct).ConfigureAwait(false);
                if (info is not null && info.DirectLink.Length > 0)
                {
                    links.Add(new QualityLink(Label(quality), info.DirectLink, referer, info.FileSize, ParseSizeBytes(info.FileSize)));
                }
                else
                {
                    unresolved.Add(quality + ": " + (LastFailure.Length > 0 ? LastFailure : "unknown"));
                }
            }

            if (links.Count == 0)
                return ScanOutcome.Fail(
                    "failed to extract a download link. " + string.Join("; ", unresolved.Take(4)),
                    _gateway.LastFailureKind == SiteFailureKind.None ? SiteFailureKind.MarkupChanged : _gateway.LastFailureKind);

            var title = Titles.PageTitleOf(doc, pageUrl).Title;
            var poster = Poster.Find(doc, pageUrl);
            return ScanOutcome.Success(new ScanResult(title, poster, pageUrl, links, unresolved));
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (SiteHttpException ex)
        {
            return ScanOutcome.Fail(ex.Message, ex.Kind, transient: ex.Kind is SiteFailureKind.Timeout or SiteFailureKind.NoConnection);
        }
        catch (PageTooDeepException)
        {
            return ScanOutcome.Fail("the page is nested too deeply to read safely", SiteFailureKind.MarkupChanged);
        }
        catch (Exception ex)
        {
            return ScanOutcome.Fail("unexpected error: " + ex.GetType().Name + ": " + ex.Message, SiteFailureKind.Unclassified);
        }
    }

    private static SiteFailureKind KindOf(int status) => status switch
    {
        403 or 429 or 503 => SiteFailureKind.Refused,
        404 => SiteFailureKind.NotFound,
        _ => SiteFailureKind.Unclassified,
    };

    /// <summary>True when a page address was answered with the site's home page instead of the page itself.</summary>
    public static bool MovedToHome(string requested, string landed)
        => UrlUtils.Path(landed).Trim('/').Length == 0 && UrlUtils.Path(requested).Trim('/').Length > 0;

    /// <summary>"1080" becomes "1080p"; anything else is shown as the page words it.</summary>
    public static string Label(string quality)
    {
        var trimmed = quality.Trim();
        if (trimmed.Length == 0) return "Unknown";
        return Regex.IsMatch(trimmed, "^\\d{3,4}$") ? trimmed + "p" : trimmed;
    }

    /// <summary>"450 MB", "1.2 GB" and Arabic units to bytes. Anything else is 0.</summary>
    public static long ParseSizeBytes(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return 0;
        var m = Regex.Match(text, "(\\d[\\d.,]*)\\s*(KB|MB|GB|كيلو\\s*بايت|ميجا\\s*بايت|جيجا\\s*بايت)", RegexOptions.IgnoreCase);
        if (!m.Success) return 0;
        var number = m.Groups[1].Value;
        if (number.Contains(',') && number.Contains('.')) number = number.Replace(",", "");
        else if (number.Contains(','))
            number = Regex.IsMatch(number, "^\\d{1,3}(,\\d{3})+$") ? number.Replace(",", "") : number.Replace(",", ".");
        if (!double.TryParse(number, NumberStyles.Float, CultureInfo.InvariantCulture, out var value)) return 0;
        var unit = Regex.Replace(m.Groups[2].Value.ToLowerInvariant(), "\\s+", " ");
        double multiplier = unit switch
        {
            "kb" or "كيلو بايت" => 1024d,
            "mb" or "ميجا بايت" => 1024d * 1024,
            "gb" or "جيجا بايت" => 1024d * 1024 * 1024,
            _ => 0d,
        };
        var bytes = value * multiplier;
        if (bytes <= 0 || bytes > 1.0e15) return 0;
        return (long)bytes;
    }
}
