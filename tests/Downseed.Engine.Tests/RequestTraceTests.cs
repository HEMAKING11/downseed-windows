using Downseed.Engine;
using Xunit;

namespace Downseed.Engine.Tests;

/// <summary>
/// Hema's question (2026-12-14, 03:19): when the app gets a 404, what is different about its request from a browser's
/// request for the same address and the same quality? Answering it needs the app's own request written down - method,
/// literal address, header names, cookie names, referer, user agent - and the answer that came back. These tests are
/// the record that it is written down, and that no secret is written with it.
/// </summary>
public sealed class RequestTraceTests
{
    private const string Page = "https://example.test/episode/s04e01";

    [Fact]
    public async Task The_request_and_its_answer_are_written_down_so_a_browser_can_be_compared_with_them()
    {
        var body = TestMedia.Mp4(mediaBytes: 64 * 1024);
        var folder = TestFolders.New("trace-ok");
        var queue = Path.Combine(folder, "queue.json");
        await using var host = new FakeFileServer(body);
        var lines = new List<string>();

        await using var manager = new DownloadManager(new EngineSettings { Folder = folder, QueueFile = queue }, queue);
        manager.Diagnostic += (_, d) => { lock (lines) lines.Add(d.Event + " " + d.Detail); };
        manager.SetLinkResolver(new OneLink(host.UrlFor("film.mp4")));
        await manager.StartAsync();

        var row = await manager.AddAsync(new DownloadRequest
        {
            PageUrl = Page, Quality = "720p", Title = "film", Folder = folder, ExpectedSize = body.Length,
        });
        var done = await WaitFor(manager, row.Id, r => r.State is DownloadState.Done or DownloadState.Failed, 60);
        Assert.Equal(DownloadState.Done, done.State);

        var file = Path.Combine(folder, "requests.log");
        Assert.True(File.Exists(file));
        var trace = (await File.ReadAllTextAsync(file)).Split('\n').FirstOrDefault(l => l.Contains("| http | ")) ?? "";
        Assert.NotEqual("", trace);
        // What leaves the process is still redacted: the address becomes <url> in the event stream.
        lock (lines) Assert.Contains(lines, l => l.Contains("http GET <url>", StringComparison.Ordinal));
        // The request: the method and the literal address, so anyone can open exactly this in a browser.
        Assert.Contains("GET " + host.UrlFor("film.mp4"), trace);
        // Which headers went out, by name. A range ask is what the engine sends and a browser does not.
        Assert.Contains("| headers: ", trace);
        Assert.Contains("range", trace);
        Assert.Contains("referer", trace);
        Assert.Contains("user-agent", trace);
        // Which cookies went out, by name. None here: this client's jar is its own, not a browser's session.
        Assert.Contains("| cookies: none", trace);
        Assert.Contains("| ua: Mozilla/5.0", trace);
        // The answer: the status, what it said it was, and whether it was a page rather than a file.
        // The probe and every part ask for a range, so the answer is 206; what matters is that the status and the
        // body's kind are both written down.
        Assert.Contains("-> status ", trace);
        Assert.Contains("| html: no", trace);
    }

    [Fact]
    public async Task A_404_is_written_with_the_status_and_the_same_literal_address()
    {
        var body = TestMedia.Mp4(mediaBytes: 64 * 1024);
        var folder = TestFolders.New("trace-404");
        var queue = Path.Combine(folder, "queue.json");
        await using var host = new FakeFileServer(body) { RefuseWithStatus = 404, RefuseCount = 1000 };
        var lines = new List<string>();

        await using var manager = new DownloadManager(new EngineSettings { Folder = folder, QueueFile = queue }, queue);
        manager.Diagnostic += (_, d) => { lock (lines) lines.Add(d.Event + " " + d.Detail); };
        manager.SetLinkResolver(new OneLink(host.UrlFor("film.mp4")));
        await manager.StartAsync();

        var row = await manager.AddAsync(new DownloadRequest { PageUrl = Page, Quality = "720p", Title = "film", Folder = folder });
        await WaitFor(manager, row.Id, r => r.State is DownloadState.Done or DownloadState.Failed, 60);

        var file = Path.Combine(folder, "requests.log");
        var trace = (await File.ReadAllTextAsync(file)).Split('\n').FirstOrDefault(l => l.Contains("| http | ") && l.Contains("status 404")) ?? "";
        Assert.NotEqual("", trace);
        // The address in the line is the address that failed: no row id to look up, no address to reconstruct.
        Assert.Contains("GET " + host.UrlFor("film.mp4"), trace);
    }

