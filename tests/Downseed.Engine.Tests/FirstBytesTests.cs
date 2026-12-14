using System.Text.Json;
using System.Text.RegularExpressions;
using Downseed.Engine;
using Xunit;

namespace Downseed.Engine.Tests;

/// <summary>
/// A kill in the first moment of a transfer must not cost the transfer. The record used to be written at start with
/// zero bytes and updated on the tick, so a kill inside that quarter of a second left a record that said nothing had
/// been fetched - and the row came back at zero, which is the one thing the person forbade: a partly downloaded file
/// that fails must continue from where it stopped.
/// </summary>
public sealed class FirstBytesTests
{
    // Two points where the client has certainly written to its part: below this the socket buffer can still be
    // holding everything the server has sent, and a record with nothing in it is then the truth, not a defect.
    [Theory]
    [InlineData(150_000)]
    [InlineData(400_000)]
    public async Task A_kill_right_after_the_first_bytes_keeps_the_bytes_it_had(int killAfterBytes)
    {
        var body = TestMedia.Mp4(mediaBytes: 12 * 1024 * 1024);
        await using var server = new FakeFileServer(body) { ThrottleBytesPerSecond = 800 * 1024 };
        var dir = TestFolders.New("firstbytes");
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
            Assert.False(first.HasExited, "the download finished before the kill landed");
            first.Kill(entireProcessTree: true);
            await first.WaitForExitAsync();
        }

        using var doc = JsonDocument.Parse(await File.ReadAllBytesAsync(queue));
        var jobs = doc.RootElement.GetProperty("jobs");
        Assert.Equal(1, jobs.GetArrayLength());
        var row = jobs[0];
        long bytes = row.TryGetProperty("bytes", out var b) ? b.GetInt64() : 0;
        long chunkBytes = 0;
        if (row.TryGetProperty("chunks", out var chunks) && chunks.ValueKind == JsonValueKind.Array)
            foreach (var chunk in chunks.EnumerateArray())
            {
                var parts = chunk.EnumerateArray().Select(x => x.GetInt64()).ToArray();
                if (parts.Length >= 3) chunkBytes += parts[2] - parts[0];
            }
        Console.WriteLine($"[firstbytes] kill after {killAfterBytes}: the record says bytes={bytes}, chunks carry {chunkBytes}");

        // What the person is owed is not "the record always has bytes" - a kill that lands before the client has
        // written anything has nothing to record, and starting from zero there is the truth. What is owed is that the
        // resume asks for exactly what the record says, never more and never less: the row must not claim bytes it
        // does not have, and must not throw away bytes it does.
        var second = await ProcessRunner.RunAsync($"run {url} --title movie.mp4 --out {outDir} --queue {queue} --timeout 120");
        Assert.True(second.ExitCode == 0, "the second run failed: " + second.StdOut + second.StdErr);
        var printed = Regex.Match(second.StdOut, @"resume-from (\d+)");
        Assert.True(printed.Success, "the second run said nothing about where it resumed:\n" + second.StdOut + second.StdErr);
        var resumedAt = printed.Success ? long.Parse(printed.Groups[1].Value) : -1;
        Console.WriteLine($"[firstbytes] kill after {killAfterBytes}: record says {bytes} (chunks {chunkBytes}), resume asked for {resumedAt}");
        Assert.True(bytes > 0, "the record carries no bytes for a transfer that had already written them");
        Assert.True(resumedAt == bytes,
            $"the record says {bytes} bytes and the resume asked for {resumedAt}: the row and the resume disagree");
        if (bytes > 0) Assert.True(chunkBytes > 0, "the record claims bytes but no chunk says where it stopped");
    }
}
