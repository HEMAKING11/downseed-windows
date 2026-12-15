using Downseed.Site;
using Xunit;

namespace Downseed.Site.Tests;

/// <summary>
/// The shapes the series screen has to survive that the first capture did not show: a page whose season
/// list is only the season it is on, a page whose episode rows arrive in a different shape, a page whose
/// rows are only reachable through the season request, and rows that point at another host.
///
/// Measured on the live site 2026-12-12 across fourteen series pages: the site's own `ul.episodes__list`
/// was there every time, and every episode address was on the page's own host. So the different-shape and
/// foreign-host pages here are synthetic, and say so; the season-source cases are real captures.
/// </summary>
public class SeriesHardeningTests
{
    private static string Fixture(string name)
        => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Fixtures", name));

    private static SeriesResult Read(string fixture, string url) => SeriesPage.Parse(Fixture(fixture), url);

    // ---- where the season list came from ---------------------------------------------------

    [Fact]
    public void A_page_whose_switcher_lists_every_season_reports_the_site_list()
    {
        var series = Read("series-root-alhayba-2026-12-12.html",
            "https://m.myseed.tv/selary/%d9%85%d8%b3%d9%84%d8%b3%d9%84-%d8%a7%d9%84%d9%87%d9%8a%d8%a8%d8%a9/");

        Assert.Equal(SeasonListSource.Switcher, series.SeasonSource);
        Assert.Equal(5, series.Seasons.Count);
    }

    [Fact]
    public void A_season_page_the_site_names_only_once_is_reported_as_a_named_list_and_not_as_complete()
    {
        // The live season page of a show whose seasons the site does not group: the switcher is empty and
        // the page names one season. The screen must not present that as the whole show.
        var series = Read("series-season-bayt-baba-s1-2026-12-12.html",
            "https://m.myseed.tv/selary/%d9%85%d8%b3%d9%84%d8%b3%d9%84-%d8%a8%d9%8a%d8%aa-%d8%a8%d8%a7%d8%a8%d8%a7-%d8%a7%d9%84%d9%85%d9%88%d8%b3%d9%85-%d8%a7%d9%84%d8%a7%d9%88%d9%84/");

        Assert.Equal(SeasonListSource.Named, series.SeasonSource);
        var season = Assert.Single(series.Seasons);
        Assert.Equal("الموسم الاول", season.Name);
        Assert.Equal("", season.Term);
    }

    [Fact]
    public void A_page_that_names_no_season_at_all_reports_none()
    {
        var series = Read("series-empty-2026-12-12.html", "https://m.myseed.tv/selary/new/");

        Assert.Equal(SeasonListSource.None, series.SeasonSource);
        Assert.Empty(series.Seasons);
        Assert.True(series.IsEmpty);
    }

    // ---- a different episode-row shape ------------------------------------------------------

    [Fact]
    public void Episodes_are_read_when_the_site_changes_its_list_class()
    {
        var series = Read("series-other-list-shape.html", "https://m.myseed.tv/selary/show-x/");

        Assert.Equal(4, series.Episodes.Count);
        Assert.Equal(new[] { 1, 2, 3, 4 }, series.Episodes.Select(e => e.Number));
        Assert.Equal("https://m.myseed.tv/show-x-ep-1/", series.Episodes[0].Url);
    }

    [Fact]
    public void Two_episode_like_rows_are_not_a_list_and_are_not_guessed_into_one()
    {
        var series = Read("series-too-few-rows.html", "https://m.myseed.tv/selary/show-y/");

        Assert.Empty(series.Episodes);
    }

    [Fact]
    public void A_recommendation_strip_is_never_read_as_the_episode_list()
    {
        var series = Read("series-related-strip.html", "https://m.myseed.tv/selary/show-z/");

        Assert.Empty(series.Episodes);
    }

    // ---- rows on another host ---------------------------------------------------------------

    [Fact]
    public void Episode_links_on_another_host_are_kept_absolute_and_not_rewritten()
    {
        var series = Read("series-foreign-host-rows.html", "https://m.myseed.tv/selary/show-host/");

        Assert.Equal(3, series.Episodes.Count);
        Assert.Equal("https://arabseed.com/حلقة-1/", series.Episodes[0].Url);
        Assert.Equal("https://cdn.example.tv/show/ep-2/", series.Episodes[1].Url);
        Assert.Equal("https://m.myseed.tv/show-own-ep-3/", series.Episodes[2].Url);
        Assert.Equal(new[] { 1, 2, 3 }, series.Episodes.Select(e => e.Number));
    }

    // ---- rows only the season request can give ----------------------------------------------

