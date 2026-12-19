using System.Diagnostics;
using Downseed.Engine;
using Xunit;

namespace Downseed.Engine.Tests;

/// <summary>
/// A row the person cancelled with its bytes kept, continued later. The thing that makes this a real question rather
/// than a bookkeeping one: a segmented part is preallocated to the whole file, so a row cancelled at 11.8% of 40 MB has
/// a 40 MB file on the disk holding 4.7 MB of bytes and 35.3 MB of nothing. Any answer that reads the part's length
/// calls that file finished. Only the chunk map knows which bytes are real, so the map has to survive the cancel and
/// the restart, and a continuation has to ask the server for what the map says is missing.
///
/// The planted case is Hema's own: cancel at 11.8% of 40,000,000 bytes (4,718,592), continue, and the file must come
/// out 40,000,000 bytes with no gap in it. A gap is invisible to a length check and invisible to the gate, so this test
/// compares the bytes: the body is a pattern with no zero in it, which makes an unwritten run of zeros in the finished
/// file a diff rather than a guess.
/// </summary>
public sealed class CancelKeepsTheMapTests
{
    /// <summary>The media bytes the file is built from; the finished file is a few hundred bytes longer than this.</summary>
    private const int MediaBytes = 40_000_000;
    /// <summary>The byte the cancel lands on: 11.8% of 40 MB, the number Hema planted.</summary>
    private const long CancelAt = 4_718_592;

    /// <summary>The file the server holds: a valid MP4 whose media bytes are a pattern with no zero in it.</summary>
    private static byte[] PatternedBody()
    {
        var body = TestMedia.Mp4(mediaBytes: MediaBytes);
        // The mdat payload is the tail of the file, and the box walker in the gate reads sizes, not contents: filling
        // the tail with a non-zero pattern keeps the file structurally valid and makes an unwritten byte visible.
        int at = body.AsSpan().IndexOf("mdat"u8);
        Assert.True(at > 0, "the test body has no mdat box to fill");
        for (int i = at + 4; i < body.Length; i++) body[i] = (byte)((i * 131 + 7) % 251 + 1);
        return body;
    }

    private static async Task<DownloadRow> WaitFor(DownloadManager manager, string id, Func<DownloadRow, bool> until, int seconds = 180)
    {
        var deadline = DateTime.UtcNow.AddSeconds(seconds);
        DownloadRow? last = null;
        while (DateTime.UtcNow < deadline)
        {
            var now = manager.Get(id);
            if (now is not null)
            {
                last = now;
                if (until(now)) return now;
            }
            await Task.Delay(5);
        }
        throw new Xunit.Sdk.XunitException($"the row never reached the state the test waits for; last seen {last?.State} at {last?.BytesDone} bytes");
    }

    private static async Task<(DownloadManager Manager, string Folder, string Queue, FakeFileServer Server, byte[] Body, string Id)> StartDownload()
    {
        var body = PatternedBody();
        var server = new FakeFileServer(body) { ThrottleBytesPerSecond = 256 * 1024 };
        var folder = TestFolders.New("cancel-map");
        Directory.CreateDirectory(folder);
        var queue = Path.Combine(folder, "queue.json");
        var manager = new DownloadManager(new EngineSettings { Folder = folder, QueueFile = queue }, queue);
        await manager.StartAsync();
        var row = await manager.AddAsync(new DownloadRequest { Url = server.UrlFor("film.mp4"), Title = "film.mp4", Folder = folder });
        return (manager, folder, queue, server, body, row.Id);
    }

