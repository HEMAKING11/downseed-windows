using Downseed.Engine;
using Xunit;

namespace Downseed.Engine.Tests;

/// <summary>
/// The part file belongs to the job, not to the title. Two episodes of one show can carry the same title - a bare
/// "الحلقة 4" template, or the same number from two seasons saved in one folder - and a part named after the
/// title alone is one file that both rows preallocate and write at their own offsets, which loses a download.
/// </summary>
public sealed class PartFileTests
{
    private static string NewFolder()
    {
        var dir = Path.Combine(Path.GetTempPath(), "downseed-part-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(dir);
        return dir;
    }

    private static async Task<DownloadRow> WaitFor(DownloadManager manager, string id, Func<DownloadRow, bool> match, int seconds = 90)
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
    public async Task Two_episodes_with_the_same_title_in_one_folder_do_not_share_a_part_file()
    {
        // Two different files, both called "الحلقة 4": different bytes, so a shared part shows up as one row
        // finishing with the other episode's content, or as a copy the gate refuses.
        var firstBody = TestMedia.Mp4(mediaBytes: 1024 * 1024, width: 1920);
        var secondBody = TestMedia.Mp4(mediaBytes: 1024 * 1024, width: 1280);
        await using var first = new FakeFileServer(firstBody);
        await using var second = new FakeFileServer(secondBody);
        var folder = NewFolder();
        var queue = Path.Combine(folder, "queue.json");
        await using var manager = new DownloadManager(new EngineSettings { Folder = folder, FilesAtOnce = 2, QueueFile = queue }, queue);
        await manager.StartAsync();

        const string title = "الحلقة 4";
        var a = await manager.AddAsync(new DownloadRequest { Url = first.UrlFor("a.mp4"), Title = title, Quality = "1080p", Folder = folder, GroupKey = "Show" });
        var b = await manager.AddAsync(new DownloadRequest { Url = second.UrlFor("b.mp4"), Title = title, Quality = "720p", Folder = folder, GroupKey = "Show" });

        var doneA = await WaitFor(manager, a.Id, r => r.State is DownloadState.Done or DownloadState.Failed);
        var doneB = await WaitFor(manager, b.Id, r => r.State is DownloadState.Done or DownloadState.Failed);

        Assert.Equal(DownloadState.Done, doneA.State);
        Assert.Equal(DownloadState.Done, doneB.State);
        Assert.Equal("", doneA.ReasonCode);
        Assert.Equal("", doneB.ReasonCode);
        Assert.NotEqual(doneA.FinalPath, doneB.FinalPath);

        // Each row carries its own bytes: the two files are the two bodies, not one body twice and one half.
        var landedA = await File.ReadAllBytesAsync(doneA.FinalPath);
        var landedB = await File.ReadAllBytesAsync(doneB.FinalPath);
        Assert.Equal(Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(firstBody)),
                     Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(landedA)));
        Assert.Equal(Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(secondBody)),
                     Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(landedB)));
        Assert.Empty(Directory.GetFiles(folder, "*.part"));
    }

    [Fact]
    public async Task A_part_named_by_an_older_build_is_discarded_and_the_download_restarts_cleanly()
    {
        var body = TestMedia.Mp4(mediaBytes: 512 * 1024);
        await using var server = new FakeFileServer(body) { ThrottleBytesPerSecond = 128 * 1024 };
        var folder = NewFolder();
        var queue = Path.Combine(folder, "queue.json");
        var settings = new EngineSettings { Folder = folder, QueueFile = queue };
        string id;

        await using (var manager = new DownloadManager(settings, queue))
        {
            await manager.StartAsync();
            var row = await manager.AddAsync(new DownloadRequest { Url = server.UrlFor("a.mp4"), Title = "الحلقة 4", Folder = folder });
            id = row.Id;
            await WaitFor(manager, id, r => r.BytesDone > 0, 60);
            await manager.PauseAsync(id);
            await WaitFor(manager, id, r => r.State == DownloadState.Paused, 30);
        }

        // The way an older build wrote it: the part named after the title alone, and the record pointing at it.
        var ownPart = Directory.GetFiles(folder, "*.part").Single();
        var oldPart = Path.Combine(folder, "الحلقة 4.part");
        File.Move(ownPart, oldPart);
        var text = await File.ReadAllTextAsync(queue);
        var rewritten = System.Text.RegularExpressions.Regex.Replace(text, "\"part\":\"[^\"]*\"",
            "\"part\":" + System.Text.Json.JsonSerializer.Serialize(oldPart));
        // the queue file escapes non-ASCII, so the check is on the same escaped form the writer produced
        Assert.Contains(System.Text.Json.JsonSerializer.Serialize(oldPart), rewritten);
        await File.WriteAllTextAsync(queue, rewritten);

        await using (var manager = new DownloadManager(settings, queue))
        {
            await manager.StartAsync();
            var back = manager.Get(id);
            Assert.NotNull(back);
            // Not "restore failed": the row keeps its place and says what happened, in Arabic.
            Assert.NotEqual(DownloadState.Failed, back!.State);
            Assert.Equal(DownloadState.Paused, back.State);
            Assert.Equal("part_from_older_build", back.ReasonCode);
            Assert.Contains("أقدم", back.ReasonArabic);
            // And the old file is gone: nothing is left in the folder that no download owns.
            Assert.False(File.Exists(oldPart));
            Assert.Empty(Directory.GetFiles(folder, "*.part"));

            await manager.ResumeAsync(id);
            var done = await WaitFor(manager, id, r => r.State is DownloadState.Done or DownloadState.Failed);
            Assert.Equal(DownloadState.Done, done.State);
            var landed = await File.ReadAllBytesAsync(done.FinalPath);
            Assert.Equal(Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(body)),
                         Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(landed)));
            Assert.Empty(Directory.GetFiles(folder, "*.part"));
        }
    }
}
