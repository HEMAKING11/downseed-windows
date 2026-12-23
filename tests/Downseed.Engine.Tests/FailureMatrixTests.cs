using System.Security.Cryptography;
using Downseed.Engine;
using Xunit;

namespace Downseed.Engine.Tests;

/// <summary>
/// The failure matrix: every way a download is known to go wrong, each as an automated test, because he will
/// not be the one testing this. A test that only proves the happy path leaves the failures to him, which is
/// exactly what the brief rules out.
///
/// Two of these cannot be produced on a test machine at all - a full disk, and a write that fails underneath
/// the engine - so they use the engine's own fault seam (<see cref="DownloadManager.WriteFault"/>), which is
/// asked before every block of bytes is written and changes no decision the engine makes on its own.
/// </summary>
public sealed class FailureMatrixTests
{
    private static string NewFolder()
    {
        var dir = TestFolders.New("mx");
        Directory.CreateDirectory(dir);
        return dir;
    }

    private static async Task<DownloadRow> WaitFor(DownloadManager manager, string id, Func<DownloadRow, bool> match, int seconds = 30)
    {
        var deadline = DateTime.UtcNow.AddSeconds(seconds);
        DownloadRow? last = null;
        while (DateTime.UtcNow < deadline)
        {
            last = manager.Get(id);
            if (last is not null && match(last)) return last;
            await Task.Delay(50);
        }
        throw new TimeoutException("the row never reached the expected state: " + (last?.State.ToString() ?? "missing")
            + " " + (last?.StatusKey ?? "") + " " + (last?.ReasonCode ?? ""));
    }

    private static string Sha(byte[] bytes) => Convert.ToHexString(SHA256.HashData(bytes));

    /// <summary>The files a person would find in the folder: not the engine's own part, queue or profile.</summary>
    private static string[] MediaFiles(string folder) =>
        // Everything the engine may legitimately have in the folder is not a media file: the part it is writing,
        // the queue file, and the queue's own temp file while a save is in flight.
        //
        // The .tmp exclusion is here because the queue's temp file is named queue.json.PID.tmp - it does not end
        // in .json, so it was counted as a stray media file, and on Windows a save that failed (or was still
        // running when the test looked) left it behind. QueueStore now deletes its temp file in a finally, which
        // is the actual fix; this exclusion is the belt to that braces, and the reason it is needed is written
        // down here so nobody has to rediscover it.
        // A media file is a file with a media extension, using the engine's own list. The blocklist this replaces
        // counted the queue's own backup file as a stray media file, so the test failed on a folder holding nothing
        // but the engine's records and read as if a download had been left behind.
        Directory.GetFiles(folder).Where(FileNames.HasMediaExtension).ToArray();

    // ---- 1. a disk that fills in the middle of a download -------------------------------------------
    [Fact]
    public async Task DiskFull_MidDownload_StopsWithTheFolderNamedAndEveryByteKept()
    {
        var body = TestMedia.Mp4(mediaBytes: 2 * 1024 * 1024);
        await using var server = new FakeFileServer(body) { ThrottleBytesPerSecond = 400 * 1024 };
        var folder = NewFolder();
        var queue = Path.Combine(folder, "queue.json");
        await using var manager = new DownloadManager(new EngineSettings { Folder = folder, QueueFile = queue }, queue);

        long written = 0;
        manager.WriteFault = _ =>
        {
            // the disk fills after the first half megabyte, exactly as a real one does
            if (Interlocked.Add(ref written, 32 * 1024) < 512 * 1024) return null;
            var full = new IOException("No space left on device") { HResult = 28 };
            return full;
        };
        await manager.StartAsync();

        var row = await manager.AddAsync(new DownloadRequest { Url = server.UrlFor("big.mp4"), Title = "big.mp4", Folder = folder });
        var stopped = await WaitFor(manager, row.Id, r => r.State is DownloadState.Paused or DownloadState.Failed, 60);

        Assert.Equal("no_space", stopped.ReasonCode);
        Assert.Contains("مساحة", stopped.ReasonArabic);
        Assert.True(stopped.BytesDone > 0, "the bytes already written were thrown away");
        var part = Directory.GetFiles(folder, "*.part").Single();
        Assert.True(new FileInfo(part).Length > 0);
        Assert.Empty(MediaFiles(folder));
        Assert.NotEqual(DownloadState.Done, stopped.State);
    }

