using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.RegularExpressions;

namespace Downseed.Scenarios;

/// <summary>One request the test server answered, kept so a scenario can prove what the app asked for.</summary>
public sealed record ServedRequest(DateTimeOffset At, string Method, string Path, string Range, int Status, long BodyBytes, string RetryAfter = "");

/// <summary>
/// A local HTTP server the scenarios point the real engine at. It is a real socket, not a stub: the engine
/// runs its own HttpClient, its own probe, its own ranged transfers and its own retry ladder against it.
///
/// Behaviours are the shapes a real CDN shows:
/// - Segmented: 206 + Content-Range + a strong ETag, throttled, so a kill lands mid-transfer.
/// - NoRange: ignores Range and answers 200 with the whole body every time.
/// - HtmlPage: answers 200 text/html (a Cloudflare/error page where the file should be).
/// - HtmlAsBinary: answers 200 application/octet-stream whose body is an HTML page (the type lies).
/// - Expired: every path under /dead is 403, everything else is segmented.
/// </summary>
public sealed class TestServer : IDisposable
{
    public enum Behavior { Segmented, SegmentedNoKeepAlive, NoRange, HtmlPage, HtmlAsBinary, Expired, BusyTwiceThenOk, NotFoundAlways, BusyAlways }

    private readonly HttpListener _listener = new();
    private readonly CancellationTokenSource _stop = new();
    private readonly List<ServedRequest> _requests = new();
    private readonly object _gate = new();
    private long _served;
    private int _busy;
    private Task? _loop;

    public TestServer(byte[] payload, Behavior behavior, int bytesPerSecond = 0)
    {
        Payload = payload;
        Mode = behavior;
        BytesPerSecond = bytesPerSecond;
        Port = FreePort();
        Prefix = $"http://127.0.0.1:{Port}/";
        _listener.Prefixes.Add(Prefix);
        _listener.Start();
        _loop = Task.Run(() => AcceptLoopAsync(_stop.Token));
    }

    public byte[] Payload { get; }
    public Behavior Mode { get; set; }
    public int BytesPerSecond { get; set; }
    public int Port { get; }
    public string Prefix { get; }
    public string Url(string path = "/file") => Prefix.TrimEnd('/') + path;

    public long BytesServed => Interlocked.Read(ref _served);

    public IReadOnlyList<ServedRequest> Requests
    {
        get { lock (_gate) return _requests.ToList(); }
    }

    public int CountWhere(Func<ServedRequest, bool> predicate)
    {
        lock (_gate) return _requests.Count(predicate);
    }

    private static int FreePort()
    {
        var probe = new TcpListener(IPAddress.Loopback, 0);
        probe.Start();
        int port = ((IPEndPoint)probe.LocalEndpoint).Port;
        probe.Stop();
        return port;
    }

