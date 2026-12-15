namespace Downseed.Site;

/// <summary>A series page in, its seasons and episodes out. The same door shape as <see cref="ISiteClient"/>.</summary>
public interface ISeriesClient
{
    /// <summary>
    /// The series page in, its seasons and episodes out. <paramref name="progress"/> is told the steps this call
    /// takes, the same shape the single-page scan uses, so one sink can drive the screen for both doors.
    /// </summary>
    Task<SeriesOutcome> ScanSeriesAsync(string url, CancellationToken ct = default, IProgress<ScanServer>? progress = null);

    /// <summary>The episodes of a season the scanned page named, by that season's own id.</summary>
    Task<SeasonOutcome> LoadSeasonAsync(SeriesResult series, SeasonInfo season, CancellationToken ct = default);

    /// <summary>The series page's own season list when this page shows only the season it is on.</summary>
    Task<SeriesOutcome> WithEverySeasonAsync(SeriesResult series, CancellationToken ct = default);

    /// <summary>The page's episodes, filled from the season request when the page itself shows none.</summary>
    Task<SeriesOutcome> WithEpisodesAsync(SeriesResult series, CancellationToken ct = default);
}

/// <summary>
/// The app's door to a series page. The reading lives in <see cref="SeriesPage"/>; this only fetches,
/// the way <see cref="SiteClient"/> does for one episode.
/// </summary>
public sealed class SeriesClient : ISeriesClient, IDisposable
{
    private readonly string _userAgent;

    public SeriesClient(string? userAgent = null) => _userAgent = userAgent ?? "";

    public async Task<SeriesOutcome> ScanSeriesAsync(string url, CancellationToken ct = default, IProgress<ScanServer>? progress = null)
    {
        using var http = new SiteHttp(string.IsNullOrEmpty(_userAgent) ? DefaultUserAgent : _userAgent);
        return await SeriesPage.ReadAsync(http, url.Trim(), ct, progress).ConfigureAwait(false);
    }

    public async Task<SeasonOutcome> LoadSeasonAsync(SeriesResult series, SeasonInfo season, CancellationToken ct = default)
    {
        using var http = new SiteHttp(string.IsNullOrEmpty(_userAgent) ? DefaultUserAgent : _userAgent);
        return await SeriesPage.LoadSeasonAsync(http, series, season, ct).ConfigureAwait(false);
    }

    public async Task<SeriesOutcome> WithEverySeasonAsync(SeriesResult series, CancellationToken ct = default)
    {
        using var http = new SiteHttp(string.IsNullOrEmpty(_userAgent) ? DefaultUserAgent : _userAgent);
        return await SeriesPage.WithEverySeasonAsync(http, series, ct).ConfigureAwait(false);
    }

    public async Task<SeriesOutcome> WithEpisodesAsync(SeriesResult series, CancellationToken ct = default)
    {
        using var http = new SiteHttp(string.IsNullOrEmpty(_userAgent) ? DefaultUserAgent : _userAgent);
        return await SeriesPage.WithEpisodesAsync(http, series, ct).ConfigureAwait(false);
    }

    private const string DefaultUserAgent = "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/131.0.0.0 Safari/537.36";

    public void Dispose()
    {
    }
}
