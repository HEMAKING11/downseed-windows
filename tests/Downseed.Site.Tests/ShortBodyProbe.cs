using System.Net;
using System.Net.Sockets;
using System.Text;
using Downseed.Site;
using Xunit;

namespace Downseed.Site.Tests;

/// <summary>
/// A body that stops before the length it declared is a dropped connection, and it is retried as one.
/// Measured 2026-12-15: this arrived as <c>HttpIOException</c>, escaped every catch in the transport, and came out of
/// the scan as "unexpected error: HttpIOException" - the generic sentence, no retry. The film page is 164,510 bytes
/// and its first download block starts at 79,766, so a body cut short reads as a page that carries no download.
/// </summary>
public sealed class ShortBodyTests
{
    private static int ServeOnce(byte[] head, byte[] body, int send)
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        _ = Task.Run(async () =>
        {
            using var client = await listener.AcceptTcpClientAsync();
            using var stream = client.GetStream();
            await stream.ReadAsync(new byte[4096]);
            await stream.WriteAsync(head);
            await stream.WriteAsync(body.AsMemory(0, Math.Min(send, body.Length)));
            await stream.FlushAsync();
            client.Client.Shutdown(SocketShutdown.Both);
            client.Close();
            listener.Stop();
        });
        return port;
    }

    private static byte[] Head(int length) => Encoding.ASCII.GetBytes(
        "HTTP/1.1 200 OK\r\nContent-Type: text/html; charset=utf-8\r\nContent-Length: " + length + "\r\nConnection: close\r\n\r\n");

    [Fact]
    public async Task A_body_shorter_than_its_declared_length_is_a_dropped_connection()
    {
        var page = Encoding.UTF8.GetBytes("<html><body>" + new string('x', 2000) + "</body></html>");
        var port = ServeOnce(Head(page.Length), page, 500);

        using var http = new SiteHttp("probe/1.0");
        var ex = await Assert.ThrowsAsync<SiteHttpException>(() => http.GetAsync("http://127.0.0.1:" + port + "/x"));
        Assert.Equal(SiteFailureKind.NoConnection, ex.Kind);
    }

    [Fact]
    public async Task A_whole_body_is_not_mistaken_for_a_short_one()
    {
        var page = Encoding.UTF8.GetBytes("<html><body>" + new string('x', 2000) + "</body></html>");
        var port = ServeOnce(Head(page.Length), page, page.Length);

        using var http = new SiteHttp("probe/1.0");
        var r = await http.GetAsync("http://127.0.0.1:" + port + "/x");
        Assert.Equal(200, r.Status);
        Assert.Equal(page.Length, r.Body.Length);
    }
}
