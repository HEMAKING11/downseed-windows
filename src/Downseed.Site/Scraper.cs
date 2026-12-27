using Downseed.Engine;
using System.Globalization;
using System.Text.RegularExpressions;

namespace Downseed.Site;

/// <summary>
/// One quality's resolved link.
/// <para>
/// <c>SizeBytes</c> is the size the page states, rounded, not a measurement. The page prints two decimals of a MiB, so
/// the value can sit up to about 5,242 bytes either side of the real length; on the one file we measured it happened
/// to land on the exact byte count, which is luck. Compare it as a band of about ±0.01%, never for equality: an
/// equality check fails a healthy download the moment the rounding falls the other way.
/// </para>
/// </summary>
public sealed record QualityLink(string Quality, string DirectUrl, string Referer, string SizeText, long SizeBytes)
{
    /// <summary>The server tile this link came from, as the page words it («سيرفر ماي سيد المباشر», «File-Up»).
    /// A row that moves to another mirror says which one it is on.</summary>
    public string ServerLabel { get; init; } = "";

    /// <summary>The host this link points at, which is what a caller reports back when the file turns out to be gone.</summary>
    public string ServerHost { get; init; } = "";

    /// <summary>The server's place in the list the page named for this quality, 1-based, and how many it named.
    /// Both 0 when the page gave no list to count.</summary>
    public int PageIndex { get; init; }

    public int PageCount { get; init; }

    /// <summary>
    /// Every server the page named for this quality, in the page's own order, with the one the engine resolved marked as
    /// the default and the rest carried as the manual path - each with its own address, which lands on that server's
    /// page for a person to finish. Kept on the quality because the person is choosing the quality and the server at the
    /// same moment: Hema, 2026-12-27, «تتحط بدائل تحت مسار عرب سيد، وكل واحد منها يتمشي يدوي عن طريق البراوزر». Before
    /// this the list stopped at the site layer and a person only met a manual address after a row had already failed.
    /// </summary>
    public IReadOnlyList<ServerOffer> Servers { get; init; } = Array.Empty<ServerOffer>();

}

/// <summary>
/// One server the page offered for a quality. <see cref="Url"/> is what a press hands the shell: for the default it is
/// the file's own address, so a link opener sees a file and starts it, and for the others it is the address that lands
/// on that server's page, which is the only thing a server behind a captcha or a countdown can be given.
/// </summary>
public sealed record ServerOffer(string Label, string Host, string Url, bool IsDefault, bool Manual);

public sealed record ScanResult(
    string Title,
    string Poster,
    string PageUrl,
    IReadOnlyList<QualityLink> Links,
    IReadOnlyList<string> Unresolved)
{
    /// <summary>
    /// Every mirror the page offered, for every quality, in the order the resolver would try them. Kept so a link
    /// the engine proves gone can be replaced by the next mirror without fetching the page again.
    /// </summary>
    public IReadOnlyList<MirrorLink> Mirrors { get; init; } = Array.Empty<MirrorLink>();
}

/// <summary>
/// The servers a quality carries, built from the page's own tile list. The default is the one the engine resolved, and
/// its address is the file's; every other tile keeps its wrapper address, because that is what a person opens when the
/// engine cannot take that server at all.
/// </summary>
internal static class ServerOffers
{
    public static IReadOnlyList<ServerOffer> Build(IReadOnlyList<MirrorLink> plan, FileInfo? chosen, string direct)
    {
        var offers = new List<ServerOffer>();
        var chosenLabel = chosen?.ServerLabel ?? "";
        foreach (var mirror in plan)
        {
            var isDefault = chosen is not null && chosenLabel.Length > 0
                            && string.Equals(mirror.ServerLabel, chosenLabel, StringComparison.OrdinalIgnoreCase);
            var url = isDefault && direct.Length > 0 ? direct : mirror.WrapperHref;
            if (url.Length == 0) continue;
            offers.Add(new ServerOffer(mirror.ServerLabel, mirror.ServerHost, url, isDefault, !isDefault));
        }
        if (offers.Count == 0 && chosen is not null && chosen.ServerLabel.Length > 0 && direct.Length > 0)
            offers.Add(new ServerOffer(chosen.ServerLabel, chosen.ServerHost, direct, true, false));
        return offers;
    }
}

