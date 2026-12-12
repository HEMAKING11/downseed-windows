using System.Text.RegularExpressions;
using Downseed.Site;
using Xunit;

namespace Downseed.Site.Tests;

/// <summary>A transport that answers from a function and records what it was asked and told.</summary>
internal sealed class MapHttp : ISiteHttp
{
    private readonly Func<string, SiteResponse?> _answer;

    public MapHttp(Func<string, SiteResponse?> answer) => _answer = answer;

    public List<string> Requested { get; } = new();
    public List<(string Url, string Name, string Value)> Cookies { get; } = new();
    public List<string> Referers { get; } = new();

    public Task<SiteResponse> GetAsync(string url, CancellationToken ct = default)
    {
        Requested.Add(url);
        var answer = _answer(url);
        if (answer is null) throw new SiteHttpException("no answer for " + url, SiteFailureKind.NoConnection);
        return Task.FromResult(answer);
    }

    public void SetReferer(string referer) => Referers.Add(referer);

    public void SetCookie(string url, string name, string value) => Cookies.Add((url, name, value));

    public static SiteResponse Html(string url, string body) =>
        new(200, new Dictionary<string, string> { ["content-type"] = "text/html" }, url, body);

    public static SiteResponse Redirect(string url, string location) =>
        new(302, new Dictionary<string, string> { ["location"] = location }, url, "");
}

/// <summary>
/// The gateway's key, proven offline against the shape the site served on 2026-12-12: the wrapper answers 302 with
/// <c>Set-Cookie: _lnk_&lt;r&gt;=&lt;the server address, url-encoded&gt;</c> and <c>Location: /category/dl/?r=&lt;r&gt;</c>,
/// and the gateway page reads that cookie. Without it the site answers with its home page.
/// </summary>
public class GatewayKeyTests
{
    private const string Site = "https://myseed.tv/";
    private const string Wrapper = "https://myseed.tv/l/aHR0cHM6Ly9kLmFyYWJzZWVkLnRvcC9rOHBsNXFmMWtjYXg=";
    private const string GatewayUrl = "https://myseed.tv/category/dl/?r=156989199";
    private const string Destination = "https://d.arabseed.top/k8pl5qf1kcax";

    private static SiteResponse HomePage(string url) => MapHttp.Html(url,
        "<html><head><title>ماي سيد</title></head><body><nav><a href=\"/movies/\">أفلام</a></nav></body></html>");

    [Fact]
    public void The_key_is_the_wrapper_payload_under_the_id_the_gateway_asks_for()
    {
        var key = Gateway.KeyFor(Wrapper, GatewayUrl);

        Assert.NotNull(key);
        Assert.Equal("_lnk_156989199", key!.Name);
        Assert.Equal(Uri.UnescapeDataString(Uri.EscapeDataString(Destination)), Uri.UnescapeDataString(key.Value));
        Assert.Equal("myseed.tv", key.SetByHost);
    }

    [Fact]
    public void A_link_that_is_not_a_wrapper_has_no_key()
    {
        Assert.Null(Gateway.KeyFor("https://myseed.tv/some-episode/", GatewayUrl));
        Assert.Null(Gateway.KeyFor(Wrapper, "https://myseed.tv/category/dl/"));
    }

    [Fact]
    public async Task The_cookie_is_put_on_the_host_that_answers_the_gateway_even_when_it_is_not_the_wrappers_host()
    {
        // The wrapper sits on myseed.tv and answers with a gateway on another host, which is what a migration
        // step looks like. The jar alone would drop the key there.
        const string otherGateway = "https://cdn-mirror.example/category/dl/?r=987654";
        const string button = "https://cdn-mirror.example/category/dl/?r=987654&as_1=1";
        const string file = "https://cdnfdc05.cdn.makeup/d/x/[arabseed].El.Heba.Ep30.720p.mp4";

        var http = new MapHttp(url => url switch
        {
            Wrapper => MapHttp.Redirect(Wrapper, otherGateway),
            otherGateway => MapHttp.Html(otherGateway,
                "<html><body><a class=\"downloadbtn\" href=\"" + button + "\">تحميل</a></body></html>"),
            button => MapHttp.Html(button,
                "<html><body><a class=\"downloadbtn\" href=\"" + file + "\">تحميل</a></body></html>"),
            _ => null,
        });
        var fetch = new Fetcher(http);
        var gateway = new Gateway(fetch, http);
        var anchor = Html.Parse("<html><body><a href=\"" + Wrapper + "\" class=\"download__item\">سيرفر</a></body></html>")
            .QuerySelectorAll("a[href]").First();

        var info = await gateway.DownloadInfoAsync(
            new[] { new Anchor(anchor, Wrapper) }, Site, Site, CancellationToken.None);

        Assert.NotNull(info);
        Assert.Equal(file, info!.DirectLink);
        var carried = Assert.Single(http.Cookies);
        Assert.Equal("cdn-mirror.example", UrlUtils.Host(carried.Url));
        Assert.Equal("_lnk_987654", carried.Name);
        Assert.Equal(Destination, Uri.UnescapeDataString(carried.Value));
    }

