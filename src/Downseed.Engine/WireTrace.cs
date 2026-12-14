namespace Downseed.Engine;

/// <summary>
/// One line per HTTP request the app makes, from either stack, with the same fields on both sides. The question it
/// exists for: the page request and the file request leave the same box for the same site, and one answers while the
/// other does not. Measuring both with the same fields is the only way that difference gets read instead of guessed.
///
/// Values are shapes only - scheme, host, whether TLS completed, the status, the body length, the time to first byte,
/// and whether a referer or a range was sent - never a path, a query, a token or a body. These lines end up in a
/// public artifact, so nothing that could carry a link goes in them.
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

    /// <summary>The parts of an address that are safe to print: the scheme and the host, never the path.</summary>
    public static (string Scheme, string Host) Address(Uri? uri) =>
        uri is null ? ("", "") : (uri.Scheme, uri.Host);
}
