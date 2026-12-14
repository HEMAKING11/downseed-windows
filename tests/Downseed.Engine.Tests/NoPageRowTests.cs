using Downseed.Engine;
using Xunit;

namespace Downseed.Engine.Tests;

/// <summary>
/// A row with no page is a pasted link, and an empty page address must be the same thing as a missing one. The
/// engine used to ask `PageUrl is null` in twelve places, so a row carrying "" was treated as a page row: its URL
/// was blanked, it asked the resolver for a fresh link from an empty address, and a gone file never said so.
/// </summary>
public class NoPageRowTests
{
    private static string NewFolder()
    {
        var dir = TestFolders.New("no-page");
        Directory.CreateDirectory(dir);
        return dir;
    }

    private static async Task<DownloadRow> WaitFor(DownloadManager manager, string id, Func<DownloadRow, bool> match, int seconds = 30)
    {
        var deadline = DateTime.UtcNow.AddSeconds(seconds);
        DownloadRow? last = null;
        while (DateTime.UtcNow < deadline)
        {
            last = manager.Get(id);
            if (last is not null && match(last)) return last;
            await Task.Delay(25);
        }
        throw new TimeoutException("the row never reached the expected state: " + (last?.State.ToString() ?? "missing")
                                   + " reason=" + (last?.ReasonCode ?? "-"));
    }

    private sealed class CountingResolver : ILinkResolver
    {
        public int Calls;
        public Task<LinkLookup> FreshLinkAsync(string pageUrl, string quality, CancellationToken cancellationToken)
        {
            Interlocked.Increment(ref Calls);
            return Task.FromResult(LinkLookup.NoLink("the page offers no link"));
        }
    }

    [Fact]
    public async Task A_row_with_an_empty_page_never_asks_the_resolver_for_a_fresh_link()
    {
        var body = TestMedia.Mp4(mediaBytes: 128 * 1024);
        await using var server = new FakeFileServer(body) { RefuseWithStatus = 404, RefuseCount = int.MaxValue };
        var folder = NewFolder();
        var queue = Path.Combine(folder, "queue.json");
        await using var manager = new DownloadManager(new EngineSettings { Folder = folder, QueueFile = queue }, queue);
        var resolver = new CountingResolver();
        manager.SetLinkResolver(resolver);
        await manager.StartAsync();

        var row = await manager.AddAsync(new DownloadRequest
        {
            Url = server.UrlFor("q.mp4"),
            PageUrl = "",
            Title = "q",
            Folder = folder,
        });

        var ended = await WaitFor(manager, row.Id, r => r.State is DownloadState.Failed or DownloadState.Paused or DownloadState.Done);

        Assert.Equal(0, resolver.Calls);                       // no page, so there is nothing to resolve from
        Assert.DoesNotContain("link_passes", ended.ReasonCode); // and no link ladder spent on an empty address
        Assert.Equal("no_file", ended.ReasonCode);             // a 404 on a pasted link: the file is not there, named
        Assert.Equal(DownloadState.Failed, ended.State);
    }
}
