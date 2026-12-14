using System.Text.Json;
using System.Text.Json.Nodes;
using Downseed.Engine;
using Xunit;

namespace Downseed.Engine.Tests;

/// <summary>
/// The queue record is the only memory of where a download got to. A restore cannot rebuild a row's watermark
/// for a single-connection record (there is no chunk plan to rebuild it from), so the row comes back at zero
/// while the bytes sit in the part file - and the save that follows used to write that zero over the record.
/// That made every future resume, including the one this port is about to build, depend on a number that the
/// open had already erased.
///
/// These tests pin both halves: the number survives a restore, and it is dropped exactly where the bytes are
/// really gone - a part that belongs to another row, a part that is missing, and a download that starts its
/// part again from zero. A number that outlived its part would be worse than the bug it fixes: the dialog would
/// promise a continuation from a file that is not there.
/// </summary>
public sealed class RecordedBytesTests
{
    private const long CutAt = 64 * 1024;
    private const string Id = "abc12345";

    [Fact]
    public async Task A_restore_does_not_write_a_smaller_number_over_the_record()
    {
        var folder = TestFolders.New("recorded-bytes");
        var queue = Seed(folder, bytes: CutAt, writePart: true);

        await using (var manager = new DownloadManager(new EngineSettings { Folder = folder, QueueFile = queue }, queue))
        {
            await manager.StartAsync();
            var row = await WaitFor(manager, r => r.State == DownloadState.Paused, 30);

            // The row itself still knows nothing it can act on: no watermark, and it says it cannot be continued.
            // The policy is untouched - what changed is only what the record keeps.
            Assert.Equal(0, row.BytesDone);
            Assert.Equal(ResumeState.Impossible, row.Resume);

            await manager.ShutdownAsync();   // closing the app writes the queue
        }

        Assert.Equal(CutAt, RecordedBytes(queue));
    }

    [Fact]
    public async Task A_record_whose_part_is_missing_loses_the_number_with_the_part()
    {
        var folder = TestFolders.New("recorded-bytes-missing");
        var queue = Seed(folder, bytes: CutAt, writePart: false);

        await using (var manager = new DownloadManager(new EngineSettings { Folder = folder, QueueFile = queue }, queue))
        {
            await manager.StartAsync();
            var row = await WaitFor(manager, r => r.State == DownloadState.Paused, 30);
            Assert.Equal(0, row.BytesDone);
            await manager.ShutdownAsync();
        }

        Assert.Equal(0, RecordedBytes(queue));
    }

    [Fact]
    public async Task A_record_whose_part_was_cut_short_loses_the_number_too()
    {
        var folder = TestFolders.New("recorded-bytes-short");
        // The record says 64 KB and the part holds 8 KB of it. What is left is not the prefix the number
        // describes, so the number goes with the rest of the bytes.
        var queue = Seed(folder, bytes: CutAt, writePart: false);
        File.WriteAllBytes(Path.Combine(folder, "film." + Id + ".part"), new byte[8 * 1024]);

        await using (var manager = new DownloadManager(new EngineSettings { Folder = folder, QueueFile = queue }, queue))
        {
            await manager.StartAsync();
            await WaitFor(manager, r => r.State == DownloadState.Paused, 30);
            await manager.ShutdownAsync();
        }

        Assert.Equal(0, RecordedBytes(queue));
    }

    [Fact]
    public async Task A_record_whose_part_belongs_to_another_row_loses_the_number_with_the_part()
    {
        var folder = TestFolders.New("recorded-bytes-orphan");
        // The older build named the part after the title alone, which two rows of the same title shared. The bytes
        // in it are not this row's, so they go with the path - and so must the number that pointed at them.
        var orphan = Path.Combine(folder, "film.part");
        var queue = Seed(folder, bytes: CutAt, writePart: true, partFileName: "film.part");

        await using (var manager = new DownloadManager(new EngineSettings { Folder = folder, QueueFile = queue }, queue))
        {
            await manager.StartAsync();
            var row = await WaitFor(manager, r => r.State == DownloadState.Paused, 30);
            Assert.Equal("part_from_older_build", row.ReasonCode);
            await manager.ShutdownAsync();
        }

        Assert.False(File.Exists(orphan), "the part nothing owns was left in the folder");
        Assert.Equal(0, RecordedBytes(queue));
    }

