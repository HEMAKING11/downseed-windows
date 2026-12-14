using Downseed.Engine;
using Downseed.Site;
using Xunit;

namespace Downseed.Site.Tests;

/// <summary>
/// One quality page lists the same three servers for every quality. Two of them answer with a check meant for a
/// person, and that answer cannot change in the few seconds between one quality's walk and the next one's - so the
/// second and third walks were paying for the same page again, and the requests were ones we are not allowed to use.
///
/// The verdict lives for one scan and no longer. It is not a memory of "this host is a gate": a host that answered
/// with a check a minute ago may be serving now, and a walk that refused to look would be refusing on old evidence.
/// </summary>
public class GateVerdictTests
{
    private const string Site = "https://m.myseed.tv/";
    private const string QualityPage = "https://m.myseed.tv/download/film/";
    private const string GateHost = "frdl.io";

    private static string Real(string name) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Fixtures", "real", name));

    private const string FilePage =
        "<html><body><a class=\"downloadbtn\" href=\"https://cdn.example.test/v/film.mp4\">تحميل</a></body></html>";

    private sealed class MapHttp : ISiteHttp
    {
        private readonly Func<string, SiteResponse?> _answer;
        public MapHttp(Func<string, SiteResponse?> answer) => _answer = answer;
        public List<string> Asked { get; } = new();
        public int AskedOf(string host) => Asked.Count(u => u.Contains(host, StringComparison.Ordinal));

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

    /// <summary>The real chain: a wrapper on the site answers either with the site's own gateway (a server we can
    /// read) or with the gate host's page (a server we cannot).</summary>
    private static MapHttp Chain() => new(url =>
    {
        if (url.Contains("/l/", StringComparison.Ordinal))
        {
            var id = url[(url.LastIndexOf('/') + 1)..];
            return id.StartsWith("GATE", StringComparison.Ordinal)
                ? MapHttp.Redirect(url, "https://" + GateHost + "/page/" + id)
                : MapHttp.Redirect(url, "https://myseed.tv/category/dl/?r=12345");
        }
        if (url.Contains(GateHost, StringComparison.Ordinal)) return MapHttp.Html(url, Real("frdl-my-gate-2026-12-13.html"));
        if (url.Contains("myseed.tv", StringComparison.Ordinal)) return MapHttp.Html(url, FilePage);
        return null;
    });

    private static MirrorLink[] Quality(string suffix) => new[]
    {
        Mirror("سيرفر 1", GateHost, "GATE" + suffix),
        Mirror("سيرفر ماي سيد المباشر", "d.arabseed.top", "OK" + suffix),
    };

    [Fact]
    public async Task A_host_that_answered_with_a_check_is_not_asked_again_for_the_next_quality()
    {
        var http = Chain();
        var gateway = new Gateway(new Fetcher(http), http);

        var first = await gateway.TryMirrorsAsync(Quality("1"), Site, CancellationToken.None);
        Assert.NotNull(first);
        Assert.Equal("d.arabseed.top", first!.ServerHost);
        var askedAfterFirst = http.AskedOf(GateHost);
        Assert.True(askedAfterFirst > 0, "the gate's page has to be read once to be classified");

        var second = await gateway.TryMirrorsAsync(Quality("2"), Site, CancellationToken.None);
        Assert.NotNull(second);
        Assert.Equal("d.arabseed.top", second!.ServerHost);

        // The same host, the same scan, seconds later: not asked again, and the address it gave the first time is
        // still the one on offer.
        Assert.Equal(askedAfterFirst, http.AskedOf(GateHost));
        Assert.NotNull(gateway.LastManual);
        Assert.Equal(GateHost, gateway.LastManual!.ServerHost);
        Assert.Contains(GateHost, gateway.LastManual.Url);
    }

    [Fact]
    public async Task When_the_only_server_left_is_a_known_gate_the_walk_says_so_without_asking_it()
    {
        var http = Chain();
        var gateway = new Gateway(new Fetcher(http), http);
        await gateway.TryMirrorsAsync(Quality("1"), Site, CancellationToken.None);
        var askedAfterFirst = http.AskedOf(GateHost);

        // A quality whose only server is the one already known to be a gate: there is nowhere to go, and the walk
        // must say that in the terms of a gate - not as a server that failed, and not as "every mirror tried".
        var onlyGate = new[] { Mirror("سيرفر 1", GateHost, "GATE3") };
        var info = await gateway.TryMirrorsAsync(onlyGate, Site, CancellationToken.None);

        Assert.Null(info);
        Assert.Equal(askedAfterFirst, http.AskedOf(GateHost));      // not asked again
        Assert.Contains("needs the person", gateway.LastFailure);
        Assert.DoesNotContain("every mirror tried", gateway.LastFailure);
        Assert.NotNull(gateway.LastManual);
        Assert.Contains(GateHost, gateway.LastManual!.Url);          // the address to hand over is still there
    }

    [Fact]
    public async Task A_known_gate_is_tried_after_every_server_we_can_read()
    {
        var http = Chain();
        var gateway = new Gateway(new Fetcher(http), http);
        await gateway.TryMirrorsAsync(Quality("1"), Site, CancellationToken.None);

        // The page's own order: the gate first, the readable server second.
        var doc = Html.Parse("<div class=\"quality-720\">"
                             + "<a href=\"https://" + GateHost + "/page/GATE9\">gate</a>"
                             + "<a href=\"" + Site + "l/OK9\">ok</a></div>");
        var candidates = doc.QuerySelectorAll("a").Select(a => new Anchor(a, a.GetAttribute("href") ?? "")).ToList();

        var plan = gateway.MirrorsFor(candidates, "720", QualityPage);

        Assert.Equal(GateHost, plan[^1].ServerHost);
        // Its place in the page's list is untouched by the reordering: a row that says "1 of 2" is describing the
        // page, not our plan.
        Assert.Equal(1, plan[^1].PageIndex);
        Assert.Equal(2, plan[^1].PageCount);
    }

    [Fact]
    public async Task A_new_scan_asks_the_host_again()
    {
        var http = Chain();
        var gateway = new Gateway(new Fetcher(http), http);
        await gateway.TryMirrorsAsync(Quality("1"), Site, CancellationToken.None);
        var askedAfterFirst = http.AskedOf(GateHost);

        // What a scan does before it walks anything. The verdict was about a page read a moment ago; a scan that
        // starts later must look again rather than refuse a host on old evidence.
        gateway.ResetHostVerdicts();
        gateway.ResetGateVerdicts();
        await gateway.TryMirrorsAsync(Quality("2"), Site, CancellationToken.None);

        Assert.True(http.AskedOf(GateHost) > askedAfterFirst);
    }
}
