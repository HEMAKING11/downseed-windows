using Downseed.Engine;
using Xunit;

namespace Downseed.Engine.Tests;

/// <summary>
/// A page row whose quality answer is about the page's own list rather than about a server. The row used to end on
/// one fixed sentence - "the page carries no download link yet" - whatever the resolver said, which is how a page
/// listing four qualities with their sizes produced "the link is not working: five attempts, no bytes".
/// </summary>
public class QualityAnswerEndingTests
{
    private sealed class Answering : ILinkResolver
    {
        private readonly LinkLookup _answer;
        public int Calls;

        public Answering(LinkLookup answer) => _answer = answer;

        public Task<LinkLookup> FreshLinkAsync(string pageUrl, string quality, CancellationToken cancellationToken)
        {
            Interlocked.Increment(ref Calls);
            return Task.FromResult(_answer);
        }
    }

    private static async Task<(DownloadRow Row, Answering Resolver)> Run(LinkLookup answer)
    {
        var body = TestMedia.Mp4(mediaBytes: 64 * 1024);
        await using var server = new FakeFileServer(body) { RefuseWithStatus = 403, RefuseCount = int.MaxValue };
        var folder = TestFolders.New("quality-answer");
        Directory.CreateDirectory(folder);
        var queue = Path.Combine(folder, "queue.json");
        await using var manager = new DownloadManager(new EngineSettings { Folder = folder, QueueFile = queue }, queue);
        var resolver = new Answering(answer);
        manager.SetLinkResolver(resolver);
        await manager.StartAsync();

        var row = await manager.AddAsync(new DownloadRequest
        {
            Url = server.UrlFor("q.mp4"),
            PageUrl = server.UrlFor("film/"),
            Quality = "480p",
            Title = "q",
            Folder = folder,
        });

        var deadline = DateTime.UtcNow.AddSeconds(60);
        DownloadRow? last = null;
        while (DateTime.UtcNow < deadline)
        {
            last = manager.Get(row.Id);
            if (last is not null && last.State is DownloadState.Failed or DownloadState.Paused or DownloadState.Done) return (last, resolver);
            await Task.Delay(25);
        }
        throw new TimeoutException("the row never ended: " + (last?.State.ToString() ?? "missing") + " reason=" + (last?.ReasonCode ?? "-"));
    }

    [Fact]
    public async Task A_page_that_lists_no_server_for_the_quality_says_the_quality_is_gone()
    {
        var (ended, _) = await Run(LinkLookup.QualityGone("the page lists no server for 480p"));

        Assert.Equal(DownloadState.Failed, ended.State);
        Assert.Equal("quality_gone", ended.ReasonCode);
        Assert.DoesNotContain("no_link", ended.ReasonCode);
        Assert.DoesNotContain("الرابط مش شغال", ended.ReasonArabic);
    }

    [Fact]
    public async Task A_page_whose_servers_were_all_tried_says_that_and_keeps_no_count()
    {
        var (ended, _) = await Run(LinkLookup.MirrorsExhausted("every mirror tried (3 of 3): a.example: no gateway", tried: 3));

        Assert.Equal(DownloadState.Failed, ended.State);
        Assert.Equal("all_mirrors_tried", ended.ReasonCode);
        Assert.False(string.IsNullOrEmpty(ended.ReasonArabic));
        Assert.DoesNotContain("{", ended.ReasonArabic);
        // The count left the sentence on 2026-12-15, by the reviewer's table: a raw number cannot be said in Arabic
        // («جرّبنا 3» is wrong at three), and the person does not need it to decide anything. What the row still says
        // is that every copy was tried and none of them has the file - and it must not put a number back.
        Assert.Contains("كل النسخ", ended.ReasonArabic);
        Assert.DoesNotContain("3", ended.ReasonArabic);
    }

    [Fact]
    public async Task Neither_answer_is_spent_on_a_refresh_the_page_cannot_answer()
    {
        // The row must not walk the same page three more times for an answer that cannot change.
        var (_, resolver) = await Run(LinkLookup.QualityGone("the page lists no server for 480p"));

        Assert.Equal(1, resolver.Calls);
    }
}