    [Fact]
    public async Task A_wrapper_that_answers_with_a_gateway_on_another_host_is_still_found()
    {
        const string otherGateway = "https://cdn-mirror.example/category/dl/?r=987654";
        var http = new MapHttp(url => url == Wrapper ? MapHttp.Redirect(Wrapper, otherGateway) : null);
        var gateway = new Gateway(new Fetcher(http), http);

        var (found, _) = await gateway.FindGatewayAsync(Wrapper, Site, CancellationToken.None);

        Assert.Equal(otherGateway, found);
    }

    [Fact]
    public async Task A_plain_link_that_redirects_to_a_numbered_page_is_not_taken_as_a_gateway()
    {
        // Only the wrapper's own redirect is trusted on shape. Any other link has to land on the site family.
        const string otherGateway = "https://cdn-mirror.example/category/dl/?r=987654";
        const string plain = "https://myseed.tv/some-episode/";
        var http = new MapHttp(url => url == plain
            ? MapHttp.Redirect(plain, otherGateway)
            : url == otherGateway ? MapHttp.Html(otherGateway, "<html><body><a href=\"/\">الرئيسية</a></body></html>") : null);
        var gateway = new Gateway(new Fetcher(http), http);

        var (found, _) = await gateway.FindGatewayAsync(plain, Site, CancellationToken.None);

        Assert.Null(found);
    }

    [Fact]
    public async Task A_gateway_that_answers_with_the_home_page_says_so_instead_of_no_button()
    {
        var http = new MapHttp(url => url == GatewayUrl
            ? new SiteResponse(200, new Dictionary<string, string> { ["content-type"] = "text/html" }, "https://myseed.tv/",
                "<html><head><title>ماي سيد</title></head><body><a href=\"/movies/\">أفلام</a></body></html>")
            : null);
        var gateway = new Gateway(new Fetcher(http), http);

        var info = await gateway.FollowGatewayAsync(GatewayUrl, Site, CancellationToken.None);

        Assert.Null(info);
        Assert.Contains("home page", gateway.LastFailure);
        Assert.Contains("myseed.tv", gateway.LastFailure);
        Assert.Contains("cookie", gateway.LastFailure);
        Assert.DoesNotContain("no next-step", gateway.LastFailure);
        Assert.DoesNotContain("no file button", gateway.LastFailure);
    }

    [Fact]
    public async Task A_gateway_page_that_really_has_no_button_still_says_no_button()
    {
        // The honest sentence has to survive: a gateway page that arrived at its own address but carries no
        // button is a markup change, and must not be reported as a moved page.
        var http = new MapHttp(url => url == GatewayUrl
            ? MapHttp.Html(GatewayUrl, "<html><body><p>سيرفرات التحميل</p><a href=\"/\">الرئيسية</a></body></html>")
            : null);
        var gateway = new Gateway(new Fetcher(http), http);

        var info = await gateway.FollowGatewayAsync(GatewayUrl, Site, CancellationToken.None);

        Assert.Null(info);
        Assert.Contains("no next-step or file button found", gateway.LastFailure);
    }

    [Fact]
    public void A_page_answered_with_the_site_home_page_is_a_moved_page_not_a_dead_link()
    {
        Assert.True(Scraper.MovedToHome("https://m.myseed.tv/some-episode/", "https://myseed.tv/"));
        Assert.False(Scraper.MovedToHome("https://m.myseed.tv/some-episode/", "https://myseed.tv/some-episode/"));
        Assert.False(Scraper.MovedToHome("https://myseed.tv/", "https://myseed.tv/"));
    }

    [Fact]
    public async Task A_moved_episode_page_is_reported_as_moved_and_the_scan_stops_there()
    {
        const string old = "https://m.myseed.tv/some-episode/";
        var http = new MapHttp(url => url == old
            ? new SiteResponse(200, new Dictionary<string, string> { ["content-type"] = "text/html" }, "https://myseed.tv/",
                "<html><body><a href=\"/movies/\">أفلام</a></body></html>")
            : null);
        var scraper = new Scraper(http);

        var outcome = await scraper.ScanEpisodeAsync(old, CancellationToken.None);

        Assert.False(outcome.Ok);
        Assert.Equal(SiteFailureKind.Moved, outcome.Kind);
        Assert.Contains("moved", outcome.Message);
        Assert.Contains("m.myseed.tv", outcome.Message);
    }
}
