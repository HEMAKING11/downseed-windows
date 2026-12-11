using Downseed.Engine;

namespace Downseed.Site;

public interface ISiteClient : ILinkResolver
{
    Task<ScanOutcome> ScanAsync(string url, CancellationToken ct = default);
}

/// <summary>The app's single door to the site: one page in, quality links out, plus fresh links for the engine's retry ladder.</summary>
public sealed class SiteClient : ISiteClient, ILinkResolver, IDisposable
{
    private readonly string _userAgent;

    public SiteClient(string? userAgent = null) => _userAgent = userAgent ?? "";

    public async Task<ScanOutcome> ScanAsync(string url, CancellationToken ct = default)
    {
        using var http = new SiteHttp(string.IsNullOrEmpty(_userAgent) ? DefaultUserAgent : _userAgent);
        var scraper = new Scraper(http);
        return await scraper.ScanEpisodeAsync(url.Trim(), ct).ConfigureAwait(false);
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

    private const string DefaultUserAgent = "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/131.0.0.0 Safari/537.36";

    public void Dispose()
    {
    }
}
