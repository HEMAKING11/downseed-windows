using System.Net;

namespace Downseed.Harness;

/// <summary>
/// A range server for the live job, in the same executable, so a measurement of resume and retry depends on nothing
/// outside the job: no site, no shared server, no other lane's process being alive at the right moment.
///
///   downseed-engine serve [--bytes N] [--rate R] [--rate-total R] [--port P] [--seconds S]
///                         [--cut-after N] [--refuse /p:404,/q:410] [--html /p] [--stall /p]
///
/// Every path used to answer with the same file, so a link that does not exist came back `done` with a good checksum
/// and no failure screen could be staged at all. Three switches fix that, each naming the paths it applies to:
/// --refuse gives a named path a status instead of bytes, --html gives it a page instead of a file, and --stall sends
/// the headers and then nothing. Everything not named still gets the file, so one server can stage both.
///
/// The body is a pattern, not a random file: byte i is (byte)(i % 251), so the test can hash what should have arrived
/// without holding two hundred megabytes to compare against. The rate is bytes per second for the whole server, and
/// it is what makes the kill land mid-transfer on a runner that would otherwise finish the file in a blink.
/// </summary>
internal static class ServeCommand
{
    public static int Run(Dictionary<string, string> options)
    {
        long bytes = long.TryParse(Get(options, "bytes"), out var b) && b > 0 ? b : 200L * 1024 * 1024;
        // --rate is per connection, which is how a real host limits a transfer: eight connections each held to 4 MB/s
        // is eight times the file's speed. --rate-total is the whole server, for the steps that need a transfer to
        // last a known time rather than a known speed. The comment here used to claim --rate was the whole server;
        // the code paced each connection separately, so a four-connection download ran at four times the number.
        long rate = long.TryParse(Get(options, "rate"), out var r) && r > 0 ? r : 8L * 1024 * 1024;
        long rateTotal = long.TryParse(Get(options, "rate-total"), out var rt) && rt > 0 ? rt : 0;
        var throttle = new Throttle(rateTotal);
        int port = int.TryParse(Get(options, "port"), out var p) && p > 0 ? p : 8099;
        int seconds = int.TryParse(Get(options, "seconds"), out var s) && s > 0 ? s : 900;
        // Cut one connection once, after this many bytes have left the server in total: the real disconnect a person
        // hits at two in the morning, in the one place a test can make it happen on purpose. 0 never cuts.
        long cutAfter = long.TryParse(Get(options, "cut-after"), out var c) && c > 0 ? c : 0;
        CutState cut = new(cutAfter);
        // What a named path answers with instead of the file. One server can stage a missing file, a page that is not
        // a file and a server that says nothing after its headers, all beside the working link.
        var staged = new Staged(options);

        var listener = new HttpListener();
        listener.Prefixes.Add($"http://127.0.0.1:{port}/");
        listener.Start();
        Console.WriteLine($"serve: http://127.0.0.1:{port}/file.bin, {bytes} bytes at {rate} bytes/s per connection"
            + (rateTotal > 0 ? $" and {rateTotal} bytes/s for the whole server" : "")
            + ", pattern byte i = i % 251"
            + (cutAfter > 0 ? $", cutting one connection after {cutAfter} bytes" : ""));
        if (staged.Any) Console.WriteLine("serve: staged " + staged.Describe());
        Console.Out.Flush();

        var stop = DateTime.UtcNow.AddSeconds(seconds);
        var loop = Task.Run(async () =>
        {
            while (DateTime.UtcNow < stop && listener.IsListening)
            {
                HttpListenerContext context;
                try { context = await listener.GetContextAsync().ConfigureAwait(false); }
                catch (Exception) { return; }
                _ = Task.Run(() => AnswerAsync(context, bytes, rate, throttle, cut, staged, seconds));
            }
        });

        Console.WriteLine("serve: ready");
        Console.Out.Flush();
        loop.Wait(TimeSpan.FromSeconds(seconds));
        try { listener.Stop(); } catch (Exception) { }
        // The other half of an allocation measurement. A test host runs this server in the same process as the
        // engine, so its counter answers for both; a number taken that way says nothing about the engine alone.
        if (Get(options, "alloc") == "true")
        {
            GC.Collect();
            GC.WaitForPendingFinalizers();
            GC.Collect();
            using var self = System.Diagnostics.Process.GetCurrentProcess();
            self.Refresh();
            Console.WriteLine($"ALLOC server allocated {GC.GetTotalAllocatedBytes(precise: true) / (1024.0 * 1024):0.0} MiB"
                + $" gen2 {GC.CollectionCount(2)}, working set after a forced collection"
                + $" {self.WorkingSet64 / (1024.0 * 1024):0.0} MiB");
            Console.Out.Flush();
        }
        return 0;
    }

