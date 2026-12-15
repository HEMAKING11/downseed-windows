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

    /// <summary>
    /// A real JPEG, 400x225, 8.6 KB, served at /poster/&lt;n&gt;.jpg. The rows the seeder writes carry no picture
    /// address, so a queue with pictures in it is not something the fixtures could express: the app logged
    /// "frame=missing url=" and never asked for anything. This is the picture, small enough to sit in the source.
    /// </summary>
    private static readonly byte[] PosterJpeg = Convert.FromBase64String(
        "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" +
        "AMwADMAAz//Z");

    public TestServer(byte[] payload, Behavior behavior, int bytesPerSecond = 0, int fixedPort = 0)
    {
        Payload = payload;
        Mode = behavior;
        BytesPerSecond = bytesPerSecond;
        // A fixed port, when the caller needs the same address to come back after it has gone: a network cut is only
        // a cut if the same address is unreachable for a while and then reachable again.
        Port = fixedPort > 0 ? fixedPort : FreePort();
        Prefix = $"http://127.0.0.1:{Port}/";
        _listener.Prefixes.Add(Prefix);
        _listener.Start();
        _loop = Task.Run(() => AcceptLoopAsync(_stop.Token));
    }

    public byte[] Payload { get; }
    /// <summary>Where saved pages live, when the caller wants /page/&lt;name&gt; to answer with one. Empty means the
    /// route is not there at all, so a scenario that does not use it cannot accidentally get a page.</summary>
    public string PagesDir { get; set; } = "";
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
            // A saved page, served from disk at a loopback address: the picker's timing has to be a property of the
            // app, not of whether the site answers 500 or decides today that a film is a series of eight episodes.
            if (path.StartsWith("/page/", StringComparison.Ordinal) && PagesDir.Length > 0)
            {
                var name = path.Substring("/page/".Length);
                name = Path.GetFileName(Uri.UnescapeDataString(name));
                var file = Path.Combine(PagesDir, name);
                if (File.Exists(file))
                {
                    var page = File.ReadAllBytes(file);
                    status = 200;
                    res.StatusCode = 200;
                    res.ContentType = "text/html; charset=utf-8";
                    res.ContentLength64 = page.Length;
                    await res.OutputStream.WriteAsync(page, ct).ConfigureAwait(false);
                    body = page.Length;
                    return;
                }
                status = 404;
                res.StatusCode = 404;
                res.ContentType = "text/plain";
                var missing = Encoding.UTF8.GetBytes("no saved page called " + name);
                res.ContentLength64 = missing.Length;
                await res.OutputStream.WriteAsync(missing, ct).ConfigureAwait(false);
                body = missing.Length;
                return;
            }

            // A picture a row can point at. The deferral that fetches a card's picture when it comes near the screen
            // can only be measured against rows that have one, and the seeder writes no picture address.
            if (path.StartsWith("/poster/", StringComparison.Ordinal))
            {
                status = 200;
                res.StatusCode = 200;
                res.ContentType = "image/jpeg";
                res.ContentLength64 = PosterJpeg.Length;
                await res.OutputStream.WriteAsync(PosterJpeg, ct).ConfigureAwait(false);
                body = PosterJpeg.Length;
                return;
            }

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
