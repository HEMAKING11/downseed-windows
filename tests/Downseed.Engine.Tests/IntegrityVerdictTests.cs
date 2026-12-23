using Downseed.Engine;
using Xunit;

namespace Downseed.Engine.Tests;

/// <summary>
/// What a finished row says it proved, and what it does when the disk writes its bytes back differently from what it
/// took. Two kinds of evidence (the container walk and the readback), and one ending that does not wait for a press.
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
        // Three endings, each with its own evidence: the first failure pauses and waits for the person, the second
        // starts the file again by itself, the third stops the row and points at the folder. The comparison's answer
        // comes from the seam in memory, because what is proved is the decision and not that a disk can corrupt a file.
        // The whole test is on a 30-second budget, so a wrong ending fails with the row's own state instead of hanging.
        var deadline = DateTime.UtcNow.AddSeconds(30);
        var body = TestMedia.Mp4(mediaBytes: 512 * 1024);
        await using var server = new FakeFileServer(body);
        var folder = TestFolders.New("integrity-readback");
        var queue = Path.Combine(folder, "queue.json");
        await using var manager = new DownloadManager(new EngineSettings { Folder = folder, QueueFile = queue }, queue);
        int calls = 0;
        manager.BeforeReadbackSeam = job => { calls++; return false; };   // the comparison's answer: not a match
        await manager.StartAsync();

        var row = await manager.AddAsync(new DownloadRequest { Url = server.UrlFor("film.mp4"), Title = "film.mp4", Folder = folder });

        // Ending one: counted, paused, waiting for the person.
        var first = await WaitFor(manager, row.Id, r => r.ReasonCode == "readback_mismatch", deadline);
        Assert.Equal(DownloadState.Paused, first.State);
        Assert.Equal(1, calls);

        // Ending two: the second failure does not ask, it starts the file again from zero by itself.
        await manager.ResumeAsync(row.Id);
        var second = await WaitFor(manager, row.Id, r => r.ReasonCode == "readback_failed_twice", deadline);
        Assert.Equal(DownloadState.Paused, second.State);

        // Ending three: nobody pressed anything, and the row stopped and named the folder to change.
        var third = await WaitFor(manager, row.Id, r => r.ReasonCode == "readback_failed_thrice", deadline);
        Assert.Equal(DownloadState.Paused, third.State);
        // The sentence promised «another folder in Settings» in the catalogue's own words, and the copy pass moved
        // it from «مجلد تاني» to «مجلدًا آخر من الإعدادات». The promise is the same one; the words it is written in
        // are the catalogue's, so the test reads the sentence that is there instead of the one that used to be.
        Assert.Contains("مجلدًا آخر", third.ReasonArabic);
        Assert.Contains("الإعدادات", third.ReasonArabic);
        Assert.Empty(third.NoteValues);
        Assert.DoesNotContain("{", third.ReasonArabic);
        Assert.True(calls >= 3, "the readback was not reached once per ending: " + calls);
        manager.BeforeReadbackSeam = null;
    }

    [Fact]
    public async Task The_readback_seam_is_actually_reached()
    {
        var body = TestMedia.Mp4(mediaBytes: 512 * 1024);
        await using var server = new FakeFileServer(body);
        var folder = TestFolders.New("integrity-seam");
        var queue = Path.Combine(folder, "queue.json");
        await using var manager = new DownloadManager(new EngineSettings { Folder = folder, QueueFile = queue }, queue);
        bool reached = false;
        int calls = 0;
        manager.BeforeReadbackSeam = job =>
        {
            reached = true;
            calls++;
            Console.WriteLine("[seam] call " + calls + " mode " + job.Mode + " chunks " + job.Chunks.Count
                + " hashes " + job.ChunkHashes.Count + " bytes " + job.BytesDone);
            return false;
        };
        await manager.StartAsync();
        var row = await manager.AddAsync(new DownloadRequest { Url = server.UrlFor("film.mp4"), Title = "film.mp4", Folder = folder });
        DownloadRow done;
        try
        {
            done = await WaitFor(manager, row.Id, r => r.State is DownloadState.Done or DownloadState.Failed or DownloadState.Paused, 30);
        }
        finally
        {
            manager.BeforeReadbackSeam = null;
        }
        Assert.True(reached, "the readback was never reached: state " + done.State + " reason " + done.ReasonCode
            + " integrity " + done.Integrity + " verified " + done.Verified);
        // And the answer it gave has to be the answer the row uses: a comparison that said "these bytes do not match"
        // cannot end in a row that says the checksum is fine.
        Assert.True(done.State == DownloadState.Paused && done.ReasonCode == "readback_mismatch",
            "the readback said the bytes do not match and the row ended as " + done.State + " reason "
            + done.ReasonCode + " integrity " + done.Integrity + " verified " + done.Verified
            + " seam calls " + calls);
    }

    /// <summary>Waits until the test's own deadline, so a wrong ending fails with the row's state instead of hanging.</summary>
    private static async Task<DownloadRow> WaitFor(DownloadManager manager, string id, Func<DownloadRow, bool> match, DateTime deadline)
    {
        DownloadRow? last = null;
        while (DateTime.UtcNow < deadline)
        {
            last = manager.Get(id);
            if (last is not null && match(last)) return last;
            await Task.Delay(25);
        }
        throw new TimeoutException("the row never reached the expected state within the test's own budget: "
                                   + (last?.StatusKey ?? "missing") + " reason=" + (last?.ReasonCode ?? "-")
                                   + " bytes=" + (last?.BytesDone ?? 0) + " integrity=" + (last?.Integrity ?? "-"));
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
