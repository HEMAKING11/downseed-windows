using Microsoft.UI.Xaml.Media.Imaging;
using SixLabors.ImageSharp;
using Windows.Storage.Streams;

namespace Downseed.App;

/// <summary>
/// Loads a poster into a BitmapImage. The site serves webp, which WinUI cannot decode on a clean Windows,
/// so the bytes are decoded here and re-encoded as png for the XAML image. Results are cached per URL.
/// </summary>
public static class PosterLoader
{
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(15) };
    private static readonly Dictionary<string, BitmapImage?> Cache = new(StringComparer.Ordinal);
    private static readonly SemaphoreSlim Gate = new(4);

    public static async Task<BitmapImage?> LoadAsync(string url)
    {
        lock (Cache) if (Cache.TryGetValue(url, out var cached)) return cached;

        Diag.Log("poster: start " + url);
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
                Diag.Log("poster: fetch failed " + ex.GetType().Name + " " + url);
                Remember(url, null);
                return null;
            }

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
                Diag.Log("poster: decode failed " + ex.GetType().Name + " " + url);
                Remember(url, null);
                return null;
            }

            var bitmap = new BitmapImage();
            using var stream = new InMemoryRandomAccessStream();
            using (var writer = new DataWriter(stream.GetOutputStreamAt(0)))
            {
                writer.WriteBytes(png);
                await writer.StoreAsync();
                await writer.FlushAsync();
                writer.DetachStream();
            }
            stream.Seek(0);
            await bitmap.SetSourceAsync(stream);
            Remember(url, bitmap);
            return bitmap;
        }
        finally
        {
            Gate.Release();
        }
    }

    private static void Remember(string url, BitmapImage? image)
    {
        lock (Cache) Cache[url] = image;
    }
}
