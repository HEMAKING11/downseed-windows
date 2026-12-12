using System.Text.RegularExpressions;
using Downseed.Site;
using Xunit;

namespace Downseed.Site.Tests;

/// <summary>
/// The chain against the live site, which is the only thing that catches the next migration. It is off unless
/// <c>DOWNSEED_LIVE=1</c>, so the offline suite stays deterministic and green; the Windows runner sets the flag.
///
/// What it proves, on the real site, with a cold client and no cookies to start from:
///   - one episode and one film reach a direct .mp4 address, at 720p and 480p;
///   - the gateway cookie is set by the host that answers the wrapper and read by the host that answers the
///     gateway, and its name is <c>_lnk_&lt;r&gt;</c> for the gateway's own <c>?r=</c> id.
///
/// The second assertion is the one that matters: a test that passes only because the jar happened to hold a cookie
/// is why the failure of 2026-12-12 took an hour to explain.
/// </summary>
public class LiveChainTests
{
    private static bool Live => Environment.GetEnvironmentVariable("DOWNSEED_LIVE") == "1";

    private const string EpisodeUrl =
        "https://m.myseed.tv/%D9%85%D8%B4%D8%A7%D9%87%D8%AF%D8%A9-%D9%85%D8%B3%D9%84%D8%B3%D9%84-%D8%A7%D9%84%D9%87%D9%8A%D8%A8%D8%A9-%D8%B1%D8%A7%D8%B3-%D8%A7%D9%84%D8%AC%D8%A8%D9%84-%D8%A7%D9%84%D8%AD%D9%84%D9%82%D8%A9-30/";

    private const string FilmUrl =
        "https://myseed.tv/%D9%81%D9%8A%D9%84%D9%85-jinx-2026-%D9%85%D8%AA%D8%B1%D8%AC%D9%85/";

    [Theory]
    [InlineData(EpisodeUrl)]
    [InlineData(FilmUrl)]
    public async Task The_live_chain_reaches_a_direct_file_from_a_cold_client(string url)
    {
        if (!Live) return;
        using var http = new SiteHttp();
        var scraper = new Scraper(http);

        var outcome = await scraper.ScanEpisodeAsync(url, CancellationToken.None);

        Assert.True(outcome.Ok, outcome.Message + " | " + scraper.LastFailure);
        Assert.NotNull(outcome.Result);
        Assert.NotEmpty(outcome.Result!.Links);
        Assert.All(outcome.Result.Links, link =>
            Assert.Contains(".mp4", link.DirectUrl, StringComparison.OrdinalIgnoreCase));
        Assert.Contains(outcome.Result.Links, link => link.Quality == "720p");
        Assert.Contains(outcome.Result.Links, link => link.Quality == "480p");
        Assert.Empty(outcome.Result.Unresolved);
    }

    [Fact]
    public async Task The_gateway_cookie_is_set_by_the_host_that_answers_the_gateway()
    {
        if (!Live) return;
        using var http = new SiteHttp();
        var fetch = new Fetcher(http);
        var gateway = new Gateway(fetch, http);

        var page = await fetch.BoundedGetAsync(EpisodeUrl, true, CancellationToken.None);
        var downloadPage = gateway.FindDownloadPage(Html.Parse(page.Body), page.Url);
        Assert.NotNull(downloadPage.Url);

        http.SetReferer(UrlUtils.BaseUrl(page.Url) + "/");
        var quality = await fetch.BoundedGetAsync(downloadPage.Url!, true, CancellationToken.None);
        var groups = gateway.ServerCandidates(Html.Parse(quality.Body), quality.Url);
        Assert.NotEmpty(groups);
        var anchor = groups.Values.SelectMany(list => list).First();

        // One request, and the answer says both things: where the cookie comes from and where the gateway lives.
        var hop = await fetch.HopAsync(anchor.Href, CancellationToken.None);
        Assert.NotNull(hop.Next);
        Assert.True(hop.Response.Headers.TryGetValue("set-cookie", out var setCookie), "the wrapper set no cookie");
        setCookie ??= "";

        var name = Regex.Match(setCookie, "^([^=]+)=").Groups[1].Value.Trim();
        var rawValue = Regex.Match(setCookie, "^[^=]+=([^;]*)").Groups[1].Value;
        var domain = Regex.Match(setCookie, "(?i)domain=([^;\\s]+)").Groups[1].Value.Trim().TrimStart('.');
        var settingHost = domain.Length > 0 ? domain : UrlUtils.Host(anchor.Href);
        var readingHost = UrlUtils.Host(hop.Next!);

        Assert.False(string.IsNullOrEmpty(name), "the wrapper's cookie has no name: " + setCookie);
        Assert.Equal(readingHost, settingHost);

        var key = Gateway.KeyFor(anchor.Href, hop.Next!);
        Assert.NotNull(key);
        Assert.Equal(key!.Name, name);
        Assert.Equal(Uri.UnescapeDataString(key.Value), Uri.UnescapeDataString(rawValue));

        // And the key really is what opens the gateway: put it on the reading host and the button is there.
        http.SetCookie(hop.Next!, key.Name, key.Value);
        var gatewayPage = await fetch.BoundedGetAsync(hop.Next!, true, CancellationToken.None);
        var doc = Html.Parse(gatewayPage.Body);
        Assert.NotEmpty(doc.QuerySelectorAll("a.downloadbtn"));
    }
}
