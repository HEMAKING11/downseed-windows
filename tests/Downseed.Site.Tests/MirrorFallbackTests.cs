using System.Text;
using Downseed.Site;
using Xunit;

namespace Downseed.Site.Tests;

/// <summary>
/// A download page that offers four mirrors for one quality, which is the shape the live page has: the direct tile
/// marked «الأسرع», then File-Up, Samaup and Uptobox. The resolver has to keep all four, and hand back the next one
/// when the downloader reports that the one it took is gone.
///
/// The fixture is owned: every host here is a name that does not resolve, so nothing leaves the machine.
/// </summary>
public class MirrorFallbackTests
{
    private const string EpisodePage = "https://myseed.tv/some-episode/";
    private const string DownloadPage = "https://myseed.tv/some-episode/download/";
    private const string Site = "https://myseed.tv/";

    private static readonly (string Label, string Host, string File, string Id)[] Servers =
    {
        ("سيرفر ماي سيد المباشر", "cdn.dead.example", "https://cdn.dead.example/x/[arabseed].Show.S01E01.720p.mp4", "700001"),
        ("File-Up", "file-up.example", "https://file-up.example/f/[arabseed].Show.S01E01.720p.mp4", "700002"),
        ("Samaup", "samaup.example", "https://samaup.example/s/[arabseed].Show.S01E01.720p.mp4", "700003"),
        ("Uptobox", "uptobox.example", "https://uptobox.example/u/[arabseed].Show.S01E01.720p.mp4", "700004"),
    };

