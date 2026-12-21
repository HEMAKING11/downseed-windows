#if DOWNSEED_SHOTS
using System.Net;
using System.Net.Sockets;
using System.Text;

namespace Downseed.App;

/// <summary>
/// Fifty files served from 127.0.0.1, so a queue of fifty rows can be measured without the site. One listener, any
/// path, ranges and a stable ETag per path: the point is the queue's own throughput, not the network's.
///
/// TEST HARNESS ONLY: nothing in the app creates this outside the perf mode.
/// </summary>
internal sealed class LoopbackMany : IDisposable
{
    private readonly TcpListener _listener;
    private readonly CancellationTokenSource _stop = new();
    private readonly byte[] _bytes;
    private long _requests;

    public LoopbackMany(int size = 65536)
    {
        _bytes = new byte[size];
        for (var i = 0; i < size; i++) _bytes[i] = (byte)(i % 251);
        _listener = new TcpListener(IPAddress.Loopback, 0);
        _listener.Start();
        Port = ((IPEndPoint)_listener.LocalEndpoint).Port;
        _ = Task.Run(AcceptAsync);
    }

    public int Port { get; }

    public int Length => _bytes.Length;

    /// <summary>Requests answered, which is how the mode says every row really came through this server.</summary>
    public long Requests => Interlocked.Read(ref _requests);

    public string UrlFor(int index) => "http://127.0.0.1:" + Port + "/f" + index + ".bin";

    private async Task AcceptAsync()
    {
        while (!_stop.IsCancellationRequested)
        {
            TcpClient client;
            try { client = await _listener.AcceptTcpClientAsync(_stop.Token); }
            catch { return; }
            _ = Task.Run(() => ServeAsync(client));
        }
    }

    private async Task ServeAsync(TcpClient client)
    {
        using (client)
        {
            try
            {
                var stream = client.GetStream();
                var head = new StringBuilder();
                var buffer = new byte[2048];
                while (!head.ToString().Contains("\r\n\r\n"))
                {
                    var read = await stream.ReadAsync(buffer, 0, buffer.Length);
                    if (read <= 0) return;
                    head.Append(Encoding.ASCII.GetString(buffer, 0, read));
                    if (head.Length > 16384) return;
                }

                var text = head.ToString();
                var firstLine = text.Split("\r\n")[0].Split(' ');
                if (firstLine.Length < 2) return;
                var method = firstLine[0];
                var path = firstLine[1];

                long start = 0;
                long end = _bytes.Length - 1;
                var partial = false;
                foreach (var line in text.Split("\r\n"))
                {
                    if (!line.StartsWith("Range:", StringComparison.OrdinalIgnoreCase)) continue;
                    var spec = line[6..].Trim();
                    if (!spec.StartsWith("bytes=", StringComparison.OrdinalIgnoreCase)) continue;
                    spec = spec[6..].Split(',')[0].Trim();
                    var dash = spec.IndexOf('-');
                    if (dash < 0) continue;
                    long.TryParse(spec[..dash], out start);
                    var tail = spec[(dash + 1)..];
                    if (tail.Length > 0) long.TryParse(tail, out end);
                    partial = true;
                }
                if (start < 0) start = 0;
                if (end >= _bytes.Length) end = _bytes.Length - 1;
                var count = (int)Math.Max(0, end - start + 1);

                var reply = new StringBuilder();
                reply.Append(partial ? "HTTP/1.1 206 Partial Content\r\n" : "HTTP/1.1 200 OK\r\n");
                reply.Append("Content-Type: application/octet-stream\r\n");
                reply.Append("Accept-Ranges: bytes\r\n");
                reply.Append("ETag: \"perf").Append(path).Append("\"\r\n");
                reply.Append("Content-Length: ").Append(count).Append("\r\n");
                if (partial)
                    reply.Append("Content-Range: bytes ").Append(start).Append('-').Append(end).Append('/').Append(_bytes.Length).Append("\r\n");
                reply.Append("Connection: close\r\n\r\n");

                var headBytes = Encoding.ASCII.GetBytes(reply.ToString());
                await stream.WriteAsync(headBytes, 0, headBytes.Length);
                if (!string.Equals(method, "HEAD", StringComparison.OrdinalIgnoreCase))
                    await stream.WriteAsync(_bytes, (int)start, count);
                await stream.FlushAsync();
                Interlocked.Increment(ref _requests);
            }
            catch
            {
                // One connection: the engine decides what a broken answer means.
            }
        }
    }

    public void Dispose()
    {
        _stop.Cancel();
        try { _listener.Stop(); } catch { /* already stopped */ }
    }
}
#endif