    [Fact]
    public async Task A_cancelled_row_continued_in_the_same_run_finishes_with_no_gap()
    {
        var (manager, folder, _, server, body, id) = await StartDownload();
        await using var _ = manager;
        await using var __ = server;
        using var warp = new Warp(manager, secondsPerStep: 2.0);

        await WaitFor(manager, id, r => r.BytesDone >= CancelAt);
        await manager.CancelAsync(id, deleteBytes: false);
        var cancelled = await WaitFor(manager, id, r => r.State == DownloadState.Canceled);

        var part = Directory.GetFiles(folder, "*.part").Single();
        long partLength = new FileInfo(part).Length;
        long mapBytes = cancelled.BytesDone;
        long servedAtCancel = Interlocked.Read(ref server.ServedBytes);

        Console.WriteLine($"[cancel-map] cancelled at {mapBytes} of {body.Length} ({(100.0 * mapBytes / body.Length):0.0}%),"
            + $" part on disk {partLength} bytes, wire carried {servedAtCancel} before the cancel,"
            + $" canContinue={cancelled.CanResume} resumeState={cancelled.Resume}");

        Assert.Equal(DownloadState.Canceled, cancelled.State);
        Assert.Equal(body.Length, partLength);                     // preallocated: the length proves nothing on its own
        Assert.True(mapBytes >= CancelAt && mapBytes < body.Length, $"the map must carry the bytes written, not the file's length; it said {mapBytes}");

        await manager.ResumeAsync(id);
        var done = await WaitFor(manager, id, r => r.State is DownloadState.Done or DownloadState.Failed);

        long served = Interlocked.Read(ref server.ServedBytes);
        Console.WriteLine($"[cancel-map] after the continuation: state {done.State}, {done.BytesDone} bytes,"
            + $" wire carried {served} in total ({served / (double)body.Length:0.00}x the file), file {new FileInfo(done.FinalPath).Length} bytes");

        Assert.Equal(DownloadState.Done, done.State);
        Assert.Equal(body.Length, new FileInfo(done.FinalPath).Length);
        var landed = File.ReadAllBytes(done.FinalPath);
        Assert.True(landed.AsSpan().SequenceEqual(body), "the finished file must be the file the server holds, byte for byte");
        // The continuation asked for the rest, not for the file again: a restart from zero would carry about 2x.
        Assert.True(served < body.Length * 1.25, $"the wire carried {served} bytes for a {body.Length}-byte file");
    }

    [Fact]
    public async Task A_cancelled_row_comes_back_from_the_restart_with_its_map_and_finishes_with_no_gap()
    {
        var (manager, folder, queue, server, body, id) = await StartDownload();
        await using var __ = server;
        string part;
        long mapBytes;
        {
            await using var first = manager;
            using var warp = new Warp(first, secondsPerStep: 2.0);
            await WaitFor(first, id, r => r.BytesDone >= CancelAt);
            await first.CancelAsync(id, deleteBytes: false);
            var cancelled = await WaitFor(first, id, r => r.State == DownloadState.Canceled);
            mapBytes = cancelled.BytesDone;
            part = Directory.GetFiles(folder, "*.part").Single();
            await first.ShutdownAsync();
        }

        // ---- the restart: a new manager on the same queue file, the way the app is opened again ------
        await using var second = new DownloadManager(new EngineSettings { Folder = folder, QueueFile = queue }, queue);
        using var warp2 = new Warp(second, secondsPerStep: 2.0);
        await second.StartAsync();
        var back = second.Get(id);
        Assert.NotNull(back);
        Console.WriteLine($"[cancel-map] after the restart: state {back!.State}, bytes {back.BytesDone},"
            + $" resumeState {back.Resume}, canResume {back.CanResume}, part {new FileInfo(part).Length} bytes");

        Assert.Equal(DownloadState.Canceled, back.State);      // cancelled is what he did; it must not come back paused
        Assert.Equal(mapBytes, back.BytesDone);                 // the map came back, not the file's length
        Assert.Equal(ResumeState.Possible, back.Resume);

        long servedBefore = Interlocked.Read(ref server.ServedBytes);
        await second.ResumeAsync(id);
        var done = await WaitFor(second, id, r => r.State is DownloadState.Done or DownloadState.Failed);
        long served = Interlocked.Read(ref server.ServedBytes) - servedBefore;

        Console.WriteLine($"[cancel-map] continued after the restart: state {done.State}, {done.BytesDone} bytes,"
            + $" wire carried {served} for the remainder ({served / (double)(body.Length - mapBytes):0.00}x what was left),"
            + $" file {new FileInfo(done.FinalPath).Length} bytes");

        Assert.Equal(DownloadState.Done, done.State);
        Assert.Equal(body.Length, new FileInfo(done.FinalPath).Length);
        var landed = File.ReadAllBytes(done.FinalPath);
        Assert.True(landed.AsSpan().SequenceEqual(body), "the finished file must be the file the server holds, byte for byte");
        Assert.True(served < (body.Length - mapBytes) * 1.5, $"the continuation asked for {served} bytes of a {body.Length - mapBytes}-byte remainder");
    }

