using Downseed.Engine;
using Xunit;

namespace Downseed.Engine.Tests;

/// <summary>
/// A link the site answers is not a link that does not work. A pasted address answered 403 used to end as
/// "the link is not working: 3 attempts, no bytes", which tells the person to replace an address that is fine and
/// hides the fact that the site is refusing them. A 404 used to end the same way, when the site had already said
/// the file is not there. Each answer now ends with the sentence that matches it.
/// </summary>
public class RefusalEndingTests
{
    private static async Task<DownloadRow> EndOfPastableLink(int status)
    {
        var body = TestMedia.Mp4(mediaBytes: 64 * 1024);
        await using var server = new FakeFileServer(body) { RefuseWithStatus = status, RefuseCount = int.MaxValue };
        var folder = TestFolders.New("refusal-ending");
        Directory.CreateDirectory(folder);
        var queue = Path.Combine(folder, "queue.json");
        await using var manager = new DownloadManager(new EngineSettings { Folder = folder, QueueFile = queue }, queue);
        await manager.StartAsync();

        var row = await manager.AddAsync(new DownloadRequest { Url = server.UrlFor("q.mp4"), PageUrl = "", Title = "q", Folder = folder });
        var deadline = DateTime.UtcNow.AddSeconds(60);
        DownloadRow? last = null;
        while (DateTime.UtcNow < deadline)
        {
            last = manager.Get(row.Id);
            if (last is not null && last.State is DownloadState.Failed or DownloadState.Paused or DownloadState.Done) return last;
            await Task.Delay(25);
        }
        throw new TimeoutException("the row never ended: " + (last?.State.ToString() ?? "missing") + " reason=" + (last?.ReasonCode ?? "-"));
    }

    [Fact]
    public async Task A_pasted_link_the_site_refuses_says_the_site_refused_it()
    {
        var ended = await EndOfPastableLink(403);

        Assert.Equal(DownloadState.Failed, ended.State);
        Assert.Equal("refused_pasted", ended.ReasonCode);
        // The row shows the catalogue's sentence for that code, whatever the wording is this month: the code above
        // says which sentence, and this says the row did not invent its own. Pinning words here went red in the
        // Egyptian catalogue pass on a row that was saying the right thing.
        Assert.Equal(Arabic.Sentence("refused_pasted"), ended.ReasonArabic);
        Assert.DoesNotContain("{", ended.ReasonArabic);   // no unfilled placeholder reaches the row
    }

    [Fact]
    public async Task A_pasted_link_the_site_answers_404_for_says_there_is_no_file()
    {
        var ended = await EndOfPastableLink(404);

        Assert.Equal(DownloadState.Failed, ended.State);
        Assert.Equal("no_file", ended.ReasonCode);
        Assert.Equal(Arabic.Sentence("no_file"), ended.ReasonArabic);
        Assert.DoesNotContain("{", ended.ReasonArabic);
    }
}