    // ---- 2. a server that refuses Range -------------------------------------------------------------
    [Fact]
    public async Task ServerRefusingRange_DownloadsInOneConnectionAndFinishes()
    {
        var body = TestMedia.Mp4(mediaBytes: 512 * 1024);
        await using var server = new FakeFileServer(body) { SupportRanges = false };
        var folder = NewFolder();
        var queue = Path.Combine(folder, "queue.json");
        await using var manager = new DownloadManager(new EngineSettings { Folder = folder, QueueFile = queue }, queue);
        await manager.StartAsync();

        var row = await manager.AddAsync(new DownloadRequest { Url = server.UrlFor("norange.mp4"), Title = "norange.mp4", Folder = folder });
        var done = await WaitFor(manager, row.Id, r => r.State is DownloadState.Done or DownloadState.Failed, 60);

        Assert.Equal(DownloadState.Done, done.State);
        Assert.Equal(0, server.RangeRequests);
        Assert.Equal(Sha(body), Sha(await File.ReadAllBytesAsync(done.FinalPath)));
    }

    // ---- 3. the link expires while the download is running ------------------------------------------
    [Fact]
    public async Task LinkExpiringMidDownload_IsReissuedFromThePageAndTheFileFinishes()
    {
        var body = TestMedia.Mp4(mediaBytes: 12 * 1024 * 1024);
        await using var server = new FakeFileServer(body);
        int oldRequests = 0;
        server.Intercept = (req, res) =>
        {
            if (!req.Url!.AbsolutePath.EndsWith("old.mp4", StringComparison.Ordinal)) return false;
            if (Interlocked.Increment(ref oldRequests) <= 1) return false;   // the first range is served
            res.StatusCode = 403;                                            // then the link has expired
            res.ContentLength64 = 0;
            res.Close();
            return true;
        };
        var resolver = new ScriptedResolver(server.UrlFor("fresh.mp4"));
        var folder = NewFolder();
        var queue = Path.Combine(folder, "queue.json");
        await using var manager = new DownloadManager(new EngineSettings { Folder = folder, QueueFile = queue }, queue);
        manager.SetLinkResolver(resolver);
        await manager.StartAsync();

        var row = await manager.AddAsync(new DownloadRequest
        {
            Url = server.UrlFor("old.mp4"),
            PageUrl = server.UrlFor("page/film"),
            Title = "film.mp4",
            Folder = folder,
        });
        var done = await WaitFor(manager, row.Id, r => r.State is DownloadState.Done or DownloadState.Failed or DownloadState.Paused, 90);

        Assert.Equal(DownloadState.Done, done.State);
        Assert.True(resolver.Calls >= 1, "the expired link was never re-issued through the page");
        Assert.Equal(Sha(body), Sha(await File.ReadAllBytesAsync(done.FinalPath)));
    }

    // ---- 4. the connection drops at 99% --------------------------------------------------------------
    [Fact]
    public async Task ConnectionDroppingJustBeforeTheLastByte_ResumesAndFinishes()
    {
        var body = TestMedia.Mp4(mediaBytes: 6 * 1024 * 1024);
        await using var server = new FakeFileServer(body);
        int dropped = 0;
        server.Intercept = (req, res) =>
        {
            if (req.Headers["Range"] is null) return false;                   // the probe is answered normally
            var range = req.Headers["Range"]!.Replace("bytes=", "");
            long start = long.Parse(range.Split('-')[0]);
            long end = long.Parse(range.Split('-')[1]);
            // The request that carries the file's last byte is the one that dies: the failure happens when
            // everything but a sliver is on the disk, which is the shape that used to cost a whole re-download.
            if (end != body.Length - 1) return false;
            if (Interlocked.Exchange(ref dropped, 1) == 1) return false;      // drop once, then let it through
            res.StatusCode = 206;
            res.AddHeader("ETag", server.Etag);
            res.AddHeader("Content-Range", $"bytes {start}-{end}/{body.Length}");
            res.ContentLength64 = end - start + 1;
            res.OutputStream.Write(body, (int)start, 4096);                   // a little, then the line dies
            res.OutputStream.Flush();
            res.Abort();
            return true;
        };

        var folder = NewFolder();
        var queue = Path.Combine(folder, "queue.json");
        await using var manager = new DownloadManager(new EngineSettings { Folder = folder, QueueFile = queue }, queue);
        await manager.StartAsync();

        var row = await manager.AddAsync(new DownloadRequest { Url = server.UrlFor("drop.mp4"), Title = "drop.mp4", Folder = folder });
        var done = await WaitFor(manager, row.Id, r => r.State is DownloadState.Done or DownloadState.Failed, 90);

        Assert.Equal(DownloadState.Done, done.State);
        Assert.Equal(1, dropped);
        // It continued from the bytes it had: the second pass did not ask for the whole file again.
        Assert.True(Interlocked.Read(ref server.ServedBytes) < body.Length * 1.5,
            "the drop cost a whole second copy of the file");
        Assert.Equal(Sha(body), Sha(await File.ReadAllBytesAsync(done.FinalPath)));
    }

