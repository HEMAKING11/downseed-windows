using Downseed.Engine;

namespace Downseed.Site;

public interface ISiteClient : ILinkResolver
{
    Task<ScanOutcome> ScanAsync(string url, CancellationToken ct = default);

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

    public async Task<ScanOutcome> ScanAsync(string url, CancellationToken ct = default)
    {
        using var http = new SiteHttp(string.IsNullOrEmpty(_userAgent) ? DefaultUserAgent : _userAgent);
        var scraper = new Scraper(http);
        _last = scraper;
        var outcome = await scraper.ScanEpisodeAsync(url.Trim(), ct).ConfigureAwait(false);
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
    public async Task<string?> FreshLinkAsync(string pageUrl, string quality, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(pageUrl)) return null;
        var outcome = await ScanAsync(pageUrl, ct).ConfigureAwait(false);
        if (!outcome.Ok || outcome.Result is null) return null;
        var match = outcome.Result.Links.FirstOrDefault(l =>
            string.Equals(l.Quality, quality, StringComparison.OrdinalIgnoreCase)
            || string.Equals(Scraper.Label(l.Quality), quality, StringComparison.OrdinalIgnoreCase));
        return match?.DirectUrl;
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
