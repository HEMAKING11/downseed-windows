using System.Text.Json;
using System.Text.RegularExpressions;
using Downseed.Engine;
using Xunit;

namespace Downseed.Engine.Tests;

/// <summary>
/// A kill in the first moment of a transfer must not cost the transfer. The record used to be written at start with
/// zero bytes and updated only on the tick, so a kill inside that quarter of a second left a record that said nothing
/// had been fetched - and the row came back at zero, which is the one thing the person forbade: a partly downloaded
/// file that fails must continue from where it stopped.
///
/// The second thing this pins down is the record's own honesty. It is built while the transfer runs, so its byte
/// count and its chunk positions used to be read at two different instants: the record could say 164,088 bytes while
/// its chunks vouched for 196,856, and a restart trusts the chunks - a resume past the bytes the record promised.
/// </summary>
public sealed class FirstBytesTests
{
    /// <summary>The byte count the queue file currently claims, or 0 while it says nothing or cannot be read.</summary>
    private static long RecordedBytes(string queuePath)
    {
        try
        {
            using var doc = JsonDocument.Parse(File.ReadAllBytes(queuePath));
            var jobs = doc.RootElement.GetProperty("jobs");
            if (jobs.GetArrayLength() == 0) return 0;
            return jobs[0].TryGetProperty("bytes", out var b) ? b.GetInt64() : 0;
        }
        catch (Exception)
        {
            return 0;   // the file is being replaced right now
        }
    }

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
            // The kill lands once the RECORD says the transfer has bytes, not once the server has served them: the
            // server's counter runs ahead of the client by whatever the socket is holding, so a kill on that number
            // can land before the client has written anything - and a record with nothing in it is then the truth,
            // not a defect. This waits for the fact, then kills at once.
            var deadline = DateTime.UtcNow.AddSeconds(90);
            var started = DateTime.UtcNow;
            var claimed = 0L;
            long seenRecorded = 0;
            long seenServed = 0;
            while (DateTime.UtcNow < deadline)
            {
                seenServed = Interlocked.Read(ref server.ServedBytes);
                seenRecorded = RecordedBytes(queue);
                if (seenServed > killAfterBytes && seenRecorded > 0)
                {
                    claimed = seenRecorded;
                    break;
                }
                if (first.HasExited) break;
                await Task.Delay(20);
            }
            Assert.False(first.HasExited, "the download finished before the kill landed");
            // The numbers that were seen, in the failure itself: run 51100101209 failed this at 150000 bytes in 693 ms
            // with the message below and nothing else, and a failure that carries only its verdict cannot be diagnosed
            // from a log - it cost a whole cycle to learn nothing.
            Assert.True(claimed > 0,
                $"the record never showed a byte before the kill point, so nothing was measured: served={seenServed}"
                + $" recorded={seenRecorded} after {(DateTime.UtcNow - started).TotalMilliseconds:0} ms");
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

        // What the person is owed is that the resume asks for exactly what the record says: the row must not claim
        // bytes it does not have, and must not throw away bytes it does.
        var second = await ProcessRunner.RunAsync($"run {url} --title movie.mp4 --out {outDir} --queue {queue} --timeout 120");
        Assert.True(second.ExitCode == 0, "the second run failed: " + second.StdOut + second.StdErr);
        var printed = Regex.Match(second.StdOut, @"resume-from (\d+)");
        var resumedAt = printed.Success ? long.Parse(printed.Groups[1].Value) : -1;
        Console.WriteLine($"[firstbytes] kill after {killAfterBytes}: record says {bytes} (chunks {chunkBytes}), resume asked for {resumedAt}");

        Assert.True(bytes > 0, "the record carries no bytes for a transfer that had already written them");
        Assert.True(chunkBytes > 0, "the record claims bytes but no chunk says where it stopped");
        Assert.True(resumedAt == bytes,
            $"the record says {bytes} bytes and the resume asked for {resumedAt}: the row and the resume disagree");
    }
}
