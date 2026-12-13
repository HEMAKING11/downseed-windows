using Downseed.Engine;
using Xunit;

namespace Downseed.Engine.Tests;

/// <summary>
/// A walk that stopped at a gate is not a failed download and not a list of servers that were tried. The row has to
/// say the one thing that is true - the file is not directly downloadable, a person has to open it - and it must not
/// reach the sentence about trying every server, which is the lie this exists to keep out of the window.
/// </summary>
public class ManualGateRowTests
{
    private sealed class GateResolver : ILinkResolver
    {
        public int Calls;
        public Task<LinkLookup> FreshLinkAsync(string pageUrl, string quality, CancellationToken cancellationToken)
        {
            Interlocked.Increment(ref Calls);
            return Task.FromResult(LinkLookup.Manual("https://gate.example/landing/7", "File-Up",
                "this server answers with a check meant for a person, so the file is not ours to fetch"));
        }
    }

    [Fact]
    public void The_sentence_says_the_file_needs_the_person_and_never_that_servers_were_tried()
    {
        Assert.True(Arabic.Has("needs_the_person"));
        var sentence = Arabic.Sentence("needs_the_person");
        Assert.NotEqual("needs_the_person", sentence);
        // No braces left showing: this sentence asks for no value, so nothing can be printed un-filled.
        Assert.DoesNotContain("{", sentence);
        // The claim this whole path exists to keep out of the row.
        Assert.DoesNotContain("جرّبنا", sentence);
        Assert.DoesNotContain("سيرفرات", sentence);
    }

    [Fact]
    public async Task A_gate_only_walk_ends_needing_the_person_and_not_out_of_servers()
    {
        var body = TestMedia.Mp4(mediaBytes: 128 * 1024);
        await using var server = new FakeFileServer(body) { RefuseWithStatus = 404, RefuseCount = int.MaxValue };
        var folder = TestFolders.New("manual-gate-row");
        Directory.CreateDirectory(folder);
        var queue = Path.Combine(folder, "queue.json");
        await using var manager = new DownloadManager(new EngineSettings { Folder = folder, QueueFile = queue }, queue);
        var resolver = new GateResolver();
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
        DownloadRow? ended = null;
        var deadline = DateTime.UtcNow.AddSeconds(25);
        while (DateTime.UtcNow < deadline)
        {
            var now = manager.Get(row.Id);
            if (now is not null)
            {
                if (now.ReasonCode.Length > 0 && (seen.Count == 0 || seen[^1] != now.ReasonCode)) seen.Add(now.ReasonCode);
                if (now.ReasonCode == "needs_the_person") { ended = now; break; }
            }
            await Task.Delay(20);
        }

        Assert.NotNull(ended);
        Assert.Equal("needs_the_person", ended!.ReasonCode);
        // Not a failure: the file is one hand's work away, and a failed row offers a retry that cannot help.
        Assert.NotEqual(DownloadState.Failed, ended.State);
        Assert.False(ended.CanResume);
        // The address the row would hand over, and the page's own name for the server.
        Assert.Equal("https://gate.example/landing/7", ended.ManualUrl);
        Assert.Equal("File-Up", ended.ManualLabel);
        // Nothing on the way there claimed the servers were tried, and the walk never spent the link ladder on a gate.
        Assert.DoesNotContain("all_mirrors_tried", seen);
        Assert.DoesNotContain("page_unreadable", seen);
        Assert.True(resolver.Calls > 0, "the resolver was never asked, so this was not a gate stop");
    }
}
