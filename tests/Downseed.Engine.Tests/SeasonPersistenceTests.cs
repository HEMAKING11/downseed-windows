using Downseed.Engine;
using Xunit;

namespace Downseed.Engine.Tests;

/// <summary>
/// A row has to be able to say "S02E5". The season is the caller's to supply and the engine's to carry: it is
/// written beside the episode, read back on the next start, and never invented from a group name or a title.
/// </summary>
public sealed class SeasonPersistenceTests
{
    private static string NewFolder()
    {
        var dir = Path.Combine(Path.GetTempPath(), "downseed-season-" + Guid.NewGuid().ToString("N")[..8]);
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
            await Task.Delay(50);
        }
        throw new TimeoutException("the row never reached the expected state: " + (last?.State.ToString() ?? "missing"));
    }

    [Fact]
    public async Task A_season_survives_a_restart_beside_its_episode()
    {
        var body = TestMedia.Mp4(mediaBytes: 64 * 1024);
        await using var server = new FakeFileServer(body);
        var folder = NewFolder();
        var queue = Path.Combine(folder, "queue.json");
        var settings = new EngineSettings { Folder = folder, QueueFile = queue };
        string id, path;

        await using (var manager = new DownloadManager(settings, queue))
        {
            await manager.StartAsync();
            var row = await manager.AddAsync(new DownloadRequest
            {
                Url = server.UrlFor("file.mp4"),
                PageUrl = "https://www.myseed.tv/series/show/season/2/episode/5/",
                Title = "show",
                Quality = "1080p",
                GroupKey = "Show",
                Season = 2,
                Episode = 5,
                Folder = folder,
            });
            id = row.Id;
            Assert.Equal(2, row.Season);
            Assert.Equal(5, row.Episode);
            var done = await WaitFor(manager, id, r => r.State is DownloadState.Done or DownloadState.Failed);
            Assert.Equal(DownloadState.Done, done.State);
            path = done.FinalPath;
            // The record the same download writes carries the same season, so the two never disagree.
            var record = manager.FindCompleted("Show", 2, 5);
            Assert.NotNull(record);
            Assert.Equal(2, record!.Season);
            Assert.Equal(path, record.Path);
        }

        await using (var manager = new DownloadManager(settings, queue))
        {
            await manager.StartAsync();
            var back = manager.Get(id);
            Assert.NotNull(back);
            Assert.Equal(2, back!.Season);
            Assert.Equal(5, back.Episode);
            Assert.Equal(DownloadState.Done, back.State);
            Assert.Equal(path, back.FinalPath);
        }
    }

    [Fact]
    public async Task A_paused_row_keeps_its_season_across_a_restart()
    {
        var body = TestMedia.Mp4(mediaBytes: 2 * 1024 * 1024);
        await using var server = new FakeFileServer(body);
        var folder = NewFolder();
        var queue = Path.Combine(folder, "queue.json");
        var settings = new EngineSettings { Folder = folder, QueueFile = queue, SpeedLimitBytesPerSecond = 64 * 1024 };
        string id;

        await using (var manager = new DownloadManager(settings, queue))
        {
            await manager.StartAsync();
            var row = await manager.AddAsync(new DownloadRequest
            {
                Url = server.UrlFor("file.mp4"),
                Title = "show",
                GroupKey = "Show",
                Season = 3,
                Episode = 7,
                Folder = folder,
            });
            id = row.Id;
            await WaitFor(manager, id, r => r.BytesDone > 0 || r.State == DownloadState.Failed);
            await manager.PauseAsync(id);
            await WaitFor(manager, id, r => r.State == DownloadState.Paused);
        }

        await using (var manager = new DownloadManager(settings, queue))
        {
            await manager.StartAsync();
            var back = manager.Get(id);
            Assert.NotNull(back);
            Assert.Equal(3, back!.Season);
            Assert.Equal(7, back.Episode);
            Assert.Equal(DownloadState.Paused, back.State);
        }
    }

    [Fact]
    public async Task A_row_with_no_season_comes_back_with_none_not_a_zero()
    {
        var body = TestMedia.Mp4(mediaBytes: 64 * 1024);
        await using var server = new FakeFileServer(body);
        var folder = NewFolder();
        var queue = Path.Combine(folder, "queue.json");
        var settings = new EngineSettings { Folder = folder, QueueFile = queue };
        string id;

        await using (var manager = new DownloadManager(settings, queue))
        {
            await manager.StartAsync();
            // The title and the group name both contain a season, and neither may be read as one.
            var row = await manager.AddAsync(new DownloadRequest
            {
                Url = server.UrlFor("file.mp4"),
                Title = "Show S02E09",
                GroupKey = "Show S02",
                Episode = 9,
                Folder = folder,
            });
            id = row.Id;
            Assert.Null(row.Season);
            var done = await WaitFor(manager, id, r => r.State is DownloadState.Done or DownloadState.Failed);
            Assert.Equal(DownloadState.Done, done.State);
        }

        await using (var manager = new DownloadManager(settings, queue))
        {
            await manager.StartAsync();
            var back = manager.Get(id);
            Assert.NotNull(back);
            Assert.Null(back!.Season);
            Assert.Equal(9, back.Episode);
        }
    }

    [Fact]
    public async Task A_queue_written_before_season_existed_restores_without_one()
    {
        var body = TestMedia.Mp4(mediaBytes: 64 * 1024);
        await using var server = new FakeFileServer(body);
        var folder = NewFolder();
        var queue = Path.Combine(folder, "queue.json");
        var settings = new EngineSettings { Folder = folder, QueueFile = queue };
        string id;

        await using (var manager = new DownloadManager(settings, queue))
        {
            await manager.StartAsync();
            var row = await manager.AddAsync(new DownloadRequest
            {
                Url = server.UrlFor("file.mp4"),
                Title = "show",
                GroupKey = "Show",
                Season = 4,
                Episode = 1,
                Folder = folder,
            });
            id = row.Id;
            var done = await WaitFor(manager, id, r => r.State is DownloadState.Done or DownloadState.Failed);
            Assert.Equal(DownloadState.Done, done.State);
        }

        // An older build wrote no season field at all: take the keys out and the file is what it would have written.
        var text = await File.ReadAllTextAsync(queue);
        Assert.Contains("\"season\":4", text);
        var old = System.Text.RegularExpressions.Regex.Replace(text, "\"season\":\\s*4,?", "", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
        await File.WriteAllTextAsync(queue, old);

        await using (var manager = new DownloadManager(settings, queue))
        {
            await manager.StartAsync();
            var back = manager.Get(id);
            Assert.NotNull(back);
            Assert.Null(back!.Season);
            Assert.Equal(1, back.Episode);
        }
    }

    [Fact]
    public async Task A_label_that_states_the_season_carries_it_and_the_record_agrees()
    {
        var body = TestMedia.Mp4(mediaBytes: 64 * 1024);
        await using var server = new FakeFileServer(body);
        var folder = NewFolder();
        var queue = Path.Combine(folder, "queue.json");
        await using var manager = new DownloadManager(new EngineSettings { Folder = folder, QueueFile = queue }, queue);
        await manager.StartAsync();

        var row = await manager.AddAsync(new DownloadRequest
        {
            Url = server.UrlFor("file.mp4"),
            Title = "show",
            GroupKey = "Show",
            Episode = 4,
            EpisodeLabel = "S01E04",
            Folder = folder,
        });
        Assert.Equal(1, row.Season);

        var done = await WaitFor(manager, row.Id, r => r.State is DownloadState.Done or DownloadState.Failed);
        Assert.Equal(DownloadState.Done, done.State);
        Assert.Equal(1, done.Season);

        var record = manager.FindCompleted("Show", 1, 4);
        Assert.NotNull(record);
        Assert.Equal(1, record!.Season);
        Assert.Equal(4, record.Episode);
        Assert.Equal(done.FinalPath, record.Path);
    }
}
