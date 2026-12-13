using Downseed.Engine;
using Downseed.Site;
using Xunit;

namespace Downseed.Site.Tests;

/// <summary>
/// The page lists three qualities and three servers each. Walking every one of them to build a list he did not ask
/// for is what made the first press slow: listing costs two requests, and the walk belongs to the quality he picks.
/// </summary>
public class ListOnlyTests
{
    private const string EpisodePage = "https://m.myseed.tv/selary/x/";
    private const string DownloadPage = "https://m.myseed.tv/download/film/";

    private sealed class Recorder : ISiteHttp
    {
        private readonly string _qualityPage;
        public Recorder(string qualityPage) => _qualityPage = qualityPage;
        public List<string> Asked { get; } = new();
        public Task<SiteResponse> GetAsync(string url, CancellationToken ct = default)
        {
            Asked.Add(url);
            if (url == EpisodePage)
                return Task.FromResult(new SiteResponse(200, new Dictionary<string, string> { ["content-type"] = "text/html" }, url,
                    "<html><body><a class=\"downloadbtn\" href=\"" + DownloadPage + "\">تحميل</a></body></html>"));
            if (url == DownloadPage)
                return Task.FromResult(new SiteResponse(200, new Dictionary<string, string> { ["content-type"] = "text/html" }, url,
                    File.ReadAllText(_qualityPage)));
            // Any server walk: a wrapper redirects to a gateway, and the gateway carries the file.
            if (url.Contains("/l/", StringComparison.Ordinal))
                return Task.FromResult(new SiteResponse(302, new Dictionary<string, string> { ["location"] = "https://myseed.tv/category/dl/?r=12345" }, url));
            return Task.FromResult(new SiteResponse(200, new Dictionary<string, string> { ["content-type"] = "text/html" }, url,
                "<html><body><a class=\"downloadbtn\" href=\"https://cdn.example.test/v/f.mp4\">تحميل</a></body></html>"));
        }
        public void SetReferer(string referer) { }
    }

    private static string Fixture() => Path.Combine(AppContext.BaseDirectory, "Fixtures", "clayface.film-download.html");

    [Fact]
    public async Task A_list_only_scan_lists_the_qualities_with_their_sizes_and_walks_no_server()
    {
        var http = new Recorder(Fixture());
        var outcome = await new Scraper(http).ScanEpisodeAsync(EpisodePage, CancellationToken.None, listOnly: true);

        Assert.True(outcome.Ok, outcome.Message);
        var result = outcome.Result!;
        Assert.Equal(2, http.Asked.Count);                     // the episode page and the download page, nothing else
        Assert.DoesNotContain(http.Asked, u => u.Contains("/l/", StringComparison.Ordinal));
        Assert.Equal(3, result.Links.Count);                   // 1080, 720, 480
        Assert.All(result.Links, l => Assert.Equal("", l.DirectUrl));
        Assert.All(result.Links, l => Assert.True(l.SizeBytes > 0, "a listed quality shows the size the block states"));
        Assert.Equal(9, result.Mirrors.Count);                 // three servers for each of three qualities, kept
    }

    [Fact]
    public async Task Every_mirror_carries_its_place_in_the_list_the_page_named()
    {
        var http = new Recorder(Fixture());
        var listed = await new Scraper(http).ScanEpisodeAsync(EpisodePage, CancellationToken.None, listOnly: true);
        var page = listed.Result!;

        foreach (var quality in new[] { "1080", "720", "480" })
        {
            var mine = page.Mirrors.Where(m => m.Quality == quality).ToList();
            Assert.Equal(3, mine.Count);
            // The page's own numbering: 1..3 for the three servers it names, whatever order the walk later takes.
            Assert.Equal(new[] { 1, 2, 3 }, mine.Select(m => m.PageIndex).OrderBy(i => i).ToArray());
            Assert.All(mine, m => Assert.Equal(3, m.PageCount));
        }
    }

    [Fact]
    public async Task The_offer_carries_the_servers_place_in_the_list_the_page_named()
    {
        var lister = new Recorder(Fixture());
        var listed = await new Scraper(lister).ScanEpisodeAsync(EpisodePage, CancellationToken.None, listOnly: true);
        var page = listed.Result!;

        var walker = new Recorder(Fixture());
        var walked = await new Scraper(walker).ResolveQualityAsync(page, "720p", CancellationToken.None);

        Assert.Equal(MirrorOutcome.Found, walked.Outcome);
        var offer = walked.Offer!;
        Assert.Equal(3, offer.Count);                       // the page lists three servers for this quality
        Assert.InRange(offer.Index, 1, 3);
        var asked = walker.Asked.First(u => u.Contains("/l/", StringComparison.Ordinal));
        var mirror = page.Mirrors.First(m => m.WrapperHref == asked);
        Assert.Equal(mirror.PageIndex, offer.Index);        // the number is the one the page gave that server
        Assert.Equal(offer.DisplayName, mirror.ServerLabel);
    }

    [Fact]
    public void The_server_name_is_the_page_own_words_not_something_we_composed()
    {
        var doc = Html.Parse(File.ReadAllText(Fixture()));
        var gateway = new Gateway(new Fetcher(new Recorder(Fixture())), null);
        var groups = gateway.ServerCandidates(doc, DownloadPage);

        Assert.NotEmpty(groups);
        foreach (var anchors in groups.Values)
            foreach (var a in anchors)
            {
                var tile = Html.Collapse(a.Element.TextContent);
                var label = Gateway.ServerLabelOf(a.Element);
                Assert.False(string.IsNullOrWhiteSpace(label));
                // The tile's own text, or its own heading: either way it is a substring of what the page prints.
                Assert.Contains(label, tile, StringComparison.Ordinal);
            }
    }

    [Fact]
    public async Task Resolving_one_quality_walks_only_that_quality()
    {
        var lister = new Recorder(Fixture());
        var listed = await new Scraper(lister).ScanEpisodeAsync(EpisodePage, CancellationToken.None, listOnly: true);
        var page = listed.Result!;

        var walker = new Recorder(Fixture());
        var walked = await new Scraper(walker).ResolveQualityAsync(page, "720p", CancellationToken.None);

        Assert.Equal(MirrorOutcome.Found, walked.Outcome);
        var mine = page.Mirrors.Where(m => m.Quality == "720").Select(m => m.WrapperHref).ToHashSet(StringComparer.Ordinal);
        var others = page.Mirrors.Where(m => m.Quality != "720").Select(m => m.WrapperHref).ToHashSet(StringComparer.Ordinal);
        var askedWrappers = walker.Asked.Where(u => u.Contains("/l/", StringComparison.Ordinal)).ToList();
        Assert.NotEmpty(askedWrappers);
        Assert.All(askedWrappers, u => Assert.Contains(u, mine));
        Assert.DoesNotContain(walker.Asked, u => others.Contains(u));
    }
}
