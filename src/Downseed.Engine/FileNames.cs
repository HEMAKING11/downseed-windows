using System.Text;
using System.Text.RegularExpressions;

namespace Downseed.Engine;

/// <summary>
/// File names, cut the way the two filesystems the app writes to require.
///
/// Ported from the Python engine, and every rule there is there for a reason that cost a real download:
/// a name is cleaned of the characters a filesystem refuses, of Unicode format characters (a bidi override
/// in a title draws "invoice\u202Efdp.exe" as "invoiceexe.pdf", and the row would show the spoof too), and
/// of control characters and whitespace runs (a newline in a page title is a layout instruction from a
/// stranger). The stem is cut in bytes to fit one path component, and then again in characters so the
/// whole Windows path fits.
/// </summary>
public static class FileNames
{
    private const int MaxStemBytes = 200;   // a single name must fit 255 bytes on every filesystem we write to
    private const int MaxExtBytes = 24;     // anything longer is not an extension, it is a dot inside a long name
    public const int WinPathBudget = 259;   // MAX_PATH is 260 including the terminating null
    public const int WinPathRoom = 16;      // what the engine puts beside the file: ".part", " (999)"

    private static readonly HashSet<string> Reserved = new(StringComparer.OrdinalIgnoreCase)
    {
        "con", "prn", "aux", "nul",
        "com1", "com2", "com3", "com4", "com5", "com6", "com7", "com8", "com9",
        "lpt1", "lpt2", "lpt3", "lpt4", "lpt5", "lpt6", "lpt7", "lpt8", "lpt9",
    };

    public sealed class NoRoomForNameException : Exception
    {
        public string Folder { get; }
        public NoRoomForNameException(string folder) : base("no room for a file name in " + folder) => Folder = folder;
    }

    public static string Sanitize(string? name, string fallback = "video.mp4")
    {
        string s = Uri.UnescapeDataString(name ?? "");
        s = s.Replace('\\', '/');
        int slash = s.LastIndexOf('/');
        if (slash >= 0) s = s[(slash + 1)..];
        s = s.Normalize(NormalizationForm.FormC);
        s = StripFormatChars(s);
        s = Regex.Replace(s, "[<>:\"/\\\\|?*]", "_");
        s = Regex.Replace(s, @"[\x00-\x1f\x7f\s]+", " ").Trim(' ', '.');
        if (s.Length == 0) return fallback;

        var (stem, ext) = SplitExtension(s);
        stem = CutBytes(stem, MaxStemBytes).Trim(' ', '.');
        if (stem.Length == 0) return fallback;
        if (Reserved.Contains(stem.Split('.')[0])) stem = "_" + stem;
        return ext.Length > 0 ? stem + "." + ext : stem;
    }

    /// <summary>
    /// The name cut so the folder plus the name fits what Windows takes for a whole path, with the room the
    /// engine needs beside it taken off first. Throws when not one character of a name fits: the folder is
    /// the problem, and the row has to say so instead of handing a path to the OS that cannot exist.
    /// </summary>
    public static string FitToFolder(string name, string folder, int budget = WinPathBudget)
    {
        if (string.IsNullOrEmpty(folder)) return name;
        int room = budget - folder.Length - 1 - WinPathRoom;
        var (stem, ext) = SplitExtension(name);
        int tail = ext.Length > 0 ? ext.Length + 1 : 0;
        if (room - tail < 1) (ext, tail) = ("", 0);
        int keep = room - tail;
        if (keep < 1) throw new NoRoomForNameException(folder);
        if (stem.Length <= keep) return name;
        var cut = stem[..keep].Trim(' ', '.');
        if (cut.Length == 0) throw new NoRoomForNameException(folder);
        return ext.Length > 0 ? cut + "." + ext : cut;
    }

    public static string FromUrl(string url)
    {
        try
        {
            var path = new Uri(url, UriKind.Absolute).AbsolutePath;
            return Sanitize(Path.GetFileName(path));
        }
        catch
        {
            return Sanitize(Path.GetFileName(url));
        }
    }


