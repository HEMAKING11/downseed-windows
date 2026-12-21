using System.Net;
using System.Net.Sockets;
using System.Text;
using Downseed.Site;
using Xunit;

namespace Downseed.Site.Tests;

/// <summary>
/// The edges of the chain, pinned: a page that arrives late, and the door answering "busy".
///
/// The wait for a page is twelve seconds (<see cref="SiteHttp.TimeoutMs"/>). That number was a constant nobody had
/// tested, so a change to it could turn a working site into "the site is not answering" with every test still green.
/// The two tests below put a real socket on the other side of that line and prove both sides of it: a page that
/// arrives inside the wait is a page, and one that does not is the site not answering. They run at a few hundred
/// milliseconds rather than twelve seconds, because the rule is "inside the wait" and "past the wait", not the
/// number itself.
/// </summary>
public class BoundaryTests
{
    /// <summary>A one-shot HTTP server on a loopback port that answers after <paramref name="delayMs"/>.</summary>
    private static async Task<(TcpListener Listener, string Url)> SlowServer(int delayMs)
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        _ = Task.Run(async () =>
        {
            try
            {
                using var client = await listener.AcceptTcpClientAsync().ConfigureAwait(false);
                using var stream = client.GetStream();
                var buffer = new byte[4096];
                await stream.ReadAsync(buffer).ConfigureAwait(false);
                await Task.Delay(delayMs).ConfigureAwait(false);
                var body = Encoding.UTF8.GetBytes("<html><head><title>t</title></head><body>ok</body></html>");
                var head = Encoding.ASCII.GetBytes(
                    "HTTP/1.1 200 OK\r\nContent-Type: text/html; charset=utf-8\r\nContent-Length: " + body.Length
                    + "\r\nConnection: close\r\n\r\n");
                await stream.WriteAsync(head).ConfigureAwait(false);
                await stream.WriteAsync(body).ConfigureAwait(false);
                await stream.FlushAsync().ConfigureAwait(false);
            }
            catch
            {
                // The test asserts on the client side; a socket that closed early is that assertion's business.
            }
        });
        return (listener, "http://127.0.0.1:" + port.ToString(System.Globalization.CultureInfo.InvariantCulture) + "/film/");
    }

    [Fact]
    public async Task A_page_that_arrives_inside_the_wait_is_a_page()
    {
        var (listener, url) = await SlowServer(250).ConfigureAwait(false);
        try
        {
            using var http = new SiteHttp(timeoutMs: 900);
            var answer = await http.GetAsync(url, CancellationToken.None).ConfigureAwait(false);
            Assert.Equal(200, answer.Status);
            Assert.Contains("ok", answer.Body, StringComparison.Ordinal);
        }
        finally
        {
            listener.Stop();
        }
    }

    [Fact]
    public async Task A_page_that_arrives_after_the_wait_is_the_site_not_answering()
    {
        var (listener, url) = await SlowServer(1400).ConfigureAwait(false);
        try
        {
            using var http = new SiteHttp(timeoutMs: 400);
            var ex = await Assert.ThrowsAsync<SiteHttpException>(
                () => http.GetAsync(url, CancellationToken.None)).ConfigureAwait(false);
            // Timeout, not "no connection": the server was reached and stayed silent, and the retry ladder treats
            // those two differently.
            Assert.Equal(SiteFailureKind.Timeout, ex.Kind);
        }
        finally
        {
            listener.Stop();
        }
    }

    private const string Episode = "https://myseed.tv/some-episode/";
    private const string Door = "https://myseed.tv/some-episode/download/";

    private static MapHttp DoorMap(Func<string, SiteResponse?> door)
    {
        var http = new MapHttp(url =>
        {
            if (url == Episode)
                return MapHttp.Html(Episode, "<html><body><a class=\"btton download__btn\" href=\"/some-episode/download/\">تحميل الآن</a></body></html>");
            if (url == Door) return door(url);
            return null;
        });
        return http;
    }

    [Fact]
    public async Task A_door_answering_busy_is_asked_again_instead_of_ending_the_scan()
    {
        // 429 is the site saying "slow down", on the page that is fetched for every film. It used to be asked once
        // and end the scan as a refusal - the one page in the chain with no second chance.
        var asks = 0;
        var http = DoorMap(url =>
        {
            asks++;
            return asks == 1
                ? new SiteResponse(429, new Dictionary<string, string>(), url, "slow down")
                : MapHttp.Html(url, "<html><body><div class=\"tab__inner\" data-quality=\"720\">"
                    + "<a class=\"download__item\" href=\"https://myseed.tv/l/abc\">سيرفر</a></div></body></html>");
        });

        var outcome = await new Scraper(http).ScanEpisodeAsync(Episode, CancellationToken.None);

        Assert.Equal(2, asks);
        // It got past the busy answer: whatever the walk does with the rest, the 429 is not what ended the row.
        Assert.DoesNotContain("429", outcome.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_door_that_stays_busy_ends_the_scan_with_the_status_and_not_in_a_loop()
    {
        var asks = 0;
        var http = DoorMap(url =>
        {
            asks++;
            return new SiteResponse(429, new Dictionary<string, string>(), url, "slow down");
        });

        var outcome = await new Scraper(http).ScanEpisodeAsync(Episode, CancellationToken.None);

        // Two waits and a first ask: three, and no more. A busy edge that never clears is a refusal in the end.
        Assert.Equal(3, asks);
        Assert.False(outcome.Ok);
        Assert.Equal(SiteFailureKind.Refused, outcome.Kind);
        Assert.Contains("429", outcome.Message, StringComparison.Ordinal);
    }
}