    private async Task AcceptLoopAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            HttpListenerContext ctx;
            try { ctx = await _listener.GetContextAsync().ConfigureAwait(false); }
            catch (Exception) { return; }
            _ = Task.Run(() => HandleAsync(ctx, ct), CancellationToken.None);
        }
    }

    private async Task HandleAsync(HttpListenerContext ctx, CancellationToken ct)
    {
        var req = ctx.Request;
        var res = ctx.Response;
        string path = req.Url?.AbsolutePath ?? "/";
        string range = req.Headers["Range"] ?? "";
        int status = 0;
        long body = 0;
        string retryAfterSent = "";
        try
        {
            if (Mode == Behavior.Expired && path.StartsWith("/dead", StringComparison.Ordinal))
            {
                status = 403;
                res.StatusCode = 403;
                res.ContentType = "text/plain";
                var message = Encoding.UTF8.GetBytes("expired");
                res.ContentLength64 = message.Length;
                await res.OutputStream.WriteAsync(message, ct).ConfigureAwait(false);
                body = message.Length;
                return;
            }

            // A link that is simply not there. Terminal: retrying it is pointless, so the app must not treat
            // this the way it treats a busy server.
            if (Mode == Behavior.NotFoundAlways)
            {
                status = 404;
                res.StatusCode = 404;
                res.ContentType = "text/plain";
                var gone = Encoding.UTF8.GetBytes("no file here");
                res.ContentLength64 = gone.Length;
                await res.OutputStream.WriteAsync(gone, ct).ConfigureAwait(false);
                body = gone.Length;
                return;
            }

            // A server that is busy every time. Past the breaker this has to park the row as resumable, not
            // leave it looking like a transfer in progress and not report it as a plain no-bytes failure.
            if (Mode == Behavior.BusyAlways)
            {
                status = 429;
                res.StatusCode = 429;
                res.ContentType = "text/plain";
                res.AddHeader("Retry-After", "30");
                retryAfterSent = "30";
                var busy = Encoding.UTF8.GetBytes("too many requests");
                res.ContentLength64 = busy.Length;
                await res.OutputStream.WriteAsync(busy, ct).ConfigureAwait(false);
                body = busy.Length;
                return;
            }

            // A server that is busy twice and then answers: transient, so the transfer has to recover.
            if (Mode == Behavior.BusyTwiceThenOk && Interlocked.Increment(ref _busy) <= 2)
            {
                status = 503;
                res.StatusCode = 503;
                res.ContentType = "text/plain";
                var busy = Encoding.UTF8.GetBytes("busy");
                res.ContentLength64 = busy.Length;
                await res.OutputStream.WriteAsync(busy, ct).ConfigureAwait(false);
                body = busy.Length;
                return;
            }

            if (Mode == Behavior.HtmlPage)
            {
                var html = Encoding.UTF8.GetBytes(
                    "<!DOCTYPE html><html><head><title>Just a moment...</title></head><body>checking your browser</body></html>");
                status = 200;
                res.StatusCode = 200;
                res.ContentType = "text/html; charset=UTF-8";
                res.ContentLength64 = html.Length;
                await res.OutputStream.WriteAsync(html, ct).ConfigureAwait(false);
                body = html.Length;
                return;
            }

            if (Mode == Behavior.HtmlAsBinary)
            {
                var html = Encoding.UTF8.GetBytes(
                    "<!DOCTYPE html><html><head><title>error</title></head><body>the file is not here</body></html>");
                status = 200;
                res.StatusCode = 200;
                res.ContentType = "application/octet-stream";
                res.ContentLength64 = html.Length;
                await res.OutputStream.WriteAsync(html, ct).ConfigureAwait(false);
                body = html.Length;
                return;
            }

            // A CDN that hangs up after every response: the shape a dropped transfer was found against.
            if (Mode == Behavior.SegmentedNoKeepAlive) res.KeepAlive = false;

            var total = Payload.Length;
            var (start, end) = ParseRange(range, total);
            bool partial = Mode != Behavior.NoRange && start is not null;

            res.AddHeader("Accept-Ranges", Mode == Behavior.NoRange ? "none" : "bytes");
            res.AddHeader("ETag", "\"downseed-scenario-v1\"");
            res.AddHeader("Last-Modified", "Wed, 10 Dec 2026 10:00:00 GMT");

            if (partial)
            {
                long a = start!.Value;
                long b = end!.Value;
                status = 206;
                res.StatusCode = 206;
                res.ContentType = "video/mp4";
                res.AddHeader("Content-Range", $"bytes {a}-{b}/{total}");
                res.ContentLength64 = b - a + 1;
                body = await WriteThrottledAsync(res.OutputStream, Payload, a, b - a + 1, ct).ConfigureAwait(false);
            }
            else
            {
                status = 200;
                res.StatusCode = 200;
                res.ContentType = "video/mp4";
                res.ContentLength64 = total;
                body = await WriteThrottledAsync(res.OutputStream, Payload, 0, total, ct).ConfigureAwait(false);
            }
        }
        catch (Exception)
        {
            // a client that hangs up mid-body is the normal case for the kill scenarios
        }
        finally
        {
            // _served is counted block by block inside the writer, so a body cut off by the client still
            // counts the bytes it really sent. This record keeps what this one request managed.
            lock (_gate) _requests.Add(new ServedRequest(DateTimeOffset.Now, req.HttpMethod, path, range, status, body, retryAfterSent));
            try { res.Close(); } catch { }
        }
    }

    private async Task<long> WriteThrottledAsync(Stream outStream, byte[] data, long offset, long count, CancellationToken ct)
    {
        const int block = 32 * 1024;
        long written = 0;
        var clock = Stopwatch.StartNew();
        try
        {
            while (written < count && !ct.IsCancellationRequested)
            {
                int n = (int)Math.Min(block, count - written);
                await outStream.WriteAsync(data.AsMemory((int)(offset + written), n), ct).ConfigureAwait(false);
                written += n;
                Interlocked.Add(ref _served, n);
                int rate = BytesPerSecond;
                if (rate > 0)
                {
                    double shouldTake = (double)written / rate;
                    double elapsed = clock.Elapsed.TotalSeconds;
                    if (shouldTake > elapsed)
                        await Task.Delay(TimeSpan.FromSeconds(Math.Min(shouldTake - elapsed, 0.25)), ct).ConfigureAwait(false);
                }
            }
        }
        catch (Exception)
        {
            // the client hung up mid-body: what it already took is the honest number
        }
        return written;
    }

    private static readonly Regex RangeRx = new(@"bytes=(\d+)-(\d*)", RegexOptions.Compiled | RegexOptions.IgnoreCase);

    private static (long? Start, long? End) ParseRange(string header, long total)
    {
        if (string.IsNullOrWhiteSpace(header)) return (null, null);
        var m = RangeRx.Match(header);
        if (!m.Success) return (null, null);
        long a = long.Parse(m.Groups[1].Value);
        long b = m.Groups[2].Success && m.Groups[2].Value.Length > 0
            ? long.Parse(m.Groups[2].Value)
            : total - 1;
        if (a >= total) return (null, null);
        if (b >= total) b = total - 1;
        if (b < a) return (null, null);
        return (a, b);
    }

    public void Dispose()
    {
        _stop.Cancel();
        try { _listener.Stop(); } catch { }
        try { _listener.Close(); } catch { }
        try { _loop?.Wait(2000); } catch { }
        _stop.Dispose();
    }
}
