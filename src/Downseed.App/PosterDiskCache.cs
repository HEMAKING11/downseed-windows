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
    /// <summary>Sixty megabytes: about a thousand posters at the size this app draws, which is several sessions' worth
    /// of browsing and small enough to sit in a profile without being noticed.</summary>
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
           + " mb=" + Math.Round(Bytes() / 1048576.0, 1);

    /// <summary>One address, one file. A hash and not the address itself: an address carries a path, and a path can
    /// carry a title. The extension is .png because the bytes are the png this app made.</summary>
    private static string PathOf(string url)
    {
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(url));
        return Path.Combine(Folder, Convert.ToHexString(hash, 0, 16).ToLowerInvariant() + ".png");
    }

    /// <summary>The bytes this address already produced, or null. Never throws: a cache that can fail a screen is not
    /// a cache.</summary>
    public static async Task<byte[]?> TryReadAsync(string url)
    {
        try
        {
            var path = PathOf(url);
            if (!File.Exists(path)) return null;
            var bytes = await File.ReadAllBytesAsync(path).ConfigureAwait(false);
            // An empty or half-written file is not a picture: it is a write that was interrupted, and handing it to the
            // window is a broken image where a poster should be.
            if (bytes.Length == 0) { TryDelete(path); return null; }
            // Reading it makes it the newest thing in the folder: the trim is by use, not by when it first arrived, or
            // the pictures a person looks at every day are the first ones evicted.
            try { File.SetLastWriteTimeUtc(path, DateTime.UtcNow); } catch (Exception) { }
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

    /// <summary>Keep the bytes for the next launch. Written off the UI thread and never awaited by the caller: the
    /// picture is on the screen already, and a disk that is slow is not a reason to hold a frame.</summary>
    public static void Write(string url, byte[] bytes)
    {
        if (bytes.Length == 0) return;
        _ = Task.Run(async () =>
        {
            try
            {
                Directory.CreateDirectory(Folder);
                var path = PathOf(url);
                var temp = path + ".tmp";
                await File.WriteAllBytesAsync(temp, bytes).ConfigureAwait(false);
                File.Move(temp, path, overwrite: true);
                Interlocked.Increment(ref _diskWrites);
                var written = Interlocked.Add(ref _writtenSinceTrim, bytes.Length);
                // The folder is measured when enough new bytes have landed to matter, not on every write: a stat per
                // picture is a cost on the picture path for a check that matters once in hundreds.
                if (written >= 8L * 1024 * 1024) Trim();
            }
            catch (Exception ex)
            {
                Interlocked.Increment(ref _diskFails);
                Diag.Log("poster disk: write failed " + ex.GetType().Name);
            }
        });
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