    /// <summary>
    /// The extensions a download can honestly carry. A URL path often ends in something else - ".php",
    /// ".html", ".aspx" - and a page address is not the file's name, so only a media extension is taken
    /// from it. Anything else falls through to the response's content type.
    /// </summary>
    private static readonly HashSet<string> MediaExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        "mp4", "m4v", "mkv", "webm", "avi", "mov", "ts", "m2ts", "mts", "flv", "wmv",
        "mpg", "mpeg", "3gp", "ogv", "ogm", "divx", "vob", "m2v", "mxf", "asf",
    };

    /// <summary>Whether this name already ends in a media suffix, so no second one is added.</summary>
    public static bool HasMediaExtension(string name)
    {
        var ext = Path.GetExtension(name).TrimStart('.');
        return ext.Length > 0 && MediaExtensions.Contains(ext);
    }

    /// <summary>The extension the file's own address states, or empty when it states none we can trust.</summary>
    public static string ExtensionFromUrl(string? url)
    {
        if (string.IsNullOrWhiteSpace(url)) return "";
        try
        {
            var path = new Uri(url, UriKind.Absolute).AbsolutePath;
            var ext = Path.GetExtension(path).TrimStart('.');
            if (ext.Length is > 0 and <= 5 && MediaExtensions.Contains(ext)) return "." + ext.ToLowerInvariant();
        }
        catch (UriFormatException)
        {
            // not a URL we can read: the content type gets the next say
        }
        return "";
    }

    /// <summary>
    /// The extension the server's own content type names. A signed CDN link usually has no extension in
    /// its path ("/hls/…?token=…"), so without this the file lands with no suffix and Windows does not know
    /// what it is. A type this does not recognise says nothing, and the file is left without a suffix
    /// rather than given a wrong one.
    /// </summary>
    public static string ExtensionFromContentType(string? contentType)
    {
        if (string.IsNullOrWhiteSpace(contentType)) return "";
        var media = contentType.Split(';')[0].Trim().ToLowerInvariant();
        return media switch
        {
            "video/mp4" => ".mp4",
            "video/x-m4v" or "video/m4v" => ".m4v",
            "video/x-matroska" or "video/mkv" => ".mkv",
            "video/webm" => ".webm",
            "video/x-msvideo" or "video/avi" => ".avi",
            "video/quicktime" => ".mov",
            "video/mp2t" => ".ts",
            "video/x-flv" => ".flv",
            "video/x-ms-wmv" or "video/x-ms-asf" => ".wmv",
            "video/mpeg" => ".mpg",
            "video/3gpp" => ".3gp",
            "video/ogg" => ".ogv",
            _ => "",
        };
    }

    /// <summary>
    /// The suffix a download lands with: the address's own extension first, then the server's content type,
    /// and only then nothing. A file with no suffix is a file Windows cannot open by double-click, which is
    /// why the order matters and why "nothing" is the last resort rather than the default.
    /// </summary>
    public static string ResolveExtension(string? url, string? contentType)
    {
        var fromUrl = ExtensionFromUrl(url);
        if (fromUrl.Length > 0) return fromUrl;
        return ExtensionFromContentType(contentType);
    }

    /// <summary>
    /// A page's identity, reduced to what makes two spellings the same page: the host and the path.
    ///
    /// The site spells one page several ways - http against https, "www." or not, a trailing slash, a query
    /// string that changes per visit - and a film has nothing else to be identified by: no series, no episode.
    /// This is the key the completed-file record matches a film on, so the shell can answer "do I already have
    /// this film" instead of refusing the question.
    /// </summary>
    public static string PageKeyOf(string? url)
    {
        if (string.IsNullOrWhiteSpace(url)) return "";
        if (!Uri.TryCreate(url.Trim(), UriKind.Absolute, out var uri)) return "";
        var host = uri.Host.ToLowerInvariant();
        if (host.StartsWith("www.", StringComparison.Ordinal)) host = host[4..];
        var path = uri.AbsolutePath.TrimEnd('/');
        if (path.Length == 0) path = "/";
        return host + path;
    }

    private static (string Stem, string Ext) SplitExtension(string name)
    {
        int dot = name.LastIndexOf('.');
        if (dot <= 0 || dot == name.Length - 1) return (name, "");
        string stem = name[..dot], ext = name[(dot + 1)..];
        if (Encoding.UTF8.GetByteCount(ext) > MaxExtBytes) return (name, "");
        return (stem, ext);
    }

    /// <summary>The longest prefix of text that fits in limit UTF-8 bytes, never half a character.</summary>
    private static string CutBytes(string text, int limit)
    {
        if (Encoding.UTF8.GetByteCount(text) <= limit) return text;
        int bytes = 0;
        int i = 0;
        var e = System.Globalization.StringInfo.GetTextElementEnumerator(text);
        int last = 0;
        while (e.MoveNext())
        {
            string el = (string)e.Current;
            int b = Encoding.UTF8.GetByteCount(el);
            if (bytes + b > limit) break;
            bytes += b;
            i++;
            last = e.ElementIndex + el.Length;
        }
        return text[..last];
    }

    /// <summary>
    /// Every Unicode format character, by category rather than by list: category Cf is the bidi overrides
    /// (U+202A-U+202E, U+2066-U+2069), the zero-width set (U+200B-U+200F, U+FEFF) and U+061C. A predicate on
    /// the category is a rule; a hand-listed set is a bug waiting for the next codepoint Unicode adds.
    /// </summary>
    private static string StripFormatChars(string s)
    {
        var sb = new StringBuilder(s.Length);
        foreach (var ch in s)
            if (System.Globalization.CharUnicodeInfo.GetUnicodeCategory(ch) != System.Globalization.UnicodeCategory.Format)
                sb.Append(ch);
        return sb.ToString();
    }
}

