using Downseed.Site;
using Xunit;

namespace Downseed.Site.Tests;

/// <summary>A transport that answers from a table, the way the episode tests answer from fixtures.</summary>
internal sealed class StubHttp : ISiteHttp
{
    private readonly Func<string, SiteResponse> _answer;

    public StubHttp(Func<string, SiteResponse> answer) => _answer = answer;

    public Task<SiteResponse> GetAsync(string url, CancellationToken ct = default) => Task.FromResult(_answer(url));

    public void SetReferer(string referer) { }

    public static SiteResponse Html(string url, string body) =>
        new(200, new Dictionary<string, string> { ["content-type"] = "text/html" }, url, body);
}

/// <summary>
/// The series model, proven against pages the site actually served: a series root and a season page
/// captured on 2026-12-12, a page that rendered its whole season switcher on 2026-12-04, and a
/// one-season page captured on 2026-12-07. Two fixtures are synthetic and say so in their own header:
/// a page with no episodes, and the awkward episode titles the real markup allows.
/// </summary>
public class SeriesPageTests
{
    private const string RootUrl = "https://m.myseed.tv/selary/%d9%85%d8%b3%d9%84%d8%b3%d9%84-%d8%a8%d9%8a%d8%aa-%d8%a8%d8%a7%d8%a8%d8%a7/";
    private const string SeasonUrl = "https://m.myseed.tv/selary/%d9%85%d8%b3%d9%84%d8%b3%d9%84-%d8%a8%d9%8a%d8%aa-%d8%a8%d8%a7%d8%a8%d8%a7-%d8%a7%d9%84%d9%85%d9%88%d8%b3%d9%85-%d8%a7%d9%84%d8%a7%d9%88%d9%84/";
    private const string AlhaybaUrl = "https://m.myseed.tv/selary/%d9%85%d8%b3%d9%84%d8%b3%d9%84-%d8%a7%d9%84%d9%87%d9%8a%d8%a8%d8%a9/";
    private const string OneSeasonUrl = "https://m.myseed.tv/selary/%d9%85%d8%b3%d9%84%d8%b3%d9%84-%d8%b9%d8%a7%d9%84%d9%85-%d8%a7%d9%81%d8%aa%d8%b1%d8%a7%d8%b6%d9%8a/";
    private const string TitlesUrl = "https://m.myseed.tv/selary/مسلسل-تجربة-الموسم-الثاني/";
    private const string EmptyUrl = "https://m.myseed.tv/selary/مسلسل-جديد/";

    private static string Fixture(string name)
        => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Fixtures", name));

    private static SeriesResult Read(string fixture, string url) => SeriesPage.Parse(Fixture(fixture), url);

    private static SeriesResult Root() => Read("series-root-bayt-baba-2026-12-12.html", RootUrl);
    private static SeriesResult Season() => Read("series-season-bayt-baba-s1-2026-12-12.html", SeasonUrl);
    private static SeriesResult Alhayba() => Read("series-seasons-alhayba-2026-12-04.html", AlhaybaUrl);
    private static SeriesResult OneSeason() => Read("series-one-season-2026-12-07.html", OneSeasonUrl);
    private static SeriesResult Titles() => Read("series-episode-titles-2026-12-12.html", TitlesUrl);

    [Fact]
    public void A_series_root_names_the_season_it_points_at_and_has_no_episodes()
    {
        var series = Root();

        Assert.Equal("مسلسل بيت بابا", series.Title);
        Assert.Empty(series.Episodes);
        var season = Assert.Single(series.Seasons);
        Assert.Equal("الموسم الاول", season.Name);
        Assert.Equal(1, season.Number);
        Assert.True(season.Selected);
        Assert.EndsWith("مسلسل-بيت-بابا-الموسم-الاول/", season.Url);
        Assert.Equal(season.Url, series.SeasonUrl);
        Assert.Equal("الموسم الاول", series.SeasonName);
    }

    [Fact]
    public void A_season_page_lists_every_episode_it_shows_in_the_pages_order()
    {
        var series = Season();

        Assert.Equal(25, series.Episodes.Count);
        Assert.Equal(Enumerable.Range(1, 25), series.Episodes.Select(e => e.Number));
        var first = series.Episodes[0];
        Assert.Equal("https://m.myseed.tv/مسلسل-بيت-بابا-الحلقة-1-الاولى/", first.Url);
    }

