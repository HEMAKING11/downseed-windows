namespace Downseed.Site;

/// <summary>
/// What a series load found, after the widening the shell used to do itself.
///
/// <see cref="SingleEpisode"/> is true when the address was one episode rather than a series: the page names the
/// episode it is on, so there is no list to choose from. <see cref="Notes"/> carries what the widening did, whether or
/// not it widened anything, because an Ok answer with an empty message is the shape of a failure nobody can see.
/// </summary>
public sealed record SeriesLoad(
    bool Ok,
    SeriesResult? Series,
    string Message,
    bool SingleEpisode,
    IReadOnlyList<string> Notes)
{
    public static SeriesLoad Fail(string message) => new(false, null, message, false, Array.Empty<string>());
}

/// <summary>One episode's page, after the batch has been through it. <see cref="Read"/> false means the page could
/// not be read on any attempt, which is a fact about the moment, not about the episode.</summary>
public sealed record EpisodeScan(EpisodeInfo Episode, IReadOnlyList<QualityLink> Links, bool Read, string Message)
{
    public bool HasLinks => Links.Count > 0;
}

/// <summary>A batch of episode scans, in the order the caller asked for them.</summary>
public sealed record EpisodeScanBatch(IReadOnlyList<EpisodeScan> Scans)
{
    /// <summary>The episodes whose page could not be read. The one sentence a batch has to say.</summary>
    public IReadOnlyList<EpisodeInfo> Unread => Scans.Where(s => !s.Read).Select(s => s.Episode).ToList();

    public bool AllRead => Scans.All(s => s.Read);

    public IReadOnlyList<QualityLink> LinksOf(string pageUrl) =>
        Scans.FirstOrDefault(s => string.Equals(s.Episode.Url, pageUrl, StringComparison.OrdinalIgnoreCase))?.Links
        ?? Array.Empty<QualityLink>();
}

/// <summary>
/// The app's one door to the site's pages: search, series, seasons, and the scans behind a download.
///
/// It exists so the policy lives here and not in a window. A search is one press and is not retried: a person who
/// sees a failure presses again, and a retry they did not ask for hides the site's answer. A batch of episode scans
/// is background work over many pages, so a page that blinks is asked again, and a page that fails every attempt is
/// reported rather than dropped.
///
/// The clients it takes are the caller's, not its own: the shell hands the same <see cref="ISiteClient"/> to the
/// engine as its link resolver, so disposing it here would pull the site out from under a running download.
/// </summary>
public interface ISiteWorkflow
{
    /// <summary>One tab of the site's search for one word.</summary>
    Task<SearchOutcome> SearchAsync(string word, string type = "", int page = 1, CancellationToken ct = default);

    /// <summary>
    /// The next page of the search just read, and only when that page said it may have one. Asking past the end is
    /// a request the site answers with 200 and no cards, so the guard belongs here rather than at every call site.
    /// </summary>
    Task<SearchOutcome> NextSearchPageAsync(SearchOutcome current, CancellationToken ct = default);

    /// <summary>A search address read as it stands: a link the person pasted, or a tab's own href.</summary>
    Task<SearchOutcome> ReadSearchAsync(string url, CancellationToken ct = default);

    /// <summary>
    /// A listing or feed page - films, series, a category, a category's later page - read into rows.
    /// <para>
    /// A page that answered comes back as a <see cref="BrowsePage"/>, empty rows included: a category with nothing on
    /// it is an answer, not a failure. A refusal, a challenge, a 404 or a page that is not a browse page at all is
    /// thrown as a <see cref="SiteHttpException"/> with the kind that says which, so the screen can tell "the site
    /// said no" from "there is nothing here".
    /// </para>
    /// </summary>
    Task<BrowsePage> ReadBrowseAsync(string url, CancellationToken ct = default);

    /// <summary>
    /// One row of a page re-asked with one of its own filter choices: the cards that choice returns, in the site's
    /// order. The choice and its term come from the page's own header, never from a list this app invented.
    /// </summary>
    Task<IReadOnlyList<SearchHit>> ReadFeedRowAsync(string pageUrl, FeedRowRequest row, CancellationToken ct = default);

    /// <summary>
    /// A series page, with every season it names and its episodes filled from the season request when the page itself
    /// shows none. Both widenings are improvements, never requirements: a page in hand is still the answer.
    /// </summary>
    Task<SeriesLoad> LoadSeriesAsync(string url, CancellationToken ct = default);

    /// <summary>One season's episodes, for a season the loaded series named.</summary>
    Task<SeasonOutcome> LoadSeasonAsync(SeriesResult series, SeasonInfo season, CancellationToken ct = default);

    /// <summary>One page to its quality links, one attempt. A press is the person's, and its failure is the answer.</summary>
    Task<ScanOutcome> ScanAsync(string url, CancellationToken ct = default);

    /// <summary>
    /// The links for a set of episodes, four pages in flight at a time, each page asked up to three times. Results
    /// come back in the order asked for; a page already read is not fetched again until
    /// <see cref="ForgetScannedPages"/> says so.
    /// </summary>
    Task<EpisodeScanBatch> ScanEpisodesAsync(IReadOnlyList<EpisodeInfo> episodes, IProgress<EpisodeScan>? progress = null, CancellationToken ct = default);