/// <summary>
/// How a file of this length is cut into range requests.
///
/// Ported: a fixed chunk size cannot serve a 5 MB file and a 1.28 GB one. total/connections kept between
/// 4 MB and 16 MB means a 100 MB file over four connections gets 16 MB (seven requests), a 20 MB file gets
/// 5 MB (four requests), and a 5 MB file gets one request.
/// </summary>
public static class ChunkPlan
{
    public const long MinChunk = 4L * 1024 * 1024;
    public const long MaxChunk = 16L * 1024 * 1024;
    public const int MaxChunks = 512;

    public static long ChunkSize(long total, int connections)
    {
        int conns = Math.Max(1, connections);
        if (total <= 0) return MinChunk;
        return Math.Max(MinChunk, Math.Min(MaxChunk, total / conns));
    }

    public static List<Chunk> Plan(long total, int connections)
    {
        var size = Math.Max(ChunkSize(total, connections), (total + MaxChunks - 1) / MaxChunks);
        var outList = new List<Chunk>();
        long s = 0;
        while (s < total)
        {
            long e = Math.Min(s + size, total) - 1;
            outList.Add(new Chunk(s, e, s));
            s = e + 1;
        }
        return outList;
    }

    /// <summary>
    /// The plan for the part of the file that is still missing, when the first <paramref name="have"/> bytes are
    /// already on the disk. The chunks are absolute offsets into the whole file, so the transfer writes them where
    /// they belong and the first one starts at the byte the row holds.
    ///
    /// A row can change shape mid-download: a server that answers the whole file once and then honours ranges leaves
    /// a single-connection row with bytes and a segmented server in front of it. The plan for that moment starts at
    /// what is held - a mode change is not an occasion to forget the bytes.
    /// </summary>
    public static List<Chunk> PlanTail(long total, int connections, long have)
    {
        if (have <= 0) return Plan(total, connections);
        if (have >= total) return new List<Chunk>();
        long size = Math.Max(ChunkSize(total - have, connections), ((total - have) + MaxChunks - 1) / MaxChunks);
        var outList = new List<Chunk>();
        long s = have;
        while (s < total)
        {
            long e = Math.Min(s + size, total) - 1;
            outList.Add(new Chunk(s, e, s));
            s = e + 1;
        }
        return outList;
    }

    /// <summary>True when the chunks cover [0,total) with no gap and no overlap.</summary>
    public static bool Tile(IReadOnlyList<Chunk> chunks, long total)
    {
        if (chunks.Count == 0 || total <= 0) return false;
        long expect = 0;
        foreach (var c in chunks)
        {
            if (c.Start != expect) return false;
            if (c.End < c.Start) return false;
            if (c.Pos < c.Start || c.Pos > c.End + 1) return false;
            expect = c.End + 1;
        }
        return expect == total;
    }
}

/// <summary>One range of the file and how far into it the bytes on disk go.</summary>
public sealed class Chunk
{
    public Chunk(long start, long end, long pos)
    {
        Start = start;
        End = end;
        Pos = pos;
    }

    public long Start { get; }
    public long End { get; }
    /// <summary>The next byte to write. The chunk is whole when this is End + 1.</summary>
    public long Pos { get; set; }

    public bool Done => Pos > End;
    public long Remaining => Math.Max(0, End - Pos + 1);
    public long Have => Pos - Start;
}
