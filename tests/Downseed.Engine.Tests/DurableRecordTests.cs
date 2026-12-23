using System.Text.Json.Nodes;
using Downseed.Engine;
using Xunit;

namespace Downseed.Engine.Tests;

/// <summary>
/// The queue record and the part file can disagree after a power cut: the record names bytes that only reached the
/// operating system's cache, and the disk holds fewer - with a run of zeros in the middle where the lost ones were.
/// A segmented part is preallocated to the whole file, so its length cannot reveal that, and nothing downstream can
/// see the hole once the row continues over it. The only thing that decides is whether the record was written after
/// its bytes were flushed. These two tests are that rule, both ways.
/// </summary>
[Collection(SerialTimingCollection.Name)]
public sealed class DurableRecordTests
{
    [Fact]
    public async Task A_record_whose_bytes_were_not_flushed_is_given_up_and_the_file_is_fetched_again()
    {
        var body = TestMedia.Mp4(mediaBytes: 8 * 1024 * 1024);
        await using var server = new FakeFileServer(body) { ThrottleBytesPerSecond = 512 * 1024 };
        var (folder, queue, part) = await HalfwayAsync(server, body);

        // The state a power cut leaves: the record says the bytes are there, the disk lost a megabyte in the middle,
        // and the record cannot vouch for either.
        SetDurable(queue, false);
        PunchHole(part, 2 * 1024 * 1024, 1024 * 1024);
        long claimed = RecordBytes(queue);

        long servedBefore = Interlocked.Read(ref server.ServedBytes);
        await using var manager = new DownloadManager(new EngineSettings { Folder = folder, QueueFile = queue }, queue);
        await manager.StartAsync();
        var restored = manager.Rows.Single();
        Console.WriteLine($"[durable] record claimed {claimed}, the row came back at {restored.BytesDone}");
        Assert.Equal(0, restored.BytesDone);   // given up, not trusted

        await manager.ResumeAsync(restored.Id);
        var done = await WaitFor(manager, restored.Id, r => r.State is DownloadState.Done or DownloadState.Failed, 180);
        Assert.Equal(DownloadState.Done, done.State);
        long served = Interlocked.Read(ref server.ServedBytes) - servedBefore;
        Console.WriteLine($"[durable] the second phase served {served} of a {body.Length} byte file");
        Assert.True(served >= body.Length - 1024 * 1024,
            $"the row kept bytes it could not vouch for: the second phase served only {served} of {body.Length}");

        // The file that lands is the file, with no zeros where the hole was.
        Assert.Equal(Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(body)),
                     Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(await File.ReadAllBytesAsync(done.FinalPath))));
    }

    [Fact]
    public async Task A_record_that_was_flushed_keeps_its_bytes_and_only_the_rest_is_fetched()
    {
        var body = TestMedia.Mp4(mediaBytes: 8 * 1024 * 1024);
        await using var server = new FakeFileServer(body) { ThrottleBytesPerSecond = 512 * 1024 };
        var (folder, queue, _) = await HalfwayAsync(server, body);
        long claimed = RecordBytes(queue);
        Assert.True(claimed > 0);

        long servedBefore = Interlocked.Read(ref server.ServedBytes);
        await using var manager = new DownloadManager(new EngineSettings { Folder = folder, QueueFile = queue }, queue);
        await manager.StartAsync();
        var restored = manager.Rows.Single();
        Console.WriteLine($"[durable] a flushed record claimed {claimed}, the row came back at {restored.BytesDone}");
        Assert.Equal(claimed, restored.BytesDone);   // trusted, because the flush happened before the record

        await manager.ResumeAsync(restored.Id);
        var done = await WaitFor(manager, restored.Id, r => r.State is DownloadState.Done or DownloadState.Failed, 180);
        Assert.Equal(DownloadState.Done, done.State);
        long served = Interlocked.Read(ref server.ServedBytes) - servedBefore;
        Console.WriteLine($"[durable] the second phase served {served} for the {body.Length - claimed} that were missing");
        Assert.True(served <= body.Length - claimed + 1024 * 1024,
            $"the resume fetched {served} bytes for the {body.Length - claimed} that were missing: that is a restart");
        Assert.Equal(Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(body)),
                     Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(await File.ReadAllBytesAsync(done.FinalPath))));
    }

    /// <summary>Download partway, pause, and close the app: a real queue record and a real part file to inspect.</summary>
    private static async Task<(string Folder, string Queue, string Part)> HalfwayAsync(FakeFileServer server, byte[] body)
    {
        var folder = TestFolders.New("durable");
        var queue = Path.Combine(folder, "queue.json");
        var manager = new DownloadManager(new EngineSettings { Folder = folder, QueueFile = queue }, queue);
        await manager.StartAsync();
        var row = await manager.AddAsync(new DownloadRequest { Url = server.UrlFor("movie.mp4"), Title = "movie.mp4", Folder = folder });
        var deadline = DateTime.UtcNow.AddSeconds(90);
        // The throttle is per connection and the engine opens four, so a file this size finishes in half a second at
        // 4 MB/s each: the pause then lands after the row is done, and a correct engine reads as a row that never
        // settled (run 51362605346). Half a megabyte a second per connection and a pause at one megabyte leave the row
        // comfortably mid-transfer on any machine.
        while (DateTime.UtcNow < deadline && manager.Get(row.Id)!.BytesDone < 1 * 1024 * 1024) await Task.Delay(25);
        await manager.PauseAsync(row.Id);
        await WaitFor(manager, row.Id, r => r.State is DownloadState.Paused, 60);
        await manager.ShutdownAsync();
        await manager.DisposeAsync();
        var part = Directory.GetFiles(folder, "*.part").Single();
        Assert.True(new FileInfo(part).Length == body.Length, "the part is preallocated to the whole file");
        return (folder, queue, part);
    }

    private static void SetDurable(string queue, bool durable)
    {
        var node = JsonNode.Parse(File.ReadAllText(queue))!;
        node["jobs"]![0]!["durable"] = durable;
        File.WriteAllText(queue, node.ToJsonString());
    }

    private static long RecordBytes(string queue) =>
        JsonNode.Parse(File.ReadAllText(queue))!["jobs"]![0]!["bytes"]!.GetValue<long>();

    /// <summary>Zeros where the lost bytes were: exactly what a cache that never reached the disk leaves behind.</summary>
    private static void PunchHole(string part, long at, long length)
    {
        using var fs = new FileStream(part, FileMode.Open, FileAccess.Write, FileShare.ReadWrite);
        fs.Position = at;
        fs.Write(new byte[length]);
        fs.Flush(true);
    }

    private static async Task<DownloadRow> WaitFor(DownloadManager manager, string id, Func<DownloadRow, bool> match, int seconds)
    {
        var deadline = DateTime.UtcNow.AddSeconds(seconds);
        DownloadRow? last = null;
        while (DateTime.UtcNow < deadline)
        {
            last = manager.Get(id);
            if (last is not null && match(last)) return last;
            await Task.Delay(50);
        }
        throw new TimeoutException("the row never settled: " + (last?.StatusKey ?? "missing") + " bytes=" + (last?.BytesDone ?? 0));
    }
}
