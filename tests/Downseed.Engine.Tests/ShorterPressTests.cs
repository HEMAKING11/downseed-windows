using System.Security.Cryptography;
using Downseed.Engine;
using Xunit;

namespace Downseed.Engine.Tests;

/// <summary>
/// A press that re-downloads a file the server has since made shorter.
///
/// The single-connection start writes its part from byte zero. It used to do that without shortening the file, so
/// when the new body was shorter than the part already was, the old tail stayed on the end and the row said Done:
/// a person opens a film and finds the end of a previous one inside it. Nothing on the row could say so, and a
/// failure would have been kinder.
///
/// Both tests assert the landed bytes, not the length. A length check passes whenever the old tail happens to be
/// the right size, which is the one thing this bug is good at.
/// </summary>
public sealed class ShorterPressTests
{
    [Fact]
    public async Task A_press_that_serves_a_shorter_file_lands_the_new_body_and_not_the_old_tail()
    {
        await LandsTheNewBodyAndNotTheOldTail(omitContentLength: false);
    }

    [Fact]
    public async Task The_same_when_the_shorter_file_names_no_length_at_all()
    {
        // No Content-Length means no total, so the completion gate has nothing to compare and cannot save the
        // file. This is the case where the old code delivered the corruption silently.
        await LandsTheNewBodyAndNotTheOldTail(omitContentLength: true);
    }

    private static async Task LandsTheNewBodyAndNotTheOldTail(bool omitContentLength)
    {
        var first = TestMedia.Mp4(mediaBytes: 256 * 1024);
        var shorter = TestMedia.Mp4(mediaBytes: 96 * 1024);
        Assert.True(shorter.Length < first.Length, "the second file is not shorter than the first");

        var folder = TestFolders.New(omitContentLength ? "shorter-press-nolen" : "shorter-press");
        var queue = Path.Combine(folder, "queue.json");
        // One connection, no ranges: the mode that writes its part from byte zero on every start.
        await using var server = new FakeFileServer(first) { SupportRanges = false, ThrottleBytesPerSecond = 64 * 1024 };
        await using var manager = new DownloadManager(new EngineSettings { Folder = folder, QueueFile = queue }, queue);
        await manager.StartAsync();

        var row = await manager.AddAsync(new DownloadRequest { Url = server.UrlFor("film.mp4"), Title = "film", Folder = folder });
        var part = row.PartPath;
        Assert.True(part.Length > 0, "the row never named a part file");

        // Stop it once the part on the disk is longer than the file the server is about to serve.
        await WaitFor(manager, row.Id, r => r.BytesDone > shorter.Length + 32 * 1024, 90);
        await manager.PauseAsync(row.Id);
        await WaitFor(manager, row.Id, r => r.State == DownloadState.Paused, 30);
        long partBefore = new FileInfo(part).Length;
        Assert.True(partBefore > shorter.Length,
            "the part is not longer than the shorter file, so the old tail could not show: " + partBefore);

        // The server now has a shorter file, and the press fetches it whole.
        server.Body = shorter;
        server.OmitContentLength = omitContentLength;
        await manager.ResumeAsync(row.Id);

        var done = await WaitFor(manager, row.Id, r => r.State is DownloadState.Done or DownloadState.Failed, 90);
        Assert.Equal(DownloadState.Done, done.State);

        var landed = await File.ReadAllBytesAsync(done.FinalPath);
        Assert.Equal(Convert.ToHexString(SHA256.HashData(shorter)), Convert.ToHexString(SHA256.HashData(landed)));
        Assert.Equal(shorter.Length, landed.Length);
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
