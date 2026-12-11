namespace Downseed.Site;

/// <summary>A series page in, its seasons and episodes out. The same door shape as <see cref="ISiteClient"/>.</summary>
public interface ISeriesClient
{
    Task<SeriesOutcome> ScanSeriesAsync(string url, CancellationToken ct = default);
}

/// <summary>
/// The app's door to a series page. The reading lives in <see cref="SeriesPage"/>; this only fetches,
/// the way <see cref="SiteClient"/> does for one episode.
/// </summary>
public sealed class SeriesClient : ISeriesClient, IDisposable
{
    private readonly string _userAgent;

    public SeriesClient(string? userAgent = null) => _userAgent = userAgent ?? "";

    public async Task<SeriesOutcome> ScanSeriesAsync(string url, CancellationToken ct = default)
    {
        using var http = new SiteHttp(string.IsNullOrEmpty(_userAgent) ? DefaultUserAgent : _userAgent);
        return await SeriesPage.ReadAsync(http, url.Trim(), ct).ConfigureAwait(false);
    }

    private const string DefaultUserAgent = "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/131.0.0.0 Safari/537.36";

    public void Dispose()
    {
    }
}
