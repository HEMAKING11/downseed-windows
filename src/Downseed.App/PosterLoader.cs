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


    // A poster that will not arrive must fail fast. Measured 2026-12-15: a fetch was still pending ninety-two seconds
    // after it started and the only reason it ended was the app closing - and HttpClient's own timeout does not cover
    // name resolution, which is where a redirected host can hang. The client carries the site's User-Agent as well,
    // because an image host is entitled to answer one client and not another.
    private static readonly HttpClient Http = new(new HttpClientHandler { AutomaticDecompression = System.Net.DecompressionMethods.All })
    {
        Timeout = TimeSpan.FromSeconds(6),
    };
    private static readonly Dictionary<string, byte[]?> Cache = new(StringComparer.Ordinal);
    private static readonly SemaphoreSlim Gate = new(4);

    public static async Task<byte[]?> LoadPngAsync(string url)
    {
        lock (Cache) if (Cache.TryGetValue(url, out var cached)) return cached;

        var clock = System.Diagnostics.Stopwatch.StartNew();
        await Gate.WaitAsync().ConfigureAwait(false);
        try
        {
            byte[] bytes;
            try
            {
                bytes = await Http.GetByteArrayAsync(url).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                Diag.Log("poster: fetch failed " + ex.GetType().Name + " host=" + HostOf(url) + " ms=" + clock.ElapsedMilliseconds);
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
        lock (Cache) Cache[url] = png;
    }
}
