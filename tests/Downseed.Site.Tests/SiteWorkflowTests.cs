using Downseed.Engine;
using Xunit;

namespace Downseed.Site.Tests;

/// <summary>
/// The workflow's promises, not the site's parsing: a page that blinks is asked again, a page that fails every
/// attempt is reported rather than dropped, a page already read is not fetched twice, no more than four pages are in
/// flight, and the order asked for is the order given back. The retry delays are zeros here, so the policy is under
/// test without the waiting.
/// </summary>
public class SiteWorkflowTests
{
    private static readonly TimeSpan[] NoWaiting = { TimeSpan.Zero, TimeSpan.Zero };

    private static EpisodeInfo Episode(int number, string url) => new(number, "الحلقة " + number, url, 0, "");

    private static ScanOutcome Reads(string url, string quality = "1080p") =>
        ScanOutcome.Success(new ScanResult("t", "", url,
            new[] { new QualityLink(quality, url + "?file=1", "", "1.2 GB", 1_288_490_188) },
            Array.Empty<string>()));

    private static ScanOutcome Broken(string why = "the page carries no download step") =>
        ScanOutcome.Fail(why, SiteFailureKind.MarkupChanged);

    [Fact]
    public async Task A_page_that_blinks_is_asked_again_and_then_read()
    {
        var site = new FakeSite();
        site.Script("e1", Broken(), Broken(), Reads("e1"));
        var flow = new SiteWorkflow(site, new FakeSeries(), new FakeSearch(), NoWaiting);

        var batch = await flow.ScanEpisodesAsync(new[] { Episode(1, "e1") });

        Assert.True(batch.Scans[0].Read, "the third attempt read the page and the batch should say so");
        Assert.Equal(3, site.Calls("e1"));
        Assert.Single(batch.Scans[0].Links);
    }

    [Fact]
    public async Task A_page_that_fails_every_attempt_is_reported_and_the_attempts_are_bounded()
    {
        var site = new FakeSite();
        site.Script("e1", Broken("refused"), Broken("refused"), Broken("refused"), Broken("refused"));
        var flow = new SiteWorkflow(site, new FakeSeries(), new FakeSearch(), NoWaiting);

        var batch = await flow.ScanEpisodesAsync(new[] { Episode(1, "e1") });

        Assert.False(batch.Scans[0].Read);
        Assert.Equal(3, site.Calls("e1"));
        Assert.Empty(batch.Scans[0].Links);
        Assert.Equal(new[] { 1 }, batch.Unread.Select(e => e.Number).ToArray());
        Assert.False(batch.AllRead);
        Assert.Contains("refused", batch.Scans[0].Message);
    }

    [Fact]
    public async Task A_page_read_once_is_not_fetched_again_in_the_same_session()
    {
        var site = new FakeSite();
        site.Script("e1", Reads("e1"), Reads("e1"), Reads("e1"));
        var flow = new SiteWorkflow(site, new FakeSeries(), new FakeSearch(), NoWaiting);

        await flow.ScanEpisodesAsync(new[] { Episode(1, "e1") });
        var second = await flow.ScanEpisodesAsync(new[] { Episode(1, "e1") });

        Assert.Equal(1, site.Calls("e1"));
        Assert.True(second.Scans[0].Read);
    }

    [Fact]
    public async Task A_failure_is_not_remembered_so_the_next_try_asks_the_site_again()
    {
        var site = new FakeSite();
        site.Script("e1", Broken(), Broken(), Broken(), Reads("e1"));
        var flow = new SiteWorkflow(site, new FakeSeries(), new FakeSearch(), NoWaiting);

        var first = await flow.ScanEpisodesAsync(new[] { Episode(1, "e1") });
        var second = await flow.ScanEpisodesAsync(new[] { Episode(1, "e1") });

        Assert.False(first.Scans[0].Read);
        Assert.True(second.Scans[0].Read, "a page that failed before must be asked again, not answered from memory");
        Assert.Equal(4, site.Calls("e1"));
    }

