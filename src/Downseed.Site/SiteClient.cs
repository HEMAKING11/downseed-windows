using Downseed.Engine;

namespace Downseed.Site;

/// <summary>
/// One server starting its walk, for a caller that wants to say what the wait is doing. <see cref="Index"/> is the
/// server's place in the plan the page listed, counting from one; <see cref="Count"/> is how many that plan has;
/// <see cref="Label"/> is the page's own name for the server, or its host when the page named none.
///
/// There is no stage number, deliberately. The walk stops when it finds a file link, so how many steps a server will
/// take is not knowable before it takes them, and a number guessed here would move while the person watched it.
/// </summary>
public readonly record struct ScanServer(int Index, int Count, string Label);

public interface ISiteClient : ILinkResolver
{
    /// <summary>
    /// One page in, its quality links out. <paramref name="progress"/> is told which server is being walked as each
    /// one starts; it is optional, and every existing caller behaves exactly as before when it is null.
    /// </summary>
    /// <param name="listOnly">
    /// List the page's qualities and their sizes without walking any server. Three requests instead of one walk per
    /// server per quality; the links come back with no address, and a caller that wants one asks for it by quality.
    /// </param>
    Task<ScanOutcome> ScanAsync(string url, CancellationToken ct = default, IProgress<ScanServer>? progress = null, bool listOnly = false);

    /// <summary>
    /// The page the last scan actually got, for diagnosis. Redacted before it is written anywhere public:
    /// the body and the final address can carry a token in a query string.
    /// </summary>
    string LastFailurePage { get; }
    string LastFailureUrl { get; }
}

/// <summary>
/// The app's single door to the site: one page in, quality links out, plus fresh links for the engine's retry ladder
/// and the page's other mirrors for a link the downloader proved gone.
/// </summary>
public sealed class SiteClient : ISiteClient, ILinkResolver, IMirrorSource, IDisposable
{
    /// <summary>How many scans are kept, so a mirror call does not re-fetch the page it just read.</summary>
    private const int CachedScans = 4;

    private readonly string _userAgent;
    private readonly object _gate = new();
    private readonly List<(string Key, ScanResult Page)> _scans = new();
    private Scraper? _last;

    public SiteClient(string? userAgent = null) => _userAgent = userAgent ?? "";

    public string LastFailurePage => _last?.LastFailurePage ?? "";
    public string LastFailureUrl => _last?.LastFailureUrl ?? "";

    public async Task<ScanOutcome> ScanAsync(string url, CancellationToken ct = default, IProgress<ScanServer>? progress = null, bool listOnly = false)
    {
        using var http = new SiteHttp(string.IsNullOrEmpty(_userAgent) ? DefaultUserAgent : _userAgent);
        var scraper = new Scraper(http);
        _last = scraper;
        var outcome = await scraper.ScanEpisodeAsync(url.Trim(), ct, progress, listOnly).ConfigureAwait(false);
        if (outcome.Ok && outcome.Result is not null) Remember(url, outcome.Result);
        return outcome;
    }

    /// <summary>
    /// The next mirror for a quality whose link the downloader proved gone. Reads the mirror list the scan already
    /// kept; only a page it has not seen is fetched. Never touches the diagnostic page fields, so two rows switching
    /// at once cannot overwrite the page a failed scan is about to save.
    /// </summary>
    public async Task<MirrorResult> NextMirrorAsync(string pageUrl, string quality, IReadOnlyCollection<string> triedHosts, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(pageUrl)) return MirrorResult.Unreadable("no page address");

        var page = Recalled(pageUrl);
        if (page is null)
        {
            var scan = await ScanAsync(pageUrl, cancellationToken).ConfigureAwait(false);
            if (!scan.Ok || scan.Result is null)
                return MirrorResult.Unreadable(scan.Message.Length > 0 ? scan.Message : "the page could not be read");
            page = scan.Result;
        }

        if (Scraper.MirrorCount(page, quality) == 0)
            return MirrorResult.Exhausted("the page offered no mirror for " + Scraper.Label(quality));

        using var http = new SiteHttp(string.IsNullOrEmpty(_userAgent) ? DefaultUserAgent : _userAgent);
        var scraper = new Scraper(http);
        // The outcome is decided in one place, on the scraper, so it cannot drift between this door and a test.
        return await scraper.NextMirrorResultAsync(page, quality, triedHosts, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Resolve the same quality again from the same page, for a link that expired.</summary>
    public async Task<LinkLookup> FreshLinkAsync(string pageUrl, string quality, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(pageUrl)) return LinkLookup.NoLink("no page address to read");
        // One quality is being asked for, so only that quality is walked. Listing the page costs three requests;
        // walking every quality costs a walk per server per quality, which is what made the first press slow.
        var page = Recalled(pageUrl);
        if (page is null)
        {
            var outcome = await ScanAsync(pageUrl, ct, null, listOnly: true).ConfigureAwait(false);
            if (!outcome.Ok || outcome.Result is null)
                return LinkLookup.Unreadable(outcome.Message.Length > 0 ? outcome.Message : "the page could not be read");
            page = outcome.Result;
        }

        using var http = new SiteHttp(string.IsNullOrEmpty(_userAgent) ? DefaultUserAgent : _userAgent);
        var scraper = new Scraper(http);
        var walked = await scraper.ResolveQualityAsync(page, quality, ct).ConfigureAwait(false);
        return walked.Outcome switch
        {
            MirrorOutcome.Found when walked.Offer is not null => LinkLookup.Found(walked.Offer.DirectUrl),
            MirrorOutcome.Exhausted => LinkLookup.NoLink(walked.Message),
            // A gate is neither a missing link nor an unreadable page: it is the answer, and it carries the address a
            // person would open. Reporting it as unreadable would send the row round the retry ladder for nothing.
            MirrorOutcome.NeedsThePerson => LinkLookup.Manual(walked.ManualUrl, walked.ManualLabel, walked.Message),
            _ => LinkLookup.Unreadable(walked.Message),
        };
    }

    private static string Key(string pageUrl) => (pageUrl ?? "").Split('#')[0].TrimEnd('/');

    private ScanResult? Recalled(string pageUrl)
    {
        var key = Key(pageUrl);
        lock (_gate)
        {
            foreach (var entry in _scans)
                if (entry.Key == key) return entry.Page;
            return null;
        }
    }

    private void Remember(string pageUrl, ScanResult page)
    {
        var key = Key(pageUrl);
        lock (_gate)
        {
            _scans.RemoveAll(e => e.Key == key);
            _scans.Add((key, page));
            while (_scans.Count > CachedScans) _scans.RemoveAt(0);
        }
    }

    private const string DefaultUserAgent = "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/131.0.0.0 Safari/537.36";

    public void Dispose()
    {
    }
}