    private sealed class CutState
    {
        private long _at;
        private long _served;
        public CutState(long at) => _at = at;
        /// <summary>The bytes this write may send before the cut, and whether the cut happens on this write.</summary>
        public (int Allowed, bool Cut) Take(int want)
        {
            long at = Interlocked.Read(ref _at);
            if (at <= 0) return (want, false);
            long served = Interlocked.Read(ref _served);
            long left = at - served;
            if (left > want) { Interlocked.Add(ref _served, want); return (want, false); }
            Interlocked.Exchange(ref _at, 0);
            return ((int)Math.Max(0, left), true);
        }
    }

    private static async Task AnswerAsync(HttpListenerContext context, long bytes, long rate, Throttle throttle, CutState cut,
        Staged staged, int seconds)
    {
        var response = context.Response;
        try
        {
            // A named path answers with what it was told to answer with, before any of the file logic runs.
            var path = Staged.Normalize(context.Request.Url?.AbsolutePath ?? "/");
            if (staged.Refuse.TryGetValue(path, out var refuseStatus))
            {
                var refused = System.Text.Encoding.UTF8.GetBytes("refused");
                response.StatusCode = refuseStatus;
                response.ContentType = "text/plain; charset=utf-8";
                response.ContentLength64 = refused.Length;
                await response.OutputStream.WriteAsync(refused).ConfigureAwait(false);
                response.Close();
                return;
            }
            if (staged.Html.Contains(path))
            {
                var page = System.Text.Encoding.UTF8.GetBytes(Staged.HtmlBody);
                response.StatusCode = 200;
                response.ContentType = "text/html; charset=utf-8";
                response.ContentLength64 = page.Length;
                await response.OutputStream.WriteAsync(page).ConfigureAwait(false);
                response.Close();
                return;
            }
            if (staged.Stall.Contains(path))
            {
                // Headers and then nothing: the client waits, and its own timeout is the branch under test.
                response.StatusCode = 200;
                response.ContentType = "application/octet-stream";
                response.AddHeader("Accept-Ranges", "bytes");
                response.ContentLength64 = bytes;
                await response.OutputStream.FlushAsync().ConfigureAwait(false);
                await Task.Delay(TimeSpan.FromSeconds(seconds)).ConfigureAwait(false);
                try { response.Abort(); } catch (Exception) { }
                return;
            }
            long from = 0, to = bytes - 1;
            bool ranged = false;
            string? range = context.Request.Headers["Range"];
            if (!string.IsNullOrEmpty(range) && range.StartsWith("bytes=", StringComparison.Ordinal))
            {
                // One range only: the engine asks for a single span per request, and a server that silently answered
                // a multi-range request with one span would look like a server that ignores ranges.
                string span = range[6..].Split(',')[0];
                int dash = span.IndexOf('-');
                if (dash > 0)
                {
                    if (long.TryParse(span[..dash], out var start)) from = start;
                    if (long.TryParse(span[(dash + 1)..], out var end)) to = Math.Min(end, bytes - 1);
                    ranged = true;
                }
            }
            if (from > to) { response.StatusCode = 416; response.Close(); return; }

            long length = to - from + 1;
            response.StatusCode = ranged ? 206 : 200;
            response.ContentType = "application/octet-stream";
            response.AddHeader("Accept-Ranges", "bytes");
            response.AddHeader("ETag", "\"pattern-251\"");
            if (ranged) response.AddHeader("Content-Range", $"bytes {from}-{to}/{bytes}");
            response.ContentLength64 = length;

            var buffer = new byte[64 * 1024];
            long at = from;
            var clock = System.Diagnostics.Stopwatch.StartNew();
            long sent = 0;
            while (at <= to)
            {
                int want = (int)Math.Min(buffer.Length, to - at + 1);
                var (allowed, doCut) = cut.Take(want);
                for (int i = 0; i < allowed; i++) buffer[i] = (byte)((at + i) % 251);
                if (allowed > 0) await response.OutputStream.WriteAsync(buffer.AsMemory(0, allowed)).ConfigureAwait(false);
                at += allowed;
                sent += allowed;
                if (doCut)
                {
                    // Cut without announcing it, the way a bad line does: the engine has to notice by itself.
                    try { response.Abort(); } catch (Exception) { }
                    return;
                }
                if (allowed < want) return;
                // This connection's own pace, so a fast runner cannot finish the file before the job has had a
                // chance to kill the process.
                double due = sent / (double)rate;
                double behind = due - clock.Elapsed.TotalSeconds;
                if (behind > 0.005) await Task.Delay(TimeSpan.FromSeconds(behind)).ConfigureAwait(false);
                // And the server-wide budget, when one was asked for: every connection shares one clock, so the file
                // arrives at that rate whatever the client does with connections.
                await throttle.WaitAsync(allowed).ConfigureAwait(false);
            }
            response.Close();
        }
        catch (Exception)
        {
            // A client that was killed mid-body lands here. That is the test working, not a failure of the server.
            try { response.Abort(); } catch (Exception) { }
        }
    }

