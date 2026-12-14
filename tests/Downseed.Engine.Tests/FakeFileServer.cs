using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Text;

namespace Downseed.Engine.Tests;

/// <summary>
/// A file server that behaves like the CDN the engine was built against: it honours Range, answers 206 with
/// a Content-Range and a strong ETag, and can be told to throttle, to refuse, or to serve something that is
/// not the file that was asked for.
///
/// It counts what it served, so a test can prove a resume did not start again from zero.
/// </summary>
public sealed class FakeFileServer : IAsyncDisposable
{
    private readonly HttpListener _listener = new();
    private readonly CancellationTokenSource _cts = new();
    private Task? _loop;

    public FakeFileServer(byte[] body, string etag = "\"downseed-test-1\"")
    {
        Body = body;
        Etag = etag;
        int port = FreePort();
        Prefix = $"http://127.0.0.1:{port}/";
        _listener.Prefixes.Add(Prefix);
        _listener.Start();
        _loop = Task.Run(() => LoopAsync(_cts.Token));
    }

    public string Prefix { get; }
    public string UrlFor(string name) => Prefix + name;
    public byte[] Body { get; set; }
    public string Etag { get; set; }
    /// <summary>The file's date, sent as Last-Modified. A host that dates its file but sends no ETag is the case the
    /// single-connection continuation exists for.</summary>
    public string LastModified { get; set; } = "";
    /// <summary>The If-Range of every request that carried one, in order.</summary>
    public readonly List<string> IfRanges = new();
    /// <summary>The Range header of every request that carried one, in order.</summary>
    public readonly List<string> RangeHeaders = new();

    /// <summary>
    /// Swap the file the moment the Nth request carrying a Range is answered (1-based, the probe counts as one).
    /// The date moves with it unless SwappedLastModified is left null. This is the race If-Range exists for: the
    /// file changes between the probe and the body request, so the date the row recorded still matches what the
    /// probe just said, and only the server can tell the client that its bytes are stale.
    /// </summary>
    public bool SwapOnContinuation;
    public byte[]? SwappedBody;
    public string? SwappedLastModified;
    private int _swapped;
    public string ContentType { get; set; } = "video/mp4";
    public bool SupportRanges { get; set; } = true;
    /// <summary>Bytes per second per connection. 0 means as fast as the loopback allows.</summary>
    public int ThrottleBytesPerSecond { get; set; }
    /// <summary>
    /// Answer a whole-file request chunked, with no Content-Length at all, the way a server that names no size
    /// does. Used to check that a download is right even when nothing on the wire says how long the file is.
    /// </summary>
    public bool OmitContentLength { get; set; }
    /// <summary>Answer this status instead of the file, for the first N requests. 0 means never.</summary>
    public int RefuseWithStatus { get; set; }
    public int RefuseCount;   // a field: the handler decrements it across threads
    /// <summary>A host that is gone: every request is dropped at the socket instead of answered.</summary>
    public volatile bool Dead;
    /// <summary>
    /// Once this many bytes have been served, a range request is answered with the whole file (200), the way a
    /// CDN that has stopped honouring ranges does mid-download. -1 keeps ranges for ever.
    /// </summary>
    public long RangeRefusedAfterServed = -1;
    /// <summary>
    /// Serve the response, then cut the connection without announcing it - no Connection: close header. That is
    /// what leaves a dead socket in the client's pool, which is the Windows failure this suite has to reproduce.
    /// </summary>
    public bool KillConnectionAfterResponse;
    /// <summary>Called for every request; return true when the request was fully handled by the hook.</summary>
    public Func<HttpListenerRequest, HttpListenerResponse, bool>? Intercept { get; set; }

    public long ServedBytes;
    /// <summary>Bytes this server wrote for each request, in the order the requests finished. A request the client
    /// abandoned half way shows the bytes it managed to write before the socket went.</summary>
    public readonly List<long> BytesPerRequest = new();
    public int Requests;
    public int RangeRequests;

