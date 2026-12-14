using System.Globalization;
using System.Net;
using System.Net.Http.Headers;

namespace Downseed.Engine;

/// <summary>
/// Everything that talks HTTP. Kept apart from the job logic so the transfer code can be read without the
/// protocol details in the way.
///
/// Two rules from the Python engine are the whole reason this class exists in this shape:
///
/// - The mode is decided by a probe (<c>Range: bytes=0-0</c>), and a strong ETag is required for several
///   connections: it is the only validator that proves the bytes of two requests belong to the same file.
///   Range support alone is not enough.
/// - Every range answer is validated (206, a Content-Range with exactly the requested start, the same
///   total, the same ETag, no content-encoding). A changed file fails the job; bytes of two versions are
///   never mixed.
/// </summary>
internal sealed class RangeClient : IDisposable
{
    private readonly HttpClient _http;

    /// <summary>
    /// The jar this client sends from. Held explicitly rather than left to the handler, because a diagnosis has to be
    /// able to say which cookies went out by name: "the app sent no cookie and the browser sent one" is the answer to
    /// a 404 that no amount of retrying finds.
    /// </summary>
    private readonly CookieContainer _cookies = new();

    public RangeClient()
    {
        var handler = new SocketsHttpHandler
        {
            CookieContainer = _cookies,
            UseCookies = true,
            AutomaticDecompression = DecompressionMethods.None,   // a compressed part is a range answer we cannot use
            ConnectTimeout = TimeSpan.FromSeconds(20),
            PooledConnectionLifetime = TimeSpan.FromMinutes(5),
            // A socket that has been idle is the one a server has most likely closed behind our back. Five
            // seconds is longer than a queue needs between two chunks of one file and far shorter than a
            // person's pause between two episodes.
            PooledConnectionIdleTimeout = TimeSpan.FromSeconds(5),
            MaxConnectionsPerServer = 32,
            AllowAutoRedirect = true,
        };
        _http = new HttpClient(handler) { Timeout = Timeout.InfiniteTimeSpan };
        _http.DefaultRequestHeaders.UserAgent.ParseAdd(UserAgent);
    }

    /// <summary>One agent for the whole program: a browser's own string, because the CDN refuses a bot's.</summary>
    public const string UserAgent =
        "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/131.0.0.0 Safari/537.36";

    public void Dispose() => _http.Dispose();

    /// <summary>How many fresh connections one request may take before it counts as a real failure.</summary>
    public const int FreshConnectionTries = 3;

    /// <summary>How many times a request has been re-sent on a fresh connection instead of a dead pooled one.</summary>
    public int FreshConnectionsUsed;

    /// <summary>
    /// Test seam: how this platform reports writing into a pooled socket the server had already closed. Given the
    /// attempt number of one request, it returns the exception that send would have thrown, or null for a real
    /// send. Off unless a test sets it, so the rule can be proved without a platform that produces resets.
    /// </summary>
    internal Func<int, Exception?>? DeadSocketFault;

