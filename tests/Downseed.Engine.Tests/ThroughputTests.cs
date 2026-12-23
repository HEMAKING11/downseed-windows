using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Text.RegularExpressions;
using Downseed.Engine;
using Xunit;

namespace Downseed.Engine.Tests;

/// <summary>
/// The two questions a person paying for bandwidth asks, answered with numbers from the wire rather than from the
/// row's own opinion of itself:
///
/// 1. Does a transfer that stops and comes back ask only for what is left? The server counts the bytes it actually
///    served, so a resume that quietly fetches the file again is visible as a total that is too big.
/// 2. How fast is it, how long does it take to get there, and how many connections come back after a restart? The
///    numbers are printed with a [perf] tag, because on a hosted runner a duration is a measurement and not a
///    promise; the assertions are the invariants that must hold whatever the machine is doing.
/// </summary>
public sealed class ThroughputTests
{
    [Fact]
    public async Task A_resumed_transfer_asks_the_server_only_for_what_is_left()
    {
        // 6 MB at 3 MB/s: long enough to stop in the middle, short enough to be a test rather than a download.
        var body = TestMedia.Mp4(mediaBytes: 6 * 1024 * 1024);
        await using var server = new FakeFileServer(body) { ThrottleBytesPerSecond = 3 * 1024 * 1024 };
        var folder = TestFolders.New("throughput-resume");
        var queue = Path.Combine(folder, "queue.json");

        string id;
        long held;
        await using (var first = new DownloadManager(new EngineSettings { Folder = folder, QueueFile = queue }, queue))
        {
            await first.StartAsync();
            var row = await first.AddAsync(new DownloadRequest { Url = server.UrlFor("film.mp4"), Title = "film.mp4", Folder = folder });
            id = row.Id;
            var running = await WaitFor(first, id, r => r.BytesDone >= 1 * 1024 * 1024 && r.State == DownloadState.Running, 90);
            await first.PauseAsync(id);
            var paused = await WaitFor(first, id, r => r.State == DownloadState.Paused, 30);
            held = paused.BytesDone > 0 ? paused.BytesDone : running.BytesDone;
            await first.ShutdownAsync();
        }
        Assert.True(held > 0, "nothing was downloaded before the stop, so this proves nothing");

        // What the server had already sent by the time the row stopped is not the measurement; the second phase is.
        long servedBefore = Interlocked.Read(ref server.ServedBytes);
        server.ResetPeak();
        int rangesBefore;
        lock (server.RangeHeaders) rangesBefore = server.RangeHeaders.Count;

        await using var second = new DownloadManager(new EngineSettings { Folder = folder, QueueFile = queue }, queue);
        await second.StartAsync();
        await WaitFor(second, id, r => r.State == DownloadState.Paused, 30);
        await second.ResumeAsync(id);
        var done = await WaitFor(second, id, r => r.State is DownloadState.Done or DownloadState.Failed, 180);

        Assert.Equal(DownloadState.Done, done.State);
        long servedSecond = Interlocked.Read(ref server.ServedBytes) - servedBefore;
        long remaining = body.Length - held;

        // The claim the person is paying for: the resumed run asks for the rest, not the file.
        Assert.True(servedSecond < body.Length,
            $"the resumed run served {servedSecond} bytes of a {body.Length}-byte file after {held} were already on the"
            + " disk: that is a restart from zero, not a continuation");
        Assert.True(servedSecond <= remaining + 512 * 1024,
            $"the resumed run served {servedSecond} bytes for the {remaining} it was missing after {held} were held"
            + $" (file {body.Length}); more than the remainder plus one block means bytes were fetched twice");

        // The connections came back: the server saw more than one request at once in the second phase.
        int ranges;
        lock (server.RangeHeaders) ranges = server.RangeHeaders.Count - rangesBefore;
        int peak = server.PeakActive;
        Console.WriteLine($"[perf] resume: file {body.Length}, held {held}, missing {remaining}, served on resume"
            + $" {servedSecond} ({100.0 * servedSecond / body.Length:0.0}% of the file), {ranges} range requests,"
            + $" peak connections {peak}");
        Assert.True(peak >= 2, $"only {peak} connection(s) were open at once after the resume: the plan did not come back");

        // The same proof, on the row this time: the number the window can show the person. A continued row carries
        // roughly what was missing; a restart from zero carries the whole file.
        Console.WriteLine($"[perf] resume (row): bytesFromServer {done.BytesFromServer}, bytesDone {done.BytesDone},"
            + $" file {body.Length}");
        Assert.True(done.BytesFromServer <= remaining + 512 * 1024,
            $"the row says it took {done.BytesFromServer} bytes off the network for a {remaining}-byte remainder");
        Assert.True(done.BytesFromServer >= remaining - 512 * 1024,
            $"the row says it took only {done.BytesFromServer} bytes off the network but {remaining} were missing");

        var landed = await File.ReadAllBytesAsync(done.FinalPath);
        Assert.Equal(body.Length, landed.Length);
        Assert.Equal(Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(body)),
                     Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(landed)));
    }

    [Fact]
    public async Task A_large_file_downloads_and_the_speed_is_measured()
    {
        // A gigabyte unless the machine is small: DOWNSEED_PERF_BYTES overrides it, so the same test can be run here
        // in seconds and on the runner at full size.
        long size = long.TryParse(Environment.GetEnvironmentVariable("DOWNSEED_PERF_BYTES"), out var asked) && asked > 0
            ? asked
            : 1024L * 1024 * 1024;
        await using var server = new RangeStreamingServer(size);
        var folder = TestFolders.New("throughput-large");
        var queue = Path.Combine(folder, "queue.json");
        await using var manager = new DownloadManager(new EngineSettings { Folder = folder, QueueFile = queue }, queue);

        // The engine's own split of the transfer into reading, writing and hashing, printed rather than guessed at.
        manager.Diagnostic += (_, d) =>
        {
            if (d.Event == "phases") Console.WriteLine($"[perf] phases: {d.Detail}");
        };
        await manager.StartAsync();
        var row = await manager.AddAsync(new DownloadRequest { Url = server.UrlFor("film.bin"), Title = "film.bin", Folder = folder });

        // Sampled here on a fixed cadence rather than from the row's change events: the engine reports when it has
        // something to say, and a rate divided by the gap between two reports is not a rate.
        var samples = new List<(double Seconds, long Bytes)>();
        var clock = Stopwatch.StartNew();
        using var sampling = new CancellationTokenSource();
        var sampler = Task.Run(async () =>
        {
            while (!sampling.IsCancellationRequested)
            {
                // The server's own count of body bytes, not the row's: the row recounts its progress in bursts, and a
                // rate taken across a burst is a number about the recount, not about the link.
                lock (samples) samples.Add((clock.Elapsed.TotalSeconds, Interlocked.Read(ref server.BodyBytesServed)));
                try { await Task.Delay(100, sampling.Token).ConfigureAwait(false); } catch (OperationCanceledException) { return; }
            }
        });
        var done = await WaitFor(manager, row.Id, r => r.State is DownloadState.Done or DownloadState.Failed, 600);
        clock.Stop();
        sampling.Cancel();
        try { await sampler.ConfigureAwait(false); } catch (OperationCanceledException) { }

        Assert.Equal(DownloadState.Done, done.State);
        Assert.Equal(size, new FileInfo(done.FinalPath).Length);

        // The ramp, measured so that it does not depend on how the samples happen to fall: the time the first tenth of
        // the file took, against the tenth of the total time a transfer already at speed would have needed. A transfer
        // that starts at full speed scores zero; one that spends a second climbing scores a second. A rate taken
        // between two samples is not used for this, because the row and the server both report in bursts.
        var curve = new List<(double Seconds, long Bytes)>();
        lock (samples) curve = samples.ToList();
        Assert.True(curve.Count > 2, "the transfer was too short to sample");
        double seconds = clock.Elapsed.TotalSeconds;
        long total = curve[^1].Bytes;
        // The last sample whose byte count moved, not the last sample taken: the sampler keeps running until the row
        // settles, so the samples after the last byte belong to the gate, not to the transfer. Reading the last
        // sample as the end of the transfer folded the readback into the rate and made the engine look slower than
        // it is - the same mistake as measuring the gate with a stopwatch that started before the download.
        double transferSeconds = curve.Last(p => p.Bytes == total).Seconds;
        double t10 = curve.First(p => p.Bytes >= total / 10).Seconds;
        double rampCost = t10 - transferSeconds / 10.0;

        Console.WriteLine($"[perf] large file: {total / (1024.0 * 1024):0} MiB served in {transferSeconds:0.00}s"
            + $" = {total / transferSeconds / (1024 * 1024):0.0} MiB/s, ramp: first 10% took {t10:0.00}s"
            + $" (cost {rampCost:0.00}s over a transfer already at speed), row settled at {seconds:0.00}s"
            + $" (verify+commit {seconds - transferSeconds:0.00}s), {server.Requests} requests,"
            + $" peak connections {server.PeakActive}, body bytes served {Interlocked.Read(ref server.BodyBytesServed)}"
            + $", integrity {done.Integrity}");

        // The invariants, whatever the machine's speed: it was segmented, the server sent the file and not more, and
        // the connections it used were more than one.
        // What must hold: the plan segmented the file (more than one range request), the engine never opened more
        // connections at once than the host cap allows, and the server sent the file and not a byte more. How many
        // connections it actually used is a measurement, not an assertion: on a warm loopback one connection can
        // saturate the link, and the policy is allowed to say so.
        Assert.True(server.Requests > 1, "the file was fetched on one connection: the plan did not segment it");
        // The ceiling is the engine's own maximum, not a number that was true before the policy could climb: with the
        // setting at 0 the policy chooses, and it is allowed to reach MaxConnectionsPerFile.
        Assert.True(server.PeakActive >= 1 && server.PeakActive <= 8,
            $"the engine had {server.PeakActive} connections open at once, outside 1..8");
        Assert.Equal(size, await ServedAsync(server, size).ConfigureAwait(false));

        // What hashing the file costs this machine, measured on the finished file in one pass. The engine hashes every
        // byte as it lands, so this is the floor that work can cost; it is printed next to the transfer time so the
        // two can be compared instead of guessed at. Deliberately after the assertions: it is a measurement, and a
        // measurement must never be the reason a behavioural check passes or fails.
        var hashClock = Stopwatch.StartNew();
        using (var fs = File.OpenRead(done.FinalPath))
        {
            using var sha = System.Security.Cryptography.SHA256.Create();
            sha.ComputeHash(fs);
        }
        hashClock.Stop();
        Console.WriteLine($"[perf] sha256 of the finished {size / (1024.0 * 1024):0} MiB: {hashClock.Elapsed.TotalSeconds:0.00}s"
            + $" = {size / hashClock.Elapsed.TotalSeconds / (1024 * 1024):0.0} MiB/s of hashing");
    }

    [Fact]
    public async Task A_raw_parallel_fetch_says_what_this_machine_can_do()
    {
        // The engine's number means nothing on its own: a hosted runner's disk is slow, and a loopback has no network
        // to be slow. This measures the same file the same way with nothing of ours in the path - four plain range
        // requests over HttpClient - twice: once read and thrown away (the wire and the server), once read and written
        // to disk at its offsets (the wire, the server and the disk). Whatever the engine scores against this is what
        // the engine costs; the rest is the machine. No assertion here is about speed: the checks are that the server
        // sent exactly the file and nothing more.
        long size = long.TryParse(Environment.GetEnvironmentVariable("DOWNSEED_PERF_BYTES"), out var asked) && asked > 0
            ? asked
            : 1024L * 1024 * 1024;
        await using var server = new RangeStreamingServer(size);
        using var http = new HttpClient(new SocketsHttpHandler { MaxConnectionsPerServer = 8 })
        {
            Timeout = TimeSpan.FromMinutes(5),
        };
        var url = server.UrlFor("film.bin");

        async Task FetchAsync(int quarter, Func<long, Stream, CancellationToken, Task> sink, CancellationToken ct)
        {
            long from = size * quarter / 4, to = size * (quarter + 1) / 4 - 1;
            using var req = new HttpRequestMessage(HttpMethod.Get, url);
            req.Headers.Range = new System.Net.Http.Headers.RangeHeaderValue(from, to);
            using var resp = await http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
            resp.EnsureSuccessStatusCode();
            await using var body = await resp.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
            await sink(from, body, ct).ConfigureAwait(false);
        }

        var wire = Stopwatch.StartNew();
        await Task.WhenAll(Enumerable.Range(0, 4).Select(q =>
            FetchAsync(q, (_, body, ct) => body.CopyToAsync(Stream.Null, ct), CancellationToken.None))).ConfigureAwait(false);
        wire.Stop();
        Console.WriteLine($"[perf] raw wire only: {size / (1024.0 * 1024):0} MiB in {wire.Elapsed.TotalSeconds:0.00}s"
            + $" = {size / wire.Elapsed.TotalSeconds / (1024 * 1024):0.0} MiB/s, {server.Requests} requests,"
            + $" peak connections {server.PeakActive}");

        var folder = TestFolders.New("throughput-raw");
        var path = Path.Combine(folder, "raw.bin");
        var disk = Stopwatch.StartNew();
        using (var part = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.ReadWrite, 0, false))
        {
            part.SetLength(size);
            await Task.WhenAll(Enumerable.Range(0, 4).Select(q => FetchAsync(q, async (from, body, ct) =>
            {
                var buffer = new byte[64 * 1024];
                long at = from;
                int n;
                while ((n = await body.ReadAsync(buffer, ct).ConfigureAwait(false)) > 0)
                {
                    await RandomAccess.WriteAsync(part.SafeFileHandle, buffer.AsMemory(0, n), at, ct).ConfigureAwait(false);
                    at += n;
                }
            }, CancellationToken.None))).ConfigureAwait(false);
        }
        disk.Stop();
        Console.WriteLine($"[perf] raw wire+disk: {size / (1024.0 * 1024):0} MiB in {disk.Elapsed.TotalSeconds:0.00}s"
            + $" = {size / disk.Elapsed.TotalSeconds / (1024 * 1024):0.0} MiB/s, {server.Requests} requests in total");

        // The server's own count is read after it has stopped writing, not at the instant the client's last read
        // returned: the final buffer is counted after the write that carries it, so reading the counter straight away
        // caught it one buffer short (2 GiB expected, 2 GiB - 64 KiB counted, run 51350046633). The check is the same
        // one - the server sent the file and not a byte more - and it still fails if bytes are really missing.
        Assert.Equal(2 * size, await ServedAsync(server, 2 * size).ConfigureAwait(false));
        Assert.Equal(size, new FileInfo(path).Length);
    }

    /// <summary>
    /// The bytes the server has written, once it has stopped writing: the counter moves after each write returns, so the
    /// last buffer of the last connection lands a moment after the client stops reading. Waits until the number is the
    /// one expected or it has stopped moving, then returns whatever it is - a real shortfall is still a shortfall.
    /// </summary>
    private static async Task<long> ServedAsync(RangeStreamingServer server, long expected)
    {
        var deadline = DateTime.UtcNow.AddSeconds(5);
        var last = Interlocked.Read(ref server.BodyBytesServed);
        while (DateTime.UtcNow < deadline)
        {
            if (last == expected) return last;
            await Task.Delay(50).ConfigureAwait(false);
            var now = Interlocked.Read(ref server.BodyBytesServed);
            if (now == last) return now;   // nothing more is coming
            last = now;
        }
        return last;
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
                                   + " reason=" + (last?.ReasonCode ?? "-") + " bytes=" + (last?.BytesDone ?? 0));
    }
}