    /// <summary>
    /// A port this process has not handed to another fake server. Asking the OS for a free port and then
    /// releasing it leaves a window where two servers started at the same time are given the same number, and
    /// then one test's client reads the other test's file - which looks exactly like a corrupted download.
    /// </summary>
    private static readonly HashSet<int> _takenPorts = new();
    private static readonly object _portLock = new();

    private static int FreePort()
    {
        for (int attempt = 0; attempt < 50; attempt++)
        {
            var l = new TcpListener(IPAddress.Loopback, 0);
            l.Start();
            int port = ((IPEndPoint)l.LocalEndpoint).Port;
            l.Stop();
            lock (_portLock)
            {
                if (_takenPorts.Add(port)) return port;
            }
        }
        throw new InvalidOperationException("no free port for a fake server");
    }

    private async Task LoopAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            HttpListenerContext ctx;
            try
            {
                ctx = await _listener.GetContextAsync().ConfigureAwait(false);
            }
            catch (Exception)
            {
                return;
            }
            _ = Task.Run(() => HandleAsync(ctx, ct), CancellationToken.None);
        }
    }

    private int _active;
    private int _peakActive;
    /// <summary>Requests this server is handling right now.</summary>
    public int Active => Volatile.Read(ref _active);
    /// <summary>The most it has handled at once since the last <see cref="ResetPeak"/>: the connection count, seen from the wire.</summary>
    public int PeakActive => Volatile.Read(ref _peakActive);
    public void ResetPeak() => Interlocked.Exchange(ref _peakActive, 0);

    private async Task HandleAsync(HttpListenerContext ctx, CancellationToken ct)
    {
        int active = Interlocked.Increment(ref _active);
        int peak;
        while (active > (peak = Volatile.Read(ref _peakActive))
               && Interlocked.CompareExchange(ref _peakActive, active, peak) != peak) { }
        try
        {
            await HandleCoreAsync(ctx, ct).ConfigureAwait(false);
        }
        finally
        {
            Interlocked.Decrement(ref _active);
        }
    }

    private async Task HandleCoreAsync(HttpListenerContext ctx, CancellationToken ct)
    {
        var req = ctx.Request;
        var res = ctx.Response;
        Interlocked.Increment(ref Requests);
        try
        {
            if (Dead)
            {
                // the server is gone: the connection is cut, which is what a dead host looks like to a client
                res.Abort();
                return;
            }
            if (Intercept is not null && Intercept(req, res)) return;

            if (RefuseCount > 0 && RefuseWithStatus > 0)
            {
                Interlocked.Decrement(ref RefuseCount);
                res.StatusCode = RefuseWithStatus;
                if (RefuseWithStatus == 429 || RefuseWithStatus == 503) res.AddHeader("Retry-After", "1");
                res.ContentLength64 = 0;
                res.Close();
                return;
            }

            var range = req.Headers["Range"];
            if (range is not null) lock (RangeHeaders) RangeHeaders.Add(range);
            if (range is not null && SwapOnContinuation)
            {
                // A continuation asks for a part that does not start at zero. That is the moment the file is
                // replaced: after the probe has already told the row which date it is continuing from.
                var m = System.Text.RegularExpressions.Regex.Match(range, @"^bytes=(\d+)-");
                if (m.Success && long.Parse(m.Groups[1].Value) > 0 && Interlocked.Exchange(ref _swapped, 1) == 0)
                {
                    if (SwappedBody is not null) Body = SwappedBody;
                    if (SwappedLastModified is not null) LastModified = SwappedLastModified;
                }
            }
            if (RangeRefusedAfterServed >= 0 && Interlocked.Read(ref ServedBytes) > RangeRefusedAfterServed)
            {
                res.StatusCode = 200;
                res.ContentLength64 = Body.Length;
                await WriteThrottledAsync(res, Body, 0, Body.Length, ct).ConfigureAwait(false);
                return;
            }
            res.AddHeader("ETag", Etag);
            if (LastModified.Length > 0) res.AddHeader("Last-Modified", LastModified);
            res.ContentType = ContentType;
            res.AddHeader("Accept-Ranges", SupportRanges ? "bytes" : "none");

            // A real server compares If-Range with its own validator and answers the whole file when it does not
            // match. That is the guard the engine leans on, so the fake has to behave the same way or the test
            // would be proving something the internet does not do.
            var ifRange = req.Headers["If-Range"];
            if (ifRange is not null)
            {
                lock (IfRanges) IfRanges.Add(ifRange);
                bool matches = string.Equals(ifRange, Etag, StringComparison.Ordinal)
                               || string.Equals(ifRange, LastModified, StringComparison.Ordinal);
                if (!matches)
                {
                    res.StatusCode = 200;
                    res.ContentLength64 = Body.Length;
                    await WriteThrottledAsync(res, Body, 0, Body.Length, ct).ConfigureAwait(false);
                    return;
                }
            }

            if (!SupportRanges || string.IsNullOrEmpty(range))
            {
                res.StatusCode = 200;
                if (OmitContentLength) res.SendChunked = true;
                else res.ContentLength64 = Body.Length;
                await WriteThrottledAsync(res, Body, 0, Body.Length, ct).ConfigureAwait(false);
                return;
            }

            Interlocked.Increment(ref RangeRequests);
            var (start, end) = ParseRange(range, Body.Length);
            if (start < 0)
            {
                res.StatusCode = 416;
                res.AddHeader("Content-Range", $"bytes */{Body.Length}");
                res.ContentLength64 = 0;
                res.Close();
                return;
            }
            long length = end - start + 1;
            res.StatusCode = 206;
            res.AddHeader("Content-Range", $"bytes {start}-{end}/{Body.Length}");
            res.ContentLength64 = length;
            await WriteThrottledAsync(res, Body, start, (int)length, ct).ConfigureAwait(false);
        }
        catch (Exception)
        {
            try { res.Abort(); } catch { /* the client went away */ }
        }
    }

    private async Task WriteThrottledAsync(HttpListenerResponse res, byte[] body, long start, int length, CancellationToken ct)
    {
        const int block = 32 * 1024;
        int sent = 0;
        try
        {
            while (sent < length)
            {
                ct.ThrowIfCancellationRequested();
                if (Dead)
                {
                    // the host is gone: the connection that is already open dies with it, not only the next one
                    res.Abort();
                    return;
                }
                int n = Math.Min(block, length - sent);
                await res.OutputStream.WriteAsync(body.AsMemory((int)(start + sent), n), ct).ConfigureAwait(false);
                await res.OutputStream.FlushAsync(ct).ConfigureAwait(false);
                Interlocked.Add(ref ServedBytes, n);
                sent += n;
                if (ThrottleBytesPerSecond > 0)
                    await Task.Delay((int)(n * 1000.0 / ThrottleBytesPerSecond), ct).ConfigureAwait(false);
            }
            lock (BytesPerRequest) BytesPerRequest.Add(sent);
            if (KillConnectionAfterResponse)
            {
                // the body is delivered, the socket is not: a pool that keeps it will write into a dead one next
                res.Abort();
                return;
            }
            res.Close();
        }
        catch (Exception)
        {
            lock (BytesPerRequest) BytesPerRequest.Add(sent);
            try { res.Abort(); } catch { /* client gone */ }
        }
    }

    private static (long Start, long End) ParseRange(string header, long total)
    {
        // "bytes=START-END"
        var text = header.Replace("bytes=", "").Trim();
        var parts = text.Split('-');
        if (parts.Length != 2) return (-1, -1);
        long start = parts[0].Length > 0 ? long.Parse(parts[0]) : 0;
        long end = parts[1].Length > 0 ? long.Parse(parts[1]) : total - 1;
        if (start >= total) return (-1, -1);
        return (start, Math.Min(end, total - 1));
    }

    public async ValueTask DisposeAsync()
    {
        _cts.Cancel();
        try { _listener.Stop(); } catch { /* already stopped */ }
        try { _listener.Close(); } catch { /* already closed */ }
        if (_loop is not null)
        {
            try { await _loop.ConfigureAwait(false); } catch { /* stopping */ }
        }
        _cts.Dispose();
    }
}

