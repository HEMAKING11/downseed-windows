using System.Net;
using System.Net.Sockets;
using System.Text;

namespace Downseed.Core.Tests;

/// <summary>
/// A local HTTP server that answers the way the CDN does (206 + strong ETag + Content-Range) so the engine takes
/// its segmented path, or 200 + Content-Length when SingleMode is set. It can stall on demand.
/// </summary>
public sealed class FakeRangeServer : IDisposable
{
    private readonly TcpListener _listener;
    private readonly CancellationTokenSource _cts = new();
    private int _requests;

    public long Total = 8L * 1024 * 1024;
    public int WriteChunk = 64 * 1024;
    public int DelayPerChunkMs;
    /// <summary>Answer 200 + Content-Length and ignore Range: the engine calls this a single-connection file.</summary>
    public bool SingleMode;
    /// <summary>Stall (headers, then nothing) on exactly this request number. 0 = never.</summary>
    public int StallOnlyRequest;

    public FakeRangeServer()
    {
        _listener = new TcpListener(IPAddress.Loopback, 0);
        _listener.Start();
        Port = ((IPEndPoint)_listener.LocalEndpoint).Port;
        _ = Task.Run(AcceptLoopAsync);
    }

    public int Port { get; }
    public string Url => "http://127.0.0.1:" + Port + "/file.mp4";
    public int Requests => Volatile.Read(ref _requests);

    private async Task AcceptLoopAsync()
    {
        while (!_cts.IsCancellationRequested)
        {
            TcpClient client;
            try { client = await _listener.AcceptTcpClientAsync(_cts.Token); }
            catch { return; }
            _ = Task.Run(() => HandleAsync(client));
        }
    }

    private async Task HandleAsync(TcpClient client)
    {
        using (client)
        {
            try
            {
                var stream = client.GetStream();
                using var reader = new StreamReader(stream, Encoding.ASCII, false, 4096, leaveOpen: true);
                if (await reader.ReadLineAsync() is null) return;
                var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                string line;
                while (!string.IsNullOrEmpty(line = await reader.ReadLineAsync()))
                {
                    var i = line.IndexOf(':');
                    if (i > 0) headers[line[..i].Trim()] = line[(i + 1)..].Trim();
                }

                int n = Interlocked.Increment(ref _requests);
                long start = 0, end = Total - 1;
                bool ranged = !SingleMode;
                if (ranged && headers.TryGetValue("Range", out var range) && range.StartsWith("bytes=", StringComparison.Ordinal))
                {
                    var parts = range[6..].Split('-');
                    long.TryParse(parts[0], out start);
                    if (parts.Length > 1 && long.TryParse(parts[1], out var e)) end = e;
                }
                if (end >= Total) end = Total - 1;
                long length = end - start + 1;

                var head = ranged
                    ? "HTTP/1.1 206 Partial Content\r\nContent-Type: video/mp4\r\nContent-Range: bytes " + start + "-" + end + "/" + Total
                      + "\r\nETag: \"v1\"\r\nAccept-Ranges: bytes\r\nContent-Length: " + length + "\r\n\r\n"
                    : "HTTP/1.1 200 OK\r\nContent-Type: video/mp4\r\nContent-Length: " + Total + "\r\n\r\n";
                await stream.WriteAsync(Encoding.ASCII.GetBytes(head), _cts.Token);
                await stream.FlushAsync(_cts.Token);

                if (StallOnlyRequest == n)
                {
                    await Task.Delay(Timeout.Infinite, _cts.Token).ContinueWith(_ => { });
                    return;
                }

                var buffer = new byte[WriteChunk];
                long pos = start;
                long last = ranged ? end : Total - 1;
                while (pos <= last && !_cts.IsCancellationRequested)
                {
                    int want = (int)Math.Min(buffer.Length, last - pos + 1);
                    await stream.WriteAsync(buffer.AsMemory(0, want), _cts.Token);
                    await stream.FlushAsync(_cts.Token);
                    pos += want;
                    if (DelayPerChunkMs > 0) await Task.Delay(DelayPerChunkMs, _cts.Token);
                }
            }
            catch { }
        }
    }

    public void Dispose()
    {
        _cts.Cancel();
        try { _listener.Stop(); } catch { }
    }
}
