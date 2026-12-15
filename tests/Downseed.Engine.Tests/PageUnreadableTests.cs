using Downseed.Engine;
using Xunit;

namespace Downseed.Engine.Tests;

/// <summary>
/// A page that could not be read and a page that has no link are two different answers, and the row must not
/// end saying the same thing for both. Before this, the resolver returned null for four different outcomes and
/// every one of them reached the row as "the page does not carry a download link yet".
/// </summary>
public class PageUnreadableTests
{
    private sealed class UnreadableResolver : ILinkResolver
    {
        public int Calls;
        public Task<LinkLookup> FreshLinkAsync(string pageUrl, string quality, CancellationToken cancellationToken)
        {
            Interlocked.Increment(ref Calls);
            return Task.FromResult(LinkLookup.Unreadable(
                "the site answered HTTP 200 with text/html, which is not a page, so it was not read"));
        }
    }

    [Fact]
    public void The_unreadable_page_has_a_sentence_of_its_own()
    {
        Assert.True(Arabic.Has("page_unreadable"));
        Assert.NotEqual("page_unreadable", Arabic.Sentence("page_unreadable"));
        // No braces left showing: the sentence names the wait, so the wait is given and nothing prints un-filled.
        var said = Arabic.Sentence("page_unreadable", ("countdown", "بعد 3 ثوان"));
        Assert.DoesNotContain("{", said);
        Assert.Matches("[0-9]|دلوقتي", said);
    }

    [Fact]
    public async Task An_unreadable_page_never_reads_as_a_page_with_no_link()
    {
        var body = TestMedia.Mp4(mediaBytes: 128 * 1024);
        await using var server = new FakeFileServer(body) { RefuseWithStatus = 403, RefuseCount = int.MaxValue };
        var folder = TestFolders.New("page-unreadable");
        Directory.CreateDirectory(folder);
        var queue = Path.Combine(folder, "queue.json");
        await using var manager = new DownloadManager(new EngineSettings { Folder = folder, QueueFile = queue }, queue);
        var resolver = new UnreadableResolver();
        manager.SetLinkResolver(resolver);
        await manager.StartAsync();

        var row = await manager.AddAsync(new DownloadRequest
        {
            Url = server.UrlFor("q.mp4"),
            PageUrl = server.UrlFor("page/ep"),
            Title = "q",
            Folder = folder,
            Quality = "720p",
        });

        var seen = new List<string>();
        var deadline = DateTime.UtcNow.AddSeconds(20);
        while (DateTime.UtcNow < deadline)
        {
            var now = manager.Get(row.Id);
            if (now is not null && now.ReasonCode.Length > 0 && (seen.Count == 0 || seen[^1] != now.ReasonCode))
                seen.Add(now.ReasonCode);
            if (seen.Contains("page_unreadable")) break;
            await Task.Delay(20);
        }

        Assert.Contains("page_unreadable", seen);
        // The link ladder's own codes: if the row ever carries one, the unreadable page was spent as a refresh and
        // the row is on its way to saying the file is gone.
        Assert.True(!seen.Contains("no_link") && !seen.Contains("link_passes_spent"),
            "the row went down the link ladder: " + string.Join(" -> ", seen));
    }

    private sealed class SilentResolver : ILinkResolver
    {
        public int Calls;
        public Task<LinkLookup> FreshLinkAsync(string pageUrl, string quality, CancellationToken cancellationToken)
        {
            Interlocked.Increment(ref Calls);
            return Task.FromResult(LinkLookup.Unreadable(
                "the site's link wrapper answered with a 1-byte body and no redirect (HTTP 200), so the gateway could not be reached")
                with { SiteSilent = true });
        }
    }

    [Fact]
    public void The_silent_site_has_a_sentence_of_its_own()
    {
        Assert.True(Arabic.Has("site_silent"));
        Assert.NotEqual("site_silent", Arabic.Sentence("site_silent"));
        // The sentence carries the wait now, so the value has to be given for the fill to be tested: a sentence with
        // no brace left is the point, and a placeholder with nothing behind it is the hole this asserts against.
        var said = Arabic.Sentence("site_silent", ("countdown", "بعد 3 ثوان"));
        Assert.DoesNotContain("{", said);
        // A brace removed is not a wait named: an empty value fills the slot and leaves the sentence saying
        // "after" with nothing after it. The wait has to arrive as a number or as "now".
        Assert.Matches("[0-9]|دلوقتي", said);
        // The sentence the user sees names the site and the retry, and does not blame servers that were never reached.
        Assert.Contains("مردّش", Arabic.Sentence("site_silent"));
    }

    [Fact]
    public async Task A_site_that_answered_nothing_does_not_read_as_servers_that_failed()
    {
        var body = TestMedia.Mp4(mediaBytes: 64 * 1024);
        await using var server = new FakeFileServer(body) { RefuseWithStatus = 403, RefuseCount = int.MaxValue };
        var folder = TestFolders.New("site-silent");
        Directory.CreateDirectory(folder);
        var queue = Path.Combine(folder, "queue.json");
        await using var manager = new DownloadManager(new EngineSettings { Folder = folder, QueueFile = queue }, queue);
        var resolver = new SilentResolver();
        manager.SetLinkResolver(resolver);
        await manager.StartAsync();

        var row = await manager.AddAsync(new DownloadRequest
        {
            Url = server.UrlFor("q.mp4"),
            PageUrl = server.UrlFor("page/ep"),
            Title = "q",
            Folder = folder,
            Quality = "720p",
        });

        var seen = new List<string>();
        var deadline = DateTime.UtcNow.AddSeconds(20);
        while (DateTime.UtcNow < deadline)
        {
            var now = manager.Get(row.Id);
            if (now is not null && now.ReasonCode.Length > 0 && (seen.Count == 0 || seen[^1] != now.ReasonCode))
                seen.Add(now.ReasonCode);
            if (seen.Contains("site_silent")) break;
            await Task.Delay(20);
        }

        Assert.Contains("site_silent", seen);
        // The defect this fixes: a site that answered nothing was reported as every server having failed.
        Assert.DoesNotContain("all_mirrors_tried", seen);
        Assert.DoesNotContain("page_unreadable", seen);
    }
}
