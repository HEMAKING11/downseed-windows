using Downseed.Site;
using Xunit;

namespace Downseed.Site.Tests;

/// <summary>A transport that answers from fixtures, mirroring the mobile app's chain test.</summary>
internal sealed class FakeHttp : ISiteHttp
{
    private readonly Func<string, SiteResponse> _answer;

    public FakeHttp(Func<string, SiteResponse> answer) => _answer = answer;

    public Task<SiteResponse> GetAsync(string url, CancellationToken ct = default) => Task.FromResult(_answer(url));

    public void SetReferer(string referer) { }

    public static SiteResponse Html(string url, string body) =>
        new(200, new Dictionary<string, string> { ["content-type"] = "text/html" }, url, body);
}

public class FilmChainTests
{
    private const string Film = "https://m.myseed.tv/%d9%81%d9%8a%d9%84%d9%85-clayface-2026-%d9%85%d8%aa%d8%b1%d8%ac%d9%85/";

    private static string Fixture(string name)
        => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Fixtures", name));

    [Fact]
    public async Task FilmChainEndsInADirectCdnFileLink()
    {
        var http = new FakeHttp(url =>
        {
            if (url == Film)
                return FakeHttp.Html(url, "<html><body><a class=\"download\" href=\"" + Film + "download/\">تحميل</a></body></html>");
            if (url.EndsWith("/download/", StringComparison.Ordinal))
                return FakeHttp.Html(url, Fixture("clayface.film-download.html"));
            if (url.Contains("/l/", StringComparison.Ordinal))
                return FakeHttp.Html("https://m.myseed.tv/category/dl/?r=1", Fixture("clayface.dl-countdown.html"));
            if (url.Contains("/category/dl/", StringComparison.Ordinal) && url.Contains("as_", StringComparison.Ordinal))
                return FakeHttp.Html(url, Fixture("clayface.dl-after-countdown.html"));
            if (url.Contains("/category/dl/", StringComparison.Ordinal))
                return FakeHttp.Html(url, Fixture("clayface.dl-countdown.html"));
            return new SiteResponse(404, new Dictionary<string, string>(), url);
        });

        var outcome = await new Scraper(http).ScanEpisodeAsync(Film, CancellationToken.None);

        Assert.True(outcome.Ok, outcome.Message);
        Assert.Contains(outcome.Result!.Links, l => l.DirectUrl.Contains("cdn.makeup") && l.DirectUrl.EndsWith(".mp4", StringComparison.OrdinalIgnoreCase));
    }
}

public class PlaceholderTests
{
    [Fact]
    public void PlaceholderPageIsDetectedByShape()
    {
        var body = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Fixtures", "filehost-placeholder.html"));
        Assert.True(PlaceholderPage.Matches(body));
    }

    [Fact]
    public void ARealPageIsNotAPlaceholder()
    {
        var body = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Fixtures", "social-reckoning-movie.page.html"));
        Assert.False(PlaceholderPage.Matches(body));
    }
}

public class TitleTests
{
    [Fact]
    public void TitleComesFromThePageNotTheSlug()
    {
        var html = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Fixtures", "social-reckoning-movie.page.html"));
        var doc = Html.Parse(html);
        var title = Titles.PageTitleOf(doc, "https://m.myseed.tv/فيلم-social-reckoning-2026-مترجم/");
        Assert.False(string.IsNullOrWhiteSpace(title.Title));
        Assert.DoesNotContain("myseed", title.Title, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("arabseed", title.Title, StringComparison.OrdinalIgnoreCase);
    }
}

public class SizeTests
{
    [Theory]
    [InlineData("450 MB", 471859200L)]
    [InlineData("1.2 GB", 1288490188L)]
    [InlineData("1,024 MB", 1073741824L)]
    [InlineData("Unknown", 0L)]
    [InlineData("", 0L)]
    public void SizeTextBecomesBytes(string text, long expected)
        => Assert.Equal(expected, Scraper.ParseSizeBytes(text));

    [Fact]
    public void ZeroSizeIsNotASize()
        => Assert.False(Discovery.HasPositiveSize("0 MB"));

    [Fact]
    public void QualityLabelsGetTheP()
    {
        Assert.Equal("1080p", Scraper.Label("1080"));
        Assert.Equal("4K HDR", Scraper.Label("4K HDR"));
    }
}

public class DiscoveryTests
{
    [Fact]
    public void WrapperDestinationIsDecoded()
    {
        var payload = Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes("https://example-cdn.test/file.mp4")).Replace('+', '-').Replace('/', '_').TrimEnd('=');
        var href = "https://m.myseed.tv/l/" + payload;
        Assert.Equal("https://example-cdn.test/file.mp4", Discovery.DecodeWrapperDestination(href));
    }

    [Fact]
    public void SameFamilyIsHostOrSubdomain()
    {
        Assert.True(UrlUtils.SameFamily("https://m.myseed.tv/a", "https://myseed.tv/b"));
        Assert.False(UrlUtils.SameFamily("https://a.example/a", "https://b.example/b"));
    }
}
