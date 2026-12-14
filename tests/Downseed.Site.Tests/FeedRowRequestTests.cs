using Downseed.Site;
using Xunit;

namespace Downseed.Site.Tests;

/// <summary>
/// The row's request, against a transport that answers the way the site does. Three rules are what this file is
/// for: the token comes from the page it belongs to, a refused token is retried exactly once, and the site is never
/// asked more than twice for one row. It is somebody else's server, and a loop there costs everybody.
/// </summary>
public class FeedRowRequestTests
{
    private const string Home = "https://myseed.tv/";
    private const string Page = "https://myseed.tv/";

    private sealed class Posting : ISiteHttp
    {
        private readonly Queue<string> _answers;
        public readonly List<string> Forms = new();
        public readonly List<string> Posts = new();
        public string PageHtml = "var main__obj = {'home__url': 'https://myseed.tv/','csrf__token': \"token-a\"}";

        public Posting(params string[] answers) => _answers = new Queue<string>(answers);

        public Task<SiteResponse> GetAsync(string url, CancellationToken ct = default)
            => Task.FromResult(new SiteResponse(200, new Dictionary<string, string>(), url, PageHtml));

        public Task<SiteResponse> PostAsync(string url, string form, CancellationToken ct = default)
        {
            Posts.Add(url);
            Forms.Add(form);
            var body = _answers.Count > 0 ? _answers.Dequeue() : "{\"type\":\"error\",\"message\":\"unauthorized request\"}";
            return Task.FromResult(new SiteResponse(200, new Dictionary<string, string>(), url, body));
        }

        public void SetReferer(string referer) { }
        public void SetCookie(string url, string name, string value) { }
    }

    private static FeedRowRequest Episodes() => new(FeedRows.EpisodesEndpoint, "WzEzNjc5Miw0XQ==", "2496", "episodes");

    [Fact]
    public async Task One_row_is_one_request_carrying_the_pages_own_token()
    {
        var http = new Posting("{\"type\":\"success\",\"html\":\"<div>cards</div>\"}");

        var answer = await FeedRows.FetchAsync(http, Home, Page, http.PageHtml, Episodes());

        Assert.True(answer.Ok);
        Assert.Equal("<div>cards</div>", answer.Html);
        Assert.Equal(1, answer.Requests);
        Assert.Single(http.Posts);
        Assert.Equal("https://myseed.tv/episoeds__slider/", http.Posts[0]);   // the site's own spelling
        Assert.Contains("cat=WzEzNjc5Miw0XQ%3D%3D", http.Forms[0]);
        Assert.Contains("exc=2496", http.Forms[0]);
        Assert.Contains("csrf_token=token-a", http.Forms[0]);
    }

    [Fact]
    public async Task A_refused_token_is_retried_once_with_the_token_of_a_fresh_page()
    {
        var http = new Posting(
            "{\"type\":\"error\",\"message\":\"unauthorized request\"}",
            "{\"type\":\"success\",\"html\":\"<div>cards</div>\"}")
        {
            PageHtml = "var main__obj = {'home__url': 'https://myseed.tv/','csrf__token': \"token-b\"}",
        };

        var answer = await FeedRows.FetchAsync(http, Home, Page, http.PageHtml, Episodes());

        Assert.True(answer.Ok);
        Assert.Equal(3, answer.Requests);     // the refused ask, the reload that brought a new token, the retry
        Assert.Equal(2, http.Posts.Count);    // and only two asks of the site
        Assert.Contains("csrf_token=token-b", http.Forms[1]);   // the new page's token, not the old one
    }

    [Fact]
    public async Task A_site_that_refuses_twice_is_the_answer_and_never_a_loop()
    {
        var http = new Posting(
            "{\"type\":\"error\",\"message\":\"unauthorized request\"}",
            "{\"type\":\"error\",\"message\":\"unauthorized request\"}",
            "{\"type\":\"success\",\"html\":\"<div>never asked for</div>\"}");

        var answer = await FeedRows.FetchAsync(http, Home, Page, http.PageHtml, Episodes());

        Assert.False(answer.Ok);
        Assert.Equal("", answer.Html);       // the row keeps what its own HTML carries
        Assert.Equal(3, answer.Requests);    // one ask, one reload, one retry - and nothing after
        Assert.Equal(2, http.Posts.Count);   // the site was asked twice for this row, not three times
    }

    private static FeedRowRequest Films() => new(FeedRows.FilmsEndpoint, "WzEzNjc5MSwyMTk1XQ==", "2496");
    private static FeedRowRequest Series() => new(FeedRows.SeriesEndpoint, "all", "2496", "series");

    [Fact]
    public async Task A_page_of_three_rows_costs_three_asks_when_nothing_is_refused()
    {
        var http = new Posting(
            "{\"type\":\"success\",\"html\":\"<div>ep</div>\"}",
            "{\"type\":\"success\",\"html\":\"<div>films</div>\"}",
            "{\"type\":\"success\",\"html\":\"<div>series</div>\"}");
        var session = new FeedSession(http, Home, Page, FeedRows.TokenOf(http.PageHtml));

        Assert.True((await session.FetchAsync(Episodes())).Ok);
        Assert.True((await session.FetchAsync(Films())).Ok);
        Assert.True((await session.FetchAsync(Series())).Ok);

        Assert.Equal(3, session.Requests);   // the ordinary case, and the number the site can expect from us
        Assert.Equal(3, http.Posts.Count);
        Assert.False(session.Reloaded);
    }

    [Fact]
    public async Task A_refused_token_costs_one_reload_for_the_whole_page_and_the_next_rows_use_the_new_one()
    {
        var http = new Posting(
            "{\"type\":\"error\",\"message\":\"unauthorized request\"}",   // the first row, with the stale token
            "{\"type\":\"success\",\"html\":\"<div>ep</div>\"}",           // the same row, after the reload
            "{\"type\":\"success\",\"html\":\"<div>films</div>\"}",
            "{\"type\":\"success\",\"html\":\"<div>series</div>\"}")
        {
            PageHtml = "var main__obj = {'csrf__token': \"token-b\"}",
        };
        var session = new FeedSession(http, Home, Page, "token-a");   // the stale token the page first carried

        Assert.True((await session.FetchAsync(Episodes())).Ok);
        Assert.True((await session.FetchAsync(Films())).Ok);
        Assert.True((await session.FetchAsync(Series())).Ok);

        // Counted, not estimated: the refused row is asked twice, the other two once, and the page is fetched once.
        // Four asks and one reload - and the reload is one for the whole page, which is the part that matters.
        Assert.Equal(5, session.Requests);
        Assert.Equal(4, http.Posts.Count);
        Assert.True(session.Reloaded);
        Assert.Contains("csrf_token=token-b", http.Forms[3]);   // every row after the reload carries the new token
    }

    [Fact]
    public void The_token_is_read_from_the_page_and_an_empty_answer_is_no_cards()
    {
        Assert.Equal("token-a", FeedRows.TokenOf("var main__obj = {'csrf__token': \"token-a\"};"));
        Assert.Equal("", FeedRows.TokenOf("no object here"));
    }
}