    [Fact]
    public async Task Pages_are_read_one_at_a_time()
    {
        var site = new FakeSite { Delay = TimeSpan.FromMilliseconds(40) };
        var episodes = Enumerable.Range(1, 12).Select(n => Episode(n, "e" + n)).ToArray();
        foreach (var e in episodes) site.Script(e.Url, Reads(e.Url));
        var flow = new SiteWorkflow(site, new FakeSeries(), new FakeSearch(), NoWaiting);

        await flow.ScanEpisodesAsync(episodes);

        // One, written out here rather than read from the constant: comparing the peak with the constant would pass
        // whatever the constant became, which is a test that cannot fail. This line said four until 17 Dec, when the
        // reviewer's rule made the reader behave like one person browsing - one session, one page at a time, a gap
        // between them - because four page reads at once is what a fetcher looks like and the site started challenging
        // us for it. Only the file download uses the connection count now.
        Assert.Equal(1, site.Peak);
        Assert.Equal(12, episodes.Length);
    }

    [Fact]
    public async Task The_batch_answers_in_the_order_it_was_asked()
    {
        var site = new FakeSite();
        for (var n = 1; n <= 6; n++) site.Script("e" + n, Reads("e" + n));
        var flow = new SiteWorkflow(site, new FakeSeries(), new FakeSearch(), NoWaiting);
        var asked = Enumerable.Range(1, 6).Select(n => Episode(n, "e" + n)).ToArray();

        var batch = await flow.ScanEpisodesAsync(asked);

        Assert.Equal(asked.Select(e => e.Number).ToArray(), batch.Scans.Select(s => s.Episode.Number).ToArray());
    }

