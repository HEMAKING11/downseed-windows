using System.Text.Json;
using Downseed.Engine;
using Xunit;

namespace Downseed.Engine.Tests;

/// <summary>
/// The core promise, killed at several different moments instead of one: a hard kill in the middle of a
/// transfer must leave a queue record that can continue, and a restart must resume from the bytes on the disk.
///
/// The failure this guards against is a save order: a row that is still transferring must never be written as
/// complete. When it is, the history holds a finished row, the jobs list holds nothing, and the bytes on the
/// disk are unreachable - the person downloads the file again.
/// </summary>
public sealed class KillPointsTests
{
    private static string NewFolder()
    {
        var dir = TestFolders.New("kill");
        Directory.CreateDirectory(dir);
        return dir;
    }

    private sealed record QueueShape(int Jobs, int History, long ClaimedBytes, long ChunkBytes, string? Status, bool UserPaused, int ChunksWithBytes);

    /// <summary>
    /// The record as the kill left it. The open is retried: killing a process tree returns before every descendant
    /// has let go of its handles, so on Windows the read can land while the killed run's own child still holds the
    /// queue file. That is the harness catching up with the kill, not the record being unwritable, and it says
    /// nothing about the row - so it waits a moment instead of failing a test that is about the row.
    /// </summary>
    private static QueueShape ReadQueue(string path)
    {
        FileStream fs = null!;
        var deadline = DateTime.UtcNow.AddSeconds(10);
        while (true)
        {
            try
            {
                fs = File.OpenRead(path);
                break;
            }
            catch (IOException) when (DateTime.UtcNow < deadline)
            {
                Thread.Sleep(100);
            }
        }
        using var _ = fs;
        using var doc = JsonDocument.Parse(fs);
        var root = doc.RootElement;
        int jobs = root.TryGetProperty("jobs", out var j) && j.ValueKind == JsonValueKind.Array ? j.GetArrayLength() : 0;
        int history = root.TryGetProperty("history", out var h) && h.ValueKind == JsonValueKind.Array ? h.GetArrayLength() : 0;
        long bytes = 0;
        long chunkBytes = 0;
        string? status = null;
        bool userPaused = false;
        int withBytes = 0;
        if (jobs > 0)
        {
            var row = root.GetProperty("jobs")[0];
            bytes = row.TryGetProperty("bytes", out var b) ? b.GetInt64() : 0;
            status = row.TryGetProperty("status", out var s) ? s.GetString() : null;
            userPaused = row.TryGetProperty("userPaused", out var up) && up.GetBoolean();
            if (row.TryGetProperty("chunks", out var chunks) && chunks.ValueKind == JsonValueKind.Array)
                foreach (var chunk in chunks.EnumerateArray())
                {
                    var parts = chunk.EnumerateArray().Select(x => x.GetInt64()).ToArray();
                    if (parts.Length >= 3 && parts[2] > parts[0]) withBytes++;
                    if (parts.Length >= 3) chunkBytes += parts[2] - parts[0];
                }
        }
        return new QueueShape(jobs, history, bytes, chunkBytes, status, userPaused, withBytes);
    }

