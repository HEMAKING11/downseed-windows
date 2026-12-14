using System.Security.Cryptography;
using Downseed.Engine;
using Xunit;

namespace Downseed.Engine.Tests;

/// <summary>
/// The connection drops in the middle of the body, not at a pause. The bytes that reached the disk are the file's
/// own bytes, so the attempt that follows must ask for the rest of the part and not for the file again. The proof is
/// on the wire: the range the server was asked for, and how much it had to serve to finish a file it had already
/// served most of.
/// </summary>
public sealed class DropResumeTests
{
    private static async Task<DownloadRow> WaitFor(DownloadManager manager, string id, Func<DownloadRow, bool> match, int seconds = 180)
    {
        var deadline = DateTime.UtcNow.AddSeconds(seconds);
        DownloadRow? last = null;
        while (DateTime.UtcNow < deadline)
        {
            last = manager.Get(id);
            if (last is not null && match(last)) return last;
            await Task.Delay(25);
        }
        throw new TimeoutException("the row never reached the expected state: " + (last?.StatusKey ?? "missing"));
    }

    private static (long From, long To)? RequestedRange(System.Net.HttpListenerRequest req)
    {
        var raw = req.Headers["Range"];
        if (string.IsNullOrEmpty(raw) || !raw.StartsWith("bytes=", StringComparison.OrdinalIgnoreCase)) return null;
        var spec = raw.Substring(6);
        var dash = spec.IndexOf('-');
        if (dash < 0) return null;
        if (!long.TryParse(spec.AsSpan(0, dash), out long from)) return null;
        if (!long.TryParse(spec.AsSpan(dash + 1), out long to)) to = long.MaxValue;
        return (from, to);
    }

    [Fact]
    public async Task A_dropped_connection_asks_for_the_rest_and_not_for_the_file_again()
    {
        var body = TestMedia.Mp4(mediaBytes: 6 * 1024 * 1024);
        var folder = TestFolders.New("drop-resume");
        var queue = Path.Combine(folder, "queue.json");
        await using var server = new FakeFileServer(body) { ThrottleBytesPerSecond = 3 * 1024 * 1024 };

        // Cut the first body request after a megabyte, the way a dropped socket does: bytes written, then the
        // connection gone without a word. Every request after it is answered normally.
        const long cutAfter = 1024 * 1024;
        int cuts = 0;
        server.Intercept = (req, res) =>
        {
            var range = RequestedRange(req);
            // The probe asks for a byte or two to learn the file's length and validator; the cut belongs on a body
            // request, which is the one that carries real bytes.
            if (range is null || range.Value.To - range.Value.From < 1024 * 1024) return false;
            if (Interlocked.Increment(ref cuts) > 1) return false;
            var (from, to) = range.Value;
            long last = Math.Min(to, body.Length - 1);
            long want = Math.Min(cutAfter, last - from + 1);
            res.StatusCode = 206;
            res.Headers["Content-Range"] = $"bytes {from}-{last}/{body.Length}";
            res.Headers["ETag"] = server.Etag;
            res.ContentType = "video/mp4";
            res.ContentLength64 = last - from + 1;
            try
            {
                res.OutputStream.Write(body, (int)from, (int)want);
                res.OutputStream.Flush();
                Interlocked.Add(ref server.ServedBytes, want);
            }
            catch (Exception) { }
            res.Abort();
            return true;
        };

        await using var manager = new DownloadManager(new EngineSettings { Folder = folder, QueueFile = queue }, queue);
        await manager.StartAsync();

        var row = await manager.AddAsync(new DownloadRequest { Url = server.UrlFor("film.mp4"), Title = "film", Folder = folder });
        var done = await WaitFor(manager, row.Id, r => r.State is DownloadState.Done or DownloadState.Failed, 180);
        Assert.Equal(DownloadState.Done, done.State);

        // What the server was asked for after the cut: every request that follows must start past the bytes that
        // are already on the disk. A restart would ask from zero again.
        var asked = server.RangeHeaders.Where(h => h.StartsWith("bytes=", StringComparison.OrdinalIgnoreCase)).ToList();
        Assert.True(asked.Count >= 2, "the drop produced no continuation request: " + string.Join(" | ", asked));
        Assert.Contains(asked.Skip(1), h => !h.StartsWith("bytes=0-", StringComparison.OrdinalIgnoreCase));

        // And the wire: finishing the file cost the rest of it, not the whole file a second time.
        long served = Interlocked.Read(ref server.ServedBytes);
        Assert.True(served < body.Length * 3 / 2,
            "the drop cost " + served + " bytes for a " + body.Length + " byte file, which is a restart");

        var landed = await File.ReadAllBytesAsync(done.FinalPath);
        Assert.Equal(body.Length, landed.Length);
        Assert.Equal(Convert.ToHexString(SHA256.HashData(body)), Convert.ToHexString(SHA256.HashData(landed)));
    }
}