/// <summary>
/// A server that serves a file of any size without holding it in memory: every byte is generated from its own offset,
/// so a gigabyte costs a megabyte of buffer and the number measured belongs to the transfer rather than to the test.
/// Ranges are answered properly, because the point is to measure the engine's own connection plan, not one socket.
/// </summary>
internal sealed class RangeStreamingServer : IAsyncDisposable
{
    private readonly HttpListener _listener = new();
    private readonly CancellationTokenSource _cts = new();
    private readonly Task? _loop;
    private readonly long _size;
    private static readonly byte[] Pattern = BuildPattern();
    private int _active;
    private int _peakActive;

    public RangeStreamingServer(long size)
    {
        _size = size;
        int port = FreePort();
        Prefix = "http://127.0.0.1:" + port + "/";
        _listener.Prefixes.Add(Prefix);
        _listener.Start();
        _loop = Task.Run(() => LoopAsync(_cts.Token));
    }

    public string Prefix { get; }
    public string UrlFor(string name) => Prefix + name;
    public long BodyBytesServed;
    /// <summary>
    /// Milliseconds to wait before each response's body, the way a real link's round trip does. A loopback has none,
    /// which is why extra connections buy nothing there and a person's setting looks pointless; with latency they
    /// cover it, and that is what a real download has.
    /// </summary>
    public int LatencyMs;
    public int Requests;
    /// <summary>Every range this server was asked for, in the order it answered them: what the engine's plan asked
    /// the wire for, so a test can say which offsets were requested rather than infer them from the result.</summary>
    public readonly List<(long Start, long End)> Ranges = new();
    public int PeakActive => Volatile.Read(ref _peakActive);

