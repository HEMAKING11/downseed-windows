using Downseed.Engine;
using Xunit;

namespace Downseed.Site.Tests;

/// <summary>
/// One shape, caught in the places it hid: an answer that says "nothing found" where the truth is "could not look",
/// a catch that turns a real failure into a default, a flag computed from something other than what it claims to
/// measure. Each test names the wrong answer it stops.
/// </summary>
public class HonestFailureTests
{
    private const string SeasonUrl = "https://m.myseed.tv/selary/%d9%85%d8%b3%d9%84%d8%b3%d9%84-%d8%a7%d9%84%d9%85%d9%88%d8%b3%d9%85-%d8%a7%d9%84%d8%a7%d9%88%d9%84/";
    private const string RootUrl = "https://m.myseed.tv/selary/%d9%85%d8%b3%d9%84%d8%b3%d9%84-%d8%a8%d9%8a%d8%aa-%d8%a8%d8%a7%d8%a8%d8%a7/";
    private const string OneSeasonUrl = "https://m.myseed.tv/selary/%d9%85%d8%b3%d9%84%d8%b3%d9%84-%d8%b9%d8%a7%d9%84%d9%85-%d8%a7%d9%81%d8%aa%d8%b1%d8%a7%d8%b6%d9%8a/";

    private static string Fixture(string name)
        => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Fixtures", name));

    private static SeriesResult HandMade(string? token, string term = "187797", EpisodeListSource from = EpisodeListSource.Page)
        => new("مسلسل تجربة", "مسلسل تجربة الموسم الأول", "", SeasonUrl,
            "https://m.myseed.tv/selary/%d8%aa%d8%ac%d8%b1%d8%a8%d8%a9/", SeasonUrl, "الموسم الأول", "",
            new[] { new SeasonInfo(1, 1, "الموسم الأول", SeasonUrl, term, true) },
            Array.Empty<EpisodeInfo>(), token, SeasonListSource.Switcher, from);

    // ---- 1: an answer that was not read is not an empty page ----------------------------------------------

    [Fact]
    public void An_answer_whose_body_was_skipped_is_not_an_empty_page()
    {
        var r = new SiteResponse(200, new Dictionary<string, string> { ["content-type"] = "application/octet-stream" },
            SeasonUrl, "", false, BodyUnread: true);
        var why = Fetcher.UnreadableAnswer(r);
        Assert.NotNull(why);
        Assert.Contains("application/octet-stream", why);
        Assert.Contains("not read", why);
    }

    [Fact]
    public void An_empty_200_is_not_a_page_either()
    {
        var r = new SiteResponse(200, new Dictionary<string, string> { ["content-type"] = "text/html" }, SeasonUrl, "");
        Assert.Contains("empty body", Fetcher.UnreadableAnswer(r));
    }

    [Fact]
    public void A_page_with_a_body_is_readable_and_a_redirect_is_not_judged()
    {
        Assert.Null(Fetcher.UnreadableAnswer(new SiteResponse(200,
            new Dictionary<string, string> { ["content-type"] = "text/html" }, SeasonUrl, "<html>x</html>")));
        Assert.Null(Fetcher.UnreadableAnswer(new SiteResponse(302, new Dictionary<string, string>(), SeasonUrl)));
    }

    [Fact]
    public void The_series_reader_reports_a_body_it_could_not_read()
    {
        var http = new StubHttp(url => new SiteResponse(200,
            new Dictionary<string, string> { ["content-type"] = "application/pdf" }, url, "", false, BodyUnread: true));
        var outcome = SeriesPage.ReadAsync(http, SeasonUrl, CancellationToken.None).GetAwaiter().GetResult();
        Assert.False(outcome.Ok);
        Assert.Contains("not a page", outcome.Message);
        // A file content type is a different answer: the address is the file, and the reader says that instead.
        var file = SeriesPage.ReadAsync(new StubHttp(u => new SiteResponse(200,
            new Dictionary<string, string> { ["content-type"] = "video/mp4" }, u, "", false, BodyUnread: true)),
            SeasonUrl, CancellationToken.None).GetAwaiter().GetResult();
        Assert.False(file.Ok);
        Assert.Contains("not a series page", file.Message);
    }

    // ---- 2: an access check is not always a 403 ------------------------------------------------------------

    [Fact]
    public void An_access_check_served_with_200_is_a_check()
    {
        var r = new SiteResponse(200, new Dictionary<string, string> { ["cf-mitigated"] = "challenge" }, SeasonUrl, "<html></html>");
        Assert.True(Fetcher.LooksLikeChallenge(r));
    }

    [Fact]
    public void An_ordinary_page_that_carries_the_platform_script_is_not_a_check()
    {
        // A protected site serves this script on its ordinary pages; treating the word alone as a check would
        // make every page on such a site unreadable.
        var r = new SiteResponse(200, new Dictionary<string, string> { ["server"] = "cloudflare" }, SeasonUrl,
            "<html><script src=\"/cdn-cgi/challenge-platform/scripts/jsd/main.js\"></script><p>real content</p></html>");
        Assert.False(Fetcher.LooksLikeChallenge(r));
    }

    [Fact]
    public void A_200_answer_carrying_the_challenge_runtime_is_a_check()
    {
        var r = new SiteResponse(200, new Dictionary<string, string> { ["server"] = "cloudflare" }, SeasonUrl,
            "<html><script>window._cf_chl_opt={cvId:'3'}</script></html>");
        Assert.True(Fetcher.LooksLikeChallenge(r));
    }