public sealed record ScanOutcome(bool Ok, ScanResult? Result, string Message, SiteFailureKind Kind, bool Transient, bool Challenged = false)
{
    /// <summary>
    /// Whether asking the same page again can plausibly answer differently. A challenge, a moved page and a page the
    /// site no longer has are answers, not glitches: retrying them costs a request per episode and changes nothing.
    /// Measured 2026-12-15: a batch of eight episodes spent sixty-eight page requests because every episode was
    /// retried twice while the site was refusing automated access.
    /// </summary>
    public bool RetryHelps => Kind is SiteFailureKind.Timeout or SiteFailureKind.NoConnection;

    public static ScanOutcome Success(ScanResult result) => new(true, result, "", SiteFailureKind.None, false);
    public static ScanOutcome Fail(string message, SiteFailureKind kind, bool transient = false, bool challenged = false)
        => new(false, null, message, kind, transient, challenged);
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

    /// <summary>
    /// The walk's failure as one safe token: no address, no sentence. A public log cannot print
    /// <see cref="LastFailure"/> (it can name a host), and "refused" and "timeout" are different problems with the
    /// same sentence in front of the person.
    /// </summary>
    public string CauseToken() => LastFailureKind switch
    {
        SiteFailureKind.Refused => "refused",
        SiteFailureKind.Timeout => "timeout",
        SiteFailureKind.NoConnection => "no_connection",
        SiteFailureKind.NotFound => "not_found",
        SiteFailureKind.Moved => "moved",
        SiteFailureKind.MarkupChanged => "markup_changed",
        SiteFailureKind.Listing => "listing",
        SiteFailureKind.Unclassified => "unclassified",
        _ => "none",
    };

    /// <summary>What the last failure was, so a caller can tell "the site refused us" from "the mirrors ran out".</summary>
    public SiteFailureKind LastFailureKind => _gateway.LastFailureKind;

    /// <summary>The last page the gateway walk read and would not advance on, and its address, so a caller can save
    /// exactly the page instead of describing it.</summary>
    public string LastFailurePage => _gateway.LastFailurePage;

    /// <summary>The address of <see cref="LastFailurePage"/> after redirects.</summary>
    public string LastFailureUrl => _gateway.LastFailureUrl;

    public async Task<ScanOutcome> ScanEpisodeAsync(string startUrl, CancellationToken ct, IProgress<ScanServer>? progress = null, bool listOnly = false)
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
            if (Fetcher.LooksLikeChallenge(response)) return ScanOutcome.Fail("blocked by the site's anti-bot challenge", SiteFailureKind.Refused, challenged: true);
            if (response.Status == 404) return ScanOutcome.Fail("page not found (404)", SiteFailureKind.NotFound);
            if (response.Status != 200) return ScanOutcome.Fail("server returned status " + response.Status, KindOf(response.Status));

            var pageUrl = response.Url.Length > 0 ? response.Url : url;
            // A 301 to another host that lands on the page is just a moved site, and the scan carries on. A redirect
            // that lands on the site root instead of the page is a moved page, and says so: it is not a dead link.
            if (MovedToHome(url, pageUrl))
                return ScanOutcome.Fail("the page moved: " + UrlUtils.Host(url) + " answered with its home page instead of the page", SiteFailureKind.Moved);

            // An address that is itself the file is a download, not a page to read: this is the paste box, and it
            // used to answer "no link on the page looks like a download page" for a perfectly good file address.
            // An answer that was not a page at all says so instead of blaming the page's shape.
            if (Fetcher.ReadAsPage(response) is { } notPage)
            {
                if (notPage.File.Length > 0) return ScanOutcome.Success(DirectFile(notPage.File, response));
                return ScanOutcome.Fail(notPage.Why, SiteFailureKind.Unclassified);
            }

            var doc = Html.Parse(response.Body);
            _gateway.Observe(url, pageUrl);

