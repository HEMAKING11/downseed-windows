using System.Text.RegularExpressions;
using AngleSharp.Dom;

namespace Downseed.Site;

public sealed record FileInfo(string DirectLink, string FileName, string FileSize)
{
    /// <summary>The server tile this file came from, as the page words it. Empty when the page named none.</summary>
    public string ServerLabel { get; init; } = "";

    /// <summary>The host that tile pointed at, which is what a caller reports back when the file turns out to be gone.</summary>
    public string ServerHost { get; init; } = "";

    /// <summary>The server's place in the list the page named for this quality, 1-based, and how many it named.
    /// Both 0 when the page gave no list to count, and a caller must then show the name alone.</summary>
    public int PageIndex { get; init; }

    public int PageCount { get; init; }
}

/// <summary>
/// One mirror tile on a download page: the server's own name, the host it points at, and the wrapper the site puts
/// in front of it. Kept as strings so a scan can hand its mirror list to a caller that resolves a later one without
/// fetching the page again.
/// </summary>
public sealed record MirrorLink(string Quality, string ServerLabel, string ServerHost, string WrapperHref, string QualityPageUrl)
{
    /// <summary>
    /// The server's place in the list the page itself names for this quality, counting from one, and how many that
    /// list holds. This is the page's count, not the number of servers the walk intends to try: a server skipped
    /// because it already failed this session still has its place, because the page is what the person is looking at.
    /// Both are 0 when the page gave no list to count, and a caller must then show the name alone.
    /// </summary>
    public int PageIndex { get; init; }

    public int PageCount { get; init; }
}

/// <summary>
/// The key the wrapper hands to the gateway: a cookie named <c>_lnk_&lt;r&gt;</c> whose value is the server address
/// the wrapper decoded to, set on the wrapper's host and read by the gateway. Carried explicitly so a host hop
/// cannot drop it.
/// </summary>
public sealed record GatewayKey(string Name, string Value, string SetByHost);

/// <summary>
/// A server the person has to finish themselves: the page it answered with is a captcha or a countdown, not a file.
/// <see cref="Url"/> is the address that lands on that page, so a caller can hand it over rather than fetch it.
/// </summary>
public sealed record ManualOffer(string Url, string ServerLabel, string ServerHost, string Reason);

public sealed record Pick(string? Url, string Why = "");

public sealed record Anchor(IElement Element, string Href);

/// <summary>
/// The download-page and gateway steps, ported from the mobile scraper: page structure to a file link.
/// Positive evidence only; ambiguity is reported and never guessed; steps are bounded; a challenge is reported, never bypassed.
/// </summary>
public sealed class Gateway
{
    private readonly Fetcher _fetch;
    private readonly ISiteHttp? _http;
    private readonly List<string> _observed = new();
    private readonly Dictionary<string, bool> _hostVerdict = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// Hosts that answered a walk with a check meant for a person, and the address that answer landed on. Scoped to
    /// one scan: the same host a few seconds later in the same scan will answer the same way, and asking it again
    /// spends a request on a page whose answer we already know. Cleared with the rest of the scan's host knowledge,
    /// never kept across scans - a host that was a gate yesterday may be serving today, and a memory that outlives
    /// the scan would refuse a page nobody looked at.
    /// </summary>
    private readonly Dictionary<string, ManualOffer> _gateVerdict = new(StringComparer.OrdinalIgnoreCase);

    public Gateway(Fetcher fetch, ISiteHttp? http = null)
    {
        _fetch = fetch;
        _http = http;
    }

    public string LastFailure { get; private set; } = "";

    /// <summary>The last page the gateway walk read, and its address. Set before any failure, so a caller can save
    /// exactly the page that would not advance instead of describing it.</summary>
    public string LastFailurePage { get; private set; } = "";

    /// <summary>The address of <see cref="LastFailurePage"/> after redirects.</summary>
    public string LastFailureUrl { get; private set; } = "";

    /// <summary>
    /// The first server the walk found that needs the person rather than us, or null when every server it saw was
    /// ours to read. A server reported here is never fetched: there is nothing at the end of it but a page of HTML.
    /// </summary>
    public ManualOffer? LastManual { get; private set; }

    /// <summary>
    /// What the last failure actually was, so a scan does not collapse every host's reason into one kind. A site that
    /// answers with its home page, or refuses to hand over the file step, is not a changed markup.
    /// </summary>
    public SiteFailureKind LastFailureKind { get; private set; } = SiteFailureKind.None;

    public IReadOnlyList<string> Observed => _observed;

    public void Observe(params string[] urls)
    {
        _observed.Clear();
        foreach (var url in urls.Where(u => !string.IsNullOrWhiteSpace(u))) _observed.Add(url);
    }

    public void AddObserved(string url)
    {
        if (!string.IsNullOrWhiteSpace(url) && !_observed.Contains(url)) _observed.Add(url);
    }

    /// <summary>
    /// Test seam: how a server's idle clock is armed. Null in the app, where the clock is the machine's. A test sets
    /// it to record every arming and to decide for itself when the window runs out, so the rule is measured without
    /// measuring the runner's load.
    /// </summary>
    public Action<int, Action>? BudgetArmer { get; set; }

    public void ResetHostVerdicts() => _hostVerdict.Clear();

    /// <summary>Forget which hosts answered with a check. Called once at the start of a scan, beside
    /// <see cref="ResetHostVerdicts"/>: both verdicts describe the same page read a moment ago.</summary>
    public void ResetGateVerdicts() => _gateVerdict.Clear();

    /// <summary>
    /// The cookie the gateway will want, built from what the page already told us: the wrapper's own payload is the
    /// value, and the gateway's <c>?r=</c> id is the name. Null when either is missing, and then the jar is all we have.
    /// </summary>
    public static GatewayKey? KeyFor(string wrapperHref, string gatewayUrl)
    {
        var destination = Discovery.DecodeWrapperDestination(wrapperHref);
        if (destination.Length == 0) return null;
        var id = QueryValue(gatewayUrl, "r");
        if (id.Length == 0 || !Regex.IsMatch(id, "^\\d{4,}$")) return null;
        return new GatewayKey("_lnk_" + id, Uri.EscapeDataString(destination), UrlUtils.Host(wrapperHref));
    }

