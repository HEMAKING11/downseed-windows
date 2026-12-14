using Downseed.Engine;
using Downseed.Site;
using Xunit;

namespace Downseed.Site.Tests;

/// <summary>
/// Measured on the live site 2026-12-14 11:43 EET: every <c>/l/&lt;base64&gt;</c> wrapper on three different pages
/// answered HTTP 200 with a single newline and no <c>Location</c>, while the gateway itself still answered 200 when
/// asked with its own <c>?r=</c> id and cookie. The walk called that "no gateway", which says the server tile has no
/// gateway when in fact the site never answered the wrapper at all.
///
/// The same day, at 11:42:28, the identical four mirrors on one film each reached a gateway and one of them a file
/// in 0.2s - so the wrapper, not the mirror, is what changed, and the sentence has to name it.
/// </summary>
public class WrapperAnswerTests
{
    private const string Site = "https://myseed.tv/";
    private const string QualityPage = "https://myseed.tv/film/download/";
    private const string Wrapper = Site + "l/aHR0cHM6Ly9kLmFyYWJzZWVkLnRvcC8wazA5ZXdiMjJjbW0=";

    private sealed class MapHttp : ISiteHttp
    {
        private readonly Func<string, SiteResponse?> _answer;

        public MapHttp(Func<string, SiteResponse?> answer) => _answer = answer;

        public List<string> Asked { get; } = new();

        public Task<SiteResponse> GetAsync(string url, CancellationToken ct = default)
        {
            Asked.Add(url);
            var answer = _answer(url);
            if (answer is null) throw new InvalidOperationException("unexpected address " + url);
            return Task.FromResult(answer);
        }

        public void SetReferer(string referer) { }

        public static SiteResponse Html(string url, string body) =>
            new(200, new Dictionary<string, string> { ["content-type"] = "text/html" }, url, body);

        public static SiteResponse Redirect(string url, string location) =>
            new(302, new Dictionary<string, string> { ["location"] = location }, url, "");
    }

    private static MirrorLink[] OneMirror() => new[]
    {
        new MirrorLink("1080", "سيرفر ماي سيد المباشر", "d.arabseed.top", Wrapper, QualityPage),
    };

    [Fact]
    public async Task An_empty_wrapper_answer_is_named_as_the_site_answer_and_not_as_a_missing_gateway()
    {
        var http = new MapHttp(url => MapHttp.Html(url, "\n"));
        var gateway = new Gateway(new Fetcher(http), http);

        var info = await gateway.TryMirrorsAsync(OneMirror(), Site, CancellationToken.None);

        Assert.Null(info);
        Assert.Contains("link wrapper answered with a 1-byte body", gateway.LastFailure);
        Assert.Contains("no redirect", gateway.LastFailure);
        Assert.DoesNotContain("no gateway", gateway.LastFailure);
        Assert.Equal(SiteFailureKind.Refused, gateway.LastFailureKind);
    }

    [Fact]
    public async Task A_wrapper_that_sends_us_to_the_home_page_says_so_instead_of_no_gateway()
    {
        var http = new MapHttp(url => url.Contains("/l/", StringComparison.Ordinal)
            ? MapHttp.Redirect(url, Site)
            : MapHttp.Html(Site, "<html><body><nav><a href=\"/movies/\">أفلام</a></nav></body></html>"));
        var gateway = new Gateway(new Fetcher(http), http);

        var info = await gateway.TryMirrorsAsync(OneMirror(), Site, CancellationToken.None);

        Assert.Null(info);
        Assert.Contains("home page", gateway.LastFailure);
        Assert.DoesNotContain("no gateway", gateway.LastFailure);
        Assert.Equal(SiteFailureKind.Moved, gateway.LastFailureKind);
    }

    [Fact]
    public async Task The_wrapper_that_answers_with_its_gateway_still_reaches_the_file()
    {
        const string GatewayUrl = "https://myseed.tv/category/dl/?r=438690302";
        const string FilePage =
            "<html><body><a class=\"downloadbtn\" href=\"https://cdnfdcp2504.cdn.makeup/d/file.mp4\">تحميل</a></body></html>";
        var http = new MapHttp(url => url.Contains("/l/", StringComparison.Ordinal)
            ? MapHttp.Redirect(url, GatewayUrl)
            : MapHttp.Html(url, FilePage));
        var gateway = new Gateway(new Fetcher(http), http);

        var info = await gateway.TryMirrorsAsync(OneMirror(), Site, CancellationToken.None);

        Assert.NotNull(info);
        Assert.EndsWith("file.mp4", info!.DirectLink, StringComparison.Ordinal);
    }

    [Fact]
    public void The_silent_site_reaches_the_row_as_the_site_and_not_as_a_mirror_that_failed()
    {
        var page = new ScanResult("t", "", QualityPage, Array.Empty<QualityLink>(), Array.Empty<string>())
        {
            Mirrors = OneMirror(),
        };

        var silent = Scraper.LinkFrom(MirrorResult.Silent("the site answered the walk with nothing"), page, "1080p");
        Assert.Equal(LinkOutcome.PageUnreadable, silent.Outcome);
        Assert.True(silent.SiteSilent);

        // A page that really could not be read keeps its own answer: the two must not share a sentence.
        var unreadable = Scraper.LinkFrom(MirrorResult.Unreadable("the page could not be read"), page, "1080p");
        Assert.Equal(LinkOutcome.PageUnreadable, unreadable.Outcome);
        Assert.False(unreadable.SiteSilent);
    }
}