    [Fact]
    public async Task A_cancelled_batch_stops_instead_of_finishing_the_rest()
    {
        var site = new FakeSite { Delay = TimeSpan.FromMilliseconds(30) };
        var episodes = Enumerable.Range(1, 12).Select(n => Episode(n, "e" + n)).ToArray();
        foreach (var e in episodes) site.Script(e.Url, Reads(e.Url));
        var flow = new SiteWorkflow(site, new FakeSeries(), new FakeSearch(), NoWaiting);
        using var cancel = new CancellationTokenSource();
        cancel.CancelAfter(TimeSpan.FromMilliseconds(5));

        // The cancel lands before any page can finish, so what is under test is only whether the batch stops at all:
        // a batch that swallowed it would return normally, and the dialog would sit there waiting for rows.
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => flow.ScanEpisodesAsync(episodes, null, cancel.Token));
    }

    [Fact]
    public async Task Progress_is_told_about_every_episode_exactly_once()
    {
        var site = new FakeSite();
        site.Script("e1", Reads("e1"));
        site.Script("e2", Broken());
        var seen = new List<int>();
        var flow = new SiteWorkflow(site, new FakeSeries(), new FakeSearch(), NoWaiting);

        await flow.ScanEpisodesAsync(new[] { Episode(1, "e1"), Episode(2, "e2") },
            new Progress<EpisodeScan>(s => { lock (seen) seen.Add(s.Episode.Number); }));

        // Progress<T> posts to the calling context; give it a moment to drain rather than assume it ran inline.
        for (var i = 0; i < 50 && seen.Count < 2; i++) await Task.Delay(10);
        Assert.Equal(new[] { 1, 2 }, seen.OrderBy(n => n).ToArray());
    }

    [Fact]
    public async Task The_next_search_page_is_not_asked_for_when_the_page_said_it_was_the_last()
    {
        var search = new FakeSearch();
        var flow = new SiteWorkflow(new FakeSite(), new FakeSeries(), search, NoWaiting);
        var last = SearchOutcome.Success(Page(page: 1, hits: 3));

        var next = await flow.NextSearchPageAsync(last);

        Assert.False(next.Ok);
        Assert.Equal(0, search.Calls);
    }

    [Fact]
    public async Task The_next_search_page_asks_for_the_one_after_it()
    {
        var search = new FakeSearch();
        var flow = new SiteWorkflow(new FakeSite(), new FakeSeries(), search, NoWaiting);
        var full = SearchOutcome.Success(Page(page: 2, hits: SearchPage.PageSize));

        await flow.NextSearchPageAsync(full);

        Assert.Equal(1, search.Calls);
        Assert.Equal(3, search.LastPage);
        Assert.Equal("الهيبة", search.LastWord);
    }

    [Fact]
    public async Task A_series_page_that_names_one_season_is_widened_and_says_so()
    {
        var series = new FakeSeries();
        var narrow = Result(seasons: 1, episodes: 3, source: SeasonListSource.Named);
        var wide = Result(seasons: 5, episodes: 3, source: SeasonListSource.Switcher);
        series.ScriptScan(SeriesOutcome.Success(narrow));
        series.ScriptWiden(new SeriesOutcome(true, wide, "widening read the series page", SiteFailureKind.None, false));
        var flow = new SiteWorkflow(new FakeSite(), series, new FakeSearch(), NoWaiting);

        var load = await flow.LoadSeriesAsync("https://example.test/selary/x/");

        Assert.True(load.Ok);
        Assert.Equal(5, load.Series!.Seasons.Count);
        Assert.Contains(load.Notes, n => n.Contains("widen:"));
        Assert.Contains(load.Notes, n => n.Contains("seasons 1 -> 5"));
    }

    [Fact]
    public async Task A_page_for_one_episode_says_it_is_one_episode()
    {
        var series = new FakeSeries();
        series.ScriptScan(SeriesOutcome.Success(Result(seasons: 1, episodes: 0, source: SeasonListSource.Switcher,
            activeEpisode: "https://example.test/episode/4/")));
        var flow = new SiteWorkflow(new FakeSite(), series, new FakeSearch(), NoWaiting);

        var load = await flow.LoadSeriesAsync("https://example.test/episode/4/");

        Assert.True(load.Ok);
        Assert.True(load.SingleEpisode);
    }

    [Fact]
    public async Task A_series_read_that_throws_is_a_failure_not_an_exception()
    {
        var series = new FakeSeries { ThrowOnScan = new HttpRequestException("the connection dropped") };
        var flow = new SiteWorkflow(new FakeSite(), series, new FakeSearch(), NoWaiting);

        var load = await flow.LoadSeriesAsync("https://example.test/selary/x/");

        Assert.False(load.Ok);
        Assert.Contains("HttpRequestException", load.Message);
    }

    [Fact]
    public async Task A_page_with_no_seasons_and_no_episodes_is_a_failure()
    {
        var series = new FakeSeries();
        series.ScriptScan(SeriesOutcome.Success(Result(seasons: 0, episodes: 0, source: SeasonListSource.None)));
        var flow = new SiteWorkflow(new FakeSite(), series, new FakeSearch(), NoWaiting);

        var load = await flow.LoadSeriesAsync("https://example.test/selary/x/");

        Assert.False(load.Ok);
        Assert.Contains("no seasons and no episodes", load.Message);
    }

    // ---- the shapes the fakes answer with -------------------------------------------------------------

    private static SearchResult Page(int page, int hits) =>
        new("الهيبة", "الهيبة", "https://example.test/search?q=x&page=" + page, page, "",
            new[] { new SearchTab("الكل", "", "https://example.test/search?q=x", true) },
            Enumerable.Range(1, hits)
                .Select(i => new SearchHit("نتيجة " + i, "https://example.test/p/" + i, "", SearchKind.Movie, "", ""))
                .ToList());

    private static SeriesResult Result(int seasons, int episodes, SeasonListSource source, string activeEpisode = "")
    {
        var seasonList = Enumerable.Range(1, seasons)
            .Select(i => new SeasonInfo(i - 1, i, "الموسم " + i, "https://example.test/season/" + i, "term-" + i, i == 1))
            .ToList();
        var episodeList = Enumerable.Range(1, episodes)
            .Select(i => new EpisodeInfo(i, "الحلقة " + i, "https://example.test/episode/" + i, 0, "الموسم الاول"))
            .ToList();
        return new SeriesResult("مسلسل", "مسلسل", "", "https://example.test/selary/x/", "https://example.test/selary/x/",
            "", "", activeEpisode, seasonList, episodeList, "token", source);
    }

    private sealed class FakeSite : ISiteClient
    {
        private readonly Dictionary<string, Queue<ScanOutcome>> _script = new(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, int> _calls = new(StringComparer.OrdinalIgnoreCase);
        private readonly object _gate = new();
        private int _live;

        public TimeSpan Delay { get; set; }
        public int Peak { get; private set; }
        public string LastFailurePage => "";
        public string LastFailureUrl => "";

        public void Script(string url, params ScanOutcome[] outcomes)
        {
            lock (_gate)
            {
                var queue = _script.TryGetValue(url, out var q) ? q : (_script[url] = new Queue<ScanOutcome>());
                foreach (var o in outcomes) queue.Enqueue(o);
            }
        }

        public int Calls(string url)
        {
            lock (_gate) return _calls.TryGetValue(url, out var n) ? n : 0;
        }

        public Task<LinkLookup> FreshLinkAsync(string pageUrl, string quality, CancellationToken ct) =>
            Task.FromResult(LinkLookup.NoLink("the workflow tests do not resolve fresh links"));

        public async Task<ScanOutcome> ScanAsync(string url, CancellationToken ct = default,
            IProgress<ScanServer>? progress = null, bool listOnly = false)
        {
            ScanOutcome answer;
            lock (_gate)
            {
                _calls[url] = (_calls.TryGetValue(url, out var n) ? n : 0) + 1;
                _live++;
                if (_live > Peak) Peak = _live;
                if (!_script.TryGetValue(url, out var queue) || queue.Count == 0)
                    answer = ScanOutcome.Fail("nothing scripted for " + url, SiteFailureKind.Unclassified);
                else answer = queue.Dequeue();
            }
            try
            {
                if (Delay > TimeSpan.Zero) await Task.Delay(Delay, ct);
                return answer;
            }
            finally
            {
                lock (_gate) _live--;
            }
        }
    }

    private sealed class FakeSeries : ISeriesClient
    {
        private SeriesOutcome _scan = SeriesOutcome.Fail("nothing scripted", SiteFailureKind.Unclassified);
        private SeriesOutcome? _widen;
        private SeriesOutcome? _fill;

        public Exception? ThrowOnScan { get; set; }

        public void ScriptScan(SeriesOutcome outcome) => _scan = outcome;
        public void ScriptWiden(SeriesOutcome outcome) => _widen = outcome;

        public Task<SeriesOutcome> ScanSeriesAsync(string url, CancellationToken ct = default, IProgress<ScanServer>? progress = null) =>
            ThrowOnScan is not null ? Task.FromException<SeriesOutcome>(ThrowOnScan) : Task.FromResult(_scan);

        public Task<SeasonOutcome> LoadSeasonAsync(SeriesResult series, SeasonInfo season, CancellationToken ct = default) =>
            Task.FromResult(SeasonOutcome.Fail(SeasonLoad.Network, "not scripted"));

        public Task<SeriesOutcome> WithEverySeasonAsync(SeriesResult series, CancellationToken ct = default) =>
            Task.FromResult(_widen ?? SeriesOutcome.Success(series));

        public Task<SeriesOutcome> WithEpisodesAsync(SeriesResult series, CancellationToken ct = default) =>
            Task.FromResult(_fill ?? SeriesOutcome.Success(series));
    }

    private sealed class FakeSearch : ISearchClient
    {
        public Task<string> PostFeedRowAsync(string pageUrl, FeedRowRequest row, CancellationToken ct = default) =>
            throw new NotSupportedException("these tests do not re-ask a feed row");

        private readonly object _gate = new();
        private int _calls;

        public int Calls { get { lock (_gate) return _calls; } }
        public int LastPage { get; private set; }
        public string LastWord { get; private set; } = "";

        public Task<SearchOutcome> SearchAsync(string word, string type = "", int page = 1, CancellationToken ct = default)
        {
            lock (_gate) { _calls++; LastPage = page; LastWord = word; }
            return Task.FromResult(SearchOutcome.Success(Page(page, 1)));
        }

        public Task<SearchOutcome> NextPageAsync(SearchResult page, CancellationToken ct = default) =>
            SearchAsync(page.Query, page.ActiveType, page.Page + 1, ct);

        public Task<SearchOutcome> ReadAsync(string url, CancellationToken ct = default)
        {
            lock (_gate) _calls++;
            return Task.FromResult(SearchOutcome.Success(Page(1, 1)));
        }

        /// <summary>What a browse read gets back. Null means "answer with the films fixture", which is what the
        /// browse tests want; a test that cares sets it.</summary>
        public Func<PageFetch>? BrowseAnswer { get; set; }

        public Task<PageFetch> FetchAsync(string url, TimeSpan[]? retryDelays = null, CancellationToken ct = default)
        {
            lock (_gate) _calls++;
            if (BrowseAnswer is { } make) return Task.FromResult(make());
            var body = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Fixtures", "movies-2026-12-14.html"));
            return Task.FromResult(new PageFetch(
                new SiteResponse(200, new Dictionary<string, string> { ["content-type"] = "text/html" }, url, body), url, null));
        }
    }
}