/// <summary>Builds real container bytes, so the integrity gate is exercised against files a player would open.</summary>
public static class TestMedia
{
    /// <summary>
    /// A minimal but structurally valid MP4: ftyp, moov (with mvhd and one track), mdat. Every box accounts
    /// for its bytes, which is exactly what the gate checks.
    /// </summary>
    public static byte[] Mp4(int mediaBytes = 64 * 1024, int width = 1920, int height = 1080)
    {
        var mdat = Box("mdat", new byte[mediaBytes]);
        var moov = Box("moov", Concat(
            Mvhd(12.0),
            Box("trak", Box("tkhd", Tkhd(width, height)))));
        var ftyp = Box("ftyp", Encoding.ASCII.GetBytes("isom").Concat(new byte[] { 0, 0, 2, 0 }).Concat(Encoding.ASCII.GetBytes("isomiso2")).ToArray());
        return Concat(ftyp, moov, mdat);
    }

    /// <summary>The same file with its last box cut in half: the gate must call this short.</summary>
    public static byte[] Mp4CutShort(int mediaBytes = 64 * 1024)
    {
        var full = Mp4(mediaBytes);
        return full.Take(full.Length - mediaBytes / 2).ToArray();
    }

    public static byte[] Mkv(int payload = 4096)
    {
        // EBML header (1A45DFA3) with a small body, then a Segment (18538067) whose size is known.
        var ebml = Concat(new byte[] { 0x1A, 0x45, 0xDF, 0xA3 }, Vint(8), new byte[8]);
        var clusterBody = new byte[payload];
        // a Cluster is an EBML element (id 1F 43 B6 75), not an MP4 box: the walker reads its own format
        var segmentBody = Concat(new byte[] { 0x1F, 0x43, 0xB6, 0x75 }, Vint((ulong)clusterBody.Length), clusterBody);
        var segment = Concat(new byte[] { 0x18, 0x53, 0x80, 0x67 }, Vint((ulong)segmentBody.Length), segmentBody);
        return Concat(ebml, segment);
    }

