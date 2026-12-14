using System.Diagnostics;
using Downseed.Engine;
using Xunit;

namespace Downseed.Engine.Tests;

/// <summary>
/// A file bigger than 4 GiB. Every offset, length and count on the way to the disk is a 64-bit number in the plan,
/// and a single 32-bit hop anywhere - a cast, an int parameter, a byte counter declared as int - turns the file
/// into a file that is quietly wrong past the 4 GiB mark or fails outright. Nothing on this machine's normal test
/// sizes reaches that, so this one does it for real: the whole file goes to the disk and is read back.
/// </summary>
public sealed class LargeFileTests
{
    // Past uint.MaxValue (4,294,967,295) by 64 MiB, so every offset in the last stretch has to be 64-bit.
    private static readonly long Size = 4L * 1024 * 1024 * 1024 + 64L * 1024 * 1024;

    [Fact]
    public async Task A_file_past_four_gigabytes_lands_whole_and_its_last_byte_is_the_files_own()
    {
        await using var server = new RangeStreamingServer(Size);
        var folder = TestFolders.New("large-file");
        var queue = Path.Combine(folder, "queue.json");
        await using var manager = new DownloadManager(new EngineSettings { Folder = folder, QueueFile = queue }, queue);
        await manager.StartAsync();

        var clock = Stopwatch.StartNew();
        var row = await manager.AddAsync(new DownloadRequest { Url = server.UrlFor("film.bin"), Title = "film.bin", Folder = folder });
        var done = await WaitFor(manager, row.Id, r => r.State is DownloadState.Done or DownloadState.Failed or DownloadState.Paused, 900);
        clock.Stop();

        try
        {
            Assert.Equal(DownloadState.Done, done.State);

            // 1. The file on the disk is the whole file: not 4 GiB and a remainder lost to a 32-bit length.
            var info = new FileInfo(done.FinalPath);
            Assert.Equal(Size, info.Length);
            Assert.Equal(Size, Interlocked.Read(ref server.BodyBytesServed));

            // 2. The plan asked the wire for the end of the file, and for a part that starts past 4 GiB. A plan that
            //    wrapped at 32 bits would ask for offsets that are small again, and the server would answer them.
            List<(long Start, long End)> ranges;
            lock (server.Ranges) ranges = server.Ranges.ToList();
            Assert.True(ranges.Count > 1, "the file was fetched on one connection: the plan did not segment it");
            Assert.Contains(ranges, r => r.Start > uint.MaxValue);
            Assert.Equal(Size - 1, ranges.Max(r => r.End));

            // 3. The bytes themselves, at the offsets a 32-bit truncation would have put somewhere else.
            await using (var fs = new FileStream(done.FinalPath, FileMode.Open, FileAccess.Read, FileShare.Read, 64 * 1024))
            {
                foreach (long at in new[] { 0L, 1L << 32, (1L << 32) + 12_345, Size - 4096, Size - 1 })
                {
                    fs.Position = at;
                    var b = new byte[1];
                    Assert.Equal(1, fs.Read(b, 0, 1));
                    Assert.True(b[0] == RangeStreamingServer.ByteAt(at),
                        $"the byte at offset {at} is not the file's byte: the download put it somewhere else");
                }
            }

            // 4. And the whole file, hashed from the disk against the hash of what the server's pattern says it
            //    should be. The expected hash is taken over the pattern, so knowing the answer costs no memory.
            string onDisk = await Sha256OfFileAsync(done.FinalPath);
            string expected = RangeStreamingServer.ExpectedSha256(Size);
            Assert.Equal(expected, onDisk);

            Console.WriteLine($"[perf] 4 GiB: {Size} bytes in {clock.Elapsed.TotalSeconds:0.0}s"
                + $" = {Size / clock.Elapsed.TotalSeconds / (1024 * 1024):0.0} MiB/s, {ranges.Count} ranges,"
                + $" {server.Requests} requests, peak connections {server.PeakActive},"
                + $" bytes served {Interlocked.Read(ref server.BodyBytesServed)}, row says {done.BytesFromServer}");
        }
        finally
        {
            // The file is 4 GiB and a runner has one disk: it goes as soon as the numbers are read.
            try { File.Delete(done.FinalPath); } catch (IOException) { }
        }
    }

    private static async Task<string> Sha256OfFileAsync(string path)
    {
        using var hash = System.Security.Cryptography.IncrementalHash.CreateHash(System.Security.Cryptography.HashAlgorithmName.SHA256);
        await using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 20, FileOptions.SequentialScan);
        var buffer = new byte[1 << 20];
        int n;
        while ((n = await fs.ReadAsync(buffer)) > 0) hash.AppendData(buffer, 0, n);
        return Convert.ToHexString(hash.GetHashAndReset());
    }

    private static async Task<DownloadRow> WaitFor(DownloadManager manager, string id, Func<DownloadRow, bool> match, int seconds)
    {
        var deadline = DateTime.UtcNow.AddSeconds(seconds);
        DownloadRow? last = null;
        while (DateTime.UtcNow < deadline)
        {
            last = manager.Get(id);
            if (last is not null && match(last)) return last;
            await Task.Delay(100);
        }
        throw new TimeoutException("the row never reached the expected state: " + (last?.StatusKey ?? "missing")
                                   + " reason=" + (last?.ReasonCode ?? "-") + " bytes=" + (last?.BytesDone ?? 0));
    }
}