    [Fact]
    public async Task ACancelledRowWhoseMapDoesNotTileTheFileIsNotContinued()
    {
        // The planted row: the same cancel, but the map that came back does not cover the file. There is no press to
        // give, because the engine cannot name the bytes it would be continuing from - and a press there would be the
        // lie the whole job was about.
        var (manager, folder, queue, server, _, id) = await StartDownload();
        await using var __ = server;
        string part;
        {
            await using var first = manager;
            using var warp = new Warp(first, secondsPerStep: 2.0);
            await WaitFor(first, id, r => r.BytesDone >= CancelAt);
            await first.CancelAsync(id, deleteBytes: false);
            await WaitFor(first, id, r => r.State == DownloadState.Canceled);
            part = Directory.GetFiles(folder, "*.part").Single();
            await first.ShutdownAsync();
        }

        // The map loses a chunk: the file is still the whole length on the disk, so a build that read the length would
        // still call this continuable. Only the map says otherwise.
        var json = System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(queue))!;
        var rows = json["jobs"]!.AsArray();
        Assert.Single(rows);
        var chunks = rows[0]!["chunks"]!.AsArray();
        Assert.True(chunks.Count > 1, "the fixture needs more than one chunk to drop one");
        chunks.RemoveAt(chunks.Count - 1);
        File.WriteAllText(queue, json.ToJsonString());

        await using var second = new DownloadManager(new EngineSettings { Folder = folder, QueueFile = queue }, queue);
        using var warp2 = new Warp(second, secondsPerStep: 2.0);
        await second.StartAsync();
        var back = second.Get(id);
        Assert.NotNull(back);
        Console.WriteLine($"[cancel-map] planted row whose map does not tile: state {back!.State}, bytes {back.BytesDone},"
            + $" resumeState {back.Resume}, canResume {back.CanResume}, part {new FileInfo(part).Length} bytes");

        Assert.Equal(DownloadState.Canceled, back.State);
        Assert.NotEqual(ResumeState.Possible, back.Resume);
        Assert.False(back.CanResume);

        await second.ResumeAsync(id);
        await Task.Delay(500);
        var after = second.Get(id);
        Assert.NotNull(after);
        Assert.Equal(DownloadState.Canceled, after!.State);   // the press did nothing, because there is nothing to continue
    }

    private sealed class Warp : IDisposable
    {
        private readonly CancellationTokenSource _cts = new();
        private readonly Task _task;

        public Warp(DownloadManager manager, double secondsPerStep)
        {
            long micros = 0;
            manager.Clock = () => DateTimeOffset.UnixEpoch.AddMilliseconds(Interlocked.Read(ref micros) / 1000.0);
            _task = Task.Run(async () =>
            {
                while (!_cts.IsCancellationRequested)
                {
                    Interlocked.Add(ref micros, (long)(secondsPerStep * 1_000_000));
                    try { await Task.Delay(50, _cts.Token).ConfigureAwait(false); } catch (OperationCanceledException) { return; }
                }
            });
        }

        public void Dispose()
        {
            _cts.Cancel();
            try { _task.Wait(2000); } catch (AggregateException) { }
        }
    }
}
