using Downseed.Engine;
using Xunit;

namespace Downseed.Engine.Tests;

/// <summary>
/// A completed record claims a file. Two rules make the claim checkable: the record carries a real length, and a
/// record with no length claims nothing at all - because without one, a twelve-byte stub at the recorded path
/// would answer «عندك» for an episode that was never downloaded.
/// </summary>
public sealed class RecordSizeTests
{
    private static string NewFolder()
    {
        var dir = Path.Combine(Path.GetTempPath(), "downseed-size-" + Guid.NewGuid().ToString("N")[..8]);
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

    [Fact]
    public async Task A_record_with_no_recorded_size_does_not_claim_any_file_at_its_path()
    {
        var folder = NewFolder();
        var queue = Path.Combine(folder, "queue.json");
        var path = Path.Combine(folder, "episode.mp4");
        await File.WriteAllTextAsync(path, "not an episode");   // twelve bytes wearing the episode's name

        // A history row written without a length: no "total", no "bytes". That is what an old or a damaged
        // record looks like, and it must not become a claim about whatever file happens to sit at the path.
        var json = "{\"version\":2,\"jobs\":[],\"history\":[{\"id\":\"h1\",\"name\":\"episode\",\"title\":\"Ep 1\","
                 + "\"destDir\":" + System.Text.Json.JsonSerializer.Serialize(folder) + ","
                 + "\"finalPath\":" + System.Text.Json.JsonSerializer.Serialize(path) + ","
                 + "\"status\":\"done\",\"quality\":\"1080p\",\"groupKey\":\"Show\",\"episodeLabel\":\"S01E01\","
                 + "\"episode\":1,\"completedAt\":\"2026-12-11T22:00:00+02:00\"}]}";
        await File.WriteAllTextAsync(queue, json);

        await using var manager = new DownloadManager(new EngineSettings { Folder = folder, QueueFile = queue }, queue);
        await manager.StartAsync();
        await Task.Delay(200);

        // No record at all: without a length there is nothing to check the file against, so the row makes no
        // claim. It is still a finished row in the list; it just cannot answer "you have it".
        Assert.Empty(manager.CompletedFiles);
        Assert.Null(manager.FindCompleted("Show", 0, 1));
        Assert.Null(manager.FindCompletedByPage(path));
    }

    [Fact]
    public async Task A_finished_record_always_carries_the_length_of_the_file_it_wrote()
    {
        // A server that names no length at all: no Content-Length, no Content-Range total it can trust.
        var body = TestMedia.Mp4(mediaBytes: 512 * 1024);
        await using var server = new FakeFileServer(body) { SupportRanges = false };
        var folder = NewFolder();
        var queue = Path.Combine(folder, "queue.json");
        await using var manager = new DownloadManager(new EngineSettings { Folder = folder, QueueFile = queue }, queue);
        await manager.StartAsync();

        var row = await manager.AddAsync(new DownloadRequest { Url = server.UrlFor("film.mp4"), Title = "film", Folder = folder });
        var done = await WaitFor(manager, row.Id, r => r.State is DownloadState.Done or DownloadState.Failed);
        Assert.Equal(DownloadState.Done, done.State);

        var record = manager.CompletedAt(done.FinalPath);
        Assert.NotNull(record);
        Assert.True(record!.Size > 0, "a finished record must carry a length");
        Assert.Equal(new FileInfo(done.FinalPath).Length, record.Size);
        // And it is a claim that holds: the lookup answers for the file that is really there.
        Assert.NotNull(manager.CompletedAt(done.FinalPath));
    }
}
