using Downseed.Engine;
using Xunit;

namespace Downseed.Site.Tests;

/// <summary>
/// One rule, asked everywhere a body is parsed: a body that was skipped, or a 2xx with no body, is not a page, and
/// the address it came from decides whether it is the file. The paste box is why this matters: a direct file link
/// used to be read as a page and answered with "no link on the page looks like a download page".
/// </summary>
public class NotAPageTests
{
    private const string FileUrl = "https://cdn.example.test/v/film.mp4";

    private static SiteResponse AFile(string url) => new(200,
        new Dictionary<string, string> { ["content-type"] = "video/mp4", ["content-length"] = "430870364" },
        url, "", false, BodyUnread: true);

    // ---- the paste box ----------------------------------------------------------------------------------

    [Fact]
    public async Task A_pasted_file_address_is_a_download_not_a_page_with_no_link()
    {
        // Measured before the rule: ok=False, MarkupChanged, "could not find the download page link: no link on
        // the page looks like a download page". The app's front door refused a perfectly good file.
        var http = new StubHttp(url => AFile(url));
        var outcome = await new Scraper(http).ScanEpisodeAsync(FileUrl, CancellationToken.None);

        Assert.True(outcome.Ok, outcome.Message);
        var result = outcome.Result!;
        Assert.Single(result.Links);
        Assert.Equal(FileUrl, result.Links[0].DirectUrl);
        Assert.Equal("", result.PageUrl);                 // no page: the engine takes this as a pasted link
        Assert.Equal("film", result.Title);
        Assert.Equal(430870364L, result.Links[0].SizeBytes);
    }

    [Fact]
    public async Task A_json_answer_to_a_page_address_is_not_blamed_on_the_page_shape()
    {
        var http = new StubHttp(url => new SiteResponse(200,
            new Dictionary<string, string> { ["content-type"] = "application/json" }, url, "{\"error\":\"nope\"}"));
        var outcome = await new Scraper(http).ScanEpisodeAsync("https://m.myseed.tv/selary/x/", CancellationToken.None);

        // A JSON body is read as text, so it reaches the page reader; what must not happen is the sentence that
        // blames the page's shape for an answer that was never a page.
        Assert.False(outcome.Ok);
        Assert.DoesNotContain("no link on the page looks like a download page", outcome.Message);
    }

    [Fact]
    public async Task A_quality_page_that_answers_with_the_file_is_the_file()
    {
        var http = new StubHttp(url => url.Contains("/download/", StringComparison.Ordinal)
            ? AFile(FileUrl)
            : StubHttp.Html(url, "<html><body><a class=\"downloadbtn\" href=\"/download/film/\">تحميل</a></body></html>"));
        var outcome = await new Scraper(http).ScanEpisodeAsync("https://m.myseed.tv/selary/x/", CancellationToken.None);

        Assert.True(outcome.Ok, outcome.Message);
        Assert.Equal(FileUrl, outcome.Result!.Links[0].DirectUrl);
    }

    // ---- the hop, and the two readers that only needed the same rule -------------------------------------

    [Fact]
    public async Task A_wrapper_that_answers_with_the_file_and_no_redirect_is_itself_the_download_address()
    {
        // There is no separate file address to hand back here: the wrapper answered with the video, so the wrapper's
        // own address is what serves the file. It used to be recorded as "error SiteHttpException".
        const string wrapper = "https://m.myseed.tv/l/AAAA";
        var http = new StubHttp(url => AFile(url));
        var gateway = new Gateway(new Fetcher(http), http);

        var (next, _) = await gateway.FindGatewayAsync(wrapper, "https://m.myseed.tv/", CancellationToken.None);

        Assert.Equal(wrapper, next);
    }

    [Fact]
    public async Task A_search_page_that_is_a_file_says_so()
    {
        var http = new StubHttp(url => AFile(url));
        var outcome = await SearchPage.ReadAsync(http, FileUrl, CancellationToken.None);

        Assert.False(outcome.Ok);
        Assert.Contains("not a search page", outcome.Message);
    }

    [Fact]
    public async Task A_series_page_that_is_a_file_says_so()
    {
        var http = new StubHttp(url => AFile(url));
        var outcome = await SeriesPage.ReadAsync(http, FileUrl, CancellationToken.None);

        Assert.False(outcome.Ok);
        Assert.Contains("not a series page", outcome.Message);
    }

    // ---- the rule itself ---------------------------------------------------------------------------------

    [Fact]
    public void The_rule_names_the_file_when_the_address_is_one_and_the_failure_when_it_is_not()
    {
        var file = Fetcher.ReadAsPage(AFile(FileUrl));
        Assert.NotNull(file);
        Assert.Equal(FileUrl, file!.File);
        Assert.Equal("", file.Why);

        var page = Fetcher.ReadAsPage(new SiteResponse(200,
            new Dictionary<string, string> { ["content-type"] = "text/html" }, "https://m.myseed.tv/x/", ""));
        Assert.NotNull(page);
        Assert.Equal("", page!.File);
        Assert.Contains("empty body", page.Why);

        Assert.Null(Fetcher.ReadAsPage(new SiteResponse(200,
            new Dictionary<string, string> { ["content-type"] = "text/html" }, "https://m.myseed.tv/x/", "<html>x</html>")));
    }
}
