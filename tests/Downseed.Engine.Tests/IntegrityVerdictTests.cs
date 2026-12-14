using Downseed.Engine;
using Xunit;

namespace Downseed.Engine.Tests;

/// <summary>
/// What a finished row says it proved. The container walk is one kind of evidence and the readback is another, and a
/// file whose container this check does not know but whose every byte matched on the readback is not "not checked" -
/// that word hid the only evidence the row had.
/// </summary>
public sealed class IntegrityVerdictTests
{
    [Fact]
    public async Task An_unknown_container_whose_readback_passed_says_checksum_ok()
    {
        var body = TestMedia.UnknownContainer(512 * 1024);
        await using var server = new FakeFileServer(body);
        var folder = TestFolders.New("integrity-checksum");
        var queue = Path.Combine(folder, "queue.json");
        await using var manager = new DownloadManager(new EngineSettings { Folder = folder, QueueFile = queue }, queue);
        await manager.StartAsync();

        var row = await manager.AddAsync(new DownloadRequest { Url = server.UrlFor("film.bin"), Title = "film.bin", Folder = folder });
        var done = await WaitFor(manager, row.Id, r => r.State is DownloadState.Done or DownloadState.Failed or DownloadState.Paused, 90);

        Assert.Equal(DownloadState.Done, done.State);
        // The container is not one the check knows, so it cannot say the structure is whole; the readback compared every
        // chunk with the hash kept while it was written, and that is what the row reports.
        Assert.Equal("checksum_ok", done.Integrity);
        Assert.Contains("readback", done.Verified);
        Assert.DoesNotContain("structure", done.Verified);
    }

    [Fact]
    public async Task A_readback_that_keeps_disagreeing_counts_up_and_then_stops_at_the_folder()
    {
        // One bad readback is a bad write and the press may fix it. Two in a row is not something a press fixes, and the
        // third stops the row and points at the folder - which is the only thing left for the person to change.
        var body = TestMedia.Mp4(mediaBytes: 512 * 1024);
        await using var server = new FakeFileServer(body);
        var folder = TestFolders.New("integrity-readback");
        var queue = Path.Combine(folder, "queue.json");
        await using var manager = new DownloadManager(new EngineSettings { Folder = folder, QueueFile = queue }, queue);
        // A disk that writes a byte back differently from the one it took.
        manager.BeforeReadback = job =>
        {
            if (job.PartPath.Length == 0 || !File.Exists(job.PartPath)) return;
            // The engine may still be letting go of its own handle on a slow runner, and a sharing violation here would
            // turn this into a dropped connection instead of a bad readback - which is a different test. So: wait for
            // the handle, and if it never comes, say nothing and let the test's own timeout report it.
            for (int attempt = 0; attempt < 40; attempt++)
            {
                try
                {
                    using var fs = new FileStream(job.PartPath, FileMode.Open, FileAccess.ReadWrite, FileShare.ReadWrite | FileShare.Delete);
                    if (fs.Length < 1024) return;
                    fs.Seek(512, SeekOrigin.Begin);
                    int was = fs.ReadByte();
                    fs.Seek(512, SeekOrigin.Begin);
                    fs.WriteByte((byte)(was ^ 0xFF));
                    return;
                }
                catch (IOException)
                {
                    Thread.Sleep(50);
                }
                catch (UnauthorizedAccessException)
                {
                    Thread.Sleep(50);
                }
            }
        };
        await manager.StartAsync();

        var row = await manager.AddAsync(new DownloadRequest { Url = server.UrlFor("film.mp4"), Title = "film.mp4", Folder = folder });
        var first = await WaitFor(manager, row.Id, r => r.State is DownloadState.Paused or DownloadState.Failed, 90);
        Assert.Equal("readback_mismatch", first.ReasonCode);

        // The first failure waits for the person, as every rejected copy does: one press is what says "try that part
        // again". It is the second failure that stops asking.
        await manager.ResumeAsync(row.Id);
        var second = await WaitFor(manager, row.Id, r => r.ReasonCode == "readback_failed_twice", 90);
        Assert.Equal(DownloadState.Paused, second.State);

        // And because the disk keeps writing the byte back differently, the row reaches the third failure without
        // anybody pressing anything - which is what proves the automatic restart happened.
        var third = await WaitFor(manager, row.Id, r => r.ReasonCode == "readback_failed_thrice", 120);
        Assert.Equal(DownloadState.Paused, third.State);
        // The approved sentence tells the person to choose another folder; it names no path, so the row publishes no
        // values for it and the sentence must have no brace left in it.
        Assert.Contains("فولدر تاني", third.ReasonArabic);
        Assert.Empty(third.NoteValues);
        Assert.DoesNotContain("{", third.ReasonArabic);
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
                                   + " reason=" + (last?.ReasonCode ?? "-") + " integrity=" + (last?.Integrity ?? "-"));
    }
}