    /// <summary>Drop the remembered pages, for a refresh that must not trust what was read before.</summary>
    void ForgetScannedPages();
}

/// <summary>The one implementation. See <see cref="ISiteWorkflow"/> for what each method promises.</summary>
public sealed class SiteWorkflow : ISiteWorkflow
{
    /// <summary>
    /// At most four page scans in flight, however many episodes were asked for: thirty at once is a pattern a site is
    /// entitled to bounce, and the person is waiting on the first rows, not on the thirtieth.
    /// </summary>
    /// <summary>
    /// How many episode pages may be in flight at once, and it is one. Four was the old number, and four page reads at a
    /// time is what a fetcher looks like: the reviewer's rule is that the reader behaves like one person browsing - one
    /// session, one page at a time, a gap between them - and only the file download uses the connection count. A batch of
    /// thirty episodes now takes thirty page reads with a gap each rather than eight rounds of four.
    /// </summary>
    public const int ScanParallelism = 1;

    /// <summary>
    /// The gap between two page reads. Not a retry and not a backoff: the pause a person leaves between opening one page
    /// and the next. Half a second is a judgement, chosen to be visible in a trace without making a thirty-episode batch
    /// feel slow; it is one number and it is here to be changed.
    /// </summary>
    public const int PageGapMs = 500;

    private readonly ISiteClient _site;
    private readonly ISeriesClient _series;
    private readonly ISearchClient _search;
    private readonly TimeSpan[] _retryDelays;
    private readonly object _gate = new();
    private readonly Dictionary<string, IReadOnlyList<QualityLink>> _links = new(StringComparer.OrdinalIgnoreCase);

    /// <param name="retryDelays">
    /// How long to wait before each further attempt at a page that did not read. The number of delays is the number of
    /// extra attempts, so the default of two gives three tries. A test passes zeros to keep the policy and lose the
    /// waiting.
    /// </param>
    public SiteWorkflow(ISiteClient site, ISeriesClient series, ISearchClient search, TimeSpan[]? retryDelays = null)
    {
        _site = site;
        _series = series;
        _search = search;
        _retryDelays = retryDelays ?? new[] { TimeSpan.FromMilliseconds(700), TimeSpan.FromMilliseconds(1400) };
    }

    /// <summary>The three clients this app uses, wired the way the window wires them today.</summary>
    public static SiteWorkflow CreateDefault(string? userAgent = null) =>
        new(new SiteClient(userAgent), new SeriesClient(userAgent), new SearchClient(userAgent: userAgent));

    public Task<SearchOutcome> SearchAsync(string word, string type = "", int page = 1, CancellationToken ct = default) =>
        _search.SearchAsync(word, type, page, ct);

    public Task<SearchOutcome> NextSearchPageAsync(SearchOutcome current, CancellationToken ct = default)
    {
        if (current is null || !current.Ok || current.Result is null)
            return Task.FromResult(SearchOutcome.Fail("there is no page to continue from", SiteFailureKind.Unclassified));
        if (!current.Result.MayHaveMore)
            return Task.FromResult(SearchOutcome.Fail("the page said it is the last one", SiteFailureKind.Unclassified));
        return _search.NextPageAsync(current.Result, ct);
    }

    public Task<SearchOutcome> ReadSearchAsync(string url, CancellationToken ct = default) => _search.ReadAsync(url, ct);

    public async Task<BrowsePage> ReadBrowseAsync(string url, CancellationToken ct = default)
    {
        var fetched = await _search.FetchAsync(url, _retryDelays, ct).ConfigureAwait(false);
        if (!fetched.Ok)
            throw new SiteHttpException(fetched.Failure!.Message, fetched.Failure.Kind, url);
        var page = BrowseReader.Parse(fetched.Response!.Body, fetched.PageUrl);
        // A 200 with neither a heading nor a card is some other page - a maintenance page, a redirect home. An empty
        // listing still states its heading, and that one is a legitimate empty page.
        if (page.Rows.Count == 0 && page.Title.Length == 0)
            throw new SiteHttpException("the answer is not a browse page", SiteFailureKind.MarkupChanged, url);
        return page;
    }

    public async Task<IReadOnlyList<SearchHit>> ReadFeedRowAsync(string pageUrl, FeedRowRequest row, CancellationToken ct = default)
    {
        var html = await _search.PostFeedRowAsync(pageUrl, row, ct).ConfigureAwait(false);
        return FeedCards.Read(html, pageUrl);
    }

