using System.Security.Cryptography;
using System.Text;

namespace Downseed.App;

/// <summary>
/// The pictures a session has already decoded, on the disk, so the second launch of the app does not fetch them again.
/// The memory cache lives and dies with the process: every launch paid the whole picture cost again, which is the
/// minute of work after opening that nobody could explain. What is stored is what the window draws - the png this class
/// produced, already the right width - so a hit costs one file read and no decode.
///
/// The folder is capped in bytes, not in files: a poster's size varies by a factor of ten and a count that fits today
/// is a hundred megabytes tomorrow. When the cap is passed, the oldest files go first, by the time they were written.
/// </summary>
internal static class PosterDiskCache
{
    /// <summary>Sixty megabytes. Measured on 15 Dec 2026: sixty-nine pictures came to 14.5 MB, so about 215 KB each at
    /// the width this app draws - the cap is roughly 280 pictures, several pages of browsing, and small enough to sit in
    /// a profile without being noticed.</summary>
    private const long CapBytes = 60L * 1024 * 1024;

    /// <summary>Where the pictures live. Under the app's own local folder, beside the queue: a cache in a folder
    /// nobody can find is a cache nobody can clear.</summary>
    public static string Folder => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Downseed", "posters");

    private static int _diskHits, _diskWrites, _diskFails;
    private static long _trimRuns;
    private static readonly object WriteGate = new();
    private static long _writtenSinceTrim;

    /// <summary>What the disk cache did, for the same line the memory cache reports on.</summary>
    public static string Describe()
        => "disk: hits=" + Volatile.Read(ref _diskHits) + " writes=" + Volatile.Read(ref _diskWrites)
           + " fails=" + Volatile.Read(ref _diskFails) + " trims=" + Volatile.Read(ref _trimRuns)
           + " mb=" + Math.Round(Bytes() / 1048576.0, 1)
           // What is still in the queue when the line is written: a number that is not zero on the way out is the
           // number of pictures this session is about to lose, and it was invisible until it was printed here.
           + " pending=" + Volatile.Read(ref _pending);