    [Fact]
    public async Task The_literal_address_goes_to_a_file_beside_the_queue_and_not_into_the_event_stream()
    {
        var body = TestMedia.Mp4(mediaBytes: 32 * 1024);
        var folder = TestFolders.New("trace-file");
        var queue = Path.Combine(folder, "queue.json");
        await using var host = new FakeFileServer(body);
        var events = new List<string>();

        await using var manager = new DownloadManager(new EngineSettings { Folder = folder, QueueFile = queue }, queue);
        manager.Diagnostic += (_, d) => { lock (events) events.Add(d.Detail); };
        manager.SetLinkResolver(new OneLink(host.UrlFor("film.mp4")));
        await manager.StartAsync();

        var row = await manager.AddAsync(new DownloadRequest { PageUrl = Page, Quality = "720p", Title = "film", Folder = folder });
        await WaitFor(manager, row.Id, r => r.State is DownloadState.Done or DownloadState.Failed, 60);

        var file = Path.Combine(folder, "requests.log");
        Assert.True(File.Exists(file), "the request record has to sit beside the queue");
        var text = await File.ReadAllTextAsync(file);
        Assert.Contains("GET " + host.UrlFor("film.mp4"), text);   // the literal address, for the comparison
        // A signed address is one whose last segment is a token; this fixture's address ends in film.mp4, which is a
        // name and not a token, so the tag is absent there by design and present for the shape that needs it.
        using var client = new RangeClient();
        var signed = client.DescribeRequest(new HttpRequestMessage(HttpMethod.Get, "https://d.arabseed.top/yddi1ougttan"));
        Assert.Contains("token-sha8:", signed);
        Assert.Contains("| cookies: none", text);
        Assert.Contains("-> status ", text);

        // The event stream is the public one: no address, no token, nothing that came out of a header.
        lock (events) Assert.DoesNotContain(events, e => e.Contains(host.UrlFor("film.mp4"), StringComparison.Ordinal));
    }

    [Fact]
    public void A_request_summary_never_carries_a_header_value_that_is_a_session()
    {
        using var client = new RangeClient();
        var request = new HttpRequestMessage(HttpMethod.Get, "https://host.example/file.mp4");
        request.Headers.TryAddWithoutValidation("Referer", "https://myseed.tv/");
        request.Headers.TryAddWithoutValidation("Authorization", "Bearer secret-token-value");
        request.Headers.TryAddWithoutValidation("Cookie", "session=abc123; token=xyz");

        var summary = client.DescribeRequest(request);

        Assert.Contains("GET https://host.example/file.mp4", summary);
        // Names, not values.
        Assert.Contains("authorization", summary);
        Assert.DoesNotContain("secret-token-value", summary);
        Assert.DoesNotContain("abc123", summary);
        // The two that are the comparison itself are the exception, and they are not secrets.
        Assert.Contains("referer: https://myseed.tv/", summary);
    }

    private static async Task<DownloadRow> WaitFor(DownloadManager manager, string id, Func<DownloadRow, bool> match, int seconds)
    {
        var deadline = DateTime.UtcNow.AddSeconds(seconds);
        DownloadRow? last = null;
        while (DateTime.UtcNow < deadline)
        {
            last = manager.Get(id);
            if (last is not null && match(last)) return last;
            await Task.Delay(25);
        }
        throw new TimeoutException("the row never reached the expected state: " + (last?.StatusKey ?? "missing"));
    }

    private sealed class OneLink : ILinkResolver
    {
        private readonly string _url;
        public OneLink(string url) => _url = url;
        public Task<LinkLookup> FreshLinkAsync(string pageUrl, string quality, CancellationToken cancellationToken)
            => Task.FromResult(LinkLookup.Found(_url));
    }
}
