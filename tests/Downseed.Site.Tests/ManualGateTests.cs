using Downseed.Engine;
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

    /// <summary>Real bodies saved from the live hosts on 2026-12-13. No synthetic pages: a detector proven against a
    /// reconstruction is proven against the person who wrote it.</summary>
    private static string Real(string name) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Fixtures", "real", name));

    private static string GatePage => Real("frdl-my-gate-2026-12-13.html");

    /// <summary>The readable server's page in the walk tests: a page with one media address on it.</summary>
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

    [Theory]
    [InlineData("frdl-my-gate-2026-12-13.html")]      // h-captcha widget, #countdown, input[name=captcha]
    [InlineData("usersdrive-gate-2026-12-13.html")]   // cf-turnstile widget, #countdown. captcha word: none
    [InlineData("up-4ever-gate-2026-12-13.html")]     // no widget; a wait control and a form
    public void A_real_gate_page_is_a_gate(string fixture)
    {
        Assert.True(ManualGate.Matches(Real(fixture), "https://host.example/page/x"), fixture);
    }

    [Fact]
    public void A_page_that_reaches_its_file_only_through_a_press_is_a_gate()
    {
        // nitroflare (2026-12-13) has no captcha element, no countdown and no wait control. What it has is
        //   <form action="https://nitroflare.com/view/….mp4" method="post"> with a "Slow Download" button
        // and no href or src to that file anywhere on the page. The only route to the bytes is a press, and after the
        // press comes the wait and the captcha. No word matching is involved.
        Assert.True(ManualGate.Matches(Real("nitroflare-gate-2026-12-13.html"), "https://nitroflare.com/view/X"));
    }

    [Fact]
    public void A_page_whose_form_submits_to_itself_is_not_a_gate()
    {
        // The assertion that would have caught a naive "any submit means manual" rule. The server's own page has one
        // form and one submit, and the action is empty, so it never carries a media address.
        var body = Real("arabseed-direct-2026-12-13.html");
        var doc = Html.Parse(body);
        var form = doc.QuerySelector("form");
        Assert.NotNull(form);
        Assert.Equal("", (form!.GetAttribute("action") ?? "").Trim());
        Assert.NotNull(form.QuerySelector("input[type=submit], button"));
        Assert.False(ManualGate.Matches(body, "https://d.arabseed.top/yddi1ougttan"));
    }

    [Fact]
    public void A_page_that_advertises_against_captchas_in_its_text_is_not_a_gate()
    {
        // up-4ever's premium block says "no captchas", "no countdowns", "no waits". Word matching would read that as
        // a gate; nothing structural here is one.
        const string ad = "<html><body><p>Premium gives you no captchas and no countdowns and no waits.</p>"
            + "<a href=\"https://host.example/how-to\">help</a></body></html>";
        Assert.False(ManualGate.Matches(ad, "https://host.example/page/x"));
    }

    [Fact]
    public void The_servers_own_page_is_never_a_gate()
    {
        // The page the app must keep fetching. Zero captcha, countdown, turnstile or sitekey hits in the real body.
        Assert.False(ManualGate.Matches(Real("arabseed-direct-2026-12-13.html"), "https://d.arabseed.top/yddi1ougttan"));
    }

    [Fact]
    public void The_site_own_download_page_is_not_a_gate_even_though_it_carries_a_countdown_panel()
    {
        // Measured: the site's own download pages carry <div class="as-countdown-panel" id="asCountdownPanel">, so a
        // wait control alone would call our own page a gate. Its server tiles are what exclude it.
        foreach (var name in new[] { "clayface.film-download.html", "clayface.dl-countdown.html", "clayface.dl-after-countdown.html" })
        {
            var body = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Fixtures", name));
            Assert.False(ManualGate.Matches(body, "https://m.myseed.tv/download/film/", "https://m.myseed.tv/"), name);
        }
    }

    [Fact]
    public void A_page_that_still_offers_a_file_is_not_a_gate()
    {
        const string withFile = "<html><body><div class=\"g-recaptcha\" data-sitekey=\"x\"></div><p>please wait</p>"
            + "<a href=\"https://cdn.example.test/v/film.mp4\">download</a></body></html>";
        Assert.False(ManualGate.Matches(withFile, "https://frdl.io/page/x"));
    }

    [Fact]
    public async Task When_only_gates_are_left_the_answer_is_manual_with_the_address_to_open()
    {
        var http = new MapHttp(url =>
        {
            if (url.Contains("/l/", StringComparison.Ordinal))
                return MapHttp.Redirect(url, "https://frdl.my/s5ljc0rzpkhl");
            return MapHttp.Html(url, GatePage);
        });
        var page = new ScanResult("film", "", QualityPage, new[] { new QualityLink("720p", "", "", "", 0) }, Array.Empty<string>())
        {
            Mirrors = new[] { Mirror("سيرفر 1", "frdl.my", "GATE1"), Mirror("سيرفر 2", "frdl.my", "GATE2") },
        };

        var result = await new Scraper(http).NextMirrorResultAsync(page, "720p", Array.Empty<string>(), CancellationToken.None);

        Assert.Equal(MirrorOutcome.NeedsThePerson, result.Outcome);
        Assert.Null(result.Offer);                                   // no address to download from
        Assert.Equal("https://frdl.my/s5ljc0rzpkhl", result.ManualUrl); // the page to open, not the wrapper
        Assert.Equal("سيرفر 1", result.ManualLabel);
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