    /// <summary>
    /// The hash of the whole generated file, taken over the pattern instead of the file: the content is the pattern
    /// repeated, so this costs a few thousand hashes and no disk at all. A test that had to hold the file to know
    /// what it should contain would be a test of this machine's memory.
    /// </summary>
    public static string ExpectedSha256(long size)
    {
        using var hash = System.Security.Cryptography.IncrementalHash.CreateHash(System.Security.Cryptography.HashAlgorithmName.SHA256);
        long left = size;
        while (left > 0)
        {
            int n = (int)Math.Min(Pattern.Length, left);
            hash.AppendData(Pattern, 0, n);
            left -= n;
        }
        return Convert.ToHexString(hash.GetHashAndReset());
    }

    /// <summary>The bytes the generated file holds at an offset, without asking the server for them.</summary>
    public static byte ByteAt(long offset) => Pattern[offset % Pattern.Length];

    private static byte[] BuildPattern()
    {
        var pattern = new byte[1024 * 1024];
        for (int i = 0; i < pattern.Length; i++) pattern[i] = (byte)((i * 31 + 7) % 251);
        return pattern;
    }

    private static int FreePort()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        int port = ((IPEndPoint)listener.LocalEndpoint).Port;
        listener.Stop();
        return port;
    }

    private async Task LoopAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            HttpListenerContext context;
            try { context = await _listener.GetContextAsync().ConfigureAwait(false); }
            catch (Exception) { return; }
            _ = Task.Run(() => HandleAsync(context), CancellationToken.None);
        }
    }

    private async Task HandleAsync(HttpListenerContext context)
    {
        int active = Interlocked.Increment(ref _active);
        int peak;
        while (active > (peak = Volatile.Read(ref _peakActive))
               && Interlocked.CompareExchange(ref _peakActive, active, peak) != peak) { }
        try
        {
            var request = context.Request;
            var response = context.Response;
            Interlocked.Increment(ref Requests);
            var match = Regex.Match(request.Headers["Range"] ?? "", @"bytes=(\d+)-(\d*)");
            long start = 0;
            long end = _size - 1;
            if (match.Success)
            {
                start = long.Parse(match.Groups[1].Value);
                if (match.Groups[2].Value.Length > 0) end = Math.Min(long.Parse(match.Groups[2].Value), _size - 1);
                lock (Ranges) Ranges.Add((start, end));
                if (start == 0 && end == 0)
                {
                    // The probe: one byte, answered honestly. Declaring the whole file's length and then closing
                    // without writing it is a response that lies about its own length, and the engine is right to
                    // read that as a dead connection - the first version of this server did exactly that and the
                    // transfer spent two seconds waiting for a body that was never coming.
                    response.StatusCode = 206;
                    response.AddHeader("Content-Range", "bytes 0-0/" + _size);
                    response.AddHeader("Accept-Ranges", "bytes");
                    response.AddHeader("ETag", "\"stream-1\"");
                    response.ContentLength64 = 1;
                    response.OutputStream.WriteByte(Pattern[0]);
                    response.Close();
                    return;
                }
                response.StatusCode = 206;
                response.AddHeader("Content-Range", "bytes " + start + "-" + end + "/" + _size);
            }
            else
            {
                response.StatusCode = 200;
            }
            if (LatencyMs > 0) await Task.Delay(LatencyMs).ConfigureAwait(false);
            response.ContentLength64 = end - start + 1;
            response.AddHeader("Accept-Ranges", "bytes");
            response.AddHeader("ETag", "\"stream-1\"");
            response.ContentType = "application/octet-stream";

            const int block = 64 * 1024;
            long at = start;
            while (at <= end)
            {
                int n = (int)Math.Min(block, end - at + 1);
                int offset = (int)(at % Pattern.Length);
                if (offset + n > Pattern.Length) n = Pattern.Length - offset;
                await response.OutputStream.WriteAsync(Pattern.AsMemory(offset, n)).ConfigureAwait(false);
                Interlocked.Add(ref BodyBytesServed, n);
                at += n;
            }
            response.Close();
        }
        catch (Exception)
        {
            try { context.Response.Abort(); } catch { /* the client went away */ }
        }
        finally
        {
            Interlocked.Decrement(ref _active);
        }
    }

    public async ValueTask DisposeAsync()
    {
        _cts.Cancel();
        try { _listener.Stop(); } catch { }
        try { _listener.Close(); } catch { }
        if (_loop is not null)
        {
            try { await _loop.ConfigureAwait(false); } catch { }
        }
        _cts.Dispose();
    }
}