            // A link that lands on a list of titles is not a film page, and reading one as a series is how a film
            // became eight episodes. The address says it before the markup does.
            if (Listing.LooksLikeListPage(doc, pageUrl))
                return ScanOutcome.Fail("the link landed on a list of titles, not on one film: " + pageUrl, SiteFailureKind.Listing);

            var downloadPage = _gateway.FindDownloadPage(doc, pageUrl);
            if (downloadPage.Url is null)
                return ScanOutcome.Fail("could not find the download page link: " + downloadPage.Why, SiteFailureKind.MarkupChanged);

            var qualityPage = downloadPage.Url;
            _http.SetReferer(UrlUtils.BaseUrl(pageUrl) + "/");
            // The door is the one page in the chain that is fetched for every film, and it used to be the one page
            // asked exactly once: a 429 ("slow down") or a 5xx ended the whole scan as a refusal, on the page most
            // likely to be busy. A busy edge answers the same request a moment later, so it gets the same short
            // waits the page reader gives a 5xx, and only a real answer ends the hop.
            SiteResponse qualityResponse;
            for (var attempt = 0; ; attempt++)
            {
                var wait = attempt < PageFetching.DefaultRetryDelays.Length;
                try
                {
                    qualityResponse = await _fetch.BoundedGetAsync(qualityPage, true, ct).ConfigureAwait(false);
                }
                catch (SiteHttpException ex) when (wait && ex.Kind is SiteFailureKind.Timeout or SiteFailureKind.NoConnection)
                {
                    await Task.Delay(PageFetching.DefaultRetryDelays[attempt], ct).ConfigureAwait(false);
                    continue;
                }
                if (wait && (qualityResponse.Status == 429 || qualityResponse.Status >= 500))
                {
                    await Task.Delay(PageFetching.DefaultRetryDelays[attempt], ct).ConfigureAwait(false);
                    continue;
                }
                break;
            }
            // A status that is not 200 has no page in it. Without this line the error body was parsed as if it were
            // the door, and a busy edge ended as "unsupported quality-page shape" - the site's markup blamed for the
            // site being busy. Measured 2026-12-21: a door answering 429 three times reported MarkupChanged.
            if (qualityResponse.Status != 200)
                return ScanOutcome.Fail("server returned status " + qualityResponse.Status, KindOf(qualityResponse.Status));
            if (qualityResponse.Truncated) return ScanOutcome.Fail("the quality page did not arrive whole", SiteFailureKind.MarkupChanged);
            if (Fetcher.LooksLikeChallenge(qualityResponse)) return ScanOutcome.Fail("blocked by the site's anti-bot challenge on the quality page", SiteFailureKind.Refused, challenged: true);

            // Same rule one page down: a quality page that answers with the file has answered.
            if (Fetcher.ReadAsPage(qualityResponse) is { } notQuality)
            {
                if (notQuality.File.Length > 0) return ScanOutcome.Success(DirectFile(notQuality.File, qualityResponse));
                return ScanOutcome.Fail(notQuality.Why, SiteFailureKind.Unclassified);
            }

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
            var mirrors = new List<MirrorLink>();
            _gateway.ResetHostVerdicts();
            _gateway.ResetGateVerdicts();

