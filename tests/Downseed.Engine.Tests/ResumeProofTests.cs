using System.Net;
using System.Net.Sockets;
using System.Text.RegularExpressions;
using Downseed.Engine;
using Xunit;

namespace Downseed.Engine.Tests;

/// <summary>
/// The resume proof, on the wire, in one run: the bytes are cut off part way through, and the request that follows
/// must start at the byte the engine says it has, with the whole run serving no more than the file.
///
/// This exists because a total of "file size plus a partial" also fits a restart from zero, and that arithmetic
/// was once read as proof. The three numbers have to come from the same run, and one of them has to be read off the
/// disk rather than off the row.
/// </summary>
public sealed class ResumeProofTests
{
    [Fact]
    public async Task A_cut_download_continues_from_the_byte_it_reached_and_the_wire_proves_it()
    {
        var body = TestMedia.Mp4(mediaBytes: 256 * 1024);
        const int cutAfter = 64 * 1024;
        var folder = TestFolders.New("resume");
        var queue = Path.Combine(folder, "queue.json");
        await using var server = new CuttingServer(body, cutAfter: cutAfter) { QueuePath = queue };
        await using var manager = new DownloadManager(new EngineSettings { Folder = folder, QueueFile = queue }, queue);
        using var warp = new Warp(manager, secondsPerStep: 1.5);
        await manager.StartAsync();

        var row = await manager.AddAsync(new DownloadRequest { Url = server.UrlFor("film.mp4"), Title = "film", Folder = folder });
        var part = row.PartPath;
        Assert.True(part.Length > 0, "the row never named a part file");
        Assert.StartsWith(folder, part, StringComparison.OrdinalIgnoreCase);

        var done = await WaitFor(manager, row.Id, r => r.State is DownloadState.Done or DownloadState.Failed, 90);
        Assert.True(server.CutHappened, "the server never got to cut a body");
        Assert.Equal(DownloadState.Done, done.State);

        // (1) What was on the disk while it ran, read from the file itself. It is preallocated to the whole length,
        // so its size is NOT how far the transfer got - which is exactly what made the old arithmetic look like
        // proof when it was not.
        Assert.Equal(body.Length, server.LengthOnDiskAtCut);

        // (2) The request that followed the cut asks to start at the byte the server actually delivered before it
        // cut, not at zero.
        Assert.Single(server.AfterCut);
        Assert.Equal(cutAfter, server.AfterCut[0].Start);

        // (3) The whole run's body bytes: the file, not the file plus the partial. A restart from zero would have
        // served the cut bytes and then the whole file again.
        Assert.Equal(body.Length, server.BodyBytesServed);
        Assert.Equal(body.Length, done.BytesDone);

        var landed = await File.ReadAllBytesAsync(done.FinalPath);
        Assert.Equal(Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(body)),
                     Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(landed)));
    }

    [Fact]
    public async Task A_single_connection_row_restored_from_the_queue_starts_over_and_the_bytes_before_are_gone()
    {
        // The case a person hits: a host with no validator and no ranges, a row stopped part way, the app closed,
        // the app reopened, and the press. This pins what the engine actually does, so the next person to touch
        // restore sees the cost instead of discovering it in a dialog that promised otherwise.
        var first = TestMedia.Mp4(mediaBytes: 256 * 1024);
        var second = (byte[])first.Clone();
        second[second.Length * 3 / 4] ^= 0xFF;   // same length, different bytes, still a valid container
        var folder = TestFolders.New("resume-restore");
        var queue = Path.Combine(folder, "queue.json");
        await using var server = new CuttingServer(first, cutAfter: 0) { Ranges = false, QueuePath = queue, Throttle = 96 * 1024 };

        string id;
        long hadBytes;
        string part;
        await using (var one = new DownloadManager(new EngineSettings { Folder = folder, QueueFile = queue }, queue))
        {
            await one.StartAsync();
            var row = await one.AddAsync(new DownloadRequest { Url = server.UrlFor("film.mp4"), Title = "film", Folder = folder });
            id = row.Id;
            part = row.PartPath;
            await WaitFor(one, id, r => r.BytesDone > 0 && r.State == DownloadState.Running, 60);
            hadBytes = one.Get(id)!.BytesDone;
            Assert.Equal(ResumeState.Impossible, one.Get(id)!.Resume);
            await one.ShutdownAsync();
        }
        Assert.True(hadBytes > 0);
        Assert.True(File.Exists(part));
        long partBefore = new FileInfo(part).Length;
        Assert.True(partBefore > 0);

        await using var two = new DownloadManager(new EngineSettings { Folder = folder, QueueFile = queue }, queue);
        await two.StartAsync();
        var restored = await WaitFor(two, id, r => r.State == DownloadState.Paused, 30);

        // (a) The restore comes back with no watermark at all: the bytes are on the disk and the row cannot see
        // them, because a single-connection record carries no chunk plan to rebuild them from.
        Assert.Equal(0, restored.BytesDone);
        Assert.Equal(ResumeState.Impossible, restored.Resume);
        Assert.True(File.Exists(part), "the part file was deleted rather than left");

        // (b) The press starts the file again from zero, and the bytes that were there are gone: the server now
        // serves a different file of the same length, and that is what lands.
        server.ServeInstead(second);
        // The stopped run's last block is still being written by the server, and on Windows that keeps succeeding
        // for a while after the client has closed its side: a fixed pause is a guess, and on a slow runner the guess
        // was short by eight blocks, which the counter then charged to the press. So: wait until nothing is in flight
        // and the count has stopped moving, then zero it, and what is measured afterwards is the press's own.
        long quietAt = -1;
        var quietBy = DateTime.UtcNow.AddSeconds(30);
        while (DateTime.UtcNow < quietBy)
        {
            long now = Interlocked.Read(ref server.BodyBytesServed);
            if (server.InFlight == 0 && now == quietAt) break;
            quietAt = now;
            await Task.Delay(200);
        }
        Assert.Equal(0, server.InFlight);
        server.Reset();
        await two.ResumeAsync(id);

        // What this test is named after is the bytes, so it waits for the file rather than for a state. Waiting for
        // the row to say done made it a test of the retry clock: one dropped connection on a slow runner parked the
        // row and the failure looked like a resume that did not work. The row's eventual state has its own tests.
        // The name the file lands under is not known until the row commits, so the file is looked for through the
        // row rather than through the name it had while it was paused.
        var deadline = DateTime.UtcNow.AddSeconds(90);
        string final = "";
        while (DateTime.UtcNow < deadline)
        {
            var now = two.Get(id);
            if (now is not null && now.FinalPath.Length > 0 && File.Exists(now.FinalPath)) { final = now.FinalPath; break; }
            await Task.Delay(25);
        }
        Assert.True(final.Length > 0, "the press never landed the file");

        lock (server.Starts) Assert.Contains(-1, server.Starts);   // no Range header: a whole-file fetch
        long served = Interlocked.Read(ref server.BodyBytesServed);
        int starts;
        lock (server.Starts) starts = server.Starts.Count;
        // One whole file per request, and nothing else: a restart that took the rest instead of the whole would not add
        // up to that, and bytes no request asked for are bandwidth the person pays for.
        Assert.True(served == second.Length * starts,
            $"the press served {served} body bytes over {starts} whole-file request(s) for a {second.Length}-byte"
            + $" file (in flight {server.InFlight}); the bytes must be exactly one whole file per request");
        var landed = await File.ReadAllBytesAsync(final);
        Assert.Equal(Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(second)),
                     Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(landed)));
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
                                   + " reason=" + (last?.ReasonCode ?? "-"));
    }

    /// <summary>
    /// A server that answers ranges, records every request, and cuts the first real body part way through - then
    /// serves the continuation normally. Every byte it writes for the file is counted, so the total can be checked
    /// against the file's own length.
    /// </summary>
    private sealed class CuttingServer : IAsyncDisposable
    {
        private readonly HttpListener _listener = new();
        private readonly CancellationTokenSource _cts = new();
        private byte[] _body;
        private readonly long _cutAfter;
        /// <summary>When false the server sends no ETag and ignores Range: a host the engine can only fetch whole.</summary>
        public bool Ranges { get; init; } = true;
        /// <summary>Bytes per second for the whole-file answers, so a row can be caught while it is still running.</summary>
        public int Throttle { get; init; }
        private int _cut;
        private Task? _loop;

        public CuttingServer(byte[] body, long cutAfter)
        {
            _body = body;
            _cutAfter = cutAfter;
            int port = FreePort();
            Prefix = "http://127.0.0.1:" + port + "/";
            _listener.Prefixes.Add(Prefix);
            _listener.Start();
            _loop = Task.Run(() => LoopAsync(_cts.Token));
        }

        public string Prefix { get; }
        public string UrlFor(string name) => Prefix + name;
        /// <summary>Swap the bytes the server serves, keeping the length.</summary>
        public void ServeInstead(byte[] body) => _body = body;
        /// <summary>Every whole-file request, as the Range start it asked for, or -1 when it carried no Range.</summary>
        public List<long> Starts { get; } = new();
        public bool CutHappened => Volatile.Read(ref _cut) > 0;
        /// <summary>The .part file's length on disk at the moment the body was cut, read from the file.</summary>
        public long LengthOnDiskAtCut;
        /// <summary>The folder the test put the queue in, so the cut can look at the part file beside it.</summary>
        public string QueuePath { get; set; } = "";
        /// <summary>Every request that arrived after the cut, as the byte it asked to start at.</summary>
        public List<(long Start, long End)> AfterCut { get; } = new();
        /// <summary>Every body byte this server wrote for the file, probes excluded.</summary>
        public long BodyBytesServed;
        private int _inFlight;
        /// <summary>
        /// Requests this server is still writing. A write to a socket the client has already closed keeps succeeding
        /// for a while - Windows accepts a good deal of it before it reports the reset - so bytes land in the counter
        /// after the run that asked for them has stopped. That is the server's own tail, not the next row's request,
        /// and a measurement that wants to be about the next row has to wait for this to be zero.
        /// </summary>
        public int InFlight => Volatile.Read(ref _inFlight);

        /// <summary>Start counting again, for the part of a run a test wants to measure on its own.</summary>
        public void Reset()
        {
            Interlocked.Exchange(ref BodyBytesServed, 0);
            lock (Starts) Starts.Clear();
        }

        private static int FreePort()
        {
            var l = new TcpListener(IPAddress.Loopback, 0);
            l.Start();
            int port = ((IPEndPoint)l.LocalEndpoint).Port;
            l.Stop();
            return port;
        }

        private async Task LoopAsync(CancellationToken ct)
        {
            while (!ct.IsCancellationRequested)
            {
                HttpListenerContext ctx;
                try { ctx = await _listener.GetContextAsync().ConfigureAwait(false); }
                catch (Exception) { return; }
                _ = Task.Run(() => HandleAsync(ctx), CancellationToken.None);
            }
        }

        private async Task HandleAsync(HttpListenerContext ctx)
        {
            var req = ctx.Request;
            var res = ctx.Response;
            Interlocked.Increment(ref _inFlight);
            try
            {
                var range = req.Headers["Range"] ?? "";
                var m = Regex.Match(range, "bytes=(\\d+)-(\\d*)");
                if (!Ranges)
                {
                    // A host with no validator and no ranges: the whole file, every time, with no Range header.
                    // The probe asks for one byte and reads only the headers, so it is answered with the length and
                    // no body - counting its bytes would make the arithmetic meaningless.
                    bool probe = m.Success && m.Groups[1].Value == "0" && m.Groups[2].Value == "0";
                    if (!probe) lock (Starts) Starts.Add(m.Success ? long.Parse(m.Groups[1].Value) : -1);
                    if (probe)
                    {
                        // No body, and no length claimed for one. This used to declare the whole file and then close
                        // without writing any of it: a response that lies about its own length. Linux's listener let
                        // it through, Windows delivered it as a truncated body, and the engine read a healthy probe
                        // as a dropped connection and retried for ever without ever asking for the file. The engine
                        // was right; the server was the liar. Chunked with nothing in it says "no length" honestly,
                        // and a one-byte body would have made the engine read the total as one byte.
                        res.StatusCode = 200;
                        res.SendChunked = true;
                        res.Close();
                        return;
                    }
                    res.StatusCode = 200;
                    res.ContentLength64 = _body.Length;
                    int block = 16 * 1024;
                    for (int at = 0; at < _body.Length; at += block)
                    {
                        int n = Math.Min(block, _body.Length - at);
                        await res.OutputStream.WriteAsync(_body.AsMemory(at, n)).ConfigureAwait(false);
                        await res.OutputStream.FlushAsync().ConfigureAwait(false);
                        Interlocked.Add(ref BodyBytesServed, n);
                        if (Throttle > 0) await Task.Delay((int)(n * 1000.0 / Throttle)).ConfigureAwait(false);
                    }
                    res.Close();
                    return;
                }
                if (!m.Success)
                {
                    res.StatusCode = 200;
                    res.ContentLength64 = _body.Length;
                    await res.OutputStream.WriteAsync(_body.AsMemory(0, _body.Length)).ConfigureAwait(false);
                    Interlocked.Add(ref BodyBytesServed, _body.Length);
                    res.Close();
                    return;
                }
                long start = long.Parse(m.Groups[1].Value);
                long end = m.Groups[2].Value.Length > 0 ? long.Parse(m.Groups[2].Value) : _body.Length - 1;
                end = Math.Min(end, _body.Length - 1);

                res.StatusCode = 206;
                res.AddHeader("Content-Range", "bytes " + start + "-" + end + "/" + _body.Length);
                res.AddHeader("ETag", "\"resume-proof-1\"");
                res.AddHeader("Accept-Ranges", "bytes");

                if (start == 0 && end == 0)
                {
                    // the probe: one byte, not part of the file's body
                    res.ContentLength64 = 1;
                    res.OutputStream.WriteByte(_body[0]);
                    res.Close();
                    return;
                }

                bool first = Interlocked.CompareExchange(ref _cut, 1, 0) == 0;
                if (!first) lock (AfterCut) AfterCut.Add((start, end));

                long want = end - start + 1;
                long send = first ? Math.Min(_cutAfter, want) : want;
                res.ContentLength64 = want;
                var slice = _body.AsMemory((int)start, (int)send);
                await res.OutputStream.WriteAsync(slice).ConfigureAwait(false);
                await res.OutputStream.FlushAsync().ConfigureAwait(false);
                Interlocked.Add(ref BodyBytesServed, send);
                if (first)
                {
                    // Read the file the engine is writing, at the moment of the cut, before anything else moves.
                    try
                    {
                        var dir = Path.GetDirectoryName(QueuePath) ?? ".";
                        var parts = Directory.GetFiles(dir, "*.part");
                        if (parts.Length > 0) LengthOnDiskAtCut = new FileInfo(parts[0]).Length;
                    }
                    catch (IOException) { }
                    // the body stops here, with no announcement: the connection is cut mid-file
                    try { res.Abort(); } catch { /* already gone */ }
                    return;
                }
                res.Close();
            }
            catch (Exception)
            {
                try { res.Abort(); } catch { /* client gone */ }
            }
            finally
            {
                Interlocked.Decrement(ref _inFlight);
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

    private sealed class Warp : IDisposable
    {
        private readonly CancellationTokenSource _cts = new();
        private readonly Task _task;
        private long _milli;
        private readonly DateTimeOffset _start = DateTimeOffset.Now;

        public Warp(DownloadManager manager, double secondsPerStep, int stepMs = 10)
        {
            manager.Clock = () => _start.AddMilliseconds(Interlocked.Read(ref _milli));
            _task = Task.Run(async () =>
            {
                while (!_cts.IsCancellationRequested)
                {
                    await Task.Delay(stepMs).ConfigureAwait(false);
                    Interlocked.Add(ref _milli, (long)(secondsPerStep * 1000.0 * stepMs / 10.0));
                }
            });
        }

        public void Advance(double seconds) => Interlocked.Add(ref _milli, (long)(seconds * 1000));

        public void Dispose()
        {
            _cts.Cancel();
            try { _task.Wait(2000); } catch (AggregateException) { }
        }
    }
}
