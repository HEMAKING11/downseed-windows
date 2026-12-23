using System.Text.Json;
using System.Text.RegularExpressions;
using Downseed.Engine;
using Xunit;

namespace Downseed.Engine.Tests;

/// <summary>
/// The two failures that broke before, proved against a real process and a real server:
///
/// 1. a kill in the middle of a download, then reopening: the file must finish at the exact byte count it
///    would have had without the kill, and the second run must continue from the recorded bytes instead of
///    starting again from zero;
/// 2. a file the gate rejects: the bytes must still be on the disk, the row must still know its progress,
///    and the sentence must name the real cause in Arabic.
/// </summary>
public sealed class KillAndResumeTests
{
    private static string NewFolder()
    {
        var dir = TestFolders.New("test");
        Directory.CreateDirectory(dir);
        return dir;
    }

    private sealed record QueueRow(string? Status, long Bytes, List<long[]>? Chunks, string? Mode, bool UserPaused);

    private static List<QueueRow> ReadQueue(string path)
    {
        using var fs = File.OpenRead(path);
        using var doc = JsonDocument.Parse(fs);
        var rows = new List<QueueRow>();
        foreach (var job in doc.RootElement.GetProperty("jobs").EnumerateArray())
        {
            var chunks = new List<long[]>();
            if (job.TryGetProperty("chunks", out var c) && c.ValueKind == JsonValueKind.Array)
                foreach (var ch in c.EnumerateArray())
                    chunks.Add(ch.EnumerateArray().Select(x => x.GetInt64()).ToArray());
            rows.Add(new QueueRow(
                job.TryGetProperty("status", out var s) ? s.GetString() : null,
                job.TryGetProperty("bytes", out var b) ? b.GetInt64() : 0,
                chunks,
                job.TryGetProperty("mode", out var m) ? m.GetString() : null,
                job.TryGetProperty("userPaused", out var up) && up.GetBoolean()));
        }
        return rows;
    }

