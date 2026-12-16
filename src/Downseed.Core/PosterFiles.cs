using System.Security.Cryptography;
using System.Text;

namespace Downseed.Core;

/// <summary>
/// What a picture in the cache folder is called, and which files the cap counts. One place, because the two answers
/// drifted apart once already: the writer started naming files .jpg while the cap still enumerated .png, so a run
/// reported sixty-nine writes and nought megabytes on disk, and the sixty megabyte cap never saw a jpeg to remove.
///
/// The extension is the one this build writes; the legacy one is what an older build wrote under the same name, and it
/// is still read, so it is still counted and still trimmed.
/// </summary>
public static class PosterFiles
{
    public const string Extension = ".jpg";
    public const string LegacyExtension = ".png";

    /// <summary>One address, one name: a hash, not the address, because an address carries a path and a path can carry
    /// a title.</summary>
    public static string NameFor(string url, string extension = Extension)
    {
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(url));
        return Convert.ToHexString(hash, 0, 16).ToLowerInvariant() + extension;
    }

    /// <summary>Every picture the cap counts: what this build writes, and what an older one wrote.</summary>
    public static List<FileInfo> In(DirectoryInfo folder)
    {
        var files = new List<FileInfo>();
        if (folder is null || !folder.Exists) return files;
        files.AddRange(folder.GetFiles("*" + Extension));
        files.AddRange(folder.GetFiles("*" + LegacyExtension));
        return files;
    }

    /// <summary>How much of the disk the pictures take now.</summary>
    public static long TotalBytes(DirectoryInfo folder)
    {
        long total = 0;
        foreach (var file in In(folder)) total += file.Length;
        return total;
    }

    /// <summary>
    /// The cap, enforced by removing the oldest files until the folder fits. Oldest first is the rule: the pictures a
    /// person looks at keep being touched, so what goes is what nobody has opened in a long time. Returns how many went.
    /// </summary>
    public static int TrimTo(DirectoryInfo folder, long capBytes)
    {
        var files = In(folder);
        long total = 0;
        foreach (var file in files) total += file.Length;
        if (total <= capBytes) return 0;
        files.Sort((a, b) => a.LastWriteTimeUtc.CompareTo(b.LastWriteTimeUtc));
        var removed = 0;
        foreach (var file in files)
        {
            if (total <= capBytes) break;
            try
            {
                total -= file.Length;
                file.Delete();
                removed++;
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
        return removed;
    }
}