    public async Task<SeriesLoad> LoadSeriesAsync(string url, CancellationToken ct = default)
    {
        SeriesOutcome outcome;
        try
        {
            outcome = await _series.ScanSeriesAsync(url, ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            return SeriesLoad.Fail("the series page threw " + ex.GetType().Name);
        }

        if (!outcome.Ok || outcome.Result is null)
            return SeriesLoad.Fail(outcome.Message.Length > 0 ? outcome.Message : "the series page could not be read");

        var series = outcome.Result;
        if (series.IsEmpty) return SeriesLoad.Fail("the page named no seasons and no episodes");

        var notes = new List<string>();
        // A season page can name only the season it shows. The series page names them all, so it is read once and its
        // answer kept only when it is wider.
        if (series.Seasons.Count == 1 && series.SeasonSource == SeasonListSource.Named)
        {
            var wider = await _series.WithEverySeasonAsync(series, ct).ConfigureAwait(false);
            if (wider.Message.Length > 0) notes.Add("widen: " + wider.Message);
            if (wider.Ok && wider.Result is not null && wider.Result.Seasons.Count > series.Seasons.Count)
            {
                notes.Add("seasons " + series.Seasons.Count + " -> " + wider.Result.Seasons.Count);
                series = wider.Result;
            }
        }
        // The page's own list is not always the season's whole list, and on a season page it can be short. The season
        // request fills it, and its answer wins only when it carries more.
        if (series.ActiveEpisodeUrl.Length == 0 && series.Episodes.Count > 0)
        {
            var filled = await _series.WithEpisodesAsync(series, ct).ConfigureAwait(false);
            if (filled.Ok && filled.Result is not null && filled.Result.Episodes.Count > series.Episodes.Count)
            {
                notes.Add("episodes " + series.Episodes.Count + " -> " + filled.Result.Episodes.Count);
                series = filled.Result;
            }
        }

        return new SeriesLoad(true, series, "", series.ActiveEpisodeUrl.Length > 0, notes);
    }

    public Task<SeasonOutcome> LoadSeasonAsync(SeriesResult series, SeasonInfo season, CancellationToken ct = default) =>
        _series.LoadSeasonAsync(series, season, ct);

    public Task<ScanOutcome> ScanAsync(string url, CancellationToken ct = default) => _site.ScanAsync(url, ct);

    public async Task<EpisodeScanBatch> ScanEpisodesAsync(IReadOnlyList<EpisodeInfo> episodes, IProgress<EpisodeScan>? progress = null, CancellationToken ct = default)
    {
        var wanted = episodes ?? Array.Empty<EpisodeInfo>();
        var results = new EpisodeScan[wanted.Count];
        using var gate = new SemaphoreSlim(ScanParallelism);

        var work = new List<Task>(wanted.Count);
        for (var i = 0; i < wanted.Count; i++)
        {
            var index = i;
            var episode = wanted[i];
            // Started as a plain async call, not on Task.Run: each one runs inline until its first real await and
            // then gives the loop back, so the semaphore is what decides how many pages are in flight. Handing each
            // page to the thread pool instead made the thread count the limit, which is why a batch of thirty used to
            // look like it obeyed four while the pool was still growing.
            work.Add(ScanSlotAsync(index, episode, gate, results, progress, ct));
        }

        await Task.WhenAll(work).ConfigureAwait(false);
        return new EpisodeScanBatch(results);
    }

    private async Task ScanSlotAsync(int index, EpisodeInfo episode, SemaphoreSlim gate, EpisodeScan[] results,
        IProgress<EpisodeScan>? progress, CancellationToken ct)
    {
        await gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            results[index] = await ScanOneAsync(episode, ct).ConfigureAwait(false);
            // The gap is inside the gate, so it is a gap between page reads rather than a race between them.
            await Task.Delay(PageGapMs, ct).ConfigureAwait(false);
        }
        finally
        {
            gate.Release();
        }
        progress?.Report(results[index]);
    }

    /// <summary>One episode, with the retry the batch promises. A page that reads is remembered; a page that does not
    /// is not, because a refused or broken page is a moment and caching it would leave that episode unreadable for the
    /// rest of the session.</summary>
    private async Task<EpisodeScan> ScanOneAsync(EpisodeInfo episode, CancellationToken ct)
    {
        var url = episode.Url ?? "";
        if (Remembered(url) is { } known) return new EpisodeScan(episode, known, true, "");

        ScanOutcome scan;
        try
        {
            scan = await _site.ScanAsync(url, ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            scan = ScanOutcome.Fail("the page threw " + ex.GetType().Name, SiteFailureKind.Unclassified);
        }

        for (var attempt = 0; (!scan.Ok || scan.Result is null) && attempt < _retryDelays.Length; attempt++)
        {
            await Task.Delay(_retryDelays[attempt], ct).ConfigureAwait(false);
            try
            {
                scan = await _site.ScanAsync(url, ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                scan = ScanOutcome.Fail("the page threw " + ex.GetType().Name, SiteFailureKind.Unclassified);
            }
        }

        if (!scan.Ok || scan.Result is null)
        {
            var why = scan.Message.Length > 0 ? scan.Message : scan.Kind.ToString();
            return new EpisodeScan(episode, Array.Empty<QualityLink>(), false, why);
        }

        var links = scan.Result.Links;
        lock (_gate) _links[url] = links;
        return new EpisodeScan(episode, links, true, "");
    }

    private IReadOnlyList<QualityLink>? Remembered(string url)
    {
        if (url.Length == 0) return null;
        lock (_gate) return _links.TryGetValue(url, out var known) ? known : null;
    }

    public void ForgetScannedPages()
    {
        lock (_gate) _links.Clear();
    }
}