    public static byte[] MkvCutShort(int payload = 4096)
    {
        var full = Mkv(payload);
        return full.Take(full.Length - payload / 2).ToArray();
    }

    public static byte[] HtmlErrorPage() =>
        Encoding.UTF8.GetBytes("<!DOCTYPE html><html><head><title>404</title></head><body><h1>Not found</h1></body></html>");

    public static byte[] JsonError() => Encoding.UTF8.GetBytes("{\"error\":\"no such file\",\"code\":404}");

    public static byte[] ZipStub() => new byte[] { 0x50, 0x4B, 0x03, 0x04, 0x14, 0x00, 0x00, 0x00 };

    /// <summary>A file of this size that is not any container the gate knows: it must be accepted silently.</summary>
    public static byte[] UnknownContainer(int size = 200 * 1024)
    {
        var data = new byte[size];
        new Random(7).NextBytes(data);
        data[0] = 0x00;   // nothing that looks like a header
        return data;
    }

    private static byte[] Box(string type, byte[] body)
    {
        var header = new byte[8];
        int size = body.Length + 8;
        header[0] = (byte)(size >> 24);
        header[1] = (byte)(size >> 16);
        header[2] = (byte)(size >> 8);
        header[3] = (byte)size;
        Encoding.ASCII.GetBytes(type).CopyTo(header, 4);
        return Concat(header, body);
    }

    private static byte[] Mvhd(double seconds)
    {
        var body = new byte[100];
        body[0] = 0;                              // version
        WriteUInt32(body, 4, 0);                  // creation
        WriteUInt32(body, 8, 0);                  // modification
        WriteUInt32(body, 12, 1000);              // timescale
        WriteUInt32(body, 16, (uint)(seconds * 1000));
        WriteUInt32(body, 20, 0x00010000);        // rate
        return Box("mvhd", body);
    }

    private static byte[] Tkhd(int width, int height)
    {
        var body = new byte[84];
        body[0] = 0;                              // version 0
        WriteUInt32(body, 76, (uint)(width << 16));
        WriteUInt32(body, 80, (uint)(height << 16));
        return body;
    }