    private static string QueryValue(string url, string name)
    {
        var query = Uri.TryCreate(url, UriKind.Absolute, out var u) ? u.Query : "";
        foreach (var pair in query.TrimStart('?').Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            var at = pair.IndexOf('=');
            if (at <= 0) continue;
            if (pair[..at].Equals(name, StringComparison.OrdinalIgnoreCase)) return pair[(at + 1)..];
        }
        return "";
    }

    private void CarryCookie(string gatewayUrl, GatewayKey key)
    {
        if (_http is null) return;
        try
        {
            _http.SetCookie(gatewayUrl, key.Name, key.Value);
        }
        catch (NotSupportedException)
        {
            // The transport keeps no jar of its own; the wrapper's own cookie is then the only path, as before.
        }
        catch (Exception)
        {
        }
    }

    private static bool IsHomePage(string url) => UrlUtils.Path(url).Trim('/').Length == 0;

    private IEnumerable<string> SiteUrls(string site) => new[] { site }.Concat(_observed);

    public bool IsSite(string url, string site) => SiteUrls(site).Any(s => UrlUtils.SameFamily(url, s));

    public bool IsGateway(string url, string site) => url.Length > 0 && IsSite(url, site) && Discovery.GatewayRe.IsMatch(url);

    /// <summary>
    /// The site answered the walk's entry point with nothing to read (an empty body and no redirect). True only for
    /// the walk that saw it, and reset when a walk starts: a host that answered nothing a minute ago may answer now.
    /// </summary>
    public bool SiteAnsweredNothing { get; private set; }

    /// <summary>The site's own front page: the address a wrapper sends us to when it has nothing to hand over.</summary>
    private bool IsSiteHome(string url, string site)
    {
        if (url.Length == 0 || !IsSite(url, site)) return false;
        var path = UrlUtils.Path(url);
        return (path.Length == 0 || path == "/") && !url.Contains('?');
    }

    private static string Abs(string baseUrl, IElement a) => UrlUtils.Resolve(baseUrl, a.GetAttribute("href") ?? "");

    private static bool Htmlish(SiteResponse r)
    {
        var contentType = r.Headers.TryGetValue("content-type", out var v) ? v.ToLowerInvariant() : "";
        return contentType.Length == 0 || contentType.Contains("html") || contentType.Contains("text") || contentType.Contains("xml") || contentType.Contains("json");
    }

    /// <summary>Link from the content page to its download/quality page, scored by structure and wording.</summary>
    public Pick FindDownloadPage(IDocument doc, string pageUrl)
    {
        var scores = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var a in doc.QuerySelectorAll("a[href]"))
        {
            var href = Abs(pageUrl, a);
            if (!UrlUtils.IsHttp(href)) continue;
            if (href.Split('#')[0] == pageUrl) continue;
            var cls = Html.ClassBlob(a).ToLowerInvariant();
            var text = Html.Text(a).ToLowerInvariant();
            var score = 0;
            if (Regex.IsMatch(UrlUtils.Path(href), "/download/?$")) score += 3;
            if (cls.Contains("download", StringComparison.Ordinal)) score += 2;
            if (text.Contains("تحميل") || text.Contains("download")) score += 1;
            if (Regex.IsMatch(cls, "nav|next|prev|episode")) score -= 5;
            if (score > 0) scores[href] = Math.Max(scores.TryGetValue(href, out var old) ? old : -9, score);
        }

