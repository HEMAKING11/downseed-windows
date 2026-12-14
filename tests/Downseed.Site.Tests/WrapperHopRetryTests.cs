using Downseed.Site;
using Xunit;

namespace Downseed.Site.Tests;

/// <summary>
/// The link wrapper, asked more than once. Measured 2026-12-14: every /l/&lt;base64&gt; link answered this app with
/// HTTP 200 and a single newline, while the same address from PowerShell answered 112,180 bytes. Nobody has shown
/// which of the two that is - a refusal or a flake - so the hop is asked again, with space between the asks, and
/// every ask writes one line. What these tests hold is the number of asks and the sentence that survives them.
/// </summary>
[CollectionDefinition("wire-trace", DisableParallelization = true)]
public sealed class WireTraceCollection
{
}

/// <summary>
/// The wire trace is one global sink, so a test that counts its lines must not run beside another test that writes
/// them. That is exactly how this test failed on the runner and passed here: the count was right about this test's
/// three asks and wrong about the six lines a neighbouring test had written into the same sink.
/// </summary>
[Collection("wire-trace")]
public class WrapperHopRetryTests
{
    // The wrapper's own shape: /l/<base64url of the server address>. Built here rather than written out, so the
    // test cannot drift from what the site actually puts in the path.
    private static readonly string Wrapper = "https://myseed.tv/l/" + Convert.ToBase64String(
            System.Text.Encoding.UTF8.GetBytes("https://myseed.tv/category/dl/?r=123456"))
        .Replace('+', '-').Replace('/', '_').TrimEnd('=');
    private const string Site = "https://myseed.tv";
    private const string GatewayUrl = "https://myseed.tv/category/dl/?r=123456";

    private static SiteResponse Newline(string url) =>
        new(200, new Dictionary<string, string> { ["content-type"] = "text/html" }, url, "\n");

    [Fact]
    public async Task AWrapperThatAnswersOneNewlineIsAskedThreeTimesAndNoMore()
    {
        var asked = 0;
        var http = new MapHttp(url => { asked++; return Newline(url); });
        var lines = new List<string>();
        var before = Downseed.Engine.WireTrace.Sink;
        Downseed.Engine.WireTrace.Sink = lines.Add;
        try
        {
            var gateway = new Gateway(new Fetcher(http));
            var (found, _) = await gateway.FindGatewayAsync(Wrapper, Site, CancellationToken.None);
            Assert.Null(found);
        }
        finally
        {
            Downseed.Engine.WireTrace.Sink = before;
        }

        Assert.True(Gateway.HopAttempts == asked,
            "asked " + asked + " times: " + string.Join(" ; ", http.Requested));
        // One line per ask, and each one carries the status and the body size. No address and no token.
        Assert.Equal(Gateway.HopAttempts, lines.Count(l => l.StartsWith("hop attempt=", StringComparison.Ordinal)));
        Assert.All(lines, l => Assert.DoesNotContain("/l/", l));
        Assert.Contains(lines, l => l.Contains("len=1", StringComparison.Ordinal));
    }

    [Fact]
    public async Task AWrapperThatAnswersOneNewlineTwiceThenTheGatewayIsFollowedOnTheThirdAsk()
    {
        var asked = 0;
        var http = new MapHttp(url =>
        {
            asked++;
            if (asked < 3) return Newline(url);
            return new SiteResponse(302, new Dictionary<string, string> { ["location"] = GatewayUrl }, url, "");
        });
        var gateway = new Gateway(new Fetcher(http));

        var (found, _) = await gateway.FindGatewayAsync(Wrapper, Site, CancellationToken.None);

        Assert.Equal(GatewayUrl, found);
        Assert.Equal(3, asked);
    }

    [Fact]
    public async Task AWrapperThatAnswersAPageIsAskedOnce()
    {
        var asked = 0;
        var http = new MapHttp(url =>
        {
            asked++;
            return MapHttp.Html(url, "<html><body><a href=\"" + GatewayUrl + "\">download</a></body></html>");
        });
        var gateway = new Gateway(new Fetcher(http));

        var (found, _) = await gateway.FindGatewayAsync(Wrapper, Site, CancellationToken.None);

        Assert.Equal(GatewayUrl, found);
        Assert.Equal(1, asked);
    }

    [Fact]
    public async Task AWrapperThatNeverAnswersKeepsTheSentenceAPersonAlreadySees()
    {
        var http = new MapHttp(url => Newline(url));
        var gateway = new Gateway(new Fetcher(http));

        await gateway.FindGatewayAsync(Wrapper, Site, CancellationToken.None);

        // The retry changes how many times the site is asked, not what the person is told.
        Assert.Equal(SiteFailureKind.Refused, gateway.LastFailureKind);
        Assert.Contains("link wrapper answered with", gateway.LastFailure, StringComparison.Ordinal);
    }
}
