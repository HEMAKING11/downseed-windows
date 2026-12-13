using System.Security.Cryptography;
using Downseed.Engine;
using Xunit;

namespace Downseed.Engine.Tests;

/// <summary>
/// A host that honours ranges but sends no strong ETag, only a date. Before this, such a row could never be
/// continued: the port demanded a quoted ETag, so every one of those hosts was single-connection and a stopped row
/// started over. The date is enough, because If-Range accepts one and a server whose file has changed answers the
/// range with the whole body instead of a part - the server, not the engine, decides whether the bytes on the disk
/// are still its file.
///
/// The second test is the one that makes the first honest: the file changes between the stop and the resume, and
/// the result has to be the new file, not a join of the two.
/// </summary>
public sealed class LastModifiedResumeTests
{
    private const string Date = "Wed, 01 Jan 2025 00:00:00 GMT";
    private const string LaterDate = "Thu, 02 Jan 2025 00:00:00 GMT";

    [Fact]
    public async Task A_row_with_no_etag_but_a_date_continues_from_where_it_stopped()
    {
        var body = TestMedia.Mp4(mediaBytes: 256 * 1024);
        var folder = TestFolders.New("lastmod-resume");
        var queue = Path.Combine(folder, "queue.json");
        await using var server = new FakeFileServer(body) { Etag = "", LastModified = Date, ThrottleBytesPerSecond = 128 * 1024 };
        await using var manager = new DownloadManager(new EngineSettings { Folder = folder, QueueFile = queue }, queue);
        await manager.StartAsync();

        var row = await manager.AddAsync(new DownloadRequest { Url = server.UrlFor("film.mp4"), Title = "film", Folder = folder });
        await WaitFor(manager, row.Id, r => r.BytesDone > 64 * 1024, 60);
        await manager.PauseAsync(row.Id);
        var stopped = await WaitFor(manager, row.Id, r => r.State == DownloadState.Paused, 30);
        long had = stopped.BytesDone;
        Assert.True(had > 0);
        Assert.Equal(ResumeState.Possible, stopped.Resume);

        long servedBefore = Interlocked.Read(ref server.ServedBytes);
        await manager.ResumeAsync(row.Id);
        var done = await WaitFor(manager, row.Id, r => r.State is DownloadState.Done or DownloadState.Failed, 90);
        Assert.Equal(DownloadState.Done, done.State);

        // The continuation asked for the rest, and named the date it was continuing from.
        Assert.Contains($"bytes={had}-", server.RangeHeaders);
        Assert.Contains(Date, server.IfRanges);
        // And the wire proves it: what the resume cost is the rest of the file, not the file again. The exact
        // figure carries the block that was already in flight when the pause landed, so it is bounded rather than
        // equal - a restart from zero would be the whole file on top of what was already served.
        long served = Interlocked.Read(ref server.ServedBytes) - servedBefore;
        Assert.True(served < body.Length, "the resume fetched the whole file again: " + served + " of " + body.Length);
        Assert.True(served >= body.Length - had, "the resume did not fetch the rest: " + served);

        var landed = await File.ReadAllBytesAsync(done.FinalPath);
        Assert.Equal(Convert.ToHexString(SHA256.HashData(body)), Convert.ToHexString(SHA256.HashData(landed)));
    }

    [Fact]
    public async Task A_file_that_changed_between_the_stop_and_the_resume_lands_the_new_body()
    {
        var first = TestMedia.Mp4(mediaBytes: 256 * 1024);
        var second = TestMedia.Mp4(mediaBytes: 200 * 1024);
        var folder = TestFolders.New("lastmod-changed");
        var queue = Path.Combine(folder, "queue.json");
        await using var server = new FakeFileServer(first) { Etag = "", LastModified = Date, ThrottleBytesPerSecond = 128 * 1024 };
        await using var manager = new DownloadManager(new EngineSettings { Folder = folder, QueueFile = queue }, queue);
        await manager.StartAsync();

        var row = await manager.AddAsync(new DownloadRequest { Url = server.UrlFor("film.mp4"), Title = "film", Folder = folder });
        await WaitFor(manager, row.Id, r => r.BytesDone > 64 * 1024, 60);
        await manager.PauseAsync(row.Id);
        await WaitFor(manager, row.Id, r => r.State == DownloadState.Paused, 30);

        // The file is replaced while the row is stopped: different bytes, different length, a newer date. The
        // server answers the If-Range with the whole body, which is the whole guard this feature rests on.
        server.Body = second;
        server.LastModified = LaterDate;
        await manager.ResumeAsync(row.Id);

        var done = await WaitFor(manager, row.Id, r => r.State is DownloadState.Done or DownloadState.Failed, 90);
        Assert.Equal(DownloadState.Done, done.State);
        var landed = await File.ReadAllBytesAsync(done.FinalPath);
        Assert.Equal(Convert.ToHexString(SHA256.HashData(second)), Convert.ToHexString(SHA256.HashData(landed)));
        Assert.Equal(second.Length, landed.Length);
    }

    [Fact]
    public async Task A_file_that_changes_between_the_probe_and_the_body_comes_back_whole()
    {
        // The race If-Range exists for, and the only case that proves it. The probe answers with the old date, the
        // row decides to continue, and then the file is replaced before the body request arrives - with its date
        // moving, which is what a real server does. Only the server can say the bytes on the disk are stale, and it
        // says it by answering the range with the whole body instead of a part.
        var first = TestMedia.Mp4(mediaBytes: 256 * 1024);
        var second = TestMedia.Mp4(mediaBytes: 200 * 1024);
        var folder = TestFolders.New("lastmod-race");
        var queue = Path.Combine(folder, "queue.json");
        await using var server = new FakeFileServer(first)
        {
            Etag = "",
            LastModified = Date,
            ThrottleBytesPerSecond = 128 * 1024,
            SwapOnContinuation = true,          // the file is replaced as the continuation is answered
            SwappedBody = second,
            SwappedLastModified = LaterDate,
        };
        await using var manager = new DownloadManager(new EngineSettings { Folder = folder, QueueFile = queue }, queue);
        await manager.StartAsync();

        var row = await manager.AddAsync(new DownloadRequest { Url = server.UrlFor("film.mp4"), Title = "film", Folder = folder });
        await WaitFor(manager, row.Id, r => r.BytesDone > 64 * 1024, 60);
        await manager.PauseAsync(row.Id);
        var stopped = await WaitFor(manager, row.Id, r => r.State == DownloadState.Paused, 30);
        Assert.Equal(ResumeState.Possible, stopped.Resume);

        await manager.ResumeAsync(row.Id);
        var done = await WaitFor(manager, row.Id, r => r.State is DownloadState.Done or DownloadState.Failed, 90);
        Assert.Equal(DownloadState.Done, done.State);

        // The request carried the date, and the answer to it was the whole new file rather than its tail.
        Assert.Contains(Date, server.IfRanges);
        var landed = await File.ReadAllBytesAsync(done.FinalPath);
        Assert.Equal(Convert.ToHexString(SHA256.HashData(second)), Convert.ToHexString(SHA256.HashData(landed)));
        Assert.Equal(second.Length, landed.Length);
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
                                   + " reason=" + (last?.ReasonCode ?? "-")
                                   + " bytes=" + (last?.BytesDone.ToString() ?? "-"));
    }
}
