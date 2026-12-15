#if DOWNSEED_SHOTS
using Downseed.Site;

namespace Downseed.App;

/// <summary>
/// The site's own saved page, read from disk, for a shot run only - never for a build that does not define
/// DOWNSEED_SHOTS.
///
/// Why it exists: a Windows runner cannot read the site (measured 2026-12-14: PowerShell gets 112,180 bytes and the
/// app gets nothing at all, with no connection reaching a local server on the same host name and no TLS complaint).
/// A screen that needs a page therefore has no way to be photographed. This answers the two browse questions from a
/// file the site itself produced, through the same reader, the same pane and the same view as production - so what a
/// frame shows is the real layout and the real reading, and what it cannot show is the transport.
///
/// Every frame it produces carries the Arabic line below, drawn into the picture, and every note it writes says
/// "source=disk". Nothing here is reachable from a menu, a route or a key: the only caller is the shots harness, and
/// without the flag this file does not compile into the app at all.
/// </summary>
internal sealed class SavedAnswerWorkflow : ISiteWorkflow
{
    /// <summary>Drawn on the frame itself, so a picture found on its own cannot be read as a live page.</summary>
    public const string Label = "صفحة محفوظة على الجهاز، مش من الموقع · البوسترات وهمية، مش بوسترات الموقع";

    private readonly ISiteWorkflow _real;
    private readonly string _dir;
    private readonly string[] _standIns;

    public SavedAnswerWorkflow(ISiteWorkflow real, string fixturesDir)
    {
        _real = real;
        _dir = fixturesDir;
        var posters = Path.Combine(fixturesDir, "posters");
        _standIns = Directory.Exists(posters)
            ? Directory.GetFiles(posters, "standin-*.jpg").OrderBy(f => f, StringComparer.Ordinal).ToArray()
            : Array.Empty<string>();
    }

    /// <summary>Where the answer for one address is on disk, and empty when this carries none.</summary>
    private string FileFor(string url)
    {
        var path = new Uri(url, UriKind.Absolute).AbsolutePath.Trim('/');
        var name = path.Length == 0 ? "main" : path.Replace('/', '-');
        foreach (var candidate in new[] { "feed-" + name + "-2026-12-14.html", name + "-2026-12-14.html" })
        {
            var full = Path.Combine(_dir, candidate);
            if (File.Exists(full)) return full;
        }
        return "";
    }

    public Task<BrowsePage> ReadBrowseAsync(string url, CancellationToken ct = default)
    {
        var file = FileFor(url);
        if (file.Length == 0) throw new SiteHttpException("no saved answer for this address", SiteFailureKind.NotFound, url);
        var page = BrowseReader.Parse(File.ReadAllText(file), url);
        return Task.FromResult(WithStandIns(page));
    }

    /// <summary>
    /// The site's art is not in the saved page - the addresses in it point at a site this machine cannot reach, and
    /// fetching them would be a live request from a run that is meant to make none. A card therefore draws a stand-in:
    /// generated art at the poster's own 2:3, deliberately busy and lit differently from card to card, some of them
    /// blown out at the bottom where the title band sits. A smooth plate would let a title band pass that a real poster
    /// would swallow, and the band is the thing these frames exist to judge. The stand-ins are named in
    /// <c>Fixtures/posters/README.md</c> and the frame carries the line that says so.
    /// </summary>
    private BrowsePage WithStandIns(BrowsePage page)
    {
        if (_standIns.Length == 0) return page;
        var rows = page.Rows
            .Select(r => r with { Cards = r.Cards.Select(c => c with { Poster = StandInFor(c.Title) }).ToArray() })
            .ToArray();
        return page with { Rows = rows };
    }

    private IReadOnlyList<SearchHit> WithStandIns(IReadOnlyList<SearchHit> hits) =>
        _standIns.Length == 0 ? hits : hits.Select(h => h with { Poster = StandInFor(h.Title) }).ToArray();

    /// <summary>The stand-in a title gets, chosen by the title so a card keeps the same picture between frames.</summary>
    private string StandInFor(string title)
    {
        var sum = 0;
        foreach (var ch in title) sum = (sum * 31 + ch) & 0x7fffffff;
        return _standIns[sum % _standIns.Length];
    }

    public Task<IReadOnlyList<SearchHit>> ReadFeedRowAsync(string pageUrl, FeedRowRequest row, CancellationToken ct = default)
    {
        // The row's own answer, saved from the site's own POST: the JSON it returned for that list. The choice's own
        // key decides which answer, exactly as it decides on the live site - pressing «الاعلي تقييما IMDb» and
        // pressing the default must not draw the same films, or a frame cannot show that the press did anything.
        // The key alone is not enough to name the answer: the episodes row carries a «rating__imdb» choice too, and
        // answering it with the films list would put films in an episodes row - a frame that looks like a bug and is
        // only a harness shortcut. The endpoint decides which row is being asked, then the key decides which answer.
        var filmsRow = row.Endpoint == Downseed.Site.FeedRows.FilmsEndpoint;
        var name = (filmsRow, row.Key, row.Type) switch
        {
            (true, "rating__imdb", _) => "filter__posts-films-rating__imdb-2026-12-14.json",
            (_, _, "episodes") => "ajax-episodes-2026-12-14.json",
            (_, _, "series") => "ajax-series-2026-12-14.json",
            _ => "filter__posts-films-default-2026-12-14.json",
        };
        var file = Path.Combine(_dir, name);
        if (!File.Exists(file)) throw new SiteHttpException("no saved answer for this row", SiteFailureKind.NotFound, pageUrl);
        // The site answers a row with JSON whose `html` is the cards, so the saved answer is read the same way the
        // live one is: take that field, then read the cards out of it with the one reader.
        using var doc = System.Text.Json.JsonDocument.Parse(File.ReadAllText(file));
        var html = doc.RootElement.TryGetProperty("html", out var field) ? field.GetString() ?? "" : "";
        return Task.FromResult(WithStandIns(FeedCards.Read(html, pageUrl)));
    }

    public Task<SearchOutcome> SearchAsync(string word, string type = "", int page = 1, CancellationToken ct = default) =>
        _real.SearchAsync(word, type, page, ct);

    public Task<SearchOutcome> NextSearchPageAsync(SearchOutcome current, CancellationToken ct = default) =>
        _real.NextSearchPageAsync(current, ct);

    public Task<SearchOutcome> ReadSearchAsync(string url, CancellationToken ct = default) => _real.ReadSearchAsync(url, ct);

    public Task<SeriesLoad> LoadSeriesAsync(string url, CancellationToken ct = default) => _real.LoadSeriesAsync(url, ct);

    public Task<SeasonOutcome> LoadSeasonAsync(SeriesResult series, SeasonInfo season, CancellationToken ct = default) =>
        _real.LoadSeasonAsync(series, season, ct);

    public Task<ScanOutcome> ScanAsync(string url, CancellationToken ct = default) => _real.ScanAsync(url, ct);

    public Task<EpisodeScanBatch> ScanEpisodesAsync(IReadOnlyList<EpisodeInfo> episodes, IProgress<EpisodeScan>? progress = null,
        CancellationToken ct = default) => _real.ScanEpisodesAsync(episodes, progress, ct);

    public void ForgetScannedPages() => _real.ForgetScannedPages();
}
#endif