    [Fact]
    public void A_page_with_no_episode_rows_is_filled_from_the_season_request()
    {
        var series = Read("series-empty-list-with-term.html", "https://m.myseed.tv/selary/مسلسل-فاضي-المواسم-الاول/");
        Assert.Empty(series.Episodes);
        var season = Assert.Single(series.Seasons);
        Assert.Equal("187797", season.Term);
        Assert.NotEmpty(series.CsrfToken);

        var answer = Fixture("season-post-alhayba-s1-2026-12-12.json");
        var http = new RecordingHttp((url, body) => RecordingHttp.Json(url, answer));

        var outcome = SeriesPage.WithEpisodesAsync(http, series, CancellationToken.None).GetAwaiter().GetResult();

        Assert.True(outcome.Ok, outcome.Message);
        Assert.Equal(30, outcome.Result!.Episodes.Count);
        Assert.Single(http.Posts);
    }

    [Fact]
    public void A_page_whose_season_has_no_id_is_never_asked_about()
    {
        // The live season page of a show the site does not group: it names its season but gives no id, so
        // there is nothing to ask about and the page's own rows are all anyone has.
        var series = Read("series-season-bayt-baba-s1-2026-12-12.html",
            "https://m.myseed.tv/selary/%d9%85%d8%b3%d9%84%d8%b3%d9%84-%d8%a8%d9%8a%d8%aa-%d8%a8%d8%a7%d8%a8%d8%a7-%d8%a7%d9%84%d9%85%d9%88%d8%b3%d9%85-%d8%a7%d9%84%d8%a7%d9%88%d9%84/");
        Assert.Equal("", Assert.Single(series.Seasons).Term);
        var http = new RecordingHttp((url, body) => RecordingHttp.Json(url, "{}"));

        var outcome = SeriesPage.WithEpisodesAsync(http, series, CancellationToken.None).GetAwaiter().GetResult();

        Assert.True(outcome.Ok);
        Assert.Same(series, outcome.Result);
        Assert.Empty(http.Posts);
    }

    [Fact]
    public void A_short_page_list_is_completed_from_the_season_request()
    {
        // The 2026-12-07 page carried three rows in its HTML; the season request carries the rest.
        var shortPage = Read("series-one-season-2026-12-07.html",
            "https://m.myseed.tv/selary/%d9%85%d8%b3%d9%84%d8%b3%d9%84-%d8%b9%d8%a7%d9%84%d9%85-%d8%a7%d9%81%d8%aa%d8%b1%d8%a7%d8%b6%d9%8a/");
        Assert.Equal(3, shortPage.Episodes.Count);
        // Give it the id and the token the page in the wild would carry, and the answer the site gave.
        var withIds = shortPage with
        {
            Seasons = new[] { new SeasonInfo(1, 1, "الموسم الاول", "", "187797", true) },
            CsrfToken = "31f72d316e",
        };
        var answer = Fixture("season-post-alhayba-s1-2026-12-12.json");
        var http = new RecordingHttp((url, body) => RecordingHttp.Json(url, answer));

        var outcome = SeriesPage.WithEpisodesAsync(http, withIds, CancellationToken.None).GetAwaiter().GetResult();

        Assert.True(outcome.Ok, outcome.Message);
        var episodes = outcome.Result!.Episodes;
        Assert.Equal(30, episodes.Count);
        Assert.Equal(Enumerable.Range(1, 30), episodes.Select(e => e.Number));
        // the page's own row for episode 1 is the one kept, not the request's copy of it
        Assert.Equal("https://m.myseed.tv/مسلسل-عالم-افتراضي-s1-eps1/", episodes[0].Url);
        Assert.Single(http.Posts);
    }

    // ---- the title that arrives with the episode's own scan ---------------------------------

    [Fact]
    public void An_episode_title_that_only_its_own_scan_can_give_is_left_empty_and_never_invented()
    {
        var series = Read("series-season-bayt-baba-s1-2026-12-12.html",
            "https://m.myseed.tv/selary/%d9%85%d8%b3%d9%84%d8%b3%d9%84-%d8%a8%d9%8a%d8%aa-%d8%a8%d8%a7%d8%a8%d8%a7-%d8%a7%d9%84%d9%85%d9%88%d8%b3%d9%85-%d8%a7%d9%84%d8%a7%d9%88%d9%84/");

        var row = series.Episodes[0];
        Assert.Equal(1, row.Number);
        Assert.Equal("", row.Title);
        Assert.False(row.Titled);
        Assert.True(row.Numbered);
        Assert.Equal("https://m.myseed.tv/مسلسل-بيت-بابا-الحلقة-1-الاولى/", row.Url);
    }

    // ---- a film is a film ----------------------------------------------------------------