    [Fact]
    public async Task A_restart_that_gives_up_the_bytes_drops_the_number()
    {
        var folder = TestFolders.New("recorded-bytes-restart");
        var queue = Seed(folder, bytes: CutAt, writePart: true);
        var part = Path.Combine(folder, "film." + Id + ".part");

        await using (var manager = new DownloadManager(new EngineSettings { Folder = folder, QueueFile = queue }, queue))
        {
            await manager.StartAsync();
            await WaitFor(manager, r => r.State == DownloadState.Paused, 30);

            var restarted = await manager.RestartAsync(Id, keepBytes: false);
            Assert.True(restarted.Ok, "the restart was refused: " + restarted.Code);
            Assert.False(restarted.Kept);
            Assert.False(File.Exists(part), "the part file survived a restart that gave the bytes up");

            await manager.ShutdownAsync();
        }

        Assert.Equal(0, RecordedBytes(queue));
    }

    [Fact]
    public async Task A_press_that_starts_the_part_again_does_not_keep_the_old_number()
    {
        var folder = TestFolders.New("recorded-bytes-press");
        var body = TestMedia.Mp4(mediaBytes: 256 * 1024);
        await using var server = new FakeFileServer(body) { SupportRanges = false, ThrottleBytesPerSecond = 16 * 1024 };
        var queue = Seed(folder, bytes: CutAt, writePart: true, url: server.UrlFor("film.mp4"));

        await using (var manager = new DownloadManager(new EngineSettings { Folder = folder, QueueFile = queue }, queue))
        {
            await manager.StartAsync();
            await WaitFor(manager, r => r.State == DownloadState.Paused, 30);

            // The press fetches the whole file again from byte zero, so the bytes the record remembered are being
            // written over. The number has to go with them at the moment the part is opened again, not later.
            await manager.ResumeAsync(Id);
            var running = await WaitFor(manager, r => r.BytesDone > 0, 30);
            Assert.True(running.BytesDone < CutAt,
                "the run passed the old number before the test could look: " + running.BytesDone);
            await manager.ShutdownAsync();
        }

        long recorded = RecordedBytes(queue);
        Assert.True(recorded < CutAt,
            "the record still claims " + recorded + " bytes, but the part was written again from zero");
    }

    // ---- the record the tests seed --------------------------------------------------------------

    private static string Seed(string folder, long bytes, bool writePart, string? partFileName = null, string? url = null)
    {
        var part = Path.Combine(folder, partFileName ?? "film." + Id + ".part");
        if (writePart) File.WriteAllBytes(part, new byte[bytes]);
        var shape = new JsonObject
        {
            ["version"] = 2,
            ["jobs"] = new JsonArray(new JsonObject
            {
                ["id"] = Id,
                ["name"] = "film",
                ["title"] = "film",
                ["destDir"] = folder,
                ["part"] = part,
                ["status"] = "paused",
                ["bytes"] = bytes,
                ["mode"] = "single",
                ["url"] = url ?? "http://127.0.0.1:9/film.mp4",
                ["sizeKnown"] = false,
                // The record a build writes after it has flushed the part: the flag is what makes a restore trust
                // the numbers, and a record without it is the case where the bytes are given up on purpose.
                ["durable"] = true,
            }),
            ["history"] = new JsonArray(),
        };
        var queue = Path.Combine(folder, "queue.json");
        File.WriteAllText(queue, shape.ToJsonString());
        return queue;
    }

    private static long RecordedBytes(string queue)
    {
        using var doc = JsonDocument.Parse(File.ReadAllText(queue));
        var jobs = doc.RootElement.GetProperty("jobs");
        Assert.True(jobs.GetArrayLength() > 0, "the record for the row was not written at all");
        return jobs[0].GetProperty("bytes").GetInt64();
    }

    private static async Task<DownloadRow> WaitFor(DownloadManager manager, Func<DownloadRow, bool> match, int seconds)
    {
        var deadline = DateTime.UtcNow.AddSeconds(seconds);
        DownloadRow? last = null;
        while (DateTime.UtcNow < deadline)
        {
            last = manager.Get(Id);
            if (last is not null && match(last)) return last;
            await Task.Delay(25);
        }
        throw new TimeoutException("the row never reached the expected state: " + (last?.StatusKey ?? "missing")
                                   + " reason=" + (last?.ReasonCode ?? "-"));
    }
}