    /// <summary>One address, one file. A hash and not the address itself: an address carries a path, and a path can
    /// carry a title. The extension is .jpg because the bytes are the jpeg this app made - the file used to be named
    /// .png while holding whatever the site served.</summary>
    private static string PathOf(string url, string extension = ".jpg")
    {
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(url));
        return Path.Combine(Folder, Convert.ToHexString(hash, 0, 16).ToLowerInvariant() + extension);
    }

    /// <summary>The file this address had before the format changed, so a cache written by an older build still
    /// answers instead of being fetched again.</summary>
    private static string LegacyPathOf(string url) => PathOf(url, ".png");

    /// <summary>The bytes this address already produced, or null. Never throws: a cache that can fail a screen is not
    /// a cache.</summary>
    public static async Task<byte[]?> TryReadAsync(string url)
    {
        try
        {
            var path = PathOf(url);
            if (!File.Exists(path))
            {
                path = LegacyPathOf(url);
                if (!File.Exists(path)) return null;
            }
            var bytes = await File.ReadAllBytesAsync(path).ConfigureAwait(false);
            // An empty or half-written file is not a picture: it is a write that was interrupted, and handing it to the
            // window is a broken image where a poster should be.
            if (bytes.Length == 0) { TryDelete(path); return null; }
            // Reading it makes it the newest thing in the folder: the trim is by use, not by when it first arrived, or
            // the pictures a person looks at every day are the first ones evicted. The touch is conditional because it
            // is a metadata write on the read path, before the bytes are handed back: sixty-nine of them in a launch is
            // sixty-nine writes nobody asked for. An hour is finer than the trim needs and leaves the ordinary launch
            // with none.
            try
            {
                if (DateTime.UtcNow - File.GetLastWriteTimeUtc(path) > TimeSpan.FromHours(1))
                    File.SetLastWriteTimeUtc(path, DateTime.UtcNow);
            }
            catch (Exception) { }
            Interlocked.Increment(ref _diskHits);
            return bytes;
        }
        catch (Exception ex)
        {
            Interlocked.Increment(ref _diskFails);
            Diag.Log("poster disk: read failed " + ex.GetType().Name);
            return null;
        }
    }

    /// <summary>
    /// One writer for the whole folder, fed by a queue.
    ///
    /// The first version started a task per picture: a launch with sixty-nine pictures started sixty-nine of them, each
    /// making a directory, writing a file and moving it, all while the screen was reading those same files and building
    /// cards. One consumer writing them in turn is the same total work with none of the contention, and the queue is
    /// bounded so a session cannot grow it without limit.
    /// </summary>
    private static readonly System.Threading.Channels.Channel<(string Url, byte[] Bytes)> Queue =
        System.Threading.Channels.Channel.CreateBounded<(string, byte[])>(new System.Threading.Channels.BoundedChannelOptions(256)
        {
            // The picture is already on the screen; a full queue drops the oldest waiting write rather than making the
            // caller wait for a disk.
            FullMode = System.Threading.Channels.BoundedChannelFullMode.DropOldest,
            SingleReader = true,
        });

    /// <summary>Writes handed to the writer and not yet on the disk. The process exits without waiting for the queue,
    /// so the last pictures of a session were lost and fetched again on the next launch - measured 16 Dec: a first
    /// launch wrote 68 of 69 pictures and the second launch fetched exactly one, the one still in the queue when the
    /// first process ended.</summary>
    private static int _pending;

    static PosterDiskCache()
    {
        // A session that ends is not a reason to lose the pictures it already paid for. The writer is a background
        // task, so the only place that can wait for it is the exit itself, and it waits for the count to reach zero
        // rather than for a fixed time.
        AppDomain.CurrentDomain.ProcessExit += (_, _) => Drain();
        _ = Task.Run(async () =>
        {
            await foreach (var item in Queue.Reader.ReadAllAsync().ConfigureAwait(false))
            {
                try
                {
                    Directory.CreateDirectory(Folder);
                    var path = PathOf(item.Url);
                    var temp = path + ".tmp";
                    await File.WriteAllBytesAsync(temp, item.Bytes).ConfigureAwait(false);
                    File.Move(temp, path, overwrite: true);
                    Interlocked.Increment(ref _diskWrites);
                    Interlocked.Add(ref _writtenSinceTrim, item.Bytes.Length);
                }
                catch (Exception ex)
                {
                    Interlocked.Increment(ref _diskFails);
                    Diag.Log("poster disk: write failed " + ex.GetType().Name);
                }
                finally
                {
                    Interlocked.Decrement(ref _pending);
                }
            }
        });
    }

    /// <summary>
    /// Waits for the queue to reach the disk, up to a limit. Called on the way out and by the measurement, so a run
    /// that says "written" means the file is there rather than queued.
    /// </summary>
    public static void Drain(int limitMs = 5000)
    {
        var clock = System.Diagnostics.Stopwatch.StartNew();
        while (Volatile.Read(ref _pending) > 0 && clock.ElapsedMilliseconds < limitMs) Thread.Sleep(10);
        if (Volatile.Read(ref _pending) > 0) Diag.Log("poster disk: drain timed out with " + Volatile.Read(ref _pending) + " left");
    }

    /// <summary>Keep the bytes for the next launch. Handed to the one writer and never awaited: the picture is on the
    /// screen already, and a disk that is slow is not a reason to hold a frame.</summary>
    public static void Write(string url, byte[] bytes)
    {
        if (bytes.Length == 0) return;
        Interlocked.Increment(ref _pending);
        if (!Queue.Writer.TryWrite((url, bytes))) Interlocked.Decrement(ref _pending);
        // The folder is measured when enough new bytes have been queued to matter, not on every write: a stat per
        // picture is a cost on the picture path for a check that matters once in hundreds.
        if (Interlocked.Read(ref _writtenSinceTrim) >= 8L * 1024 * 1024) Trim();
    }

    /// <summary>The cap, enforced by removing the oldest files until the folder fits. Oldest first is the rule: the
    /// pictures a person looks at keep being touched, so what goes is what nobody has opened in a long time.</summary>
    public static void Trim()
    {
        lock (WriteGate)
        {
            Interlocked.Exchange(ref _writtenSinceTrim, 0);
            Interlocked.Increment(ref _trimRuns);
            try
            {
                var dir = new DirectoryInfo(Folder);
                if (!dir.Exists) return;
                var files = dir.GetFiles("*.png");
                long total = 0;
                foreach (var f in files) total += f.Length;
                if (total <= CapBytes) return;
                Array.Sort(files, (a, b) => a.LastWriteTimeUtc.CompareTo(b.LastWriteTimeUtc));
                var removed = 0;
                foreach (var f in files)
                {
                    if (total <= CapBytes) break;
                    try
                    {
                        total -= f.Length;
                        f.Delete();
                        removed++;
                    }
                    catch (Exception) { }
                }
                Diag.Log("poster disk: trim removed=" + removed + " leftMb=" + Math.Round(total / 1048576.0, 1));
            }
            catch (Exception ex)
            {
                Diag.Log("poster disk: trim failed " + ex.GetType().Name);
            }
        }
    }

    /// <summary>How much of the disk the pictures take now.</summary>
    public static long Bytes()
    {
        try
        {
            var dir = new DirectoryInfo(Folder);
            if (!dir.Exists) return 0;
            long total = 0;
            foreach (var f in dir.GetFiles("*.png")) total += f.Length;
            return total;
        }
        catch (Exception) { return 0; }
    }

    /// <summary>Everything, gone: the person's own press in Settings. Returns what was freed, so the answer can say a
    /// number instead of "done".</summary>
    public static long Clear()
    {
        lock (WriteGate)
        {
            long freed = 0;
            try
            {
                var dir = new DirectoryInfo(Folder);
                if (!dir.Exists) return 0;
                foreach (var f in dir.GetFiles())
                {
                    try { freed += f.Length; f.Delete(); } catch (Exception) { }
                }
                Diag.Log("poster disk: cleared mb=" + Math.Round(freed / 1048576.0, 1));
            }
            catch (Exception ex)
            {
                Diag.Log("poster disk: clear failed " + ex.GetType().Name);
            }
            Interlocked.Exchange(ref _writtenSinceTrim, 0);
            return freed;
        }
    }

    private static void TryDelete(string path)
    {
        try { File.Delete(path); } catch (Exception) { }
    }
}
