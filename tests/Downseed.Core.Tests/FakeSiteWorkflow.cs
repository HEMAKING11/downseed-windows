using Downseed.Site;

namespace Downseed.Core.Tests;

/// <summary>
/// The site's four doors behind one fake, so a pane test can say exactly what the site does: answer, refuse, throw,
/// or answer slowly enough that a second press overtakes it.
/// </summary>
internal sealed class FakeSiteWorkflow : ISiteWorkflow
{
    public Func<string, string, int, CancellationToken, Task<SearchOutcome>> OnSearch { get; set; } =
        (_, _, page, _) => Task.FromResult(SearchOutcome.Success(Page(page, 0)));

    public Func<SearchOutcome, CancellationToken, Task<SearchOutcome>> OnNext { get; set; } =
        (current, _) => Task.FromResult(SearchOutcome.Success(Page((current.Result?.Page ?? 1) + 1, 0)));

    public Func<string, CancellationToken, Task<SearchOutcome>> OnRead { get; set; } =
        (_, _) => Task.FromResult(SearchOutcome.Success(Page(1, 0)));

    public int SearchCalls { get; private set; }
    public int NextCalls { get; private set; }
    public int ReadCalls { get; private set; }
    public string LastWord { get; private set; } = "";
    public string LastType { get; private set; } = "";
    public CancellationToken LastToken { get; private set; }

    public Task<SearchOutcome> SearchAsync(string word, string type = "", int page = 1, CancellationToken ct = default)
    {
        SearchCalls++;
        LastWord = word;
        LastType = type;
        LastToken = ct;
        return OnSearch(word, type, page, ct);
    }

    public Task<SearchOutcome> NextSearchPageAsync(SearchOutcome current, CancellationToken ct = default)
    {
        NextCalls++;
        return OnNext(current, ct);
    }

    /// <summary>What a browse read answers. The default is one row of one card, so a pane test that does not care
    /// about rows still gets a page instead of an exception.</summary>
    public Func<string, CancellationToken, Task<BrowsePage>> OnBrowse { get; set; } = (url, _) =>
        Task.FromResult(new BrowsePage(url, BrowseKind.Category, "قسم", 1, "",
            new[]
            {
                new BrowseRow("قسم", "",
                    new[] { new SearchHit("فيلم", url + "film/", "", SearchKind.Movie, "قسم", "WEB-DL") }),
            }, PagingKind.None));

    public int BrowseCalls { get; private set; }

    public Task<BrowsePage> ReadBrowseAsync(string url, CancellationToken ct = default)
    {
        BrowseCalls++;
        LastToken = ct;
        return OnBrowse(url, ct);
    }

    /// <summary>The row a filter click re-asks, and what it answered. Set by a test that needs one.</summary>
    public Func<string, FeedRowRequest, Task<IReadOnlyList<SearchHit>>> OnFeedRow { get; set; } =
        (_, _) => Task.FromResult<IReadOnlyList<SearchHit>>(Array.Empty<SearchHit>());

    public FeedRowRequest? LastFeedRequest { get; private set; }

    public Task<IReadOnlyList<SearchHit>> ReadFeedRowAsync(string pageUrl, FeedRowRequest row, CancellationToken ct = default)
    {
        LastFeedRequest = row;
        return OnFeedRow(pageUrl, row);
    }

    public Task<SearchOutcome> ReadSearchAsync(string url, CancellationToken ct = default)
    {
        ReadCalls++;
        LastWord = url;
        LastToken = ct;
        return OnRead(url, ct);
    }

    public Task<SeriesLoad> LoadSeriesAsync(string url, CancellationToken ct = default) =>
        throw new NotSupportedException("the pane tests do not read series");

    public Task<SeasonOutcome> LoadSeasonAsync(SeriesResult series, SeasonInfo season, CancellationToken ct = default) =>
        throw new NotSupportedException("the pane tests do not read seasons");

    public Task<ScanOutcome> ScanAsync(string url, CancellationToken ct = default) =>
        throw new NotSupportedException("the pane tests do not scan pages");

    public Task<EpisodeScanBatch> ScanEpisodesAsync(IReadOnlyList<EpisodeInfo> episodes, IProgress<EpisodeScan>? progress = null,
        CancellationToken ct = default) =>
        throw new NotSupportedException("the pane tests do not scan pages");

    public void ForgetScannedPages()
    {
    }

    /// <summary>A page of results: <paramref name="hits"/> cards, one tab, and a "more" flag the caller decides.</summary>
    public static SearchResult Page(int page, int hits, bool more = false, string type = "") =>
        new("الهيبة", "نتايج «الهيبة»", "https://example.test/search?q=x&page=" + page, page, type,
            new[] { new SearchTab("الكل", "", "https://example.test/search?q=x", type.Length == 0) },
            Enumerable.Range(1, hits)
                .Select(i => new SearchHit("نتيجة " + i, "https://example.test/p/" + i, "", SearchKind.Movie, "أفلام", "1080p"))
                .ToList())
        {
            // MayHaveMore is computed from the hit count, so a test that wants a next page asks for a full one.
        };

    public static SearchOutcome Found(int page, int hits, bool more) =>
        SearchOutcome.Success(new SearchResult("الهيبة", "نتايج", "https://example.test/search?q=x&page=" + page, page, "",
            new[] { new SearchTab("الكل", "", "https://example.test/search?q=x", true) },
            Enumerable.Range(1, more ? SearchPage.PageSize : hits)
                .Select(i => new SearchHit("نتيجة " + i, "https://example.test/p/" + i, "", SearchKind.Movie, "أفلام", "1080p"))
                .ToList()));

    public static SearchOutcome Empty() => SearchOutcome.Success(Page(1, 0));
}