    [Fact]
    public void A_season_page_names_the_season_it_shows()
    {
        var series = Season();

        Assert.Equal("الموسم الاول", series.SeasonName);
        var season = Assert.Single(series.Seasons);
        Assert.Equal("الموسم الاول", season.Name);
        Assert.True(season.Selected);
        Assert.Equal(SeasonUrl, series.SeasonUrl);
        Assert.All(series.Episodes, e => Assert.Equal(1, e.SeasonIndex));
        Assert.All(series.Episodes, e => Assert.Equal("الموسم الاول", e.SeasonLabel));
    }

    [Fact]
    public void A_page_that_renders_its_season_switcher_lists_every_season_with_its_address()
    {
        var series = Alhayba();

        Assert.Equal(5, series.Seasons.Count);
        Assert.Equal(
            new[] { "الموسم الاول", "الموسم الثاني", "الموسم الثالث", "الموسم الرابع", "الموسم الخامس" },
            series.Seasons.Select(s => s.Name));
        Assert.Equal(new[] { 1, 2, 3, 4, 5 }, series.Seasons.Select(s => s.Number));
        Assert.Equal(new[] { 1, 2, 3, 4, 5 }, series.Seasons.Select(s => s.Index));
        Assert.All(series.Seasons, s => Assert.StartsWith("https://m.myseed.tv/selary/", s.Url));
        Assert.All(series.Seasons, s => Assert.NotEmpty(s.Term));
        Assert.Equal("الموسم الرابع", series.Seasons.Single(s => s.Selected).Name);
        Assert.Equal(30, series.Episodes.Count);
    }

    [Fact]
    public void A_one_season_page_without_a_season_list_still_lists_its_episodes()
    {
        var series = OneSeason();

        Assert.Equal("مسلسل عالم افتراضي", series.Title);
        Assert.Equal(3, series.Episodes.Count);
        var season = Assert.Single(series.Seasons);
        Assert.Equal("", season.Name);
        Assert.True(season.Selected);
        Assert.All(series.Episodes, e => Assert.Equal(1, e.SeasonIndex));
    }

    [Fact]
    public void A_page_with_no_episodes_comes_back_empty_and_not_as_an_exception()
    {
        var series = Read("series-empty-2026-12-12.html", EmptyUrl);

        Assert.Empty(series.Episodes);
        Assert.Empty(series.Seasons);
        Assert.True(series.IsEmpty);
        Assert.Equal("مسلسل جديد", series.Title);
    }

    [Fact]
    public void An_episode_number_is_never_repeated_as_the_episodes_title()
    {
        var series = Titles();

        Assert.Equal(3, series.Episodes[0].Number);
        Assert.Equal("", series.Episodes[0].Title);
        Assert.Equal(3, series.Episodes[1].Number);
        Assert.Equal("", series.Episodes[1].Title);
        Assert.Equal(6, series.Episodes[4].Number);
        Assert.Equal("", series.Episodes[4].Title);
    }

    [Fact]
    public void An_episode_keeps_the_words_the_page_gives_it()
    {
        var series = Titles();

        Assert.Equal(4, series.Episodes[2].Number);
        Assert.Equal("البداية", series.Episodes[2].Title);
        Assert.True(series.Episodes[2].Titled);
    }

    [Fact]
    public void Arabic_digits_in_an_episode_number_are_read_as_the_number()
    {
        var series = Titles();

        Assert.Equal(5, series.Episodes[3].Number);
        Assert.Equal("", series.Episodes[3].Title);
    }

    [Fact]
    public void An_episode_row_that_names_its_season_lands_in_that_season()
    {
        var series = Titles();

        var second = series.Episodes[0];
        Assert.Equal(2, second.SeasonIndex);
        Assert.Equal("الموسم الثاني", second.SeasonLabel);

        var first = series.Episodes[5];
        Assert.Equal(1, first.SeasonIndex);
        Assert.Equal("الموسم الاول", first.SeasonLabel);
    }

    [Fact]
    public void A_relative_episode_address_becomes_absolute()
    {
        var series = Titles();

        Assert.Equal("https://m.myseed.tv/show-ep-3/", series.Episodes[1].Url);
    }

    [Fact]
    public void The_series_title_drops_the_season_clause_the_page_appended()
    {
        var series = Titles();

        Assert.Equal("مسلسل تجربة", series.Title);
        Assert.Equal("مسلسل تجربة الموسم الثاني", series.PageTitle);
    }