    [Theory]
    [InlineData(400_000)]
    [InlineData(1_500_000)]
    [InlineData(3_000_000)]
    // Timing-sensitive on a shared runner: it asserts a wall-clock window while the work runs on a warped clock,
    // and it went red on three separate dispatches of the same head (a different test each time). It still runs,
    // in its own job that is allowed to be red and names it. Quarantining it here is not deleting it: a test that
    // stops running anywhere is the failure this project already paid for once.
    [Trait("Category", "Timing")]
    [InlineData(5_500_000)]
    public async Task A_kill_at_any_point_leaves_a_row_that_resumes(int killAfterBytes)
    {
        var body = TestMedia.Mp4(mediaBytes: 12 * 1024 * 1024);
        await using var server = new FakeFileServer(body) { ThrottleBytesPerSecond = 800 * 1024 };
        var dir = NewFolder();
        var outDir = Path.Combine(dir, "out");
        Directory.CreateDirectory(outDir);
        var queue = Path.Combine(dir, "queue.json");
        var url = server.UrlFor("movie.mp4");

        using (var first = ProcessRunner.Start($"run {url} --title movie.mp4 --out {outDir} --queue {queue} --timeout 120"))
        {
            var deadline = DateTime.UtcNow.AddSeconds(90);
            while (DateTime.UtcNow < deadline)
            {
                if (Interlocked.Read(ref server.ServedBytes) > killAfterBytes) break;
                if (first.HasExited) break;
                await Task.Delay(20);
            }
            Assert.False(first.HasExited, "the download finished before the kill landed; the kill point proves nothing");
            first.Kill(entireProcessTree: true);   // SIGKILL: no flush, no shutdown path
            await first.WaitForExitAsync();
        }

        var afterKill = ReadQueue(queue);
        // The row must be a transfer with its bytes, never a finished row: this is the save-order rule.
        Assert.Equal(1, afterKill.Jobs);
        Assert.Equal(0, afterKill.History);
        Assert.True(afterKill.ClaimedBytes > 0, "the queue record carries no bytes");
        Assert.True(afterKill.ChunksWithBytes > 0, "no chunk records where it stopped");
        Assert.NotEqual("done", afterKill.Status);
        Assert.False(afterKill.UserPaused, "a kill is not the person's press");

        long servedBefore = Interlocked.Read(ref server.ServedBytes);
        var second = await ProcessRunner.RunAsync($"run {url} --title movie.mp4 --out {outDir} --queue {queue} --timeout 120");
        Assert.True(second.ExitCode == 0, "the second run failed: " + second.StdOut + second.StdErr);
        Assert.True(second.StdOut.Contains("resume-from"),
            "the second run did not continue from the recorded bytes:\n" + second.StdOut + second.StdErr);

        // The server's own counter is not the proof: it races ahead of the client by whatever is in the socket,
        // so a fast server can have served megabytes the disk never saw. The proof is the row: it resumed from
        // the byte it recorded, and the file it produced is exact.
        // The record is static after the kill and the row comes back paused, so the second run's resume point is the
        // record's own number. When it is not, the message has to carry both numbers: a bare Contains told nobody
        // whether the row claimed one offset and resumed at another (a product fault, the person sees a resume that
        // starts somewhere other than where the row said) or the test compared against a stale read (a test fault).
        var printed = System.Text.RegularExpressions.Regex.Match(second.StdOut, @"resume-from (\d+)");
        Assert.True(printed.Success, "the second run printed no resume point:\n" + second.StdOut + second.StdErr);
        long resumed = long.Parse(printed.Groups[1].Value);

        // Two numbers live in the record and they are not the same kind of thing. "bytes" is a summary written when
        // the queue was last saved, and the live byte count is only recounted periodically, so the summary can trail
        // the per-chunk counters by up to one read; the chunk array is the finer record, and it is what a resume
        // rebuilds from. So the resume point has to equal the chunk sum - the position the previous run actually
        // wrote into the part file - and it must sit between the saved summary and the part file's real length.
        // Equality with the summary would be wrong whenever the summary lagged, and a resume point past the part
        // file's length would be the engine inventing bytes it never wrote.
        long partLength = Directory.GetFiles(outDir, "*.part").Select(f => new FileInfo(f).Length).DefaultIfEmpty(0).Max();
        Assert.True(resumed == afterKill.ChunkBytes,
            $"the row's chunk records add up to {afterKill.ChunkBytes} bytes at the kill and the second run resumed from"
            + $" {resumed} (saved summary {afterKill.ClaimedBytes}, part file {partLength}, record status"
            + $" {afterKill.Status}, chunks with bytes {afterKill.ChunksWithBytes}, jobs {afterKill.Jobs}, history"
            + $" {afterKill.History}); the resume point must be the chunk sum: anything else means it continued from a"
            + " position the record does not describe\n" + second.StdOut + second.StdErr);
        Assert.True(resumed >= afterKill.ClaimedBytes,
            $"the second run resumed from {resumed}, behind the {afterKill.ClaimedBytes} bytes the saved summary"
            + " already claimed: the part file cannot be shorter than the record says it was\n" + second.StdOut + second.StdErr);
        Assert.True(partLength == 0 || resumed <= partLength,
            $"the second run resumed from {resumed} but the part file holds {partLength} bytes; a resume point past"
            + " the file is bytes the engine never wrote\n" + second.StdOut + second.StdErr);
        long servedSecond = Interlocked.Read(ref server.ServedBytes) - servedBefore;
        Assert.True(servedSecond <= body.Length + 2 * 1024 * 1024,
            $"the second run asked for {servedSecond} bytes of a {body.Length}-byte file, more than a whole copy");

        var finished = Directory.GetFiles(outDir).Where(f => !f.EndsWith(".part")).ToList();
        Assert.Single(finished);
        Assert.Equal(body.Length, new FileInfo(finished[0]).Length);
        Assert.Equal(Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(body)),
                     Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(await File.ReadAllBytesAsync(finished[0]))));
    }

    [Fact]
    public async Task A_row_that_says_done_but_has_no_file_is_saved_as_a_transfer_not_as_history()
    {
        var folder = NewFolder();
        var queue = Path.Combine(folder, "queue.json");
        var store = new QueueStore(queue);
        var job = new Job(new DownloadRequest { Url = "https://example.invalid/a.mp4", Title = "a.mp4", Folder = folder }, folder)
        {
            Id = "kill01",
        };
        job.Mode = JobMode.Segmented;
        job.Total = 1000;
        job.PartPath = Path.Combine(folder, "a.mp4.kill01.part");
        await File.WriteAllBytesAsync(job.PartPath, new byte[1000]);
        job.Chunks = new List<Chunk> { new(0, 999, 400) };
        job.BytesDone = 400;
        job.FinalPath = Path.Combine(folder, "a.mp4");   // the file is not there: the row is not finished
        job.State = DownloadState.Done;

        var error = store.Save(new[] { job });
        Assert.Null(error);

        var shape = ReadQueue(queue);
        Assert.Equal(1, shape.Jobs);
        Assert.Equal(0, shape.History);
        Assert.True(shape.ClaimedBytes > 0);
        Assert.Equal("paused", shape.Status);   // not "done": a restart must be able to continue it
    }
}