    private static string Wrapper(string destination)
    {
        var bytes = Encoding.UTF8.GetBytes(destination);
        var token = Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');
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

    /// <summary>A transport that answers the whole chain from the four mirrors, and nothing else.</summary>
    private static MapHttp Chain()
    {
        return new MapHttp(url =>
        {
            if (url == EpisodePage)
                return MapHttp.Html(url, "<html><body><a class=\"btton download__btn\" href=\"/some-episode/download/\">تحميل الآن</a></body></html>");
            if (url == DownloadPage)
                return MapHttp.Html(url, DownloadPageHtml());

            foreach (var server in Servers)
            {
                var wrapper = Wrapper(server.File);
                var gateway = "https://myseed.tv/category/dl/?r=" + server.Id;
                var step = gateway + "&as_1=1";
                if (url == wrapper) return MapHttp.Redirect(url, gateway);
                if (url == gateway)
                    return MapHttp.Html(url, "<html><body><a class=\"downloadbtn\" href=\"" + step + "\">تحميل</a></body></html>");
                if (url == step)
                    return MapHttp.Html(url, "<html><body><a href=\"" + server.File + "\">تحميل</a></body></html>");
            }
            return null;
        });
    }

    private static async Task<ScanResult> Scan()
    {
        var http = Chain();
        var scraper = new Scraper(http);
        var outcome = await scraper.ScanEpisodeAsync(EpisodePage, CancellationToken.None);
        Assert.True(outcome.Ok, outcome.Message + " | " + scraper.LastFailure);
        return outcome.Result!;
    }

    [Fact]
    public async Task The_scan_keeps_every_mirror_for_a_quality_not_only_the_one_it_took()
    {
        var page = await Scan();

        Assert.Equal(4, page.Mirrors.Count);
        Assert.Equal(new[] { "سيرفر ماي سيد المباشر", "File-Up", "Samaup", "Uptobox" }, page.Mirrors.Select(m => m.ServerLabel));
        Assert.Equal(new[] { "cdn.dead.example", "file-up.example", "samaup.example", "uptobox.example" }, page.Mirrors.Select(m => m.ServerHost));
        Assert.All(page.Mirrors, m => Assert.Equal("720", m.Quality));
        Assert.All(page.Mirrors, m => Assert.Equal(DownloadPage, m.QualityPageUrl));

        var link = Assert.Single(page.Links);
        Assert.Equal("720p", link.Quality);
        Assert.Equal("سيرفر ماي سيد المباشر", link.ServerLabel);
        Assert.Equal("cdn.dead.example", link.ServerHost);
    }

    [Fact]
    public async Task A_link_proved_gone_is_replaced_by_the_next_mirror_on_the_page()
    {
        var page = await Scan();
        var scraper = new Scraper(Chain());

        // The engine took the direct tile and the file host said it is not there.
        var next = await scraper.NextMirrorAsync(page, "720p", new[] { "cdn.dead.example" }, CancellationToken.None);

        Assert.NotNull(next);
        Assert.Equal("File-Up", next!.ServerLabel);
        Assert.Equal("file-up.example", next.ServerHost);
        Assert.Contains("file-up.example", next.DirectUrl);
        Assert.NotEqual(page.Links[0].DirectUrl, next.DirectUrl);
    }

    [Fact]
    public async Task The_walk_continues_past_the_first_dead_mirror_to_the_third()
    {
        var page = await Scan();
        var scraper = new Scraper(Chain());

        var next = await scraper.NextMirrorAsync(page, "720p", new[] { "cdn.dead.example", "file-up.example" }, CancellationToken.None);

        Assert.NotNull(next);
        Assert.Equal("Samaup", next!.ServerLabel);
    }

    [Fact]
    public async Task When_every_mirror_has_been_tried_it_ends_and_says_so()
    {
        var page = await Scan();
        var scraper = new Scraper(Chain());

        var next = await scraper.NextMirrorAsync(page, "720p",
            new[] { "cdn.dead.example", "file-up.example", "samaup.example", "uptobox.example" }, CancellationToken.None);

        Assert.Null(next);
    }

    [Fact]
    public async Task A_quality_with_no_mirror_left_is_not_reported_as_a_dead_page()
    {
        var page = await Scan();
        var http = Chain();
        var scraper = new Scraper(http);

        var next = await scraper.NextMirrorAsync(page, "720p", new[] { "cdn.dead.example", "file-up.example", "samaup.example", "uptobox.example" }, CancellationToken.None);

        Assert.Null(next);
        Assert.Contains("no mirror left to try", scraper.LastFailure);
    }

    [Fact]
    public async Task A_mirror_list_is_bounded_so_the_walk_always_ends()
    {
        // Twelve tiles on one quality: the resolver keeps at most MaxMirrorsPerQuality, so no walk can run forever.
        var tiles = new StringBuilder();
        for (var i = 0; i < 12; i++)
        {
            var file = "https://mirror" + i + ".example/f.mp4";
            tiles.Append("<li><a class=\"download__item\" href=\"" + Wrapper(file) + "\"><h4>Mirror " + i + "</h4></a></li>");
        }
        var html = "<html><body><div class=\"tab__inner\" data-quality=\"720\"><ul>" + tiles + "</ul></div></body></html>";
        var doc = Html.Parse(html);
        var gateway = new Gateway(new Fetcher(new MapHttp(_ => null)), new MapHttp(_ => null));
        var anchors = doc.QuerySelectorAll("a[href]")
            .Select(a => new Anchor(a, a.GetAttribute("href")!))
            .ToList();

        var plan = gateway.MirrorsFor(anchors, "720", DownloadPage);

        Assert.Equal(Discovery.MaxMirrorsPerQuality, plan.Count);
    }

    [Fact]
    public async Task A_scan_where_every_mirror_fails_names_all_of_them_not_the_first()
    {
        var http = new MapHttp(url =>
        {
            if (url == EpisodePage)
                return MapHttp.Html(url, "<html><body><a class=\"btton download__btn\" href=\"/some-episode/download/\">تحميل الآن</a></body></html>");
            if (url == DownloadPage)
                return MapHttp.Html(url, DownloadPageHtml());
            // Every wrapper answers, but no gateway page carries a button.
            foreach (var server in Servers)
            {
                if (url == Wrapper(server.File))
                    return MapHttp.Redirect(url, "https://myseed.tv/category/dl/?r=" + server.Id);
                if (url == "https://myseed.tv/category/dl/?r=" + server.Id)
                    return MapHttp.Html(url, "<html><body><p>لا يوجد شيء هنا</p></body></html>");
            }
            return null;
        });
        var scraper = new Scraper(http);

        var outcome = await scraper.ScanEpisodeAsync(EpisodePage, CancellationToken.None);

        Assert.False(outcome.Ok);
        Assert.Contains("every mirror tried (4 of 4)", outcome.Message);
        foreach (var server in Servers)
            Assert.Contains(server.Label, outcome.Message);
    }
}
