using System.Text;
using Downseed.Engine;
using Downseed.Site;
using Xunit;

namespace Downseed.Site.Tests;

/// <summary>
/// The engine's door to the page's other mirrors: `IMirrorSource`. It has to answer in the engine's own terms, say
/// why it ended, and never mistake "the site refused us" for "every server was tried".
///
/// The fixture is owned: every host here is a name that does not resolve, so nothing leaves the machine.
/// </summary>
public class MirrorSourceTests
{
    private const string EpisodePage = "https://myseed.tv/some-episode/";
    private const string DownloadPage = "https://myseed.tv/some-episode/download/";

    private static readonly (string Label, string Host, string File, string Id)[] Servers =
    {
        ("سيرفر ماي سيد المباشر", "cdn.dead.example", "https://cdn.dead.example/x/[arabseed].Show.S01E01.720p.mp4", "700001"),
        ("File-Up", "file-up.example", "https://file-up.example/f/[arabseed].Show.S01E01.720p.mp4", "700002"),
        ("Samaup", "samaup.example", "https://samaup.example/s/[arabseed].Show.S01E01.720p.mp4", "700003"),
    };

    private static string Wrapper(string destination)
    {
        var token = Convert.ToBase64String(Encoding.UTF8.GetBytes(destination)).TrimEnd('=').Replace('+', '-').Replace('/', '_');
        return "https://myseed.tv/l/" + token;
    }

    private static string DownloadPageHtml()
    {
        var tiles = new StringBuilder();
        foreach (var server in Servers)
        {
            var recommended = server.Host == "cdn.dead.example" ? " as-recommended-server" : "";
            tiles.Append("<li><a class=\"download__item" + recommended + "\" href=\"" + Wrapper(server.File) + "\">"
                         + "<div class=\"text\"><h4>" + server.Label + "</h4><p>التحميل الآن - 720p</p></div></a></li>");
        }
        return "<html><body><div class=\"downloads__tabs\"><div class=\"download__box\" data-quality=\"720\">720p</div></div>"
               + "<div class=\"tab__inner\" data-quality=\"720\"><ul class=\"downloads__links__list\">" + tiles + "</ul></div>"
               + "</body></html>";
    }

    /// <summary>The whole chain, answered from the three mirrors. <paramref name="refuse"/> makes the gateway refuse.</summary>
    private static MapHttp Chain(bool refuse = false, bool cancelAt = false)
    {
        return new MapHttp(url =>
        {
            if (cancelAt && url != EpisodePage && url != DownloadPage)
                throw new OperationCanceledException();
            if (url == EpisodePage)
                return MapHttp.Html(url, "<html><body><a class=\"btton download__btn\" href=\"/some-episode/download/\">تحميل الآن</a></body></html>");
            if (url == DownloadPage)
                return MapHttp.Html(url, DownloadPageHtml());

            foreach (var server in Servers)
            {
                var gateway = "https://myseed.tv/category/dl/?r=" + server.Id;
                var step = gateway + "&as_1=1";
                if (url == Wrapper(server.File)) return MapHttp.Redirect(url, gateway);
                if (url == gateway)
                    return refuse
                        ? new SiteResponse(403, new Dictionary<string, string> { ["server"] = "cloudflare", ["cf-mitigated"] = "challenge" }, url, "Just a moment...")
                        : MapHttp.Html(url, "<html><body><a class=\"downloadbtn\" href=\"" + step + "\">تحميل</a></body></html>");
                if (url == step)
                    return MapHttp.Html(url, "<html><body><a href=\"" + server.File + "\">تحميل</a></body></html>");
            }
            return null;
        });
    }

    /// <summary>SiteClient talks to the network, so the mirror source is exercised through a scraper over the stub.</summary>
    private static async Task<ScanResult> Scan(MapHttp http)
    {
        var scraper = new Scraper(http);
        var outcome = await scraper.ScanEpisodeAsync(EpisodePage, CancellationToken.None);
        Assert.True(outcome.Ok, outcome.Message + " | " + scraper.LastFailure);
        return outcome.Result!;
    }

    private static Task<MirrorResult> Next(ScanResult page, MapHttp http, string quality, params string[] tried)
        => new Scraper(http).NextMirrorResultAsync(page, quality, tried, CancellationToken.None);

    [Fact]
    public async Task A_found_mirror_carries_the_address_the_host_and_the_pages_own_name()
    {
        var page = await Scan(Chain());

        var result = await Next(page, Chain(), "720p", "cdn.dead.example");

        Assert.Equal(MirrorOutcome.Found, result.Outcome);
        Assert.NotNull(result.Offer);
        Assert.Equal("File-Up", result.Offer!.DisplayName);
        Assert.Equal("file-up.example", result.Offer.Host);
        Assert.Contains("file-up.example", result.Offer.DirectUrl);
        Assert.DoesNotContain("/category/dl/", result.Offer.DirectUrl);
    }

    [Fact]
    public async Task Every_mirror_already_tried_is_exhausted_and_says_every_one_was_tried()
    {
        var page = await Scan(Chain());

        var result = await Next(page, Chain(), "720p", "cdn.dead.example", "file-up.example", "samaup.example");

        Assert.Equal(MirrorOutcome.Exhausted, result.Outcome);
        Assert.Null(result.Offer);
        Assert.Contains("no mirror left to try", result.Message);
    }

    [Fact]
    public async Task A_site_that_refuses_the_walk_is_unreadable_not_exhausted()
    {
        // The difference matters: with a challenge we never judged the other mirrors, so a row must not claim
        // every server was tried.
        var page = await Scan(Chain());

        var result = await Next(page, Chain(refuse: true), "720p", "cdn.dead.example");

        Assert.Equal(MirrorOutcome.PageUnreadable, result.Outcome);
        Assert.Null(result.Offer);
        Assert.DoesNotContain("no mirror left", result.Message);
    }

    [Fact]
    public async Task A_quality_the_page_never_offered_is_exhausted_without_a_walk()
    {
        var page = await Scan(Chain());
        var http = Chain();

        var result = await Next(page, http, "1080p");

        Assert.Equal(MirrorOutcome.Exhausted, result.Outcome);
        Assert.Empty(http.Requested);
    }

    [Fact]
    public async Task A_cancelled_walk_stops_instead_of_moving_to_the_next_mirror()
    {
        // The walk used to swallow OperationCanceledException and try the next mirror, which is a hang with a
        // friendly face. It must come out.
        var page = await Scan(Chain());
        var http = Chain(cancelAt: true);
        var scraper = new Scraper(http);

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            scraper.NextMirrorAsync(page, "720p", Array.Empty<string>(), CancellationToken.None));
    }

    [Fact]
    public void The_stated_size_is_a_band_not_an_equality_check()
    {
        // The page prints two decimals of a MiB, so the parsed value can sit up to about 5,242 bytes either side of
        // the real length. For the one file we measured it happened to land on the exact byte count, which is luck:
        // an equality check would pass here and fail on the next file.
        var stated = Scraper.ParseSizeBytes("410.91 ميجا بايت");
        var off = Math.Abs(stated - 430870364L);

        Assert.True(off <= 5242, "the stated size is more than the rounding bound out: " + off + " bytes");
        Assert.True(off < 430870364L / 100, "a band of one per cent is already far wider than the rounding needs");
    }
}