    // ---- 5. a server that lies about Content-Length --------------------------------------------------
    [Fact]
    public async Task ServerLyingAboutContentLength_IsNeverReportedAsDone()
    {
        var body = TestMedia.Mp4(mediaBytes: 2 * 1024 * 1024);
        await using var server = new FakeFileServer(body);
        server.Intercept = (req, res) =>
        {
            if (req.Headers["Range"] is null) return false;
            // It promises the whole part and sends 60% of it, then closes: the length is a lie.
            var range = req.Headers["Range"]!.Replace("bytes=", "");
            long start = long.Parse(range.Split('-')[0]);
            long end = long.Parse(range.Split('-')[1]);
            long length = end - start + 1;
            res.StatusCode = 206;
            res.AddHeader("ETag", server.Etag);
            res.AddHeader("Content-Range", $"bytes {start}-{end}/{body.Length}");
            res.ContentLength64 = length;
            int send = (int)(length * 0.6);
            res.OutputStream.Write(body, (int)start, send);
            res.OutputStream.Flush();
            res.Abort();
            return true;
        };

        var folder = NewFolder();
        var queue = Path.Combine(folder, "queue.json");
        await using var manager = new DownloadManager(new EngineSettings { Folder = folder, QueueFile = queue }, queue);
        await manager.StartAsync();

        var row = await manager.AddAsync(new DownloadRequest { Url = server.UrlFor("liar.mp4"), Title = "liar.mp4", Folder = folder });
        var stopped = await WaitFor(manager, row.Id, r => r.State is DownloadState.Retrying or DownloadState.Paused or DownloadState.Failed or DownloadState.Done, 90);

        // The guarantee is not "the row never finishes": a server that answers a range with the whole file is
        // evidence enough to start over, and starting over can legitimately finish. The guarantee is that a
        // short file is never published as done. So a done row has to be the whole file, byte for byte, and
        // anything else has to be a stop with a reason in Arabic and nothing under the real name.
        if (stopped.State == DownloadState.Done)
        {
            var landed = await File.ReadAllBytesAsync(stopped.FinalPath);
            Assert.Equal(body.Length, landed.Length);
            Assert.Equal(Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(body)),
                         Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(landed)));
        }
        else
        {
            Assert.False(string.IsNullOrEmpty(stopped.ReasonCode));
            Assert.False(string.IsNullOrEmpty(stopped.ReasonArabic));
            Assert.Empty(MediaFiles(folder));
        }
    }

    // ---- 6. bytes corrupted in the middle of the stream ----------------------------------------------
    [Fact]
    public async Task CorruptBytesMidStream_AreRejectedWithANamedCause()
    {
        // A file whose mdat box header is overwritten with an impossible size: the container walk sees a box
        // that runs past the end, which is positive evidence, not a guess.
        var body = TestMedia.Mp4(mediaBytes: 512 * 1024);
        int mdatAt = -1;
        for (int i = 0; i + 4 < body.Length; i++)
            if (body[i + 4] == 'm' && body[i + 5] == 'd' && body[i + 6] == 'a' && body[i + 7] == 't') { mdatAt = i; break; }
        Assert.True(mdatAt > 0);
        body[mdatAt] = 0x7F;   // a size no file could have

        await using var server = new FakeFileServer(body);
        var folder = NewFolder();
        var queue = Path.Combine(folder, "queue.json");
        await using var manager = new DownloadManager(new EngineSettings { Folder = folder, QueueFile = queue }, queue);
        await manager.StartAsync();

        var row = await manager.AddAsync(new DownloadRequest { Url = server.UrlFor("corrupt.mp4"), Title = "corrupt.mp4", Folder = folder });
        var stopped = await WaitFor(manager, row.Id, r => r.State is DownloadState.Paused or DownloadState.Failed, 60);

        Assert.Equal(DownloadState.Paused, stopped.State);
        Assert.Equal("bad_copy_kept", stopped.ReasonCode);
        // The row no longer carries the cause: the approved copy says the bytes are kept and that a retry continues
        // from the same place, and the cause goes to the log with the job id. What this test still owes is that the
        // row says the right thing and does not leak a brace or a path into the sentence.
        // The row says the approved sentence, filled: comparing against the catalogue template would pass on a row
        // that printed {why} at a person, which is the one thing this assertion is here to stop.
        Assert.Equal("bad_copy_kept", stopped.ReasonCode);
        Assert.Contains("غير سليم", stopped.ReasonArabic);
        Assert.DoesNotContain("{", stopped.ReasonArabic);
        Assert.Equal(body.Length, stopped.BytesDone);          // the bytes are still there
        Assert.NotEqual(DownloadState.Done, stopped.State);
    }

    // ---- 7. forty downloads at once ------------------------------------------------------------------
    [Fact]
    public async Task FortyDownloadsAtOnce_AllLandCorrectlyUnderThePerHostCap()
    {
        var body = TestMedia.Mp4(mediaBytes: 64 * 1024);
        int inFlight = 0, peak = 0;
        await using var server = new FakeFileServer(body);
        server.Intercept = (req, res) =>
        {
            int now = Interlocked.Increment(ref inFlight);
            int seen;
            while ((seen = peak) < now && Interlocked.CompareExchange(ref peak, now, seen) != seen) { }
            _ = Task.Run(async () => { await Task.Delay(120); Interlocked.Decrement(ref inFlight); });
            return false;
        };

        var folder = NewFolder();
        var queue = Path.Combine(folder, "queue.json");
        await using var manager = new DownloadManager(
            new EngineSettings { Folder = folder, QueueFile = queue, FilesAtOnce = 3 }, queue);
        await manager.StartAsync();

        var ids = new List<string>();
        for (int i = 0; i < 40; i++)
        {
            var row = await manager.AddAsync(new DownloadRequest
            {
                Url = server.UrlFor("f" + i + ".mp4"),
                Title = "film-" + i + ".mp4",
                Folder = folder,
            });
            ids.Add(row.Id);
        }

        var deadline = DateTime.UtcNow.AddSeconds(120);
        while (DateTime.UtcNow < deadline && manager.Rows.Any(r => r.State is not (DownloadState.Done or DownloadState.Failed)))
            await Task.Delay(100);

        var rows = manager.Rows;
        Assert.Equal(40, rows.Count);
        Assert.All(rows, r => Assert.Equal(DownloadState.Done, r.State));
        foreach (var r in rows)
            Assert.Equal(Sha(body), Sha(await File.ReadAllBytesAsync(r.FinalPath)));
        // What the engine actually promises. ConnPolicy.Max is a ceiling on ONE file's connections, not on the host:
        // three files at once may each use up to four, so twelve requests on one host is the design, not a leak. The
        // assertion used to compare the host-wide peak against the per-file ceiling of eight, which passed on a
        // one-core box - where the policy never ramps all three files at once - and reddened on the runner, where it
        // does. The bound here is the configured concurrency times the per-file ceiling, which is what must hold
        // whatever the machine does.
        int hostCeiling = 3 * ConnPolicy.Max;
        Assert.True(peak <= hostCeiling,
            $"{peak} requests were open on one host at once; three files at once, each up to {ConnPolicy.Max}"
            + $" connections, is {hostCeiling}");
    }

    // ---- the row proves what it checked before it says done ------------------------------------------
    [Fact]
    public async Task ADoneRow_SaysWhichChecksProvedTheFile()
    {
        var body = TestMedia.Mp4(mediaBytes: 512 * 1024);
        await using var server = new FakeFileServer(body);
        var folder = NewFolder();
        var queue = Path.Combine(folder, "queue.json");
        await using var manager = new DownloadManager(new EngineSettings { Folder = folder, QueueFile = queue }, queue);
        await manager.StartAsync();

        var row = await manager.AddAsync(new DownloadRequest { Url = server.UrlFor("proof.mp4"), Title = "proof.mp4", Folder = folder });
        var done = await WaitFor(manager, row.Id, r => r.State is DownloadState.Done or DownloadState.Failed, 60);

        Assert.Equal(DownloadState.Done, done.State);
        Assert.Contains("size", done.Verified);
        Assert.Contains("structure", done.Verified);
        Assert.Contains("readback", done.Verified);          // two connections: the assembly is checked too
        Assert.Equal("structure_and_checksum_ok", done.Integrity);
        Assert.Equal("", done.ReasonCode);
    }

    // ---- the host is measured, not assumed ----------------------------------------------------------
    [Fact]
    public async Task TheHostsCapabilities_AreMeasuredAndRemembered()
    {
        var body = TestMedia.Mp4(mediaBytes: 256 * 1024);
        await using var server = new FakeFileServer(body) { SupportRanges = false };
        var folder = NewFolder();
        var queue = Path.Combine(folder, "queue.json");
        var hostsFile = Path.Combine(folder, "hosts.json");
        var settings = new EngineSettings { Folder = folder, QueueFile = queue };

        await using (var manager = new DownloadManager(settings, queue, new HostProfiles(hostsFile)))
        {
            await manager.StartAsync();
            var row = await manager.AddAsync(new DownloadRequest { Url = server.UrlFor("a.mp4"), Title = "a.mp4", Folder = folder });
            await WaitFor(manager, row.Id, r => r.State is DownloadState.Done or DownloadState.Failed, 60);
        }

        // A second engine, a second run: the host that refused Range is known now, and is asked for one
        // connection instead of four.
        var profiles = new HostProfiles(hostsFile);
        var host = new Uri(server.UrlFor("a.mp4")).Host;
        Assert.False(profiles.Ranged(host));
        Assert.Equal(1, profiles.PreferredConnections(host, ConnPolicy.Max));
    }
}
