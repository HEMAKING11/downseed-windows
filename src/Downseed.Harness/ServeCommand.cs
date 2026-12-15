using System.Net;

namespace Downseed.Harness;

/// <summary>
/// A range server for the live job, in the same executable, so a measurement of resume and retry depends on nothing
/// outside the job: no site, no shared server, no other lane's process being alive at the right moment.
///
///   downseed-engine serve [--bytes N] [--rate R] [--port P] [--seconds S]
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
        long rate = long.TryParse(Get(options, "rate"), out var r) && r > 0 ? r : 8L * 1024 * 1024;
        int port = int.TryParse(Get(options, "port"), out var p) && p > 0 ? p : 8099;
        int seconds = int.TryParse(Get(options, "seconds"), out var s) && s > 0 ? s : 900;

        var listener = new HttpListener();
        listener.Prefixes.Add($"http://127.0.0.1:{port}/");
        listener.Start();
        Console.WriteLine($"serve: http://127.0.0.1:{port}/file.bin, {bytes} bytes at {rate} bytes/s, pattern byte i = i % 251");
        Console.Out.Flush();

        var stop = DateTime.UtcNow.AddSeconds(seconds);
        var loop = Task.Run(async () =>
        {
            while (DateTime.UtcNow < stop && listener.IsListening)
            {
                HttpListenerContext context;
                try { context = await listener.GetContextAsync().ConfigureAwait(false); }
                catch (Exception) { return; }
                _ = Task.Run(() => AnswerAsync(context, bytes, rate));
            }
        });

        Console.WriteLine("serve: ready");
        Console.Out.Flush();
        loop.Wait(TimeSpan.FromSeconds(seconds));
        try { listener.Stop(); } catch (Exception) { }
        return 0;
    }

    private static async Task AnswerAsync(HttpListenerContext context, long bytes, long rate)
    {
        var response = context.Response;
        try
        {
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
                for (int i = 0; i < want; i++) buffer[i] = (byte)((at + i) % 251);
                await response.OutputStream.WriteAsync(buffer.AsMemory(0, want)).ConfigureAwait(false);
                at += want;
                sent += want;
                // Throttle to the rate for the whole server: sleep until the bytes sent are due, so a fast runner
                // cannot finish the file before the job has had a chance to kill the process.
                double due = sent / (double)rate;
                double behind = due - clock.Elapsed.TotalSeconds;
                if (behind > 0.005) await Task.Delay(TimeSpan.FromSeconds(behind)).ConfigureAwait(false);
            }
            response.Close();
        }
        catch (Exception)
        {
            // A client that was killed mid-body lands here. That is the test working, not a failure of the server.
            try { response.Abort(); } catch (Exception) { }
        }
    }

    private static string Get(Dictionary<string, string> o, string key) => o.TryGetValue(key, out var v) ? v : "";
}