    /// <summary>
    /// The paths a server was told to treat differently, and how. Everything else is the file, so a single server can
    /// put a working link beside a missing one and beside a page that is not a file.
    /// </summary>
    private sealed class Staged
    {
        public const string HtmlBody =
            "<!doctype html><html lang=\"ar\" dir=\"rtl\"><head><meta charset=\"utf-8\"><title>صفحة مش ملف</title></head>"
            + "<body><h1>الصفحة دي مش ملف</h1><p>مفيش حاجة تتحمّل من هنا.</p></body></html>";

        public Dictionary<string, int> Refuse { get; } = new(StringComparer.OrdinalIgnoreCase);
        public HashSet<string> Html { get; } = new(StringComparer.OrdinalIgnoreCase);
        public HashSet<string> Stall { get; } = new(StringComparer.OrdinalIgnoreCase);

        public bool Any => Refuse.Count > 0 || Html.Count > 0 || Stall.Count > 0;

        public Staged(Dictionary<string, string> options)
        {
            // --refuse /nope.bin:404,/gone.bin:410 - the status is after the last colon, so a path may contain one.
            foreach (var item in Split(options, "refuse"))
            {
                int colon = item.LastIndexOf(':');
                if (colon <= 0) continue;
                if (!int.TryParse(item[(colon + 1)..], out var status) || status < 100 || status > 599) continue;
                Refuse[Normalize(item[..colon])] = status;
            }
            foreach (var item in Split(options, "html")) Html.Add(Normalize(item));
            foreach (var item in Split(options, "stall")) Stall.Add(Normalize(item));
        }

        private static IEnumerable<string> Split(Dictionary<string, string> o, string key) =>
            o.TryGetValue(key, out var v) && v.Length > 0 && v != "true"
                ? v.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                : Array.Empty<string>();

        public static string Normalize(string path) => path.StartsWith('/') ? path : "/" + path;

        public string Describe()
        {
            var parts = new List<string>();
            foreach (var (p, status) in Refuse) parts.Add(p + "=" + status);
            foreach (var p in Html) parts.Add(p + "=html");
            foreach (var p in Stall) parts.Add(p + "=stall");
            return string.Join(" ", parts);
        }
    }

    /// <summary>
    /// One clock and one byte count for the whole server: a connection waits until the bytes it has sent are due at
    /// the total rate. Zero means no total budget and every connection is held only to its own rate.
    /// </summary>
    private sealed class Throttle
    {
        private readonly long _rate;
        private readonly System.Diagnostics.Stopwatch _clock = System.Diagnostics.Stopwatch.StartNew();
        private long _sent;
        public Throttle(long rate) => _rate = rate;
        public async Task WaitAsync(int bytes)
        {
            if (_rate <= 0 || bytes <= 0) return;
            long total = Interlocked.Add(ref _sent, bytes);
            double due = total / (double)_rate;
            double behind = due - _clock.Elapsed.TotalSeconds;
            if (behind > 0.005) await Task.Delay(TimeSpan.FromSeconds(behind)).ConfigureAwait(false);
        }
    }

    private static string Get(Dictionary<string, string> o, string key) => o.TryGetValue(key, out var v) ? v : "";
}
