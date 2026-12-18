namespace Downseed.Engine;

/// <summary>
/// One line per HTTP request the app makes, from either stack, with the same fields on both sides. The question it
/// exists for: the page request and the file request leave the same box for the same site, and one answers while the
/// other does not. Measuring both with the same fields is the only way that difference gets read instead of guessed.
///
/// Values are shapes only - scheme, host, whether TLS completed, the status, the body length, the time to first byte,
/// and whether a referer or a range was sent - and, since 2026-12-15, a page's own path so a line can say which page it
/// was about. A path is printed only when it is a page's: the query and the fragment are cut off, a token address
/// prints as "(token)", and the rest is cut at 80 characters. These lines end up in a public artifact, so
/// nothing that could carry a link goes in them.
/// </summary>
public static class WireTrace
{
    /// <summary>Where the lines go. Unset means nobody is listening and nothing is written.</summary>
    public static Action<string>? Sink;

    public static void Line(string line)
    {
        try { Sink?.Invoke(line); }
        catch { /* a subscriber's failure is not the request's */ }
    }

    private static readonly Dictionary<string, string> HostMarks = new(StringComparer.OrdinalIgnoreCase);
    private static int _hostCount;

    /// <summary>
    /// A host is where this app points, and these lines are uploaded as a public artifact: the name never goes in one.
    /// The mark keeps two lines about the same host comparable - h1 is the first host this process saw, h2 the second -
    /// so a reader can still say "the page request and the file request went to the same place" without being told
    /// where that place is. Order is per process, so a mark is only meaningful inside one run.
    /// </summary>
    public static string HostMark(string? host)
    {
        if (string.IsNullOrWhiteSpace(host)) return "";
        lock (HostMarks)
        {
            if (HostMarks.TryGetValue(host, out var mark)) return mark;
            mark = "h" + (++_hostCount).ToString(System.Globalization.CultureInfo.InvariantCulture);
            HostMarks[host] = mark;
            return mark;
        }
    }

    /// <summary>The parts of an address that are safe to print: the scheme and the host.</summary>
    public static (string Scheme, string Host) Address(Uri? uri) =>
        uri is null ? ("", "") : (uri.Scheme, uri.Host);

    /// <summary>
    /// The path of an address, for a line that has to say which page it was about - with everything that could carry a
    /// link taken out: no query, no fragment, no token, and no more than eighty characters.
    /// </summary>
    public static string PathOf(string? url)
    {
        if (string.IsNullOrWhiteSpace(url)) return "";
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri)) return "";
        var path = uri.AbsolutePath;
        // A token address says only that it was one: even the prefix that carries the token stays out of the line.
        if (path.StartsWith("/l/", StringComparison.Ordinal)) return "(token)";
        return path.Length <= 80 ? path : path[..80] + "…";
    }
}