    private static void WriteUInt32(byte[] b, int at, uint v)
    {
        b[at] = (byte)(v >> 24);
        b[at + 1] = (byte)(v >> 16);
        b[at + 2] = (byte)(v >> 8);
        b[at + 3] = (byte)v;
    }

    private static byte[] Vint(ulong value)
    {
        // one-byte length form for small values, two-byte for the rest of what the tests use
        if (value < 0x7F) return new[] { (byte)(0x80 | (byte)value) };
        if (value < 0x3FFF) return new[] { (byte)(0x40 | (byte)(value >> 8)), (byte)(value & 0xFF) };
        return new[] { (byte)(0x20 | (byte)(value >> 16)), (byte)((value >> 8) & 0xFF), (byte)(value & 0xFF) };
    }

    public static byte[] Concat(params byte[][] parts)
    {
        int total = parts.Sum(p => p.Length);
        var outBytes = new byte[total];
        int at = 0;
        foreach (var p in parts)
        {
            Buffer.BlockCopy(p, 0, outBytes, at, p.Length);
            at += p.Length;
        }
        return outBytes;
    }
}

/// <summary>A resolver that hands out a fresh link the way the site layer does.</summary>
public sealed class ScriptedResolver : ILinkResolver
{
    private readonly Queue<string?> _links;
    public int Calls;

    public ScriptedResolver(params string?[] links) => _links = new Queue<string?>(links);

    public Task<LinkLookup> FreshLinkAsync(string pageUrl, string quality, CancellationToken cancellationToken)
    {
        Interlocked.Increment(ref Calls);
        var link = _links.Count > 0 ? _links.Dequeue() : null;
        return Task.FromResult(link is null ? LinkLookup.NoLink("scripted: the page offers no link") : LinkLookup.Found(link));
    }
}

public static class ProcessRunner
{
    public sealed record Result(int ExitCode, string StdOut, string StdErr);

    /// <summary>The harness binary, built next to the test assembly's project references.</summary>
    public static string HarnessDll()
    {
        var dir = AppContext.BaseDirectory;
        var candidate = Path.GetFullPath(Path.Combine(dir, "..", "..", "..", "..", "Downseed.Harness", "bin", "Debug", "net8.0", "downseed-engine.dll"));
        if (File.Exists(candidate)) return candidate;
        var alt = Directory.GetFiles(Path.GetFullPath(Path.Combine(dir, "..", "..", "..", "..")), "downseed-engine.dll", SearchOption.AllDirectories);
        return alt.FirstOrDefault() ?? throw new FileNotFoundException("the harness binary was not found; build the solution first");
    }

    public static Process Start(string arguments)
    {
        var psi = new ProcessStartInfo("dotnet")
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
        };
        psi.ArgumentList.Add(HarnessDll());
        foreach (var a in SplitArgs(arguments)) psi.ArgumentList.Add(a);
        return Process.Start(psi)!;
    }

    public static async Task<Result> RunAsync(string arguments, int timeoutSeconds = 120)
    {
        using var p = Start(arguments);
        var stdout = p.StandardOutput.ReadToEndAsync();
        var stderr = p.StandardError.ReadToEndAsync();
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(timeoutSeconds));
        try
        {
            await p.WaitForExitAsync(cts.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            try { p.Kill(entireProcessTree: true); } catch { /* already gone */ }
            throw new TimeoutException("the harness did not finish: " + arguments);
        }
        return new Result(p.ExitCode, await stdout.ConfigureAwait(false), await stderr.ConfigureAwait(false));
    }

    private static IEnumerable<string> SplitArgs(string line)
    {
        var current = new StringBuilder();
        bool quoted = false;
        foreach (var ch in line)
        {
            if (ch == '"') { quoted = !quoted; continue; }
            if (ch == ' ' && !quoted)
            {
                if (current.Length > 0) { yield return current.ToString(); current.Clear(); }
                continue;
            }
            current.Append(ch);
        }
        if (current.Length > 0) yield return current.ToString();
    }
}