    /// <summary>
    /// Send a request, and treat a socket that was already dead as nothing at all.
    ///
    /// The pool keeps connections alive between transfers. A server that closes one without saying so - Windows
    /// sees this as a reset on the next write, while Linux usually notices the closed socket first - makes the
    /// next request fail before a single byte of it reached the server. That is not a dropped download: nothing
    /// was attempted and nothing was lost. It must not spend an attempt of the retry ladder, and the socket it
    /// happened on must never be written into again, so the retry asks for a connection of its own (Connection:
    /// close) instead of whatever the pool hands out next.
    ///
    /// A timeout is not this: it means the server was reached and did not answer, and it goes to the caller.
    /// </summary>
    public async Task<HttpResponseMessage> SendAsync(Func<HttpRequestMessage> makeRequest, TimeSpan readTimeout, CancellationToken ct,
        Action<Exchange>? trace = null)
    {
        for (int attempt = 0; ; attempt++)
        {
            using var req = makeRequest();
            bool last = attempt >= FreshConnectionTries - 1;
            if (attempt > 0) req.Headers.ConnectionClose = true;
            // The timeout covers the wait for the response headers. It has to be awaited here: returning the task
            // disposed the CTS on the way out, which killed CancelAfter, and a server that accepted the connection
            // and never answered held the row until the stall guard two minutes later. The body is bounded by the
            // caller's own read timeout.
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            cts.CancelAfter(readTimeout);
            try
            {
                if (DeadSocketFault?.Invoke(attempt) is { } dead) throw dead;
                var sent = DescribeRequest(req);
                var response = await _http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, cts.Token).ConfigureAwait(false);
                trace?.Invoke(new Exchange(sent, DescribeResponse(response)));
                return response;
            }
            catch (Exception e) when (!last && IsDeadPooledSocket(e) && !ct.IsCancellationRequested)
            {
                Interlocked.Increment(ref FreshConnectionsUsed);
            }
            catch (Exception e) when (trace is not null)
            {
                // No response at all is a fact worth recording too: it says whether the request even left.
                trace(new Exchange(DescribeRequest(req), "no response: " + e.GetType().Name));
                throw;
            }
        }
    }

    /// <summary>One request as it went out and what came back, for a diagnosis that has to be compared with a
    /// browser's own request for the same address.</summary>
    public sealed record Exchange(string Request, string Response);

    /// <summary>
    /// What was sent: the method, the literal address, every header **name** (never a value, except the two that are
    /// the comparison itself - Referer and User-Agent), and the names of the cookies the jar attached. Header and
    /// cookie values are what a person's session is made of, so they never reach a log.
    /// </summary>
    public string DescribeRequest(HttpRequestMessage req)
    {
        var url = req.RequestUri?.ToString() ?? "";
        var names = new List<string>();
        if (req.Headers.Range is not null) names.Add("range");
        if (req.Headers.IfRange is not null) names.Add("if-range");
        foreach (var header in req.Headers) names.Add(header.Key.ToLowerInvariant());
        // The client's own defaults travel with every request and are not on the message: the user agent is one, and
        // it is half of what a browser comparison is about.
        foreach (var header in _http.DefaultRequestHeaders) names.Add(header.Key.ToLowerInvariant());
        var cookies = CookieNames(req.RequestUri);
        var referer = req.Headers.TryGetValues("Referer", out var r) ? string.Join(", ", r) : "";
        var agent = req.Headers.TryGetValues("User-Agent", out var u) ? string.Join(", ", u) : UserAgent;
        return req.Method.Method + " " + url
               + " | headers: " + (names.Count > 0 ? string.Join(",", names.Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(n => n, StringComparer.Ordinal)) : "none")
               + " | cookies: " + (cookies.Count > 0 ? string.Join(",", cookies) : "none")
               + " | referer: " + (referer.Length > 0 ? referer : "none")
               + " | ua: " + agent
               + TokenTag(url);
    }

    /// <summary>
    /// The first eight hex of the address's last path segment, hashed. Two runs that were handed the same signed
    /// address can be lined up by this without either of them writing the token down; a different token gives a
    /// different tag, which is what says "the refresh really did hand over a new address".
    /// </summary>
    private static string TokenTag(string url)
    {
        if (url.Length == 0) return "";
        var path = Uri.TryCreate(url, UriKind.Absolute, out var uri) ? uri.AbsolutePath : url;
        var last = path.TrimEnd('/').Split('/').LastOrDefault() ?? "";
        if (last.Length < 8 || last.Contains('.')) return "";
        var hash = System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(last));
        return " | token-sha8: " + Convert.ToHexString(hash)[..8].ToLowerInvariant();
    }

    /// <summary>What came back: the status, the content type, where it pointed, and whether the body is a page.</summary>
    public static string DescribeResponse(HttpResponseMessage resp)
    {
        var type = resp.Content.Headers.ContentType?.ToString() ?? "";
        var location = resp.Headers.Location?.ToString() ?? "";
        var html = type.Contains("html", StringComparison.OrdinalIgnoreCase) ? "yes" : "no";
        return "status " + (int)resp.StatusCode
               + " | content-type: " + (type.Length > 0 ? type : "none")
               + " | location: " + (location.Length > 0 ? location : "none")
               + " | html: " + html
               + " | content-length: " + (resp.Content.Headers.ContentLength?.ToString() ?? "none");
    }

    /// <summary>The names of the cookies this client would send to an address. Names only: a value is a session.</summary>
    public IReadOnlyList<string> CookieNames(Uri? uri)
    {
        if (uri is null) return Array.Empty<string>();
        try
        {
            return _cookies.GetCookies(uri).Select(c => c.Name).OrderBy(n => n, StringComparer.Ordinal).ToList();
        }
        catch (CookieException)
        {
            return Array.Empty<string>();
        }
    }

    /// <summary>
    /// A transport failure before any response: the connection was gone when the request was written into it. A
    /// timeout is excluded on purpose - that is a server that was reached and stayed silent, which is a real
    /// attempt and belongs to the ladder.
    /// </summary>
    private static bool IsDeadPooledSocket(Exception e) =>
        e is HttpRequestException or System.IO.IOException;

    /// <summary>
    /// What the server said about the file. LastModified is the second-best validator: a host that sends no strong
    /// ETag but does date its file can still be continued, because If-Range takes a date and a server that has
    /// changed the file answers the range with the whole body instead of a part. The Python engine treats it the
    /// same way - its _validator_from returns a strong ETag, or failing that the Last-Modified.
    /// </summary>
    public sealed record Probe(bool Ranged, long? Total, string Etag, string ContentType, int Status, string? NotMediaCode,
        string LastModified = "",
        /// <summary>
        /// The server answered a range ask with a part. Ranged is narrower: it also demands a strong ETag, which is
        /// what the multi-connection path needs. A host can honour ranges and send only a date, and that is exactly
        /// the host a single-connection row can be continued from.
        /// </summary>
        bool HonoursRanges = false);

    private static HttpRequestMessage ProbeRequest(string url, string referer)
    {
        var req = new HttpRequestMessage(HttpMethod.Get, url);
        req.Headers.Range = new RangeHeaderValue(0, 0);
        // The probe never shares its connection. A server that ignores ranges answers this one-byte ask with the
        // whole file, and the answer is thrown away as soon as the headers are read - but the server keeps writing
        // into the socket it was given. Returning that socket to the pool let the body request land on it, and
        // whether the next request on a socket being written into gets a clean answer is a matter of timing nobody
        // controls: on Windows it came back as a dropped connection, and on a real site that ignores ranges it is
        // the first press of every download. Measured on a 262,392-byte file with no ranges: the probe transferred
        // 229,376 bytes of it before the client let go, and the file was fetched twice over the wire.
        req.Headers.ConnectionClose = true;
        req.Headers.TryAddWithoutValidation("Referer", referer);
        req.Headers.TryAddWithoutValidation("Accept", "*/*");
        req.Headers.TryAddWithoutValidation("Accept-Encoding", "identity");
        return req;
    }

    /// <summary>
    /// Ask the server what it can do with this file. A cold CDN object answers the first probe with a plain
    /// 200 and the next with 206, so a plain 200 is asked again twice before the file is called single.
    /// </summary>
    public async Task<Probe> ProbeAsync(string url, string referer, CancellationToken ct, Action<Exchange>? trace = null)
    {
        Probe? last = null;
        for (int attempt = 0; attempt <= 2; attempt++)
        {
            using var resp = await SendAsync(() => ProbeRequest(url, referer), TimeSpan.FromSeconds(30), ct, trace).ConfigureAwait(false);
            int status = (int)resp.StatusCode;
            if (IsChallenge(resp)) throw new ChallengeException(status);
            string etag = resp.Headers.ETag?.ToString() ?? "";
            string contentType = resp.Content.Headers.ContentType?.ToString() ?? "";
            string lastModified = resp.Content.Headers.LastModified?.ToString("R") ?? "";

            if (status == 206)
            {
                var (start, end, total) = ParseContentRange(resp.Content.Headers.ContentRange?.ToString());
                bool honours = total is > 0 && start == 0;
                if (honours && IsStrongEtag(etag))
                    return new Probe(true, total, etag, contentType, status, null, lastModified, true);
                last = new Probe(false, total, etag, contentType, status, null, lastModified, honours);
                return last;
            }
            if (status == 200)
            {
                long? total = resp.Content.Headers.ContentLength;
                last = new Probe(false, total, etag, contentType, status, Sniff.NotMedia(ReadOnlySpan<byte>.Empty, contentType), lastModified);
                // A cold object can answer 200 to the first range probe and 206 to the next: give it two
                // more asks, a moment apart, before the file is called single for its whole life.
                if (attempt < 2)
                {
                    await Task.Delay(TimeSpan.FromSeconds(0.6 * (attempt + 1)), ct).ConfigureAwait(false);
                    continue;
                }
                return last;
            }
            if (status is 429 or 503)
                throw new BusyException(status, RetryAfter(resp), RawRetryAfter(resp));
            if (status is 416)
                throw new RangeLostException("the server answered 416 to a one-byte range probe");
            if (status is 404 or 410)
                throw new RefusedException(status, pasted: false);
            if (status is 400 or 401 or 403)
                throw new RefusedException(status, pasted: false);
            throw new DroppedException($"unexpected status {status} from the probe");
        }
        return last ?? new Probe(false, null, "", "", 0, null);
    }

    public static bool IsStrongEtag(string etag) =>
        !string.IsNullOrWhiteSpace(etag) && !etag.TrimStart().StartsWith("W/", StringComparison.Ordinal);

    /// <summary>
    /// Whether the server said, in its own words, that this answer is a challenge. Only the explicit marker counts
    /// (the Cloudflare "cf-mitigated: challenge" header, on a 403, 429 or 503): a plain 403 is a refusal, which
    /// has its own bounded handling, and no body or look of a page is read as a challenge.
    /// </summary>
    public static bool IsChallenge(HttpResponseMessage resp)
    {
        int status = (int)resp.StatusCode;
        if (status is not (403 or 429 or 503)) return false;
        return resp.Headers.TryGetValues("cf-mitigated", out var values)
               && values.Any(v => v.Contains("challenge", StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>
    /// The host's own not-before, exactly as it said it and never shortened. A value too large to schedule is
    /// handled by the caller (parked, no automatic restart), not clamped here: clamping it would send early.
    /// </summary>
    /// <summary>The Retry-After header as it arrived, unparsed. Empty when the host sent none.</summary>
    public static string RawRetryAfter(HttpResponseMessage resp) =>
        resp.Headers.TryGetValues("Retry-After", out var values) ? string.Join(", ", values) : "";

    public static TimeSpan? RetryAfter(HttpResponseMessage resp)
    {
        var ra = resp.Headers.RetryAfter;
        if (ra?.Delta is { } delta) return delta < TimeSpan.Zero ? TimeSpan.Zero : delta;
        if (ra?.Date is { } date)
        {
            var wait = date - DateTimeOffset.UtcNow;
            return wait < TimeSpan.Zero ? TimeSpan.Zero : wait;
        }
        return null;
    }

    /// <summary>"bytes start-end/total" into its three numbers; any part may be null when absent.</summary>
    public static (long? Start, long? End, long? Total) ParseContentRange(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return (null, null, null);
        var text = value.Trim();
        if (text.StartsWith("bytes", StringComparison.OrdinalIgnoreCase)) text = text[5..].Trim();
        long? start = null, end = null, total = null;
        int slash = text.IndexOf('/');
        if (slash >= 0)
        {
            var totalText = text[(slash + 1)..].Trim();
            if (long.TryParse(totalText, NumberStyles.Integer, CultureInfo.InvariantCulture, out var t)) total = t;
            text = text[..slash];
        }
        int dash = text.IndexOf('-');
        if (dash > 0)
        {
            if (long.TryParse(text[..dash].Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var s)) start = s;
            if (long.TryParse(text[(dash + 1)..].Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var e)) end = e;
        }
        return (start, end, total);
    }
}

/// <summary>
/// A token bucket for the optional global speed limit. Shared by every connection of every job, so the
/// limit is the app's own rate, not one connection's.
/// </summary>
internal sealed class RateLimiter
{
    private readonly object _lock = new();
    private long _limit;
    private double _tokens;
    private DateTimeOffset _last = DateTimeOffset.UtcNow;

    public void SetLimit(long bytesPerSecond) { lock (_lock) { _limit = Math.Max(0, bytesPerSecond); } }

    public async Task TakeAsync(int bytes, CancellationToken ct)
    {
        long limit;
        lock (_lock) limit = _limit;
        if (limit <= 0) return;
        double waitSeconds;
        lock (_lock)
        {
            var now = DateTimeOffset.UtcNow;
            double elapsed = (now - _last).TotalSeconds;
            _last = now;
            _tokens = Math.Min(limit, _tokens + elapsed * limit);
            _tokens -= bytes;
            if (_tokens >= 0) return;
            waitSeconds = -_tokens / limit;
        }
        if (waitSeconds > 0)
            await Task.Delay(TimeSpan.FromSeconds(Math.Min(waitSeconds, 5)), ct).ConfigureAwait(false);
    }
}
