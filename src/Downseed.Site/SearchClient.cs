namespace Downseed.Site;

/// <summary>Search in, the site's own answer out. The same door shape as <see cref="ISeriesClient"/>.</summary>
public interface ISearchClient
{
    /// <summary>One tab of the search for one word. <paramref name="type"/> is the site's own tab value.</summary>
    Task<SearchOutcome> SearchAsync(string word, string type = "", int page = 1, CancellationToken ct = default);

    /// <summary>The next page of the same search, when the page said it may have more.</summary>
    Task<SearchOutcome> NextPageAsync(SearchResult page, CancellationToken ct = default);

    /// <summary>A search address read as it stands (a link the user pasted, a tab's own href).</summary>
    Task<SearchOutcome> ReadAsync(string url, CancellationToken ct = default);

    /// <summary>
    /// One page fetched under the site's own rules - the same user agent, the same referer, the same six checks and
    /// the same retry on a fault - for a reader that is not the search reader. It exists so a browse page cannot grow
    /// a second, quieter copy of the fetch.
    /// </summary>
    Task<PageFetch> FetchAsync(string url, TimeSpan[]? retryDelays = null, CancellationToken ct = default);

    /// <summary>
    /// One feed row re-asked with one of its own filter choices: the cards the site answers with, as the site sent
    /// them. The token the request needs is the page's own, so the page is read first and the row is asked with what
    /// that page carried - never with a stored token, which the site refuses.
    /// </summary>
    Task<string> PostFeedRowAsync(string pageUrl, FeedRowRequest row, CancellationToken ct = default);
}

/// <summary>
/// The app's door to the site's search. The reading lives in <see cref="SearchPage"/>; this only builds the
/// address and fetches it.
/// </summary>
public sealed class SearchClient : ISearchClient, IDisposable
{
    /// <summary>The site the app talks to. Search lives on the same host as every other page.</summary>
    // Main's decision 2026-12-20: the app reads arabseed.com, the address the Android app on his phone reads every
    // day. Measured on the runner the same day: the same reader got 5 rows and 10 cards from arabseed.com/main and
    // zero rows from m.myseed.tv, whose page no longer carries a single one of the markers the reader looks for.
    public const string DefaultSite = "https://arabseed.com";

    private readonly string _siteUrl;
    private readonly string _userAgent;

    public SearchClient(string? siteUrl = null, string? userAgent = null)
    {
        _siteUrl = string.IsNullOrWhiteSpace(siteUrl) ? DefaultSite : siteUrl.Trim().TrimEnd('/');
        _userAgent = userAgent ?? "";
    }

    public Task<SearchOutcome> SearchAsync(string word, string type = "", int page = 1, CancellationToken ct = default)
    {
        if (SearchPage.Clean(word).Length == 0)
            return Task.FromResult(SearchOutcome.Fail("empty search word", SiteFailureKind.Unclassified));
        return ReadAsync(SearchPage.UrlFor(_siteUrl, word, type, page), ct);
    }

    public Task<SearchOutcome> NextPageAsync(SearchResult page, CancellationToken ct = default)
    {
        if (page is null) return Task.FromResult(SearchOutcome.Fail("no page to continue", SiteFailureKind.Unclassified));
        return SearchAsync(page.Query, page.ActiveType, page.Page + 1, ct);
    }

    public async Task<string> PostFeedRowAsync(string pageUrl, FeedRowRequest row, CancellationToken ct = default)
    {
        using var http = new SiteHttp(string.IsNullOrEmpty(_userAgent) ? DefaultUserAgent : _userAgent);
        var fetched = await PageFetching.FetchAsync(http, pageUrl.Trim(), ct).ConfigureAwait(false);
        if (!fetched.Ok)
            throw new SiteHttpException(fetched.Failure!.Message, fetched.Failure.Kind, pageUrl);
        // The page's own origin, not the client's idea of the site: the site's script posts to the host it was served
        // from, and a POST to a different host is a different request to a server that checks.
        var origin = UrlUtils.BaseUrl(fetched.PageUrl);
        var answer = await FeedRows.FetchAsync(http, origin.Length > 0 ? origin : _siteUrl, fetched.PageUrl,
            fetched.Response!.Body, row, ct).ConfigureAwait(false);
        if (!answer.Ok)
            throw new SiteHttpException(answer.Note.Length > 0 ? answer.Note : "the row did not answer", SiteFailureKind.Unclassified, pageUrl);
        return answer.Html;
    }

    public async Task<PageFetch> FetchAsync(string url, TimeSpan[]? retryDelays = null, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(url)) return PageFetch.Fail("empty address", SiteFailureKind.Unclassified, false, 0, Array.Empty<string>());
        using var http = new SiteHttp(string.IsNullOrEmpty(_userAgent) ? DefaultUserAgent : _userAgent);
        http.SetReferer(UrlUtils.BaseUrl(_siteUrl) + "/");
        return await PageFetching.FetchAsync(http, url.Trim(), ct, retryDelays).ConfigureAwait(false);
    }

    public async Task<SearchOutcome> ReadAsync(string url, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(url)) return SearchOutcome.Fail("empty address", SiteFailureKind.Unclassified);
        using var http = new SiteHttp(string.IsNullOrEmpty(_userAgent) ? DefaultUserAgent : _userAgent);
        // The site's own pages are read with the site root as the referer; the search page needed nothing
        // extra in the browser, and this is what every other read in this layer sends.
        http.SetReferer(UrlUtils.BaseUrl(_siteUrl) + "/");
        return await SearchPage.ReadAsync(http, url.Trim(), ct).ConfigureAwait(false);
    }

    private const string DefaultUserAgent = "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/131.0.0.0 Safari/537.36";

    public void Dispose()
    {
    }
}
