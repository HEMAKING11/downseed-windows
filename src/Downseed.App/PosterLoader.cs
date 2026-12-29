using SixLabors.ImageSharp;
using SixLabors.ImageSharp.Processing;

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
    // Counters, so the picture work can be described in seconds and processor time instead of felt. Main's report:
    // the app keeps fetching and decoding posters for about a minute after it opens, at roughly three hundred and forty
    // per cent of one core. These numbers either confirm that or refute it, and either way they are what the next change
    // is judged against.
    private static int _fetches, _decodes, _fails, _asks, _hits, _transcodes, _joined;

    /// <summary>How wide the copy a tint is read from is: 32 pixels is 1024 of them, which is all an average needs.</summary>
    private const int TintWidth = 32;

    /// <summary>
    /// The colour of each poster the app has already drawn, by address. Bounded like the picture cache: a long session
    /// must not grow it, and a tint that is forgotten is a tint that is read again from the next decode.
    /// </summary>
    private static readonly Dictionary<string, Downseed.Core.PosterTint.Tint> Tints = new(StringComparer.Ordinal);
    private const int MaxTints = 512;

    /// <summary>The colour of a poster the app has already drawn, or null when it has not seen that poster.</summary>
    public static Downseed.Core.PosterTint.Tint? TintFor(string url)
    {
        lock (Tints) return Tints.TryGetValue(url, out var tint) ? tint : null;
    }

    /// <summary>
    /// Raised the first time a poster's colour is known, with the address it belongs to. A page that wants its own light
    /// from a picture cannot ask for the colour before the picture has been decoded - the tint is read from the decode -
    /// so it asks once and hears back. Raised on whatever thread finished the decode; a subscriber that draws must
    /// marshal.
    /// </summary>
    public static event Action<string>? TintReady;

    private static void RememberTint(string url, Downseed.Core.PosterTint.Tint tint)
    {
        lock (Tints)
        {
            if (Tints.Count >= MaxTints) Tints.Clear();
            Tints[url] = tint;
        }
        try { TintReady?.Invoke(url); } catch { /* a subscriber's failure is not the loader's */ }
    }
    // Which addresses were asked for. A total that counts repeats cannot say whether the cache works or whether the
    // same card is being built again: one number beside the total answers that, and it was the first question the
    // 821-fetch line raised. Bounded like the cache, because a set of every address a long session has seen is a leak
    // with the same friendly name.
    private const int AskLimit = 20000;
    private static readonly HashSet<string> Asked = new(StringComparer.Ordinal);
    private static int _unique;
    private static long _decodeMs, _imageBytes;
    private static long _firstAt, _lastAt, _cpuAtFirst, _cpuAtLast;

    /// <summary>One line about the picture work: how much of it, over how long, and what it cost in processor time.</summary>
    public static string Describe()
    {
        var window = _firstAt == 0 || _lastAt < _firstAt ? 0 : (_lastAt - _firstAt) / 1000.0;
        var cpu = _cpuAtFirst == 0 || _cpuAtLast < _cpuAtFirst ? 0 : (_cpuAtLast - _cpuAtFirst) / 10_000.0;
        return "posters: asks=" + Volatile.Read(ref _asks)
               + " unique=" + Volatile.Read(ref _unique)
               + " hits=" + Volatile.Read(ref _hits)
               + " joined=" + Volatile.Read(ref _joined)
               + " fetches=" + Volatile.Read(ref _fetches)
               + " decodes=" + Volatile.Read(ref _decodes)
               + " transcodes=" + Volatile.Read(ref _transcodes)
               + " fails=" + Volatile.Read(ref _fails)
               + " decodeMs=" + Volatile.Read(ref _decodeMs)
               + " jpgMB=" + Math.Round(Volatile.Read(ref _imageBytes) / 1048576.0, 1)
               + " windowS=" + Math.Round(window, 1)
               + " cpuMsInWindow=" + Math.Round(cpu)
               + " cpuShare=" + (window > 0 ? Math.Round(cpu / (window * 1000.0) * 100, 1) + "%" : "-")
               + " " + PosterDiskCache.Describe();
    }

    private static void Mark()
    {
        var now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        if (Interlocked.CompareExchange(ref _firstAt, now, 0) == 0)
            _cpuAtFirst = System.Diagnostics.Process.GetCurrentProcess().TotalProcessorTime.Ticks;
        Volatile.Write(ref _lastAt, now);
        _cpuAtLast = System.Diagnostics.Process.GetCurrentProcess().TotalProcessorTime.Ticks;
    }

    private const int CacheLimit = 160;
    private static readonly Dictionary<string, byte[]?> Cache = new(StringComparer.Ordinal);
    private static readonly Queue<string> CacheOrder = new();
    // Two at a time, not four: main's rule on 2026-12-15 was that the picture work must not own the machine while a
    // person is opening the app. A poster is 348 wide and arrives in milliseconds; the fourth slot bought nothing but
    // processor time taken away from the frame the person is waiting for.
    // Six, not two. Two was chosen on a runner whose pictures came over loopback, where a round trip is eleven
    // milliseconds; the home page has 69 unique pictures, and two at a time is 35 rounds, which is 0.4 s there and
    // seven to fourteen seconds on a real network. The gate exists to keep the picture work from owning the machine,
    // not to serialize it: six still leaves the frame its processor time.
    private static readonly SemaphoreSlim Gate = new(6);
    // The fetches that are on their way right now, by address, so a second card asking for the same picture joins the
    // first one's answer instead of asking again.
    private static readonly Dictionary<string, Task<byte[]?>> InFlight = new(StringComparer.Ordinal);

    public static async Task<byte[]?> LoadPngAsync(string url)
    {
        Interlocked.Increment(ref _asks);
        lock (Asked)
        {
            if (Asked.Count < AskLimit && Asked.Add(url)) Interlocked.Increment(ref _unique);
        }
        lock (Cache)
            if (Cache.TryGetValue(url, out var cached))
            {
                Interlocked.Increment(ref _hits);
                return cached;
            }

        // Then the disk. The memory cache dies with the process, so every launch paid the whole picture cost again -
        // the minute of work after opening that nobody could account for. A file read and no decode is what a second
        // launch should pay for a picture it already has.
        var fromDisk = await PosterDiskCache.TryReadAsync(url).ConfigureAwait(false);
        if (fromDisk is not null)
        {
            Interlocked.Increment(ref _hits);
            Remember(url, fromDisk);
            return fromDisk;
        }

        // One fetch per address at a time. Two cards asking for the same picture before the first answer came back both
        // missed the cache and both fetched it - measured 2026-12-15: 325 fetches for 69 distinct addresses in one
        // session. The second ask now waits on the first one's task instead of starting its own.
        Task<byte[]?> mine;
        Task<byte[]?>? running = null;
        lock (InFlight)
        {
            if (!InFlight.TryGetValue(url, out running))
            {
                mine = LoadCoreAsync(url);
                InFlight[url] = mine;
            }
            else
            {
                mine = running;
                Interlocked.Increment(ref _joined);
            }
        }
        if (ReferenceEquals(mine, running)) return await mine.ConfigureAwait(false);
        try
        {
            return await mine.ConfigureAwait(false);
        }
        finally
        {
            lock (InFlight) InFlight.Remove(url);
        }
    }

    private static async Task<byte[]?> LoadCoreAsync(string url)
    {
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
                    Diag.Log("poster: redirected to host=" + Downseed.Engine.WireTrace.HostMark(landed) + " ms=" + clock.ElapsedMilliseconds);
                resp.EnsureSuccessStatusCode();
                bytes = await resp.Content.ReadAsByteArrayAsync().ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                Interlocked.Increment(ref _fails);
                Diag.Log("poster: fetch failed " + ex.GetType().Name + CauseOf(ex) + " at=" + Downseed.Engine.WireTrace.HostMark(EndpointOf(url))
                         + " host=" + Downseed.Engine.WireTrace.HostMark(HostOf(url)) + " ms=" + clock.ElapsedMilliseconds);
                Remember(url, null);
                return null;
            }
            Interlocked.Increment(ref _fetches);
            Mark();
            Diag.Log("poster: fetch ok bytes=" + bytes.Length + " ms=" + clock.ElapsedMilliseconds);

            // Every picture is resized and re-encoded, including the ones Windows could have decoded itself. Passing
            // the site's own bytes through looked cheaper and was not: the pictures arrive several times the 320 wide
            // this app draws, so a poster cost about 320 KB on disk instead of a 320-wide image, and the file was named
            // .png while its bytes were whatever the site served. Measured on eight real posters at 320 wide, jpeg at
            // quality 85 is 62,630 bytes against png's 368,194 - 5.9 times smaller - so the 60 MB cap holds the same
            // depth in about 12 MB and the memory cache drops from about 28 MB of byte arrays to about 10.
            Interlocked.Increment(ref _transcodes);
            byte[] png;
            var tint = default(Downseed.Core.PosterTint.Tint);
            var decodeClock = System.Diagnostics.Stopwatch.StartNew();
            try
            {
                using var image = Image.Load(bytes);
                // A poster is drawn at 174 logical pixels at most (Look.CardWidth), which is 348 device pixels on the
                // largest display this app is aimed at; anything wider is detail no screen here can show. The site's
                // pictures arrive several times that, and the first measurement of this line (2026-12-15) counted
                // 303.9 MB of png for 821 pictures and 40.7 s of decode inside a 16.1 s window: that is the twenty
                // seconds the app stayed busy after opening. Resizing here pays for one picture instead of for every
                // pixel of it, and the bytes handed to the BitmapImage are then small enough to decode in a frame.
                const int MaxPosterWidth = 320;
                if (image.Width > MaxPosterWidth) image.Mutate(x => x.Resize(MaxPosterWidth, 0));
                // Direction A (main, 2026-12-27): a card's plate takes its colour from its own poster. The copy is made
                // from the image that is already decoded - there is no second decode of the bytes, which is the whole
                // point of doing it here - and the arithmetic lives in Downseed.Core so it can be pinned without a
                // window. A tint that fails must not cost the picture: the catch is here and the card simply has none.
                try
                {
                    // A copy in a known pixel order, so the arithmetic is over RGBA and not over whatever the site's
                    // format happened to be. This is a conversion of pixels that are already decoded, not a decode.
                    using var rgba = image.CloneAs<SixLabors.ImageSharp.PixelFormats.Rgba32>();
                    using var small = rgba.Clone(x => x.Resize(TintWidth, TintWidth));
                    var pixels = new byte[TintWidth * TintWidth * 4];
                    small.CopyPixelDataTo(pixels);
                    tint = Downseed.Core.PosterTint.Average(pixels, TintWidth, TintWidth);
                    RememberTint(url, tint);
                }
                catch (Exception ex) { Diag.Log("poster: tint failed " + ex.GetType().Name); }
                using var output = new MemoryStream();
                await image.SaveAsJpegAsync(output, new SixLabors.ImageSharp.Formats.Jpeg.JpegEncoder { Quality = 85 }).ConfigureAwait(false);
                png = output.ToArray();
            }
            catch (Exception ex)
            {
                Diag.Log("poster: decode failed " + ex.GetType().Name + " ms=" + clock.ElapsedMilliseconds + " host=" + Downseed.Engine.WireTrace.HostMark(EndpointOf(url)));
                Remember(url, null);
                return null;
            }

            decodeClock.Stop();
            Interlocked.Increment(ref _decodes);
            Interlocked.Add(ref _decodeMs, decodeClock.ElapsedMilliseconds);
            Interlocked.Add(ref _imageBytes, png.Length);
            Mark();
            Diag.Log("poster: decode ok jpg=" + png.Length + " ms=" + clock.ElapsedMilliseconds + " tint=" + tint.ToString());
            Remember(url, png);
            PosterDiskCache.Write(url, png);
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