    /// <summary>
    /// Measured 2026-12-15: a run classified a film page as a series of eight episodes and queued all eight. The
    /// theme renders an episodes section on single posts, so a "related episodes" strip of other shows sits on a
    /// film page, and the guessed-list fallback read it as the film's own list.
    /// </summary>
    [Fact]
    public void A_film_page_with_a_related_episodes_strip_is_not_a_series()
    {
        var doc = Html.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Fixtures",
            "clayface.film-with-related-episodes-2026-12-15.html")));

        Assert.False(SeriesPage.LooksLikeSeries(doc));
        var series = SeriesPage.Parse(doc, "https://myseed.sbs/%d9%81%d9%8a%d9%84%d9%85-clayface-2026-%d9%85%d8%aa%d8%b1%d8%ac%d9%85/");
        Assert.Empty(series.Episodes);
    }

    [Fact]
    public void The_saved_film_page_is_not_a_series()
    {
        var doc = Html.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Fixtures", "clayface.film-download.html")));

        Assert.False(SeriesPage.LooksLikeSeries(doc));
        Assert.Empty(SeriesPage.Parse(doc, "https://myseed.sbs/%d9%81%d9%8a%d9%84%d9%85-clayface-2026-%d9%85%d8%aa%d8%b1%d8%ac%d9%85/").Episodes);
    }

    [Fact]
    public void A_real_series_page_still_reads_its_episodes()
    {
        var series = Read("series-boston-blue-s2-2026-12-12.html", "https://m.myseed.tv/selary/boston-blue/");

        Assert.True(series.Episodes.Count > 0);
        Assert.NotEmpty(series.Seasons);
    }

    // ---- a refused batch stops --------------------------------------------------------------

    [Fact]
    public void A_refusal_is_an_answer_and_is_not_worth_retrying()
    {
        var challenged = ScanOutcome.Fail("blocked by the site's anti-bot challenge", SiteFailureKind.Refused, challenged: true);
        var moved = ScanOutcome.Fail("the page moved", SiteFailureKind.Moved);
        var markup = ScanOutcome.Fail("markup changed", SiteFailureKind.MarkupChanged);
        var timeout = ScanOutcome.Fail("timeout", SiteFailureKind.Timeout, transient: true);

        Assert.False(challenged.RetryHelps);
        Assert.False(moved.RetryHelps);
        Assert.False(markup.RetryHelps);
        Assert.True(timeout.RetryHelps);
    }

    [Fact]
    public void Two_refusals_stop_the_batch_instead_of_one_per_episode()
    {
        var guard = new BatchGuard();
        var challenged = ScanOutcome.Fail("blocked by the site's anti-bot challenge", SiteFailureKind.Refused, challenged: true);
        var ok = ScanOutcome.Success(new ScanResult("t", "", "https://m.myseed.tv/x/", Array.Empty<QualityLink>(), Array.Empty<string>()));

        Assert.False(guard.Register(ok));
        Assert.False(guard.Register(challenged));
        Assert.True(guard.Register(challenged));
        Assert.True(guard.Stop);
        Assert.Equal(2, guard.Challenges);
    }

    // ---- the edges of "film or series" ------------------------------------------------------

    [Fact]
    public void A_series_with_one_episode_is_still_a_series()
    {
        var doc = Html.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Fixtures",
            "series-one-episode-2026-12-15.html")));

        Assert.True(SeriesPage.LooksLikeSeries(doc));
        var series = SeriesPage.Parse(doc, "https://m.myseed.tv/selary/one-ep/");
        Assert.Single(series.Episodes);
        Assert.Equal(1, series.Episodes[0].Number);
    }

    [Fact]
    public void A_season_page_names_its_season_and_its_episodes()
    {
        var doc = Html.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Fixtures",
            "series-episode-titles-2026-12-12.html")));

        Assert.True(SeriesPage.LooksLikeSeries(doc));
        var series = SeriesPage.Parse(doc, "https://m.myseed.tv/selary/tajriba/");
        Assert.NotEmpty(series.Episodes);
        Assert.Contains("الثاني", series.SeasonName);
    }

    [Fact]
    public void A_series_page_that_shows_no_episodes_is_not_a_film()
    {
        var doc = Html.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Fixtures",
            "series-empty-2026-12-12.html")));

        // It is still a series: its episodes come from the season request, and reading it as a film would queue one
        // download of the series page itself.
        Assert.True(SeriesPage.LooksLikeSeries(doc));
        Assert.Empty(SeriesPage.Parse(doc, "https://m.myseed.tv/selary/jadid/").Episodes);
    }

    [Fact]
    public void An_episode_page_belongs_to_its_series()
    {
        var doc = Html.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Fixtures", "6shohour-s-ep1.page.html")));

        Assert.True(SeriesPage.LooksLikeSeries(doc));
        Assert.NotEmpty(SeriesPage.Parse(doc, "https://m.myseed.tv/selary/6shohour/").Episodes);
    }
}
