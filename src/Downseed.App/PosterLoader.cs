using SixLabors.ImageSharp;

namespace Downseed.App;

/// <summary>
/// Turns a poster URL into png bytes. The site serves webp, which WinUI cannot decode on a clean Windows,
/// so the bytes are decoded here with ImageSharp and re-encoded as png. Results are cached per URL.
/// This class never touches XAML: a BitmapImage has thread affinity, so the caller builds it on the UI thread.
/// </summary>
public static class PosterLoader
{
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(15) };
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
                // A stand-in in a shots run is a file on this machine, not an address: the art the site serves cannot be
                // reached from a runner, and a frame whose cards are empty plates cannot answer what it was taken for.
                bytes = Path.IsPathRooted(url) && File.Exists(url)
                    ? await File.ReadAllBytesAsync(url).ConfigureAwait(false)
                    : await Http.GetByteArrayAsync(url).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                Diag.Log("poster: fetch failed " + ex.GetType().Name + " ms=" + clock.ElapsedMilliseconds + " " + url);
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
