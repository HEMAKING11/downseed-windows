using Downseed.Engine;
using Xunit;

namespace Downseed.Engine.Tests;

/// <summary>
/// The queue file is the only thing standing between a hard kill and a lost list. The writer already renames a
/// temp file into place, so a kill cannot tear it - but a file that will not parse still left the person with an
/// empty list beside a folder full of downloaded files. These are the two ways that is now survivable: the last
/// good copy is kept, and the file is only ever written by one writer at a time.
/// </summary>
public sealed class QueueRecoveryTests
{
    private static string NewFolder()
    {
        var dir = TestFolders.New("queue-recovery");
        Directory.CreateDirectory(dir);
        return dir;
    }

    [Fact]
    public async Task A_queue_that_will_not_parse_falls_back_to_the_last_good_copy()
    {
        var body = TestMedia.Mp4(mediaBytes: 4 * 1024 * 1024);
        await using var server = new FakeFileServer(body) { ThrottleBytesPerSecond = 128 * 1024 };
        var folder = NewFolder();
        var outDir = Path.Combine(folder, "out");
        Directory.CreateDirectory(outDir);
        var queue = Path.Combine(folder, "queue.json");

        string firstId;
        await using (var first = new DownloadManager(new EngineSettings { Folder = outDir, QueueFile = queue }, queue))
        {
            await first.StartAsync();
            var row = await first.AddAsync(new DownloadRequest { Url = server.UrlFor("a.mp4"), Title = "a", Folder = outDir });
            firstId = row.Id;
            await first.ShutdownAsync();
        }

        string secondId;
        await using (var second = new DownloadManager(new EngineSettings { Folder = outDir, QueueFile = queue }, queue))
        {
            await second.StartAsync();
            var row = await second.AddAsync(new DownloadRequest { Url = server.UrlFor("b.mp4"), Title = "b", Folder = outDir });
            secondId = row.Id;
            await second.ShutdownAsync();
        }

        // The save that just ran replaced a file that already held both rows, so that file is the .bak.
        Assert.True(File.Exists(queue + ".bak"), "the save kept no previous copy: a queue that will not parse has nothing to fall back to");

        // What a power cut between the write and the rename can leave behind, or a disk that filled mid-record.
        File.WriteAllText(queue, "{\"version\":2,\"jobs\":[{\"id\":\"");

        var loaded = new QueueStore(queue).Load();

        Assert.Equal(QueueStore.LoadOutcome.Ok, loaded.Outcome);
        var ids = loaded.Records.Select(r => r.Id).ToList();
        Assert.Contains(firstId, ids);
        Assert.Contains(secondId, ids);
        // And the unreadable file is still kept aside, because it is the evidence.
        Assert.Single(Directory.GetFiles(folder, "queue.json.broken-*"));
    }

    [Fact]
    public void An_unreadable_queue_with_no_good_copy_is_still_reported_as_broken()
    {
        var folder = NewFolder();
        var queue = Path.Combine(folder, "queue.json");
        File.WriteAllText(queue, "not json");
        File.WriteAllText(queue + ".bak", "not json either");

        var loaded = new QueueStore(queue).Load();

        Assert.Equal(QueueStore.LoadOutcome.Broken, loaded.Outcome);
        Assert.Empty(loaded.Records);
        Assert.Single(Directory.GetFiles(folder, "queue.json.broken-*"));
    }

    [Fact]
    public async Task Saves_that_overlap_never_leave_a_torn_queue()
    {
        // Every add saves. Eight adds at once is eight saves at once, which is what the shared temp name used to
        // turn into a torn file: one writer truncating another's temp and the first moving the result into place.
        var body = TestMedia.Mp4(mediaBytes: 4 * 1024 * 1024);
        await using var server = new FakeFileServer(body) { ThrottleBytesPerSecond = 128 * 1024 };
        var folder = NewFolder();
        var outDir = Path.Combine(folder, "out");
        Directory.CreateDirectory(outDir);
        var queue = Path.Combine(folder, "queue.json");

        await using var manager = new DownloadManager(new EngineSettings { Folder = outDir, QueueFile = queue }, queue);
        await manager.StartAsync();
        var adds = Enumerable.Range(0, 8)
            .Select(i => manager.AddAsync(new DownloadRequest { Url = server.UrlFor("c" + i + ".mp4"), Title = "c" + i, Folder = outDir }))
            .ToArray();
        var rows = await Task.WhenAll(adds);
        await manager.ShutdownAsync();

        var loaded = new QueueStore(queue).Load();

        Assert.Equal(QueueStore.LoadOutcome.Ok, loaded.Outcome);
        Assert.Equal(rows.Length, loaded.Records.Count);
        foreach (var row in rows) Assert.Contains(row.Id, loaded.Records.Select(r => r.Id));
    }
}
