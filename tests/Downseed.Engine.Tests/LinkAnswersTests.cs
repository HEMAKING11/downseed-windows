using System.Net;
using Downseed.Engine;
using Xunit;

namespace Downseed.Engine.Tests;

/// <summary>
/// What a row says when the server answers a link with a status. Three things a person can act on differently, and
/// three answers that must not be confused: a page that claims the wrong size, a site that refuses the request, and a
/// file that is genuinely not there. The window offers "other qualities" on the last one only.
/// </summary>
public sealed class LinkAnswersTests
{
    /// <summary>A page whose link always answers, so the row spends its refresh and then has to give a final answer.</summary>
    private sealed class AlwaysSame : ILinkResolver
    {
        private readonly string _url;
        public AlwaysSame(string url) => _url = url;
        public Task<LinkLookup> FreshLinkAsync(string pageUrl, string quality, CancellationToken cancellationToken)
            => Task.FromResult(LinkLookup.Found(_url));
    }

    private static async Task<DownloadRow> Run(int status, long expectedSize = 0)
    {
        var body = TestMedia.Mp4(mediaBytes: 900 * 1024);
        await using var server = new FakeFileServer(body) { RefuseWithStatus = status, RefuseCount = int.MaxValue };
        var folder = TestFolders.New("link-answers");
        var queue = Path.Combine(folder, "queue.json");
        await using var manager = new DownloadManager(new EngineSettings { Folder = folder, QueueFile = queue }, queue);
        manager.SetLinkResolver(new AlwaysSame(server.UrlFor("q.mp4")));
        await manager.StartAsync();
        var row = await manager.AddAsync(new DownloadRequest
        {
            Url = server.UrlFor("q.mp4"),
            PageUrl = server.UrlFor("page/ep"),
            Quality = "720p",
            Title = "q",
            Folder = folder,
            ExpectedSize = expectedSize,
        });
        return await WaitFor(manager, row.Id, r => r.State is DownloadState.Failed or DownloadState.Paused or DownloadState.Done, 90);
    }

    [Fact]
    public async Task APageThatLiesAboutTheSize_DoesNotBlockTheFile()
    {
        // The page claims 1.2 GB for a 900 KB trailer. The floor that rejects a served body used to be taken from the
        // page's own claim, so the bigger the lie the higher the floor - and every real file under it was called a copy
        // that failed its check. The claim is a claim; the bytes the server sends are the file.
        var body = TestMedia.Mp4(mediaBytes: 900 * 1024);
        await using var server = new FakeFileServer(body);
        var folder = TestFolders.New("link-answers-liar");
        var queue = Path.Combine(folder, "queue.json");
        await using var manager = new DownloadManager(new EngineSettings { Folder = folder, QueueFile = queue }, queue);
        await manager.StartAsync();

        var row = await manager.AddAsync(new DownloadRequest
        {
            Url = server.UrlFor("trailer.mp4"),
            Title = "trailer.mp4",
            Folder = folder,
            ExpectedSize = 1_200_000_000,
        });
        var ended = await WaitFor(manager, row.Id, r => r.State is DownloadState.Done or DownloadState.Failed or DownloadState.Paused, 90);

        Assert.Equal(DownloadState.Done, ended.State);
        Assert.Equal(body.Length, new FileInfo(ended.FinalPath).Length);
    }

    [Theory]
    [InlineData(HttpStatusCode.Forbidden)]
    [InlineData(HttpStatusCode.NotFound)]
    [InlineData(HttpStatusCode.Gone)]
    public async Task AWrongLinkSaysWhatTheServerActuallySaid(HttpStatusCode status)
    {
        var ended = await Run((int)status);

        Assert.Equal(DownloadState.Failed, ended.State);
        // The approved sentences name the quality to change, not the status number: what the person acts on is "try
        // another quality", and the number lives in the log. What must hold is a whole sentence with no brace in it.
        Assert.False(string.IsNullOrEmpty(ended.ReasonArabic));
        Assert.DoesNotContain("{", ended.ReasonArabic);

        if (status is HttpStatusCode.NotFound or HttpStatusCode.Gone)
        {
            // The file is not there: the code the window reads to offer the other qualities, and nothing generic.
            Assert.Equal("file_gone_" + (int)status, ended.ReasonCode);
            Assert.Equal((int)status, ended.HttpStatus);
            Assert.Contains("جودة", ended.ReasonArabic);   // the approved sentences point at another quality
        }
        else
        {
            // A refusal is not a missing file: a block, a geo-refusal or an expired link. Saying "no file at this
            // link" sends the person looking for the wrong thing.
            Assert.DoesNotContain("file_gone", ended.ReasonCode);
            Assert.DoesNotContain("no_file", ended.ReasonCode);
        }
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
        throw new TimeoutException("the row never reached the expected state: " + (last?.StatusKey ?? "missing")
                                   + " reason=" + (last?.ReasonCode ?? "-"));
    }
}
