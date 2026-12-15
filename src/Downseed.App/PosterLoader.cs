using SixLabors.ImageSharp;

namespace Downseed.App;

/// <summary>
/// Turns a poster URL into png bytes. The site serves webp, which WinUI cannot decode on a clean Windows,
/// so the bytes are decoded here with ImageSharp and re-encoded as png. Results are cached per URL.
/// This class never touches XAML: a BitmapImage has thread affinity, so the caller builds it on the UI thread.
/// </summary>
public static class PosterLoader
{
    /// <summary>The host of an address, for a log line: a poster's path can carry a title, a host cannot carry a token.</summary>
    private static string HostOf(string url)
    {
        try { return new Uri(url, UriKind.Absolute).Host; }
        catch (Exception) { return "(not an address)"; }
    }

    /// <summary>
    /// Scheme and port with the host, for a log line: a connection that fails to the right host on the wrong port looks
    /// exactly like a host that is down, and the two have different fixes. A path is a title, so it never appears.
    /// </summary>
    private static string EndpointOf(string url)
    {
        try
        {
            var uri = new Uri(url, UriKind.Absolute);
            return uri.Scheme + "://" + uri.Host + ":" + uri.Port;
        }
        catch (Exception) { return "(not an address)"; }
    }


    // A poster that will not arrive must fail fast, and it must be the client the site already answers.
    //
    // Measured 2026-12-15, twice, and the first measurement was wrong: a fetch reported as pending ninety-two seconds
    // had been waiting for a slot in the gate below, not for the network - the clock started before the wait. What the
    // same run did establish is that no poster request ever reached the server (zero /wp-content/ lines in its log)
    // and that the failure was an HttpRequestException, which a timeout is not. This client had no User-Agent at all
    // while every page request in the app presents one, so the image host was being asked by a client it had never met.
    // It now carries the site's own User-Agent and the same decompression, and the failure line names the transport
    // reason instead of the wrapper, so the next run says which of name resolution, TLS, a proxy or the connection it was.
    // It is the site's own handler configuration now, not a second one built by hand. A picture and a page go to the
    // same host through the same TLS, proxy and connection settings; a caller that needs redirects or a cookie jar asks
    // for them at the one place that builds handlers, so the two cannot drift apart again.
    private static readonly HttpClient Http = new(Downseed.Site.SiteHttp.NewHandler(followRedirects: true))
    {
        Timeout = TimeSpan.FromSeconds(6),
    };

    static PosterLoader()
    {
        Http.DefaultRequestHeaders.UserAgent.ParseAdd(Downseed.Site.SiteHttp.DefaultUserAgent);
        Http.DefaultRequestHeaders.Accept.ParseAdd("image/avif,image/webp,image/apng,image/*,*/*;q=0.8");
        Http.DefaultRequestHeaders.AcceptLanguage.ParseAdd("ar,en;q=0.8");
    }

    /// <summary>
    /// What went wrong underneath, in words a log may carry: the transport reason and the inner exception's type.
    /// No address, no path - a poster's path is a title.
    /// </summary>
    private static string CauseOf(Exception ex)
    {
        var inner = ex.InnerException;
        var named = ex is HttpRequestException http ? " http=" + http.HttpRequestError : "";
        if (inner is null) return named;
        // The socket's own reason: refused, reset and timed out are three different faults with three different fixes,
        // and the wrapper exception does not say which. The enum's name carries no address.
        var socket = inner as System.Net.Sockets.SocketException;
        return named + " inner=" + inner.GetType().Name + (socket is null ? "" : " socket=" + socket.SocketErrorCode);
    }
    // Bounded, because an unbounded one is a leak with a friendly name: every poster the app has ever drawn stayed in
    // memory for the life of the process. The cap is generous for a screen (two pages of cards) and small enough that a
    // long session cannot grow it.
    private const int CacheLimit = 160;
    private static readonly Dictionary<string, byte[]?> Cache = new(StringComparer.Ordinal);
    private static readonly Queue<string> CacheOrder = new();
    private static readonly SemaphoreSlim Gate = new(4);

    public static async Task<byte[]?> LoadPngAsync(string url)
    {
        lock (Cache) if (Cache.TryGetValue(url, out var cached)) return cached;

        await Gate.WaitAsync().ConfigureAwait(false);
        // The clock starts after the gate: a wait for a free slot is not time the network spent, and reporting it as
        // such sent one whole investigation after the wrong suspect.
        var clock = System.Diagnostics.Stopwatch.StartNew();
        try
        {
            byte[] bytes;
            try
            {
                using var resp = await Http.GetAsync(url, HttpCompletionOption.ResponseContentRead).ConfigureAwait(false);
                // Whether the picture arrived from the address it was asked for or from somewhere else: a site that hands
                // its images to a CDN, and a network that cannot reach that CDN, is an environment answer and not an
                // app one - and the two have different fixes. A host, never a path.
                var landed = resp.RequestMessage?.RequestUri?.Host ?? "";
                if (landed.Length > 0 && !string.Equals(landed, HostOf(url), StringComparison.OrdinalIgnoreCase))
                    Diag.Log("poster: redirected to host=" + landed + " ms=" + clock.ElapsedMilliseconds);
                resp.EnsureSuccessStatusCode();
                bytes = await resp.Content.ReadAsByteArrayAsync().ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                Diag.Log("poster: fetch failed " + ex.GetType().Name + CauseOf(ex) + " at=" + EndpointOf(url)
                         + " host=" + HostOf(url) + " ms=" + clock.ElapsedMilliseconds);
                Remember(url, null);
                return null;
            }
            Diag.Log("poster: fetch ok bytes=" + bytes.Length + " ms=" + clock.ElapsedMilliseconds);

            byte[] png;
            try
            {
                using var image = Image.Load(bytes);
                using var output = new MemoryStream();
                await image.SaveAsPngAsync(output).ConfigureAwait(false);
                png = output.ToArray();
            }
            catch (Exception ex)
            {
                Diag.Log("poster: decode failed " + ex.GetType().Name + " ms=" + clock.ElapsedMilliseconds + " " + url);
                Remember(url, null);
                return null;
            }

            Diag.Log("poster: decode ok png=" + png.Length + " ms=" + clock.ElapsedMilliseconds);
            Remember(url, png);
            return png;
        }
        finally
        {
            Gate.Release();
        }
    }

    private static void Remember(string url, byte[]? png)
    {
        lock (Cache)
        {
            if (!Cache.ContainsKey(url)) CacheOrder.Enqueue(url);
            Cache[url] = png;
            while (CacheOrder.Count > CacheLimit)
            {
                var oldest = CacheOrder.Dequeue();
                Cache.Remove(oldest);
            }
        }
    }
}