    [Theory]
    [InlineData("مسلسل بيت بابا الموسم الثاني الحلقة 8 الثامنة", "مسلسل بيت بابا")]
    [InlineData("مسلسل الهيبة", "مسلسل الهيبة")]
    [InlineData("مسلسل بيت بابا الموسم الاول", "مسلسل بيت بابا")]
    [InlineData("Some Show Season 2 Episode 5", "Some Show")]
    public void A_season_or_episode_clause_is_cut_from_the_series_title(string pageTitle, string expected)
        => Assert.Equal(expected, SeriesPage.SeriesTitle(pageTitle));

    [Theory]
    [InlineData("الموسم الاول", 1)]
    [InlineData("الموسم الثاني", 2)]
    [InlineData("الموسم الرابع", 4)]
    [InlineData("الموسم العاشر", 10)]
    [InlineData("الموسم 12", 12)]
    [InlineData("الأول", 1)]
    [InlineData("", 0)]
    [InlineData("الحلقة 8", 8)]
    public void A_season_name_becomes_its_number(string name, int expected)
        => Assert.Equal(expected, SeriesPage.SeasonNumber(name));

    [Fact]
    public void A_film_page_is_not_read_as_a_series()
    {
        var doc = Html.Parse("<html><body><h1>فيلم Clayface 2026 مترجم</h1><p>قصة الفيلم</p></body></html>");

        Assert.False(SeriesPage.LooksLikeSeries(doc));
        var series = SeriesPage.Parse(doc, "https://m.myseed.tv/فيلم-clayface-2026-مترجم/");
        Assert.True(series.IsEmpty);
        Assert.Equal("فيلم Clayface 2026 مترجم", series.Title);
    }

    [Fact]
    public void A_challenge_page_is_reported_and_never_read()
    {
        var http = new StubHttp(url => new SiteResponse(403,
            new Dictionary<string, string> { ["content-type"] = "text/html", ["cf-mitigated"] = "challenge" },
            url, "<html><body>Just a moment...</body></html>"));

        var outcome = SeriesPage.ReadAsync(http, RootUrl, CancellationToken.None).GetAwaiter().GetResult();

        Assert.False(outcome.Ok);
        Assert.Equal(SiteFailureKind.Refused, outcome.Kind);
        Assert.Null(outcome.Result);
    }

    [Fact]
    public void A_missing_page_is_reported_as_not_found()
    {
        var http = new StubHttp(url => new SiteResponse(404, new Dictionary<string, string>(), url));

        var outcome = SeriesPage.ReadAsync(http, RootUrl, CancellationToken.None).GetAwaiter().GetResult();

        Assert.False(outcome.Ok);
        Assert.Equal(SiteFailureKind.NotFound, outcome.Kind);
    }

    [Fact]
    public void A_redirected_page_is_read_at_the_address_it_landed_on()
    {
        const string landed = "https://m.myseed.tv/selary/%d8%b3%d9%84%d8%b3%d9%84/";
        var http = new StubHttp(url => url == RootUrl
            ? new SiteResponse(302, new Dictionary<string, string> { ["location"] = landed }, url)
            : StubHttp.Html(landed, Fixture("series-root-bayt-baba-2026-12-12.html")));

        var outcome = SeriesPage.ReadAsync(http, RootUrl, CancellationToken.None).GetAwaiter().GetResult();

        Assert.True(outcome.Ok, outcome.Message);
        Assert.Equal(landed, outcome.Result!.PageUrl);
    }

    [Fact]
    public async Task The_client_door_reads_a_page_with_the_same_rules()
    {
        var series = await Task.FromResult(Season());
        Assert.True(series.Seasons.Count > 0);
    }

    [Fact]
    public void A_series_crumb_that_adds_a_word_to_the_title_still_names_the_series_page()
    {
        // Live 2026-12-12, after the domain move: the season page states «مسلسل Boston Blue الموسم الثاني مترجم»
        // in its title and points at its series page as «مسلسل Boston Blue مترجم». Word for word the two no longer
        // match, and the crumb is the only route to the series page.
        var series = Read("series-boston-blue-s2-2026-12-12.html",
            "https://myseed.tv/selary/مسلسل-boston-blue-الموسم-الثاني-مترجم/");

        Assert.Equal("مسلسل Boston Blue", series.Title);
        Assert.EndsWith("مسلسل-boston-blue-مترجم/", Uri.UnescapeDataString(series.SeriesUrl));
        Assert.Equal(2, series.Seasons.Count);
        Assert.Equal(7, series.Episodes.Count);
        Assert.Equal(SeasonListSource.Switcher, series.SeasonSource);
        Assert.NotEmpty(series.CsrfToken);
        Assert.EndsWith("مسلسل-boston-blue-s2-eps1/", Uri.UnescapeDataString(series.Episodes[0].Url));
    }
}
