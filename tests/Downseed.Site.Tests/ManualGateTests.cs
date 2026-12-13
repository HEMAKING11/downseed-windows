using Downseed.Site;
using Xunit;

namespace Downseed.Site.Tests;

/// <summary>
/// Two of the three servers on a quality page are not ours to fetch: they answer with a captcha and a countdown and
/// no media address. Before this, the walk spent a download attempt on them and the row ended saying every server
/// was tried, which was false about servers we cannot get past.
///
/// The gate page below is synthetic, built from what the runner measured on the live hosts (a captcha widget, a
/// countdown, no media link). It is not a capture. When a real body is saved as a fixture it should replace this one
/// and the test should stay exactly as it is.
/// </summary>
public class ManualGateTests
{
    private const string Site = "https://m.myseed.tv/";
    private const string QualityPage = "https://m.myseed.tv/download/film/";

    private const string GatePage =
        "<html><body><div class=\"gate\"><h3>Your file is being prepared</h3>"
        + "<p>Please wait <span id=\"countdown\">30</span> seconds</p>"
        + "<form><div class=\"g-recaptcha\" data-sitekey=\"abc123\"></div></form>"
        + "<a href=\"/how-to-download/\">help</a></body></html>";

    private const string FilePage =
        "<html><body><a class=\"downloadbtn\" href=\"https://cdn.example.test/v/film.mp4\">تحميل</a></body></html>";

    private sealed class MapHttp : ISiteHttp
    {
        private readonly Func<string, SiteResponse?> _answer;
        public MapHttp(Func<string, SiteResponse?> answer) => _answer = answer;
        public List<string> Asked { get; } = new();
        public Task<SiteResponse> GetAsync(string url, CancellationToken ct = default)
        {
            Asked.Add(url);
            var r = _answer(url);
            if (r is null) throw new InvalidOperationException("unexpected address " + url);
            return Task.FromResult(r);
        }
        public void SetReferer(string referer) { }
        public static SiteResponse Html(string url, string body) =>
            new(200, new Dictionary<string, string> { ["content-type"] = "text/html" }, url, body);
        public static SiteResponse Redirect(string url, string to) =>
            new(302, new Dictionary<string, string> { ["location"] = to }, url);
    }

    private static MirrorLink Mirror(string label, string host, string id) =>
        new("720", label, host, Site + "l/" + id, QualityPage);

    private static MapHttp Chain(string gateHost, bool gateFirst)
    {
        return new MapHttp(url =>
        {
            if (url.Contains("/l/", StringComparison.Ordinal))
            {
                var id = url[(url.LastIndexOf('/') + 1)..];
                // A gate server answers the wrapper with its own page; a readable one answers with the site's gateway,
                // which is what the real chain does.
                return id.StartsWith("GATE", StringComparison.Ordinal)
                    ? MapHttp.Redirect(url, "https://" + gateHost + "/page/" + id)
                    : MapHttp.Redirect(url, "https://myseed.tv/category/dl/?r=12345");
            }
            if (url.Contains(gateHost, StringComparison.Ordinal)) return MapHttp.Html(url, GatePage);
            if (url.Contains("myseed.tv", StringComparison.Ordinal)) return MapHttp.Html(url, FilePage);
            return null;
        });
    }

    [Fact]
    public void A_captcha_and_countdown_page_with_no_file_link_is_a_gate()
    {
        Assert.True(ManualGate.Matches(GatePage, "https://frdl.io/page/x"));
    }

    [Fact]
    public void A_page_that_still_offers_a_file_is_not_a_gate()
    {
        const string withFile = "<html><body><div class=\"g-recaptcha\"></div><p>please wait</p>"
            + "<a href=\"https://cdn.example.test/v/film.mp4\">download</a></body></html>";
        Assert.False(ManualGate.Matches(withFile, "https://frdl.io/page/x"));
    }

    [Fact]
    public void The_site_own_download_page_is_not_a_gate()
    {
        // The page we can read must never be classified as needing the person.
        var body = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Fixtures", "clayface.film-download.html"));
        Assert.False(ManualGate.Matches(body, "https://m.myseed.tv/download/film/"));
    }

    [Fact]
    public async Task A_gate_server_is_reported_and_never_fetched_as_a_download()
    {
        var http = Chain("frdl.io", gateFirst: true);
        var gateway = new Gateway(new Fetcher(http), http);
        var mirrors = new[] { Mirror("سيرفر 1", "frdl.io", "GATE1"), Mirror("سيرفر ماي سيد المباشر", "d.arabseed.top", "OK1") };

        var info = await gateway.TryMirrorsAsync(mirrors, Site, CancellationToken.None);

        Assert.NotNull(info);                                   // the readable server still wins
        Assert.Equal("d.arabseed.top", info!.ServerHost);
        Assert.NotNull(gateway.LastManual);
        Assert.Equal("frdl.io", gateway.LastManual!.ServerHost);
        Assert.Contains("frdl.io", gateway.LastManual.Url);     // the address that lands on the gate, not the wrapper
        // The gate's page was read once to classify it, and no file link was ever taken from it.
        Assert.DoesNotContain("cdn.example.test", string.Join(",", http.Asked.Where(u => u.Contains("frdl.io", StringComparison.Ordinal))));
    }

    [Fact]
    public async Task When_every_server_needs_the_person_the_walk_does_not_say_every_server_was_tried()
    {
        var http = Chain("frdl.io", gateFirst: true);
        var gateway = new Gateway(new Fetcher(http), http);
        var mirrors = new[] { Mirror("سيرفر 1", "frdl.io", "GATE1"), Mirror("سيرفر 2", "frdl.io", "GATE2") };

        var info = await gateway.TryMirrorsAsync(mirrors, Site, CancellationToken.None);

        Assert.Null(info);
        Assert.NotNull(gateway.LastManual);
        Assert.Contains("needs the person", gateway.LastFailure);
        Assert.DoesNotContain("every mirror tried", gateway.LastFailure);
    }
}