            // The marker is for the wait the person is in, which is the walk for the quality they will get. Every
            // quality is walked to build the list, so reporting all of them would restart the count once per
            // quality and mean nothing.
            var firstQuality = true;
            var sizes = listOnly ? Gateway.QualitySizes(qualityDoc) : null;
            foreach (var quality in qualities)
            {
                ct.ThrowIfCancellationRequested();
                var plan = _gateway.MirrorsFor(groups[quality], quality, qualityPage);
                mirrors.AddRange(plan);
                if (listOnly)
                {
                    // The page states the size in the block, so the list can show it without resolving anything. The
                    // mirrors are kept, which is what a later single-quality resolution walks.
                    var stated = sizes is not null && sizes.TryGetValue(quality, out var size) ? size : "";
                    links.Add(new QualityLink(Label(quality), "", referer, stated, ParseSizeBytes(stated))
                    {
                        Servers = ServerOffers.Build(plan, null, ""),
                    });
                    firstQuality = false;
                    continue;
                }
                var info = await _gateway.TryMirrorsAsync(plan, qualityPage, ct,
                    progress: firstQuality ? progress : null).ConfigureAwait(false);
                firstQuality = false;
                if (info is not null && info.DirectLink.Length > 0)
                {
                    links.Add(new QualityLink(Label(quality), info.DirectLink, referer, info.FileSize, ParseSizeBytes(info.FileSize))
                    {
                        ServerLabel = info.ServerLabel,
                        ServerHost = info.ServerHost,
                        Servers = ServerOffers.Build(plan, info, info.DirectLink),
                    });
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
            return ScanOutcome.Success(new ScanResult(title, poster, pageUrl, links, unresolved) { Mirrors = mirrors });
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (SiteHttpException ex)
        {
            return ScanOutcome.Fail(ex.Message, ex.Kind, transient: ex.Kind is SiteFailureKind.Timeout or SiteFailureKind.NoConnection, challenged: ex.Challenged);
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

    /// <summary>
    /// A direct file address as a scan result: one link and no page. The engine takes a row like this the way it
    /// takes a pasted link, which is what it is: nothing about the address came from a page.
    /// </summary>
    private static ScanResult DirectFile(string url, SiteResponse response)
    {
        var name = Uri.UnescapeDataString(UrlUtils.Path(url).Split('/').LastOrDefault() ?? "");
        if (name.Length == 0) name = "unknown";
        var sizeText = "";
        long sizeBytes = 0;
        if (response.Headers.TryGetValue("content-length", out var length) && long.TryParse(length, out var bytes) && bytes > 0)
        {
            sizeBytes = bytes;
            sizeText = (bytes / (1024.0 * 1024.0)).ToString("0.00", System.Globalization.CultureInfo.InvariantCulture) + " MB";
        }
        var title = name;
        var dot = title.LastIndexOf('.');
        if (dot > 0) title = title[..dot];
        return new ScanResult(title, "", "", new[] { new QualityLink("", url, "", sizeText, sizeBytes) }, Array.Empty<string>());
    }

    /// <summary>"1080" becomes "1080p"; anything else is shown as the page words it.</summary>
    /// <summary>
    /// The next mirror for a quality whose link a caller proved gone. Called after a gone-file answer only: a slow
    /// or failing transfer is the retry ladder's business, not the mirror's. Skips every host already tried, walks
    /// the rest in the page's own order, and ends when there is nothing left to try.
    /// </summary>
    public async Task<QualityLink?> NextMirrorAsync(ScanResult page, string quality, IReadOnlyCollection<string> triedHosts, CancellationToken ct)
    {
        if (page is null || page.Mirrors.Count == 0) return null;
        var wanted = Label(quality);
        var plan = page.Mirrors
            .Where(m => string.Equals(Label(m.Quality), wanted, StringComparison.OrdinalIgnoreCase)
                        || string.Equals(m.Quality, quality, StringComparison.OrdinalIgnoreCase))
            .ToList();
        if (plan.Count == 0) return null;

        var site = plan[0].QualityPageUrl;
        var info = await _gateway.TryMirrorsAsync(plan, site, ct, triedHosts).ConfigureAwait(false);
        if (info is null || info.DirectLink.Length == 0) return null;
        return new QualityLink(wanted, info.DirectLink, UrlUtils.BaseUrl(site) + "/", info.FileSize, ParseSizeBytes(info.FileSize))
        {
            ServerLabel = info.ServerLabel,
            ServerHost = info.ServerHost,
            PageIndex = info.PageIndex,
            PageCount = info.PageCount,
        };
    }

    /// <summary>
    /// The next mirror, reported in the engine's own terms. This is the one place the outcome is decided, so the
    /// answer to "did the site refuse us, or did the mirrors run out" cannot drift between callers.
    /// A site refusal comes back as <see cref="MirrorOutcome.PageUnreadable"/>; only cancellation is thrown.
    /// </summary>
    public async Task<MirrorResult> NextMirrorResultAsync(ScanResult page, string quality, IReadOnlyCollection<string> triedHosts, CancellationToken ct)
    {
        if (page is null) return MirrorResult.Unreadable("no page to read mirrors from");
        if (MirrorCount(page, quality) == 0)
            return MirrorResult.Exhausted("the page offered no mirror for " + Label(quality));

        QualityLink? link;
        try
        {
            link = await NextMirrorAsync(page, quality, triedHosts, ct).ConfigureAwait(false);
        }
        catch (SiteHttpException ex) when (ex.Kind == SiteFailureKind.Refused)
        {
            return MirrorResult.Unreadable(ex.Message);
        }
        catch (SiteHttpException ex) when (ex.Kind is SiteFailureKind.Timeout or SiteFailureKind.NoConnection)
        {
            return MirrorResult.Unreadable(ex.Message);
        }

        if (link is not null)
            return MirrorResult.Found(new MirrorOffer(link.DirectUrl, link.ServerHost, link.ServerLabel, link.SizeText, link.SizeBytes,
                Index: link.PageIndex, Count: link.PageCount));

        // No server we can fetch from, and at least one that is the person's to finish: that is its own answer, not
        // "every server was tried" and not a failure.
        if (_gateway.LastManual is { } manual)
            return MirrorResult.Manual(manual.Url, manual.ServerLabel, manual.Reason);

        var tried = MirrorCount(page, quality);
        return LastFailureKind is SiteFailureKind.Refused or SiteFailureKind.Timeout or SiteFailureKind.NoConnection
            ? _gateway.SiteAnsweredNothing
                ? MirrorResult.Silent(LastFailure.Length > 0 ? LastFailure : "the site answered the walk with nothing")
                : MirrorResult.Unreadable(LastFailure.Length > 0 ? LastFailure : "the site refused the mirror walk")
            : MirrorResult.Exhausted(LastFailure.Length > 0 ? LastFailure : "every mirror was tried") with { Tried = tried };
    }

    /// <summary>How many mirrors the page offered for a quality, and how many a caller has tried so far.</summary>
    /// <summary>
    /// Walk one quality's servers, from a scan already in hand, and stop at the first that yields a file. This is the
    /// single-quality path: the row that was given a quality asks for that quality, and the other two are never walked.
    /// </summary>
    public async Task<MirrorResult> ResolveQualityAsync(ScanResult page, string quality, CancellationToken ct)
    {
        if (page is null) return MirrorResult.Unreadable("no page to read");
        if (MirrorCount(page, quality) == 0)
            return MirrorResult.Exhausted("the page offered no mirror for " + Label(quality));
        return await NextMirrorResultAsync(page, quality, Array.Empty<string>(), ct).ConfigureAwait(false);
    }

    /// <summary>
    /// What one walk's ending means for the row, decided here so the answer is the same at every door into it and can
    /// be tested without a network. Three endings are three different sentences, and the difference matters: a page
    /// that lists no server for the quality is not a page whose servers were all tried, and neither of them is "the
    /// page carries no download link" - the page carries links, and the row must not say otherwise.
    /// </summary>
    public static LinkLookup LinkFrom(MirrorResult walked, ScanResult page, string quality, string cause = "")
    {
        if (MirrorCount(page, quality) == 0)
            return LinkLookup.QualityGone("the page lists no server for " + Label(quality));
        return walked.Outcome switch
        {
            MirrorOutcome.Found when walked.Offer is not null => LinkLookup.Found(walked.Offer.DirectUrl),
            MirrorOutcome.Exhausted => LinkLookup.MirrorsExhausted(walked.Message, MirrorCount(page, quality)),
            // A gate is neither a missing link nor an unreadable page: it is the answer, and it carries the address a
            // person would open. Reporting it as unreadable would send the row round the retry ladder for nothing.
            MirrorOutcome.NeedsThePerson => LinkLookup.Manual(walked.ManualUrl, walked.ManualLabel, walked.Message),
            _ => LinkLookup.Unreadable(walked.Message) with { SiteSilent = walked.SiteSilent, Cause = cause },
        };
    }

    public static int MirrorCount(ScanResult page, string quality)
    {
        if (page is null) return 0;
        var wanted = Label(quality);
        return page.Mirrors.Count(m => string.Equals(Label(m.Quality), wanted, StringComparison.OrdinalIgnoreCase));
    }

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
