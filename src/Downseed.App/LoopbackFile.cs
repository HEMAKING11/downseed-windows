using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;

namespace Downseed.App;

/// <summary>
/// One file served from 127.0.0.1 with ranges and a stable ETag, so a transfer can be proven end to end without
/// the site. It binds the loopback address only, answers GET and HEAD only, and knows one path.
///
/// TEST HARNESS ONLY: nothing in the app creates this outside a mock mode.
/// </summary>
internal sealed class LoopbackFile : IDisposable
{
    private readonly TcpListener _listener;
    private readonly byte[] _bytes;
    private readonly CancellationTokenSource _stop = new();
    private readonly int _bytesPerSecond;
    private long _served;

    /// <param name="size">How many bytes the fixture holds.</param>
    /// <param name="bytesPerSecond">0 for loopback speed. Anything else makes the transfer take that long, so a
    /// harness can catch it mid-file instead of watching a 256 KB file finish in the time it takes to block a save.
    /// A fixture that is still moving when something interrupts it is the only way to prove a resume from a part
    /// file: at loopback speed there is nothing left to resume.</param>
    public LoopbackFile(int size = 262144, int bytesPerSecond = 0)
    {
        _bytesPerSecond = bytesPerSecond;
        _bytes = new byte[size];
        for (var i = 0; i < size; i++) _bytes[i] = (byte)(i % 251);
        _listener = new TcpListener(IPAddress.Loopback, 0);
        _listener.Start();
        Port = ((IPEndPoint)_listener.LocalEndpoint).Port;
        _ = Task.Run(AcceptAsync);
    }

    public int Port { get; }

    public string Url => "http://127.0.0.1:" + Port + "/fixture.bin";

    public int Length => _bytes.Length;

    /// <summary>Bytes actually written to a socket, across every request. A resume that asks for the remaining
    /// bytes shows a total close to one file; a resume that silently starts over shows close to two.</summary>
    public long Served => Interlocked.Read(ref _served);

    public string Sha256 => Convert.ToHexString(SHA256.HashData(_bytes)).ToLowerInvariant();

    private async Task AcceptAsync()
    {
        while (!_stop.IsCancellationRequested)
        {
            TcpClient client;
            try
            {
                client = await _listener.AcceptTcpClientAsync(_stop.Token);
            }
            catch
            {
                return;
            }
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

                var range = "";
                foreach (var line in text.Split("\r\n"))
                    if (line.StartsWith("Range:", StringComparison.OrdinalIgnoreCase))
                        range = line[6..].Trim();

                long start = 0;
                long end = _bytes.Length - 1;
                var partial = false;
                if (range.StartsWith("bytes=", StringComparison.OrdinalIgnoreCase))
                {
                    var spec = range[6..].Split(',')[0].Trim();
                    var dash = spec.IndexOf('-');
                    if (dash >= 0)
                    {
                        long.TryParse(spec[..dash], out start);
                        var tail = spec[(dash + 1)..];
                        if (tail.Length > 0) long.TryParse(tail, out end);
                        partial = true;
                    }
                }

                if (start < 0) start = 0;
                if (end >= _bytes.Length) end = _bytes.Length - 1;
                var count = (int)Math.Max(0, end - start + 1);

                var reply = new StringBuilder();
                reply.Append(partial ? "HTTP/1.1 206 Partial Content\r\n" : "HTTP/1.1 200 OK\r\n");
                reply.Append("Content-Type: application/octet-stream\r\n");
                reply.Append("Accept-Ranges: bytes\r\n");
                reply.Append("ETag: \"fixture-1\"\r\n");
                reply.Append("Content-Length: ").Append(count).Append("\r\n");
                if (partial)
                    reply.Append("Content-Range: bytes ").Append(start).Append('-').Append(end).Append('/').Append(_bytes.Length).Append("\r\n");
                reply.Append("Connection: close\r\n\r\n");

                var headBytes = Encoding.ASCII.GetBytes(reply.ToString());
                await stream.WriteAsync(headBytes, 0, headBytes.Length);
                if (!string.Equals(method, "HEAD", StringComparison.OrdinalIgnoreCase))
                {
                    if (_bytesPerSecond <= 0)
                    {
                        await stream.WriteAsync(_bytes, (int)start, count);
                        Interlocked.Add(ref _served, count);
                    }
                    }
                    else
                    {
                        // A slice every 100 ms: the engine sees a live transfer, and a shutdown lands in the middle
                        // of one instead of after it.
                        var slice = Math.Max(1024, _bytesPerSecond / 10);
                        var sent = 0;
                        while (sent < count && !_stop.IsCancellationRequested)
                        {
                            var take = Math.Min(slice, count - sent);
                            await stream.WriteAsync(_bytes, (int)start + sent, take);
                            await stream.FlushAsync();
                            Interlocked.Add(ref _served, take);
                            sent += take;
                            if (sent < count) await Task.Delay(100, _stop.Token);
                        }
                    }
                }
                await stream.FlushAsync();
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
