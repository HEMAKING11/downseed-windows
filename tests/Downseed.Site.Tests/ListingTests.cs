using AngleSharp.Html.Parser;
using Downseed.Site;
using Xunit;

namespace Downseed.Site.Tests;

/// <summary>
/// A link that lands on a list of titles is not a film page. Measured 2026-12-15 from the app's own wire log: a film
/// link answered 302 and then 200 with <c>/category/dl/</c> and a 60,020-character body, and the app read that page
/// as a series of eight episodes. The body was never the film; it was the site's download list.
/// </summary>
public sealed class ListingTests
{
    private static string Fixture(string name)
        => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Fixtures", name));

    [Fact]
    public void The_sites_download_category_is_a_list_by_its_address()
    {
        Assert.True(Listing.IsListAddress("https://myseed.sbs/category/dl/"));
        Assert.True(Listing.IsListAddress("https://myseed.sbs/category/dl/?r=abc"));
        Assert.False(Listing.IsListAddress("https://myseed.sbs/film/clayface/"));
        Assert.False(Listing.IsListAddress("https://myseed.sbs/selary/something/"));
    }

    [Fact]
    public void The_page_the_film_link_landed_on_is_read_as_a_list_not_a_series()
    {
        // The saved answer to /category/dl/ - 60,082 characters, the same page the wire log counted at 60,020.
        var doc = new HtmlParser().ParseDocument(Fixture("clayface.dl-countdown.html"));
        const string pageUrl = "https://myseed.sbs/category/dl/?r=9414903";

        Assert.True(Listing.LooksLikeListPage(doc, pageUrl));
        // And it is not a series: the eight "episodes" were this page's numbered download buttons.
        Assert.False(SeriesPage.LooksLikeSeries(doc));
        Assert.Empty(SeriesPage.Parse(doc, pageUrl).Episodes);
    }

    [Fact]
    public void A_film_page_is_not_a_list()
    {
        var doc = new HtmlParser().ParseDocument(Fixture("clayface.film-download.html"));
        Assert.False(Listing.LooksLikeListPage(doc, "https://myseed.sbs/film/clayface/"));
    }

    [Fact]
    public async Task The_scanner_refuses_a_list_and_says_which_page_it_landed_on()
    {
        var html = Fixture("clayface.dl-countdown.html");
        var http = new ListingHttp(html);
        var scraper = new Scraper(http);
        var outcome = await scraper.ScanEpisodeAsync("https://myseed.sbs/category/dl/?r=9414903", default);
        Assert.False(outcome.Ok);
        Assert.Equal(SiteFailureKind.Listing, outcome.Kind);
        Assert.Contains("/category/dl/", outcome.Message);
        Assert.False(outcome.RetryHelps);
    }

    private sealed class ListingHttp : ISiteHttp
    {
        private readonly string _html;
        public ListingHttp(string html) => _html = html;
        public Task<SiteResponse> GetAsync(string url, CancellationToken ct = default) =>
            Task.FromResult(new SiteResponse(200, new Dictionary<string, string> { ["content-type"] = "text/html; charset=utf-8" }, url, _html));
        public Task<SiteResponse> PostAsync(string url, string form, CancellationToken ct = default) =>
            Task.FromResult(new SiteResponse(200, new Dictionary<string, string> { ["content-type"] = "text/html" }, url, "{}"));
        public void SetReferer(string referer) { }
        public void SetUserAgent(string userAgent) { }
        public void SetCookie(string url, string name, string value) { }
        public void Dispose() { }
    }
}