        var ranked = scores.OrderByDescending(kv => kv.Value).ToList();
        if (ranked.Count == 0 || ranked[0].Value < 2)
        {
            // Two different failures wear one sentence. "No link looks like a download page" is true of a page that
            // has its own server blocks and no door, and it is also true of a page whose door was renamed - and the
            // next person to read this log cannot tell them apart. Measured 2026-12-18: the door moved from the film
            // page to <slug>/download/ and the alarm that came back said "the download page's own shape changed"
            // while it was reading the film page. A page with not one wrapper anchor and not one download-shaped
            // link has no door at all, and that is the sentence it gets.
            var wrappers = 0;
            foreach (var a in doc.QuerySelectorAll("a[href]"))
                if (Discovery.DecodeWrapperDestination(Abs(pageUrl, a)).Length > 0) wrappers++;
            if (wrappers == 0)
                return new Pick(null, "the page carries no download door: no link ends in /download/, no class names a"
                    + " download, and not one wrapper anchor is on it. The site has most likely renamed the door;"
                    + " nothing was changed here to guess at it");
            return new Pick(null, "no link on the page looks like a download page");
        }
        if (ranked.Count > 1 && ranked[1].Value == ranked[0].Value)
            return new Pick(null, "ambiguous: several different links look equally like the download page: " + string.Join(", ", ranked.Take(3).Select(kv => kv.Key)));
        return new Pick(ranked[0].Key);
    }

    /// <summary>Server links grouped by quality: anchors outside nav/header/footer that are /l/&lt;base64&gt; wrappers or sit in a block with a quality.</summary>
    public Dictionary<string, List<Anchor>> ServerCandidates(IDocument doc, string pageUrl)
    {
        var groups = new Dictionary<string, List<Anchor>>(StringComparer.Ordinal);
        var order = new List<string>();
        var seen = new HashSet<string>(StringComparer.Ordinal);

        foreach (var a in doc.QuerySelectorAll("a[href]"))
        {
            if (Html.Inside(a, "nav", "header", "footer")) continue;
            var href = Abs(pageUrl, a);
            if (!UrlUtils.IsHttp(href)) continue;
            if (href.Split('#')[0] == pageUrl) continue;
            var quality = Discovery.QualityOf(a);
            if (Discovery.DecodeWrapperDestination(href).Length == 0 && quality == "Unknown") continue;
            if (!seen.Add(quality + "\u0000" + href)) continue;
            if (!groups.TryGetValue(quality, out var list))
            {
                list = new List<Anchor>();
                groups[quality] = list;
                order.Add(quality);
            }
            list.Add(new Anchor(a, href));
        }

        // Keep discovery order for the caller.
        var ordered = new Dictionary<string, List<Anchor>>(StringComparer.Ordinal);
        foreach (var q in order) ordered[q] = groups[q];
        return ordered;
    }

    /// <summary>
    /// The size each quality block states for itself, from the page's own meta row. Measured on the captured download
    /// page (2026-12-12): every block carries its heading, its size and its server count, so a list of qualities can
    /// show sizes without resolving a single link.
    /// </summary>
    public static Dictionary<string, string> QualitySizes(IDocument doc)
    {
        var sizes = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var block in doc.QuerySelectorAll("[data-quality]"))
        {
            var quality = (block.GetAttribute("data-quality") ?? "").Trim();
            if (quality.Length == 0 || sizes.ContainsKey(quality)) continue;
            var m = Discovery.SizeRe.Match(Html.Collapse(block.TextContent));
            if (m.Success) sizes[quality] = m.Groups[0].Value.Trim();
        }
        return sizes;
    }

    /// <summary>Follow a server link one hop at a time until a gateway URL on the observed site shows up. Bounded.</summary>
    public async Task<(string? Gateway, List<string> Trail)> FindGatewayAsync(string href, string site, CancellationToken ct, IdleBudget? idle = null)
    {
        var trail = new List<string>();
        var visited = new HashSet<string>(StringComparer.Ordinal);
        var external = 0;
        var url = href;
        // The site's own wrapper answers with a redirect to its gateway. That redirect is the gateway whatever host
        // it names, so the first hop out of a wrapper is accepted on shape, not on the site family: a migration
        // that moves the gateway to another host must not read as "no gateway".
        var fromWrapper = Discovery.DecodeWrapperDestination(href).Length > 0;

        for (var i = 0; i < Fetcher.MaxRedirectHops; i++)
        {
            if (!visited.Add(url)) return (null, trail);
            (string? Next, SiteResponse Response) hop;
            try
            {
                // The wrapper hop is the address the site answers strangely to, so it gets the retries. Every later
                // step is asked once: a step that fails on markup fails the same way twice.
                hop = fromWrapper && i == 0
                    ? await HopWithRetriesAsync(url, ct, idle).ConfigureAwait(false)
                    : await _fetch.HopAsync(url, ct).ConfigureAwait(false);
                idle?.Touch();
            }
            catch (SiteHttpException ex) when (ex.IsFile)
            {
                // The wrapper answered with the file itself and no redirect, so there was no page to read and the
                // wrapper's own address is the download address. Before this the mirror was written off as
                // "error SiteHttpException" and a working address was dropped on the floor.
                return (ex.Url, trail);
            }
            var (next, response) = hop;
            trail.Add(UrlUtils.Host(url) is { Length: > 0 } host ? host : "?");
            if (next is null)
            {
                if (Htmlish(response) && response.Body.Length > 0)
                {
                    LastFailurePage = response.Body;
                    LastFailureUrl = response.Url.Length > 0 ? response.Url : url;
                    var baseUrl = response.Url.Length > 0 ? response.Url : url;
                    var doc = Html.Parse(response.Body);
                    foreach (var a in doc.QuerySelectorAll("a[href]"))
                    {
                        var candidate = Abs(baseUrl, a);
                        if (IsGateway(candidate, site)) return (candidate, trail);
                    }
                }
                // No page and no redirect: the answer is the whole story, and it has to be named here. A wrapper
                // that answers 200 with a body this small carried nothing to follow, and calling that "no gateway"
                // blames the server tile that pointed at it. Measured 2026-12-14 11:43 EET: every /l/<base64> link
                // on three different pages answered HTTP 200 with a single newline, while the gateway itself still
                // answered 200 when asked with its own ?r= id and cookie.
                if (!response.BodyUnread && response.Body.Trim().Length == 0)
                {
                    SiteAnsweredNothing = true;
                    LastFailureUrl = response.Url.Length > 0 ? response.Url : url;
                    LastFailure = "the site's link wrapper answered with "
                        + (response.Body.Length == 0 ? "an empty body" : "a " + response.Body.Length + "-byte body")
                        + " and no redirect (HTTP " + response.Status + "), so the gateway could not be reached";
                    LastFailureKind = SiteFailureKind.Refused;
                }
                else if (fromWrapper && IsSiteHome(response.Url.Length > 0 ? response.Url : url, site))
                {
                    LastFailureUrl = response.Url.Length > 0 ? response.Url : url;
                    LastFailure = "the site's link wrapper sent us to the site's home page instead of a gateway";
                    LastFailureKind = SiteFailureKind.Moved;
                }
                return (null, trail);
            }

            // The wrapper answered with the file itself. Hand it back so the walk stops on it instead of fetching
            // a body it cannot read.
            if (IsFileAddress(next)) return (next, trail);
            if (IsGateway(next, site)) return (next, trail);
            if (fromWrapper && i == 0 && Discovery.GatewayRe.IsMatch(next)) return (next, trail);
            if (UrlUtils.Host(next).Length == 0)
            {
                // An address that will not parse is not another site: it is an address that could not be read, and
                // calling it external made a bad redirect read as "no gateway" after the hop budget ran out.
                LastFailureKind = SiteFailureKind.Unclassified;
                LastFailure = "a redirect went to an address that could not be read: " + Short(next);
                trail.Add("?");
                return (null, trail);
            }
            if (!IsSite(next, site))
            {
                external++;
                if (external > Discovery.MaxExternalHops) return (null, trail);
            }
            url = next;
        }
        return (null, trail);
    }

    /// <summary>Positive evidence only: a link whose path has a media/archive extension.</summary>
    public Pick FinalFileHref(IDocument doc, string pageUrl)
    {
        var extLinks = new List<string>();
        var extButtons = new List<string>();
        foreach (var a in doc.QuerySelectorAll("a[href]"))
        {
            var href = Abs(pageUrl, a);
            if (!UrlUtils.IsHttp(href)) continue;
            if (Discovery.FileExt.IsMatch(UrlUtils.Path(href)))
            {
                if (Discovery.ButtonLike(a)) extButtons.Add(href);
                else extLinks.Add(href);
            }
        }
        var pool = (extButtons.Count > 0 ? extButtons : extLinks).Distinct().ToList();
        return pool.Count switch
        {
            1 => new Pick(pool[0]),
            > 1 => new Pick(null, "ambiguous: several different file links on the page"),
            _ => new Pick(null),
        };
    }

    /// <summary>Last resort: one extensionless button-like external link and a visible file size on the same page.</summary>
    public string? LooseFileHref(IDocument doc, string pageUrl, string site)
    {
        if (!Discovery.HasPositiveSize(Html.Text(doc.Body ?? doc.DocumentElement))) return null;
        static string Norm(string u) => u.Split('#')[0].TrimEnd('/');
        var found = doc.QuerySelectorAll("a[href]")
            .Select(a => (Href: Abs(pageUrl, a), Element: a))
            .Where(t => UrlUtils.IsHttp(t.Href) && Discovery.ButtonLike(t.Element) && !IsSite(t.Href, site) && Norm(t.Href) != Norm(pageUrl))
            .Select(t => t.Href)
            .Distinct()
            .ToList();
        return found.Count == 1 ? found[0] : null;
    }

    public Pick NextStepHref(IDocument doc, string pageUrl, string site, HashSet<string> visited)
    {
        var currentPath = UrlUtils.Path(pageUrl);
        var currentQuery = Uri.TryCreate(pageUrl, UriKind.Absolute, out var u) ? u.Query : "";
        var scored = new Dictionary<string, int>(StringComparer.Ordinal);
        var labels = new Dictionary<string, string>(StringComparer.Ordinal);

        foreach (var a in doc.QuerySelectorAll("a[href]"))
        {
            var href = Abs(pageUrl, a);
            if (visited.Contains(href) || !UrlUtils.IsHttp(href) || !IsSite(href, site)) continue;
            var score = 0;
            if (Discovery.ButtonLike(a)) score += 2;
            var hrefQuery = Uri.TryCreate(href, UriKind.Absolute, out var hu) ? hu.Query : "";
            if (UrlUtils.Path(href) == currentPath && hrefQuery != currentQuery && hrefQuery.Contains(currentQuery, StringComparison.Ordinal)) score += 2;
            if (score >= 2)
            {
                scored[href] = Math.Max(scored.TryGetValue(href, out var old) ? old : 0, score);
                if (!labels.ContainsKey(href)) labels[href] = Html.Text(a).Trim();
            }
        }

        if (scored.Count == 0)
        {
            // A gateway page can point its one button at another host: a mirror, a CDN gate, or the site's own second
            // domain during a move. We are already inside the site's own gateway, so a lone button is taken even
            // when the site family rejects it. Measured 2026-12-12: the runner's failing step carried exactly one
            // download button and no quality block, and it never advanced.
            var offSite = doc.QuerySelectorAll("a[href]")
                .Select(a => (Href: Abs(pageUrl, a), Element: a))
                .Where(t => UrlUtils.IsHttp(t.Href) && Discovery.ButtonLike(t.Element))
                .Where(t => !visited.Contains(t.Href) && t.Href.Split('#')[0] != pageUrl)
                .Select(t => t.Href)
                .Distinct()
                .ToList();
            if (offSite.Count == 1) return new Pick(offSite[0]);
            return new Pick(null, "no next-step or file button found");
        }
        var ranked = scored.OrderByDescending(kv => kv.Value).ToList();
        if (ranked.Count > 1 && ranked[1].Value == ranked[0].Value)
            return new Pick(null, "ambiguous next step: " + string.Join(", ", ranked.Take(3).Select(kv => Short(kv.Key) + (labels.TryGetValue(kv.Key, out var l) && l.Length > 0 ? " [" + l + "]" : ""))));
        return new Pick(ranked[0].Key);
    }

    public (string Name, string? Size) ExtractFileDetails(IDocument doc, string fileLink)
    {
        var name = Html.Collapse(doc.QuerySelector(".TitleCenteral h3 span")?.TextContent);
        if (name.Length == 0) name = "";
        var size = Html.Collapse(doc.QuerySelector(".TitleCenteral h3:nth-of-type(2) span")?.TextContent);
        if (size.Length == 0)
        {
            var m = Regex.Match(Html.Text(doc.Body ?? doc.DocumentElement), "([\\d.,]+\\s*(?:MB|GB|KB|ميجا\\s*بايت|جيجا\\s*بايت|كيلو\\s*بايت))", RegexOptions.IgnoreCase);
            if (m.Success) size = m.Groups[1].Value;
        }
        if (size.Length > 0 && !Discovery.HasPositiveSize(size)) size = "";
        if (name.Length == 0)
        {
            name = fileLink.Length > 0
                ? Uri.UnescapeDataString(UrlUtils.Path(fileLink).Split('/')[^1])
                : "unknown";
        }
        return (name, size.Length > 0 ? size : null);
    }

    /// <summary>True when the page carries anything that looks like the site's download step.</summary>
    private static bool HasDownloadStep(IDocument doc)
        => doc.QuerySelector("a.downloadbtn, a.download__item, [data-quality], .downloads__links__list, .downloads__tabs, .tab__inner") is not null;

    /// <summary>
    /// Why the walk could not move on, said precisely. Measured 2026-12-12: the site's gateway page and its home page
    /// share one title, so a title cannot tell them apart; the anchor count and the button's target can. When the
    /// site re-serves the gateway instead of the file step, that is what this says, instead of "no next-step".
    /// </summary>
    private static (string Text, SiteFailureKind Kind) Reason(IDocument doc, string pageUrl, HashSet<string> visited, string why)
    {
        foreach (var a in doc.QuerySelectorAll("a[href]"))
        {
            if (!Discovery.ButtonLike(a)) continue;
            var href = Abs(pageUrl, a);
            if (visited.Contains(href) || href.Split('#')[0] == pageUrl)
                return ("the download button points back to a page already visited (" + Short(href) + "),"
                    + " so the site served the download step again instead of the file", SiteFailureKind.Refused);
        }
        if (!HasDownloadStep(doc))
            return ("the page carries no download step at all: no download button, no quality block, no server list", SiteFailureKind.Refused);
        var buttons = doc.QuerySelectorAll("a[href]")
            .Where(a => Discovery.ButtonLike(a))
            .Select(a => Short(Abs(pageUrl, a)))
            .Distinct()
            .Take(3)
            .ToList();
        var where = buttons.Count > 0 ? " (its buttons point at: " + string.Join(", ", buttons) + ")" : "";
        return (why + where, SiteFailureKind.MarkupChanged);
    }

    private static string Short(string url)
    {
        var host = UrlUtils.Host(url);
        if (host.Length == 0) return url.Length > 40 ? url[..40] : url;
        var path = Uri.UnescapeDataString(UrlUtils.Path(url));
        if (path.Length > 40) path = path[..40] + "…";
        return host + path;
    }

    private static string PageNote(IDocument doc, SiteResponse response)
    {
        var title = Regex.Replace(doc.Title ?? "", "\\s+", " ").Trim();
        if (title.Length > 60) title = title[..60];
        var body = Regex.Replace(Html.Collapse(doc.Body?.TextContent), "\\s+", " ").Trim();
        if (body.Length > 80) body = body[..80];
        var host = UrlUtils.Host(response.Url) is { Length: > 0 } h ? h : "?";
        return " [page: HTTP " + response.Status + ", " + host + ", " + doc.QuerySelectorAll("a[href]").Length + " links"
            + ", " + doc.QuerySelectorAll("a.downloadbtn").Length + " downloadbtn"
            + ", " + doc.QuerySelectorAll("a.download__item").Length + " download__item"
            + ", " + doc.QuerySelectorAll("[data-quality]").Length + " quality blocks"
            + (title.Length > 0 ? ", title \"" + title + "\"" : "")
            + (body.Length > 0 ? ", text \"" + body + "\"" : "") + "]";
    }

    /// <summary>
    /// One server's idle clock: it is reset by every step that lands, so it measures time since the last response
    /// rather than time on the server. A server that is slow but working keeps its place; only a stuck one is cut.
    /// </summary>
    public sealed class IdleBudget : IDisposable
    {
        private readonly CancellationTokenSource _cts;
        private readonly int _idleMs;
        private readonly Action<int, Action> _arm;

        /// <param name="arm">
        /// How the idle clock is started: given the window and what to do when it runs out. The real one is a timer on
        /// the clock. It is a parameter because a test that waits on a real clock measures the machine's mood, not the
        /// rule - the same test was green twice locally and red on a loaded runner at 512 ms.
        /// </param>
        public IdleBudget(CancellationToken ct, int idleMs, Action<int, Action>? arm = null)
        {
            _cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            _idleMs = idleMs;
            _arm = arm ?? DefaultArm;
            Touch();
        }

        private void DefaultArm(int window, Action cancel) => _cts.CancelAfter(window);

        public CancellationToken Token => _cts.Token;
        public bool IsSpent => _cts.IsCancellationRequested;

        /// <summary>A step landed: the server is alive, and the clock starts again.</summary>
        public void Touch() => _arm(_idleMs, () => { try { _cts.Cancel(); } catch (ObjectDisposedException) { } });

        public void Dispose() => _cts.Dispose();
    }

    /// <summary>
    /// True when an address is itself a file, not a page that links to one. This is the same extension test the page
    /// walk uses, applied to the address: an external server that answers its first stage with the file itself has
    /// given us the answer at that hop, and walking into it fetched the file's body and threw it away.
    /// </summary>
    public static bool IsFileAddress(string url)
    {
        var path = UrlUtils.Path(url);
        if (!Discovery.FileExt.IsMatch(path)) return false;
        // A file host's view page ends in the file's own name: /view/ABC123/Jinx.2026.1080p.mkv is a page about the
        // file, not the file. The extension test alone called that a file, and the engine would have downloaded the
        // page's HTML and called it a film. A view page is never a file, whatever its path ends with.
        foreach (var segment in path.Split('/', StringSplitOptions.RemoveEmptyEntries))
        {
            if (segment.Equals("view", StringComparison.OrdinalIgnoreCase)) return false;
            if (segment.Equals("file", StringComparison.OrdinalIgnoreCase)) return false;
        }
        return true;
    }

    /// <summary>
    /// True when the answer is the file itself and not a page: a media content type, never an HTML one. The path
    /// test alone cannot tell a direct link from a view page, so wherever the answer is in hand this is the test.
    /// </summary>
    public static bool IsFileAnswer(SiteResponse response)
    {
        var type = response.Headers.TryGetValue("content-type", out var v) ? v.ToLowerInvariant() : "";
        if (type.Contains("html", StringComparison.Ordinal)) return false;
        return type.StartsWith("video/", StringComparison.Ordinal)
            || type.StartsWith("audio/", StringComparison.Ordinal)
            || type.Contains("octet-stream", StringComparison.Ordinal)
            || type.Contains("application/zip", StringComparison.Ordinal)
            || type.Contains("application/x-", StringComparison.Ordinal);
    }

    /// <summary>The file an address names, named by its own last path segment and sized from the answer when the
    /// server stated a length. No request is made: this is only ever called with an address already in hand.</summary>
    private static FileInfo FileAt(string url, SiteResponse? response)
    {
        var name = Uri.UnescapeDataString(UrlUtils.Path(url).Split('/').LastOrDefault() ?? "");
        if (name.Length == 0) name = "unknown";
        var size = "Unknown";
        if (response is not null && response.Headers.TryGetValue("content-length", out var length)
            && long.TryParse(length, out var bytes) && bytes > 0)
            size = (bytes / (1024.0 * 1024.0)).ToString("0.00", System.Globalization.CultureInfo.InvariantCulture) + " MB";
        return new FileInfo(url.Replace(" ", "."), name, size);
    }

    /// <summary>
    /// How many times the link wrapper is asked inside one resolution, and the space between the asks.
    ///
    /// The wrapper is the one address measured to answer 200 with a single newline to this app while the same
    /// address from PowerShell answered 112,180 bytes, and nobody has shown that is a refusal rather than a flake.
    /// So it is asked again, with space between the asks, and every ask writes one line with its status, its body
    /// size and whether it carried a redirect - no address, no token. The budget is per resolution: the downloader's
    /// own three attempts are a separate thing, and a per-attempt retry here would multiply them.
    /// </summary>
    public const int HopAttempts = 3;

    private static readonly TimeSpan[] HopSpacing =
    {
        TimeSpan.FromMilliseconds(700),
        TimeSpan.FromMilliseconds(1600),
    };

    /// <summary>
    /// True when this answer is something a person could actually read as a page. A body of one newline is not: it
    /// is the exact answer this retry exists for, and a predicate that only asked "is the body empty" called it
    /// readable and stopped after one ask.
    /// </summary>
    private static bool IsReadableAnswer(SiteResponse r) =>
        r.Status is >= 200 and < 300 && r.Body.Trim().Length > 0 && Fetcher.UnreadableAnswer(r) is null;

    /// <summary>
    /// The wrapper hop, asked up to <see cref="HopAttempts"/> times. An answer with a redirect to follow, or a page
    /// with something in it, is the answer and ends the asking; a 200 with a newline in it is asked again.
    /// </summary>
    private async Task<(string? Next, SiteResponse Response)> HopWithRetriesAsync(string url, CancellationToken ct, IdleBudget? idle)
    {
        for (var attempt = 1; ; attempt++)
        {
            (string? Next, SiteResponse Response) hop;
            try
            {
                hop = await _fetch.HopAsync(url, ct).ConfigureAwait(false);
                idle?.Touch();
            }
            catch (SiteHttpException ex) when (!ex.IsFile)
            {
                Downseed.Engine.WireTrace.Line("hop attempt=" + attempt + " failed kind=" + ex.Kind
                                               + " of=" + HopAttempts);
                if (attempt >= HopAttempts) throw;
                await Task.Delay(HopSpacing[Math.Min(attempt - 1, HopSpacing.Length - 1)], ct).ConfigureAwait(false);
                continue;
            }
            var followed = hop.Next is { Length: > 0 };
            var readable = IsReadableAnswer(hop.Response);
            Downseed.Engine.WireTrace.Line("hop attempt=" + attempt + " status=" + hop.Response.Status
                                           + " len=" + hop.Response.Body.Length + " redirect=" + followed
                                           + " readable=" + readable + " of=" + HopAttempts);
            if (followed || readable || attempt >= HopAttempts) return hop;
            await Task.Delay(HopSpacing[Math.Min(attempt - 1, HopSpacing.Length - 1)], ct).ConfigureAwait(false);
        }
    }

    /// <summary>Walk the gateway pages (bounded) until the final file link. Null plus LastFailure otherwise.</summary>
    public async Task<FileInfo?> FollowGatewayAsync(string gatewayLink, string site, CancellationToken ct, IdleBudget? idle = null)
    {
        var visited = new HashSet<string>(StringComparer.Ordinal) { gatewayLink };
        var url = gatewayLink;

        for (var step = 1; step <= Discovery.MaxGatewaySteps; step++)
        {
            // The server handed back the file itself, not a page: that is the answer, and it costs no request.
            if (IsFileAddress(url)) return FileAt(url, null);
            SiteResponse response;
            try
            {
                response = await _fetch.GetAsync(url, follow: true, ct).ConfigureAwait(false);
                idle?.Touch();
            }
            catch (SiteHttpException ex) when (ex.IsFile)
            {
                // The answer was the file itself, so it could not be read as a page. That is the answer, not a
                // failure: the address is the thing we were walking towards.
                return FileAt(ex.Url, null);
            }
            var actual = response.Url.Length > 0 ? response.Url : url;
            // A redirect landed on the file. Before this the body was parsed as a page, nothing was found in it, and
            // the mirror was written off while the file's address sat in hand.
            // The answer is in hand here, so the content type decides: an address that ends in a media extension but
            // answers with HTML is a view page, and the walk continues into it instead of stopping on it.
            if (IsFileAddress(actual) && IsFileAnswer(response)) return FileAt(actual, response);
            if (IsHomePage(actual) && !IsHomePage(url))
            {
                // The gateway reads the wrapper's cookie. Without it the site answers with its home page, which has
                // no download button: the old sentence described that symptom and hid the cause.
                LastFailureKind = SiteFailureKind.Moved;
                LastFailure = "gateway step " + step + ": the site answered with its home page instead of the download step,"
                    + " so the link cookie the wrapper sets did not arrive (asked " + UrlUtils.Host(url)
                    + ", answered " + UrlUtils.Host(actual) + ")";
                return null;
            }
            if (PlaceholderPage.Matches(response.Body))
            {
                LastFailureKind = SiteFailureKind.Refused;
                LastFailure = "gateway step " + step + ": the host answered with its placeholder page (it expects a Referer or a browser visit); nothing was guessed";
                return null;
            }
            if (actual != url && !visited.Add(actual))
            {
                LastFailure = "gateway step " + step + ": redirect loop";
                return null;
            }
            visited.Add(actual);
            url = actual;

            var doc = Html.Parse(Htmlish(response) ? response.Body : "");
            LastFailurePage = response.Body;
            LastFailureUrl = actual;
            var (file, why) = FinalFileHref(doc, url);
            if (why.Length > 0)
            {
                LastFailureKind = SiteFailureKind.MarkupChanged;
                LastFailure = "gateway step " + step + ": " + why + PageNote(doc, response);
                return null;
            }
            if (file is not null)
            {
                var (name, size) = ExtractFileDetails(doc, file);
                return new FileInfo(file.Replace(" ", "."), name, size ?? "Unknown");
            }

            var (next, why2) = NextStepHref(doc, url, IsSite(url, site) ? site : UrlUtils.BaseUrl(url), visited);
            if (next is null)
            {
                var loose = LooseFileHref(doc, url, site);
                if (loose is not null && !why2.StartsWith("ambiguous", StringComparison.Ordinal))
                {
                    var (name, size) = ExtractFileDetails(doc, loose);
                    return new FileInfo(loose.Replace(" ", "."), name, size ?? "Unknown");
                }
                var (reason, reasonKind) = Reason(doc, url, visited, why2);
                LastFailureKind = reasonKind;
                LastFailure = "gateway step " + step + ": " + reason + PageNote(doc, response);
                return null;
            }
            visited.Add(next);
            url = next;
        }

        LastFailure = "gateway chain deeper than " + Discovery.MaxGatewaySteps + " steps";
        return null;
    }

    /// <summary>
    /// How much of a server tile's own text may become a server name. The fallback is the whole tile, so without a cap
    /// a tile carrying a paragraph would print that paragraph as a name in a row. A real name longer than this is cut,
    /// which is the smaller wrong. This is a safety valve, not a layout choice: do not tune it to fit a column.
    /// </summary>
    private const int MaxServerName = 60;

    /// <summary>The server's name as the page prints it: the tile's own heading, else the tile's own text.</summary>
    public static string ServerLabelOf(IElement anchor)
    {
        var heading = anchor.QuerySelector("h4");
        var text = Html.Collapse(heading?.TextContent ?? anchor.TextContent);
        if (text.Length > MaxServerName) text = text[..MaxServerName].Trim();
        return text;
    }

    /// <summary>
    /// The mirrors one quality page offers, in the order the resolver would try them: hosts that already worked
    /// first, then the page's own ranking hints, then page order. This is what a caller keeps, so that a link the
    /// engine proves dead can be replaced without reading the page again.
    /// </summary>
    public IReadOnlyList<MirrorLink> MirrorsFor(IReadOnlyList<Anchor> candidates, string quality, string qualityPageUrl)
    {
        return candidates
            .Select((anchor, index) => (anchor, index))
            // A host that already worked goes first, an unknown host next, and a host that answered with a check
            // for a person last: it is the one candidate that cannot yield a file, so every other server gets its
            // turn before it.
            .OrderBy(t => Rank(HostOf(t.anchor.Element, t.anchor.Href)))
            .ThenByDescending(t => Discovery.RankHintScore(t.anchor.Element))
            .ThenBy(t => t.index)
            .Take(Discovery.MaxMirrorsPerQuality)
            .Select(t => new MirrorLink(
                quality,
                ServerLabelOf(t.anchor.Element),
                HostOf(t.anchor.Element, t.anchor.Href),
                t.anchor.Href,
                qualityPageUrl)
            {
                // The candidate's own position, before the ordering above touched anything, and the page's total for
                // this quality, before the cap. A row that says "2 of 3" is describing the page, not our plan.
                PageIndex = t.index + 1,
                PageCount = candidates.Count,
            })
            .ToList();
    }

    /// <summary>
    /// Walk a quality's mirrors in order and keep the first that yields a file. Hosts the caller already tried are
    /// skipped, so this can be called again after a link is proved gone. Bounded: at most MaxMirrorsPerQuality
    /// candidates, each walked with the existing hop limits, and it always ends.
    /// </summary>
    public async Task<FileInfo?> TryMirrorsAsync(IReadOnlyList<MirrorLink> mirrors, string site, CancellationToken ct,
        IReadOnlyCollection<string>? skipHosts = null, int serverBudgetMs = Discovery.ServerBudgetMs, int walkBudgetMs = Discovery.WalkBudgetMs,
        IProgress<ScanServer>? progress = null)
    {
        var failed = new List<string>();
        var deadline = DateTime.UtcNow.AddMilliseconds(walkBudgetMs);
        LastManual = null;
        var manualCount = 0;
        LastFailureKind = SiteFailureKind.None;
        var kind = SiteFailureKind.None;
        var skipped = new HashSet<string>(skipHosts ?? Array.Empty<string>(), StringComparer.OrdinalIgnoreCase);
        var tried = 0;

        foreach (var mirror in mirrors)
        {
            if (skipped.Contains(mirror.ServerHost)) continue;
            // This host answered with a check meant for a person earlier in this scan. Asking it again cannot
            // produce a file, and the request would be one we are not allowed to use anyway: the address it gave
            // last time is the one to hand over, so it is counted as a gate and not as a server that failed.
            if (_gateVerdict.TryGetValue(mirror.ServerHost, out var knownGate))
            {
                LastManual ??= knownGate;
                manualCount++;
                failed.Add(Name(mirror) + ": needs the person (this host already answered with a check in this scan)");
                continue;
            }
            if (DateTime.UtcNow >= deadline)
            {
                failed.Add(Name(mirror) + ": not tried, the walk's own budget was spent");
                break;
            }
            tried++;
            var referer = UrlUtils.BaseUrl(mirror.QualityPageUrl) + "/";
            // The wrapper is anti-hotlink: asked with no Referer it answers 200 with a single newline and no redirect,
            // and the gateway it would have handed over is then unreachable. Measured on the runner 2026-12-20 22:36:
            // every mirror of a film's quality page answered 0x0A while the same site served its pages normally. The
            // Android app sets this same referer before it walks a quality's server links (scraper Scraper.kt:
            // http.setReferer("$base/")). This value has been computed here since the mirror patch and never applied.
            _http?.SetReferer(referer);
            var name = Name(mirror);
            LastFailurePage = "";
            LastFailureUrl = "";
            // Each server's walk starts from nothing said, so a sentence about the last one cannot be printed as
            // this one's answer.
            LastFailure = "";
            LastFailureKind = SiteFailureKind.None;
            SiteAnsweredNothing = false;

            // One place decides that a server is the person's to finish, whether the walk stopped at the hop or at
            // the page. A gate is never a download attempt and never a "no file here".
            bool NeedsThePerson()
            {
                if (!ManualGate.Matches(LastFailurePage, LastFailureUrl, site)) return false;
                LastManual ??= new ManualOffer(LastFailureUrl, mirror.ServerLabel, mirror.ServerHost,
                    "this server answers with a check meant for a person, so the file is not ours to fetch");
                // Remember the host, not just this walk: the other qualities on the same page point at the same
                // three hosts, and each of them would otherwise pay for the same answer again.
                _gateVerdict[mirror.ServerHost] = LastManual;
                manualCount++;
                failed.Add(name + ": needs the person");
                return true;
            }
            // One report per server, as its walk starts. A cancelled caller hears nothing more.
            ct.ThrowIfCancellationRequested();
            progress?.Report(new ScanServer(tried, mirrors.Count,
                mirror.ServerLabel.Length > 0 ? mirror.ServerLabel : mirror.ServerHost));
            // One server's own idle clock. It restarts at every response, so a slow server that is working keeps its
            // place and only a stuck one is abandoned for the next.
            using var budget = new IdleBudget(ct, serverBudgetMs, BudgetArmer);
            try
            {
                var (gateway, _) = await FindGatewayAsync(mirror.WrapperHref, site, budget.Token, budget).ConfigureAwait(false);
                if (gateway is null)
                {
                    if (NeedsThePerson()) continue;
                    // A hop that was cut by this server's own idle clock is not a missing gateway: the server went
                    // silent mid-walk. Saying "no gateway" there names the wrong cause and hides a server that was
                    // working until it stalled.
                    failed.Add(budget.IsSpent && !ct.IsCancellationRequested
                        ? name + ": stopped answering for " + (serverBudgetMs / 1000) + "s"
                        : LastFailure.Length > 0 ? name + ": " + LastFailure : name + ": no gateway");
                    if (kind == SiteFailureKind.None)
                        kind = LastFailureKind != SiteFailureKind.None ? LastFailureKind : SiteFailureKind.MarkupChanged;
                    continue;
                }
                var key = KeyFor(mirror.WrapperHref, gateway);
                if (key is not null) CarryCookie(gateway, key);
                var info = await FollowGatewayAsync(gateway, site, budget.Token, budget).ConfigureAwait(false);
                if (info is not null && info.DirectLink.Length > 0)
                {
                    _hostVerdict[mirror.ServerHost] = true;
                    return info with
                    {
                        ServerLabel = mirror.ServerLabel,
                        ServerHost = mirror.ServerHost,
                        PageIndex = mirror.PageIndex,
                        PageCount = mirror.PageCount,
                    };
                }
                if (NeedsThePerson()) continue;
                failed.Add(name + ": " + (LastFailure.Length > 0 ? LastFailure : "chain broke"));
                if (kind == SiteFailureKind.None && LastFailureKind != SiteFailureKind.None) kind = LastFailureKind;
            }
            catch (SiteHttpException ex) when (ex.Kind == SiteFailureKind.Refused)
            {
                throw;
            }
            catch (OperationCanceledException) when (budget.IsSpent && !ct.IsCancellationRequested)
            {
                // The server stopped answering: say so and let the next one start. A server that is merely slow has
                // already reset this clock with each step it landed.
                failed.Add(name + ": stopped answering for " + (serverBudgetMs / 1000) + "s");
                if (kind == SiteFailureKind.None) kind = SiteFailureKind.Timeout;
                continue;
            }
            catch (OperationCanceledException)
            {
                // A cancelled walk must stop here. Swallowing it would move on to the next mirror while the caller
                // believes it has been cancelled, which is a hang with a friendly face.
                throw;
            }
            catch (Exception ex)
            {
                failed.Add(name + ": " + (ex.Message.Length > 0 ? ex.Message : ex.GetType().Name));
            }
        }

        LastFailureKind = kind == SiteFailureKind.None ? SiteFailureKind.MarkupChanged : kind;
        if (tried == 0)
        {
            // Nothing was fetched because everything on offer was already settled. When what settled it was a
            // check meant for a person, "all of them were already tried" is the wrong sentence: nobody tried them,
            // and one of them is a page the person can open.
            LastFailure = LastManual is not null
                ? "no server we can download from (0 of " + mirrors.Count + " tried, "
                  + manualCount + " need the person): " + (failed.Count > 0 ? string.Join("; ", failed) : "no candidates")
                : "no mirror left to try: all " + mirrors.Count + " of them were already tried";
            return null;
        }
        // Say plainly what happened, and never claim a server was tried for one we cannot fetch from.
        var head = LastManual is not null
            ? "no server we can download from (" + tried + " of " + mirrors.Count + " tried, "
              + manualCount + " need the person): "
            : mirrors.Count > 1
                ? "every mirror tried (" + tried + " of " + mirrors.Count + "): "
                : "no server link produced a file; ";
        LastFailure = head + (failed.Count > 0 ? string.Join("; ", failed) : "no candidates");
        return null;
    }

    private static string Name(MirrorLink mirror)
        => mirror.ServerLabel.Length > 0 ? mirror.ServerLabel + " (" + mirror.ServerHost + ")" : mirror.ServerHost;

    /// <summary>Try one quality's server links in a discovered order; keep the first whose redirect chain returns a file.</summary>
    public async Task<FileInfo?> DownloadInfoAsync(IReadOnlyList<Anchor> candidates, string referer, string site, CancellationToken ct)
    {
        if (candidates.Count == 0)
        {
            LastFailure = "no candidates";
            LastFailureKind = SiteFailureKind.MarkupChanged;
            return null;
        }
        var quality = Discovery.QualityOf(candidates[0].Element);
        var plan = MirrorsFor(candidates, quality, site);
        return await TryMirrorsAsync(plan, site, ct).ConfigureAwait(false);
    }

    private bool HostVerdict(string host) => _hostVerdict.TryGetValue(host, out var ok) && ok;

    /// <summary>A host's place in the walk: 0 known good, 1 unknown, 2 known gate.</summary>
    private int Rank(string host)
    {
        if (_gateVerdict.ContainsKey(host)) return 2;
        return HostVerdict(host) ? 0 : 1;
    }

    private static string HostOf(IElement a, string href)
    {
        var destination = Discovery.DecodeWrapperDestination(href);
        return UrlUtils.Host(destination.Length > 0 ? destination : href) is { Length: > 0 } host ? host : "?";
    }
}