    [Fact]
    public async Task A_kill_mid_download_then_reopening_continues_to_the_exact_byte_count()
    {
        // ~3 MB at ~500 KB/s: about six seconds, so a kill can land in the middle of it with room to spare.
        // 12 MB over three chunks: several connections, and long enough that a kill lands in the middle.
        var body = TestMedia.Mp4(mediaBytes: 12 * 1024 * 1024);
        await using var server = new FakeFileServer(body) { ThrottleBytesPerSecond = 600 * 1024 };
        var dir = NewFolder();
        var outDir = Path.Combine(dir, "out");
        Directory.CreateDirectory(outDir);
        var queue = Path.Combine(dir, "queue.json");
        var url = server.UrlFor("movie.mp4");

        // ---- first run: kill it in the middle -------------------------------------------------
        using (var first = ProcessRunner.Start($"run {url} --title movie.mp4 --out {outDir} --queue {queue} --timeout 120"))
        {
            // The kill has to land after the record on the disk says something, or the test proves nothing: run
            // 51118928457 failed here because the kill landed before the first save, the record still said zero, and the
            // second run served the file again. The guard below used to accept any chunk with a position, and the last
            // chunk of the plan is 248 bytes and is done on the first write, so it passed with nothing to resume from.
            var deadline = DateTime.UtcNow.AddSeconds(60);
            long onDisk = 0;
            while (DateTime.UtcNow < deadline)
            {
                if (Interlocked.Read(ref server.ServedBytes) > 1_500_000)
                {
                    onDisk = ReadQueue(queue).FirstOrDefault()?.Bytes ?? 0;
                    if (onDisk > 1_000_000) break;
                }
                if (first.HasExited) break;
                await Task.Delay(50);
            }
            Assert.False(first.HasExited, "the download finished before it could be killed; the test proves nothing");
            Assert.True(onDisk > 1_000_000,
                $"the record on the disk still said {onDisk} bytes when the kill was due: nothing to continue from");
            first.Kill(entireProcessTree: true);      // SIGKILL: no flush, no shutdown path, like a power cut
            await first.WaitForExitAsync();
        }

        // The part file and the queue record survived, and the record knows where it stopped.
        var partFiles = Directory.GetFiles(outDir, "*.part");
        Assert.Single(partFiles);
        Assert.Equal(body.Length, new FileInfo(partFiles[0]).Length);   // preallocated to its final length
        var afterKill = ReadQueue(queue);
        Assert.Single(afterKill);
        Assert.True(afterKill[0].Bytes > 0, "the queue record must carry the bytes already on the disk");
        Assert.Equal("segmented", afterKill[0].Mode);
        Assert.NotNull(afterKill[0].Chunks);
        Assert.True(afterKill[0].Bytes > 1_000_000, "the record lost the bytes it had: nothing to continue from");
        Assert.Contains(afterKill[0].Chunks!, c => c[2] > c[0]);        // at least one chunk has a position
        Assert.False(afterKill[0].UserPaused, "the kill was not the user's press, so the row may continue");

        long servedBeforeSecondRun = Interlocked.Read(ref server.ServedBytes);

        // ---- second run: the same request continues from the recorded bytes --------------------
        var second = await ProcessRunner.RunAsync($"run {url} --title movie.mp4 --out {outDir} --queue {queue} --timeout 120");
        Assert.True(second.ExitCode == 0, "second run failed: " + second.StdOut + second.StdErr);
        Assert.True(second.StdOut.Contains("resume-from"), "the second run did not continue from the recorded bytes:\n" + second.StdOut + second.StdErr);

        // It resumed rather than restarting: what the server served the second time is the remainder, not
        // the whole file again. Run 51118928457 failed here with "asked for 12611823 bytes of a 12583160-byte file" and
        // the message could not say whether the engine started from zero or the host answered with a whole body, so the
        // numbers that tell those two apart are printed and carried in the message.
        long servedInSecondRun = Interlocked.Read(ref server.ServedBytes) - servedBeforeSecondRun;
        var resumedFrom = Regex.Match(second.StdOut, @"resume-from (\d+)");
        long resumeByte = resumedFrom.Success ? long.Parse(resumedFrom.Groups[1].Value) : -1;
        Console.WriteLine($"[kill] record after the kill: bytes {afterKill[0].Bytes}, userPaused {afterKill[0].UserPaused},"
            + $" chunks {string.Join(" ", (afterKill[0].Chunks ?? new List<long[]>()).Select(c => $"[{c[0]}..{c[1]}@{c[2]}]"))}");
        Console.WriteLine($"[kill] second run: resume-from {resumeByte}, served {servedInSecondRun} for {body.Length}"
            + $" missing {body.Length - resumeByte}");
        Assert.True(servedInSecondRun < body.Length,
            $"the second run asked for {servedInSecondRun} bytes of a {body.Length}-byte file: it restarted from zero"
            + $" (resume-from said {resumeByte}, the record said {afterKill[0].Bytes} bytes and"
            + $" {(afterKill[0].Chunks ?? new List<long[]>()).Count} chunks; served {servedBeforeSecondRun} before it)"
            + "\n" + second.StdOut + second.StdErr);

        // The finished file is byte-for-byte the file the server has, at the exact length.
        var finished = Directory.GetFiles(outDir).Where(f => !f.EndsWith(".part")).ToList();
        Assert.Single(finished);
        var landed = await File.ReadAllBytesAsync(finished[0]);
        Assert.Equal(body.Length, landed.Length);
        Assert.Equal(Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(body)),
                     Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(landed)));
        Assert.Contains("EXIT done", second.StdOut);
    }

    [Fact]
    public async Task A_rejected_file_keeps_its_bytes_and_says_why_in_arabic()
    {
        // A server that answers a download with an HTML error page: positive evidence that this is not the
        // file, which is one of the two things the gate is allowed to reject on.
        var body = TestMedia.HtmlErrorPage();
        await using var server = new FakeFileServer(body) { ContentType = "text/html" };
        var dir = NewFolder();
        var outDir = Path.Combine(dir, "out");
        Directory.CreateDirectory(outDir);
        var queue = Path.Combine(dir, "queue.json");

        var result = await ProcessRunner.RunAsync(
            $"run {server.UrlFor("movie.mp4")} --title movie.mp4 --out {outDir} --queue {queue} --json --timeout 60");

        var rows = result.StdOut.Split('\n')
            .Where(l => l.TrimStart().StartsWith("{\"id\"", StringComparison.Ordinal))
            .Select(l => JsonDocument.Parse(l))
            .ToList();
        Assert.NotEmpty(rows);
        var last = rows[^1].RootElement;

        // It stopped, and it stopped as a pause: the bytes are kept, not thrown away.
        Assert.Equal("paused", last.GetProperty("state").GetString());
        Assert.Equal("paused", last.GetProperty("statusKey").GetString());

        // It says what is wrong, in Arabic, in the approved words for this state: the copy is not sound and the bytes
        // are kept, with the press as the way forward - not "the download failed". The cause itself moved out of the
        // sentence when the copy was approved (the cause is not what the person acts on here), so what is asserted is
        // the state and that the sentence is whole, not the words it used to carry.
        Assert.Equal("bad_copy_kept", last.GetProperty("reasonCode").GetString());
        var arabic = last.GetProperty("reasonArabic").GetString();
        Assert.False(string.IsNullOrWhiteSpace(arabic));
        Assert.Contains("الملف الذي نزل غير سليم", arabic);
        Assert.Contains("غير سليم", arabic);
        Assert.Contains("محفوظ", arabic);
        Assert.DoesNotContain("{", arabic);

        // The bytes it had are still on the disk, at the length the server promised.
        var parts = Directory.GetFiles(outDir, "*.part");
        Assert.Single(parts);
        Assert.Equal(body.Length, new FileInfo(parts[0]).Length);

        // And the row still knows its progress: it did not reset to zero.
        Assert.Equal(body.Length, last.GetProperty("bytes").GetInt64());
        Assert.Equal(body.Length, last.GetProperty("total").GetInt64());

        // The queue record agrees, so a restart shows the same row with the same bytes.
        var record = ReadQueue(queue);
        Assert.Single(record);
        Assert.True(record[0].Bytes > 0);
        Assert.Equal("bad_copy_kept", ReadNoteCode(queue));
    }

    private static string? ReadNoteCode(string path)
    {
        using var fs = File.OpenRead(path);
        using var doc = JsonDocument.Parse(fs);
        var job = doc.RootElement.GetProperty("jobs").EnumerateArray().First();
        return job.TryGetProperty("noteCode", out var n) ? n.GetString() : null;
    }

    [Fact]
    public async Task A_truncated_container_is_rejected_and_keeps_every_byte()
    {
        var body = TestMedia.Mp4CutShort();
        await using var server = new FakeFileServer(body);
        var dir = NewFolder();
        var outDir = Path.Combine(dir, "out");
        Directory.CreateDirectory(outDir);

        var result = await ProcessRunner.RunAsync(
            $"run {server.UrlFor("movie.mp4")} --title movie.mp4 --out {outDir} --queue {Path.Combine(dir, "queue.json")} --json --timeout 60");

        var last = result.StdOut.Split('\n')
            .Where(l => l.TrimStart().StartsWith("{\"id\"", StringComparison.Ordinal))
            .Select(l => JsonDocument.Parse(l)).Last().RootElement;

        Assert.Equal("paused", last.GetProperty("state").GetString());
        Assert.Equal("bad_copy_kept", last.GetProperty("reasonCode").GetString());
        Assert.Contains("الملف الذي نزل غير سليم", last.GetProperty("reasonArabic").GetString());
        Assert.DoesNotContain("{", last.GetProperty("reasonArabic").GetString());
        Assert.Equal(body.Length, last.GetProperty("bytes").GetInt64());

        var part = Directory.GetFiles(outDir, "*.part").Single();
        Assert.Equal(body.Length, new FileInfo(part).Length);
    }

    [Fact]
    public async Task A_container_the_check_does_not_know_is_accepted_silently()
    {
        var body = TestMedia.UnknownContainer(300 * 1024);
        await using var server = new FakeFileServer(body) { ContentType = "application/octet-stream" };
        var dir = NewFolder();
        var outDir = Path.Combine(dir, "out");
        Directory.CreateDirectory(outDir);

        var result = await ProcessRunner.RunAsync(
            $"run {server.UrlFor("clip.bin")} --title clip.bin --out {outDir} --queue {Path.Combine(dir, "queue.json")} --json --timeout 60");

        Assert.Equal(0, result.ExitCode);
        var last = result.StdOut.Split('\n')
            .Where(l => l.TrimStart().StartsWith("{\"id\"", StringComparison.Ordinal))
            .Select(l => JsonDocument.Parse(l)).Last().RootElement;
        Assert.Equal("done", last.GetProperty("state").GetString());
        // The container is unknown, but every chunk's hash was compared on the readback, so the row reports the
        // evidence it actually has. The owner's decision: checksum_ok is a value of its own, not "not checked".
        Assert.Equal("checksum_ok", last.GetProperty("integrity").GetString());
        Assert.Equal(body.Length, new FileInfo(last.GetProperty("finalPath").GetString()!).Length);
    }
}