    // ---- 3: a season request that did not answer is said, not swallowed ------------------------------------

    [Fact]
    public void A_season_request_that_did_not_answer_leaves_a_note()
    {
        // StubHttp cannot post, so the request never reaches the site: the page's own rows are still true, and the
        // outcome says the other source was not read instead of pretending the season has only what the page shows.
        var http = new StubHttp(url => StubHttp.Html(url, "<html></html>"));
        var outcome = SeriesPage.WithEpisodesAsync(http, HandMade("a-token"), CancellationToken.None).GetAwaiter().GetResult();
        Assert.True(outcome.Ok);
        Assert.Contains("did not answer", outcome.Message);
    }

    [Fact]
    public void A_widening_that_failed_leaves_a_note()
    {
        var http = new StubHttp(url => new SiteResponse(500, new Dictionary<string, string>(), url));
        var series = HandMade("a-token") with
        {
            Seasons = new[] { new SeasonInfo(1, 1, "الموسم الأول", SeasonUrl, "187797", true) },
            SeriesUrl = "https://m.myseed.tv/selary/%d8%aa%d8%ac%d8%b1%d8%a8%d8%a9/",
        };
        var outcome = SeriesPage.WithEverySeasonAsync(http, series, CancellationToken.None).GetAwaiter().GetResult();
        Assert.True(outcome.Ok);
        Assert.Contains("did not answer", outcome.Message);
    }

    // ---- 4: a page with no episode list is not a season with no episodes -----------------------------------

    [Fact]
    public void A_series_root_that_carried_no_episode_list_reports_that_it_carried_none()
    {
        var series = SeriesPage.Parse(Fixture("series-root-bayt-baba-2026-12-12.html"), RootUrl);
        Assert.Equal(EpisodeListSource.None, series.EpisodesFrom);
        Assert.Empty(series.Episodes);
    }

    [Fact]
    public void A_page_that_carried_an_episode_list_reports_it_as_the_source()
    {
        var series = SeriesPage.Parse(Fixture("series-one-season-2026-12-07.html"), OneSeasonUrl);
        Assert.Equal(EpisodeListSource.Page, series.EpisodesFrom);
    }

    [Fact]
    public void A_season_page_that_lost_its_list_and_cannot_ask_is_a_failure_not_an_empty_season()
    {
        const string html = "<html><head><title>مسلسل تجربة الموسم الثاني</title></head><body>"
            + "<ul id=\"seasons__list\"><li class=\"selected\" data-url=\"" + SeasonUrl + "\" data-term=\"187797\">"
            + "<span>الموسم الثاني</span></li></ul></body></html>";
        var http = new StubHttp(url => StubHttp.Html(url, html));
        var outcome = SeriesPage.ReadAsync(http, SeasonUrl, CancellationToken.None).GetAwaiter().GetResult();
        Assert.False(outcome.Ok);
        Assert.Contains("carries no episode list", outcome.Message);
    }

    // ---- 5: a token that is not there is not a token that is empty ----------------------------------------

    [Fact]
    public void A_page_with_no_token_is_reported_as_no_token_not_as_nothing_to_add()
    {
        var http = new StubHttp(url => StubHttp.Html(url, "<html></html>"));
        var outcome = SeriesPage.WithEpisodesAsync(http, HandMade(null), CancellationToken.None).GetAwaiter().GetResult();
        Assert.True(outcome.Ok);
        Assert.Contains("no season token", outcome.Message);
    }

    [Fact]
    public void A_page_that_states_no_token_says_so_with_null()
    {
        Assert.Null(SeriesPage.CsrfTokenOf(Html.Parse("<html><body><p>no script</p></body></html>")));
    }

    // ---- 6: a fresh link has three answers, not two --------------------------------------------------------

    [Fact]
    public async Task A_fresh_link_for_no_page_address_is_not_a_page_without_a_link()
    {
        using var client = new SiteClient();
        var answer = await client.FreshLinkAsync("   ", "720p", CancellationToken.None);
        Assert.Equal(LinkOutcome.NoLink, answer.Outcome);
        Assert.Contains("no page address", answer.Message);
        Assert.Equal("", answer.Url);
    }

    [Fact]
    public void The_three_link_answers_are_three_values()
    {
        Assert.Equal(LinkOutcome.Found, LinkLookup.Found("https://cdn/x.mp4").Outcome);
        Assert.Equal(LinkOutcome.NoLink, LinkLookup.NoLink("none").Outcome);
        Assert.Equal(LinkOutcome.PageUnreadable, LinkLookup.Unreadable("refused").Outcome);
    }

    // ---- 12: an address that cannot be read is not another site --------------------------------------------

    [Fact]
    public void A_redirect_to_an_address_that_cannot_be_read_says_so_instead_of_no_gateway()
    {
        var http = new StubHttp(url => new SiteResponse(302,
            new Dictionary<string, string> { ["location"] = "http://" }, url));
        var gateway = new Gateway(new Fetcher(http), http);
        var (next, _) = gateway.FindGatewayAsync("https://m.myseed.tv/l/abc", "https://m.myseed.tv/", CancellationToken.None)
            .GetAwaiter().GetResult();
        Assert.Null(next);
        Assert.Contains("could not be read", gateway.LastFailure);
    }
}
