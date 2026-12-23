using System.Net;
using System.Security.Cryptography;
using Downseed.Engine;

namespace Downseed.Harness;

/// <summary>
/// The promise the whole app rests on, measured on a runner rather than argued: a download whose link expires in the
/// middle does not end as a failure. One server answers until it has served a few megabytes and then refuses everything
/// with 403 (what an expired signature looks like), the page hands over a second address, and the transfer continues
/// from the byte it had reached. The numbers printed are the wire's own: how much the expired link served, where the
/// first range on the fresh link started, and whether the file that landed hashes to the file that was offered.
/// </summary>
internal static class RenewCommand
{
    public static async Task<int> RunAsync(Dictionary<string, string> options)
    {
        long bytes = long.TryParse(Get(options, "bytes"), out var b) && b > 0 ? b : 8L * 1024 * 1024;
        long cutAfter = long.TryParse(Get(options, "cut-after"), out var c) && c > 0 ? c : 2L * 1024 * 1024;
        int port = int.TryParse(Get(options, "port"), out var p) && p > 0 ? p : 8123;
        int timeout = int.TryParse(Get(options, "timeout"), out var t) && t > 0 ? t : 180;

        var body = new byte[bytes];
        for (long i = 0; i < bytes; i++) body[i] = (byte)(i % 251);
        var expected = Convert.ToHexString(SHA256.HashData(body));

        var expired = Start(port, body, cutAfter, expiring: true);
        var fresh = Start(port + 1, body, cutAfter, expiring: false);
        var expiredUrl = $"http://127.0.0.1:{port}/film.mp4";
        var freshUrl = $"http://127.0.0.1:{port + 1}/film.mp4";
        // The addresses never go in a line: this log is uploaded as a public artifact, so a host goes in as its mark and
        // the path alone says which server is which (the same rule the engine's own lines follow).
        Console.WriteLine($"renew: expired link {WireTrace.HostMark("127.0.0.1:" + port)}/film.mp4 "
            + $"(serves {cutAfter} bytes then 403), fresh link {WireTrace.HostMark("127.0.0.1:" + (port + 1))}/film.mp4, "
            + $"{bytes} bytes, pattern byte i = i % 251");
        Console.Out.Flush();

        var folder = Path.Combine(Path.GetTempPath(), "downseed-renew-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(folder);
        var queue = Path.Combine(folder, "queue.json");
        await using var manager = new DownloadManager(new EngineSettings { Folder = folder, QueueFile = queue }, queue);
        var resolver = new OneLink(freshUrl);
        manager.SetLinkResolver(resolver);
        await manager.StartAsync();

        var row = await manager.AddAsync(new DownloadRequest
        {
            Url = expiredUrl,
            PageUrl = $"http://127.0.0.1:{port}/page/episode",
            Quality = "720p",
            Title = "renew.mp4",
            Folder = folder,
            ExpectedSize = bytes,
        });

        var clock = System.Diagnostics.Stopwatch.StartNew();
        DownloadRow last = row;
        while (clock.Elapsed.TotalSeconds < timeout)
        {
            last = manager.Rows.FirstOrDefault(r => r.Id == row.Id) ?? last;
            if (last.State is DownloadState.Done or DownloadState.Failed) break;
            await Task.Delay(200);
        }
        await manager.ShutdownAsync();

        var servedByExpired = Interlocked.Read(ref expired.Served);
        var servedByFresh = Interlocked.Read(ref fresh.Served);
        var firstRangeOnFresh = fresh.FirstRange;
        var path = Directory.EnumerateFiles(folder, "*.mp4").FirstOrDefault();
        var hash = path is null ? "no file" : Convert.ToHexString(SHA256.HashData(await File.ReadAllBytesAsync(path)));
        var size = path is null ? 0 : new FileInfo(path).Length;
        var match = hash == expected;

        Console.WriteLine($"renew: state={last.State} bytes-on-disk={size} expected={bytes}");
        Console.WriteLine($"renew: expired-served={servedByExpired} fresh-served={servedByFresh} "
            + $"fresh-first-range={firstRangeOnFresh} fresh-requests={fresh.Requests}");
        Console.WriteLine($"renew: sha256={hash}");
        Console.WriteLine($"renew: expected={expected} match={(match ? "yes" : "no")}");
        Console.WriteLine($"renew: link-resolver calls={OneLink.Calls}");
        Console.WriteLine("renew: expired ranges=" + string.Join(" | ", expired.Ranges));
        Console.WriteLine("renew: fresh ranges=" + string.Join(" | ", fresh.Ranges));
        Console.Out.Flush();
        try { Directory.Delete(folder, recursive: true); } catch (Exception) { }

        // The verdict is the promise: the row ended done, the file is the file, and the fresh link was asked for.
        var ok = last.State == DownloadState.Done && match && size == bytes && firstRangeOnFresh > 0;
        Console.WriteLine(ok ? "renew: PASS" : "renew: FAIL");
        return ok ? 0 : 1;
    }

    /// <summary>The page's answer, once: the second address and no other.</summary>
    private sealed class OneLink : ILinkResolver
    {
        private readonly string _url;
        public OneLink(string url) => _url = url;
        public static int Calls;
        public Task<LinkLookup> FreshLinkAsync(string pageUrl, string quality, CancellationToken cancellationToken)
        {
            Interlocked.Increment(ref Calls);
            return Task.FromResult(LinkLookup.Found(_url));
        }
    }

    private sealed class Server
    {
        public readonly List<string> Ranges = new();
        public long Served;
        public long FirstRange = -1;
        public int Requests;
    }

    /// <summary>
    /// A range server over one file. The expiring one answers the one-byte probe and then exactly one body request, and
    /// refuses every request after it with 403 - the shape an expired signed link has from the engine's side.
    /// </summary>
    private static Server Start(int port, byte[] body, long cutAfter, bool expiring)
    {
        var server = new Server();
        var listener = new HttpListener();
        listener.Prefixes.Add($"http://127.0.0.1:{port}/");
        listener.Start();
        _ = Task.Run(async () =>
        {
            while (listener.IsListening)
            {
                HttpListenerContext context;
                try { context = await listener.GetContextAsync(); }
                catch (Exception) { return; }
                _ = Task.Run(() =>
                {
                    try { Answer(context, body, cutAfter, expiring, server); }
                    catch (Exception) { try { context.Response.Abort(); } catch (Exception) { } }
                });
            }
        });
        return server;
    }

    private static void Answer(HttpListenerContext context, byte[] body, long cutAfter, bool expiring, Server server)
    {
        var response = context.Response;
        Interlocked.Increment(ref server.Requests);
        var range = context.Request.Headers["Range"] ?? "";
        long start = 0, end = body.Length - 1;
        if (range.StartsWith("bytes=", StringComparison.Ordinal))
        {
            var spec = range[6..].Split(',')[0].Trim();
            var dash = spec.IndexOf('-');
            if (dash > 0) long.TryParse(spec[..dash], out start);
            var tail = spec[(dash + 1)..];
            if (tail.Length > 0 && long.TryParse(tail, out var e)) end = Math.Min(e, body.Length - 1);
        }
        var probe = range.StartsWith("bytes=0-0", StringComparison.Ordinal);
        lock (server.Ranges) { if (server.Ranges.Count < 8) server.Ranges.Add((probe ? "probe " : "") + (range.Length > 0 ? range : "no range")); }
        if (expiring && !probe)
        {
            // The cut lands on the piece that starts at zero, which is the piece a person's transfer is always holding
            // when the link dies: the first bytes. Everything else is refused straight away, so the fresh link is asked
            // for the rest of that same piece - and a link that is simply asked from zero again is a restart, which is
            // the thing this measurement exists to catch.
            if (start != 0 || Interlocked.Increment(ref server.Served) > 1)
            {
                response.StatusCode = 403;
                response.ContentLength64 = 0;
                response.Close();
                return;
            }
            // The body is promised in full and cut short on the wire: a 206 that simply ends early is a valid short
            // answer the client may take as the whole file (the first version of this did exactly that and the row
            // finished at two megabytes). An expired link looks like a transfer that stops mid-body.
            var cut = (int)Math.Max(0, Math.Min(cutAfter, end - start + 1));
            response.StatusCode = range.Length > 0 ? 206 : 200;
            response.ContentType = "video/mp4";
            response.Headers["Accept-Ranges"] = "bytes";
            // A strong validator is what makes the engine take this host as segmented at all: ranges, a length and an
            // entity tag together. Without it the row is one connection, and one connection cannot be continued - a
            // restart from zero there is the correct behaviour, not the promise being broken.
            response.Headers["ETag"] = "\"renew-1\"";
            if (range.Length > 0) response.Headers["Content-Range"] = $"bytes {start}-{end}/{body.Length}";
            response.ContentLength64 = end - start + 1;
            response.SendChunked = false;
            try
            {
                response.OutputStream.Write(body, (int)start, cut);
                response.OutputStream.Flush();
                Thread.Sleep(50);
            }
            catch (Exception) { }
            try { response.Abort(); } catch (Exception) { }
            return;
        }
        else if (!expiring && Interlocked.Read(ref server.FirstRange) < 0 && !probe)
        {
            Interlocked.Exchange(ref server.FirstRange, start);
        }
        var length = (int)Math.Max(0, end - start + 1);
        response.StatusCode = range.Length > 0 ? 206 : 200;
        response.ContentType = "video/mp4";
        // A server that does not say it takes ranges is a server whose file can only be fetched from zero: the engine
        // reads the header, and without it a resume is a restart (this run's first version did exactly that).
        response.Headers["Accept-Ranges"] = "bytes";
        response.Headers["ETag"] = "\"renew-1\"";
        if (range.Length > 0)
            response.Headers["Content-Range"] = $"bytes {start}-{end}/{body.Length}";
        response.ContentLength64 = length;
        response.SendChunked = false;
        try
        {
            response.OutputStream.Write(body, (int)start, length);
            response.OutputStream.Flush();
        }
        catch (Exception) { }
        finally
        {
            try { response.Close(); } catch (Exception) { }
        }
    }

    private static string Get(Dictionary<string, string> options, string key)
        => options.TryGetValue(key, out var value) ? value : "";
}
