using Downseed.Engine;
using Xunit;

namespace Downseed.Engine.Tests;

/// <summary>
/// A record is a claim about the disk. Both lookups answer with a file that is still there at the length it
/// recorded, and the page lookup also needs the episode, because a site that addresses episodes by query gives
/// a whole show one page key.
/// </summary>
public sealed class CompletedHonestyTests
{
    private static string NewFolder()
    {
        var dir = Path.Combine(Path.GetTempPath(), "downseed-honest-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(dir);
        return dir;
    }

    private static async Task<DownloadRow> WaitFor(DownloadManager manager, string id, Func<DownloadRow, bool> match, int seconds = 60)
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

    private static async Task<(DownloadManager Manager, FakeFileServer Server, string Folder, string Path)> Download(
        DownloadRequest request)
    {
        var body = TestMedia.Mp4(mediaBytes: 64 * 1024);
        var server = new FakeFileServer(body);
        var folder = NewFolder();
        var queue = Path.Combine(folder, "queue.json");
        var manager = new DownloadManager(new EngineSettings { Folder = folder, QueueFile = queue }, queue);
        await manager.StartAsync();
        var row = await manager.AddAsync(request with { Url = server.UrlFor("file.mp4"), Folder = folder });
        var done = await WaitFor(manager, row.Id, r => r.State is DownloadState.Done or DownloadState.Failed);
        Assert.Equal(DownloadState.Done, done.State);
        return (manager, server, folder, done.FinalPath);
    }

    [Fact]
    public async Task A_deleted_file_is_not_a_file_he_has()
    {
        var (manager, server, _, path) = await Download(new DownloadRequest
        {
            Url = "",
            PageUrl = "https://www.myseed.tv/film/clayface-2026/",
            Title = "clayface",
            Quality = "1080p",
        });
        await using var _s = server;
        await using var _m = manager;

        Assert.NotNull(manager.FindCompletedByPage("https://myseed.tv/film/clayface-2026"));
        File.Delete(path);
        Assert.Null(manager.FindCompletedByPage("https://myseed.tv/film/clayface-2026"));
    }

    [Fact]
    public async Task A_placeholder_wearing_the_name_is_not_a_file_he_has()
    {
        var (manager, server, _, path) = await Download(new DownloadRequest
        {
            Url = "",
            GroupKey = "Show",
            Season = 1,
            Episode = 4,
            EpisodeLabel = "S01E04",
            Title = "show",
            Quality = "1080p",
        });
        await using var _s = server;
        await using var _m = manager;

        Assert.NotNull(manager.FindCompleted("Show", 1, 4));
        // Something else of the same name took the file's place: twelve bytes where the episode was.
        await File.WriteAllTextAsync(path, "not an episode");
        Assert.Null(manager.FindCompleted("Show", 1, 4));
    }

    [Fact]
    public async Task Two_episodes_whose_pages_differ_only_by_a_query_string_are_not_one_episode()
    {
        var body = TestMedia.Mp4(mediaBytes: 64 * 1024);
        await using var server = new FakeFileServer(body);
        var folder = NewFolder();
        var queue = Path.Combine(folder, "queue.json");
        await using var manager = new DownloadManager(new EngineSettings { Folder = folder, QueueFile = queue }, queue);
        await manager.StartAsync();

        // The site addresses every episode of the show through one page, told apart by the query alone.
        const string show = "https://www.myseed.tv/watch?id=42";
        var first = await manager.AddAsync(new DownloadRequest
        {
            Url = server.UrlFor("e1.mp4"), PageUrl = show + "&ep=1", Title = "show", Quality = "1080p",
            GroupKey = "Show", Season = 1, Episode = 1, EpisodeLabel = "S01E01", Folder = folder,
        });
        var d1 = await WaitFor(manager, first.Id, r => r.State is DownloadState.Done or DownloadState.Failed);
        Assert.Equal(DownloadState.Done, d1.State);

        var second = await manager.AddAsync(new DownloadRequest
        {
            Url = server.UrlFor("e2.mp4"), PageUrl = show + "&ep=2", Title = "show", Quality = "1080p",
            GroupKey = "Show", Season = 1, Episode = 2, EpisodeLabel = "S01E02", Folder = folder,
        });
        var d2 = await WaitFor(manager, second.Id, r => r.State is DownloadState.Done or DownloadState.Failed);
        Assert.Equal(DownloadState.Done, d2.State);

        // Each episode answers for itself, and only for itself.
        var one = manager.FindCompletedByPage(show + "&ep=1", 1);
        var two = manager.FindCompletedByPage(show + "&ep=2", 2);
        Assert.NotNull(one);
        Assert.NotNull(two);
        Assert.Equal(d1.FinalPath, one!.Path);
        Assert.Equal(d2.FinalPath, two!.Path);
        Assert.Equal(1, one.Episode);
        Assert.Equal(2, two.Episode);

        // The page alone, with no episode, matches neither: after one episode the show is not "already have".
        Assert.Null(manager.FindCompletedByPage(show));
        Assert.Null(manager.FindCompletedByPage(show, 3));
        // And the film question is unchanged: no page in it, no answer.
        Assert.Null(manager.FindCompletedByPage(""));
    }
}
