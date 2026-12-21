using System.Net;
using System.Net.Http.Headers;

namespace Downseed.Site;

public sealed class SiteHttpException : Exception
{
    public SiteHttpException(string message, SiteFailureKind kind, string url = "", bool challenged = false) : base(message)
    {
        Kind = kind;
        Url = url;
        Challenged = challenged;
    }

    public SiteFailureKind Kind { get; }

    /// <summary>
    /// True when the answer was the site's own access check (a challenge meant for a browser and a person), not a
    /// plain refusal. A 403 that is a geo-block and a 403 that is a Cloudflare check are the same refusal to the rest
    /// of the app; only the screen that talks to the person needs to tell them apart. Set where the check is
    /// recognised, so nothing downstream reads a message to find out.
    /// </summary>
    public bool Challenged { get; }

    /// <summary>The address the answer came from, after redirects, when the failure is about an answer rather than a
    /// connection. Empty when nothing was answered. It is what lets a caller tell "this address is the file" from
    /// "this address is a page that could not be read".</summary>
    public string Url { get; }

    /// <summary>True when the answer could not be read as a page at all, rather than the connection failing.</summary>
    public bool NotAPage { get; init; }

    /// <summary>True when the answer was the file itself, so <see cref="Url"/> is a download address.</summary>
    public bool IsFile { get; init; }
}

public enum SiteFailureKind
{
    None,
    NotFound,

    /// <summary>The page is not where the link said it was: the site answered with its own home page instead.
    /// A moved page is not a dead link, and the two must not share a sentence.</summary>
    Moved,
    Refused,
    NoConnection,
    Timeout,
    MarkupChanged,

    /// <summary>The link landed on a page that lists titles rather than on one film's page. It is an answer, not a
    /// glitch: asking the same list again finds the same list.</summary>
    Listing,

    Unclassified,
}

/// <summary>
/// One response. Body is read only for html/text/json/xml, capped, and Truncated says the page went on past the cap.
/// <see cref="BodyUnread"/> says the answer was not read at all, so an empty <see cref="Body"/> there means
/// "we did not read it" and never "the page was empty".
/// </summary>
public sealed record SiteResponse(
    int Status,
    IReadOnlyDictionary<string, string> Headers,
    string Url,
    string Body = "",
    bool Truncated = false,
    bool BodyUnread = false)
{
    public string? Location => Headers.TryGetValue("location", out var v) ? v : null;
}

/// <summary>One GET or one form POST, redirects not followed. Tests supply their own implementation.</summary>
public interface ISiteHttp
{
    Task<SiteResponse> GetAsync(string url, CancellationToken ct = default);
    void SetReferer(string referer);

    /// <summary>
    /// Put one cookie on the jar for the host of <paramref name="url"/>, for a key the site hands out on one host
    /// and reads on the next hop. A transport that cannot set cookies throws, and the caller carries on without it.
    /// </summary>
    void SetCookie(string url, string name, string value)
        => throw new NotSupportedException("this transport cannot set cookies");

    /// <summary>
    /// Present the same User-Agent the browser presented when it cleared the site's check. A transport that cannot
    /// change it throws, and the caller carries on: the cookie is the part that matters, and a client that pretends
    /// to be a browser it is not is worse than one that says what it is.
    /// </summary>
    void SetUserAgent(string userAgent)
        => throw new NotSupportedException("this transport cannot set a user agent");

    /// <summary>
    /// One form POST, redirects not followed. A transport that only reads answers throws, so every existing
    /// implementation keeps compiling and the one caller that needs to post says plainly when it cannot.
    /// </summary>
    Task<SiteResponse> PostAsync(string url, string form, CancellationToken ct = default)
        => throw new NotSupportedException("this transport cannot post");
}

/// <summary>Real network code. One GET, redirects NOT followed here.</summary>
public sealed class SiteHttp : ISiteHttp, IDisposable
{
    public const int MaxBodyBytes = 8 * 1024 * 1024;
    // Main's decision, 2026-12-21: six seconds per server, so one request has to fit twice inside it. Twelve seconds
    // was the number that made a press into four minutes: every host that never answered cost twelve, four times over.
    // The site's own pages answered in 200-840 ms on the runner, and a host that has not spoken in 2.5 s is not going
    // to.
    public const int TimeoutMs = 2500;

    private readonly HttpClient _client;
    private readonly CookieContainer _cookies;
    private readonly string _userAgent;
    private string? _referer;

    /// <summary>
    /// The client the site answers. Every part of the app that touches the site's own host uses this one string, so an
    /// image host cannot be asked by a client the site has never met and answer nothing.
    /// </summary>
    public const string DefaultUserAgent = "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/131.0.0.0 Safari/537.36";

    /// <summary>
    /// The one handler configuration for everything that talks to the site, pages and pictures alike.
    ///
    /// Two handlers in one process is two sets of TLS, proxy and connection-pool settings, and the difference between
    /// them is invisible until one of them fails: measured 2026-12-15, every poster fetch failed with a connection error
    /// to the same host whose pages loaded fine through the page client in the same run. The picture client had been
    /// built by hand and drifted. A caller that needs a different shape asks for it here instead of building its own.
    /// </summary>
    public static HttpClientHandler NewHandler(bool followRedirects, CookieContainer? cookies = null)
        => new()
        {
            AllowAutoRedirect = followRedirects,
            UseCookies = cookies is not null,
            CookieContainer = cookies ?? new CookieContainer(),
            AutomaticDecompression = DecompressionMethods.All,
        };

    /// <summary>
    /// The wait for one page. Twelve seconds is the number, and it is a rule rather than a preference: a page that
    /// arrives inside it is a page, and one that does not is the site not answering. It is a parameter only so a test
    /// can prove both sides of that line at a scale a suite can afford - the shipped value is <see cref="TimeoutMs"/>.
    /// </summary>
    public SiteHttp(string userAgent = DefaultUserAgent, int? timeoutMs = null)
    {
        _userAgent = userAgent;
        _cookies = new CookieContainer();
        // Two temporary experiment switches, set only by a chain run that is narrowing one question: does this client
        // get a single newline instead of the page because of a cookie it carries across the redirect, or because it
        // reuses a connection. Empty environment means the client as it ships.
        var noCookies = Environment.GetEnvironmentVariable("DOWNSEED_NO_COOKIES") == "1";
        var handler = new HttpClientHandler
        {
            AllowAutoRedirect = false,
            UseCookies = !noCookies,
            CookieContainer = _cookies,
            AutomaticDecompression = DecompressionMethods.All,
        };
        _client = new HttpClient(handler) { Timeout = TimeSpan.FromMilliseconds(timeoutMs ?? TimeoutMs) };
        _client.DefaultRequestHeaders.UserAgent.ParseAdd(_userAgent);
        _client.DefaultRequestHeaders.Accept.ParseAdd("text/html,application/xhtml+xml,application/xml;q=0.9,*/*;q=0.8");
        _client.DefaultRequestHeaders.AcceptLanguage.ParseAdd("ar,en;q=0.8");
        // A browser asks for compressed bytes and sends the headers a page load sends. The wire trace showed ae=none, which
        // is one more thing that makes this client look like a fetcher rather than a person: the site challenges those.
        _client.DefaultRequestHeaders.AcceptEncoding.ParseAdd("gzip, deflate, br");
        _client.DefaultRequestHeaders.TryAddWithoutValidation("Upgrade-Insecure-Requests", "1");
        _client.DefaultRequestHeaders.TryAddWithoutValidation("Sec-Fetch-Site", "same-origin");
        _client.DefaultRequestHeaders.TryAddWithoutValidation("Sec-Fetch-Mode", "navigate");
        _client.DefaultRequestHeaders.TryAddWithoutValidation("Sec-Fetch-Dest", "document");
    }

    public void SetReferer(string referer) => _referer = referer;

    /// <summary>
    /// The User-Agent the browser presented when it cleared the site's check. The site ties the clearance to the client
    /// that earned it, so the retry has to look like that client or the cookie is spent for nothing.
    /// </summary>
    public void SetUserAgent(string userAgent)
    {
        if (string.IsNullOrWhiteSpace(userAgent)) return;
        try
        {
            _client.DefaultRequestHeaders.UserAgent.Clear();
            _client.DefaultRequestHeaders.UserAgent.ParseAdd(userAgent);
        }
        catch (FormatException)
        {
            // A User-Agent the header parser refuses leaves the client as it was: the cookie is still worth the try.
        }
    }

    /// <summary>
    /// The gateway reads a cookie the wrapper set on the hop before it. This puts that cookie on the jar for the
    /// host that will read it, so the chain does not depend on the jar carrying it across a host change.
    /// </summary>
    public void SetCookie(string url, string name, string value)
    {
        if (string.IsNullOrWhiteSpace(name) || !Uri.TryCreate(url, UriKind.Absolute, out var uri)) return;
        if (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps) return;
        try
        {
            _cookies.Add(new Cookie(name, value ?? "") { Domain = uri.Host, Path = "/" });
        }
        catch (CookieException)
        {
            // A name or value the jar refuses is not worth failing the scan over: the wrapper's own cookie is
            // still on the jar, and that is the normal path.
        }
    }

    public async Task<SiteResponse> GetAsync(string url, CancellationToken ct = default)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        return await SendAsync(request, ct).ConfigureAwait(false);
    }

    /// <summary>
    /// One form POST, the way the site's own script makes it: url-encoded, asking for JSON, marked as the
    /// page's own XHR. The body is the caller's; the site's season request puts its season id and token there.
    /// </summary>
    public async Task<SiteResponse> PostAsync(string url, string form, CancellationToken ct = default)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, url);
        request.Headers.TryAddWithoutValidation("Accept", "application/json, text/javascript, */*; q=0.01");
        request.Headers.TryAddWithoutValidation("X-Requested-With", "XMLHttpRequest");
        request.Content = new StringContent(form ?? "", System.Text.Encoding.UTF8, "application/x-www-form-urlencoded");
        return await SendAsync(request, ct).ConfigureAwait(false);
    }

    private async Task<SiteResponse> SendAsync(HttpRequestMessage request, CancellationToken ct)
    {
        if (!string.IsNullOrEmpty(_referer)) request.Headers.Referrer = new Uri(_referer);
        if (Environment.GetEnvironmentVariable("DOWNSEED_FRESH_CONNECTION") == "1") request.Headers.ConnectionClose = true;
        // The page side of the wire trace: the same fields the downloader prints for a file request, so the two can be
        // put side by side in one run on one box. Shapes only - scheme, host, status, length, first byte - and whether
        // a referer was sent, as a length.
        var trace = request.RequestUri;
        var refererLength = request.Headers.Referrer?.ToString().Length ?? 0;
        // What we claim, as a fingerprint and never as a value: an encoding we ask for and the server will not give
        // is an empty body with a 200 on it, and the language and user agent are how a wrapper decides who is asking.
        // Read from the client's defaults as well as the request: the user agent, accept and accept-language are set
        // on the client, so a fingerprint that reads only the request prints nothing and says nothing.
        static string Fingerprint(string? value) => string.IsNullOrEmpty(value) ? "none" : value.Replace(" ", "");
        var defaults = _client.DefaultRequestHeaders;
        var acceptEncoding = Fingerprint(
            request.Headers.AcceptEncoding.Count > 0 ? request.Headers.AcceptEncoding.ToString() : defaults.AcceptEncoding.ToString());
        var acceptLanguage = Fingerprint(
            request.Headers.AcceptLanguage.Count > 0 ? request.Headers.AcceptLanguage.ToString() : defaults.AcceptLanguage.ToString());
        var agent = request.Headers.UserAgent.Count > 0 ? request.Headers.UserAgent.ToString() : defaults.UserAgent.ToString();
        var agentHead = agent.Length > 24 ? agent[..24].Replace(" ", "") : agent.Replace(" ", "");
        // What the jar is carrying into this request, and for which host: a cookie set on one host and sent to another
        // after a redirect is exactly the kind of thing a WAF answers with an empty document.
        var cookies = _cookies.GetCookies(trace is null ? new Uri("https://invalid/") : trace);
        // The hosts are marked, not named: this line is uploaded with every run's log, and a run that carried the site's
        // own name into an artifact failed the upload check on 2026-12-21 (285 lines across 21 files). The marks keep
        // what the line is for - which host a cookie came from, and whether it travelled to another one.
        var cookieHosts = string.Join(",", cookies.Cast<System.Net.Cookie>()
            .Select(c => Downseed.Engine.WireTrace.HostMark(c.Domain)).Distinct());
        var started = System.Diagnostics.Stopwatch.GetTimestamp();
        HttpResponseMessage response;
        try
        {
            response = await _client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
        }
        catch (TaskCanceledException) when (!ct.IsCancellationRequested)
        {
            Downseed.Engine.WireTrace.Line("wire req=page scheme=" + (trace?.Scheme ?? "") + " host=" + Downseed.Engine.WireTrace.HostMark(trace?.Host)
                + " tls=fail result=timeout referer=" + (refererLength > 0 ? "yes" : "no") + " range=no ttfb="
                + (long)System.Diagnostics.Stopwatch.GetElapsedTime(started).TotalMilliseconds + "ms");
            throw new SiteHttpException("timeout", SiteFailureKind.Timeout);
        }
        catch (HttpRequestException ex)
        {
            Downseed.Engine.WireTrace.Line("wire req=page scheme=" + (trace?.Scheme ?? "") + " host=" + Downseed.Engine.WireTrace.HostMark(trace?.Host)
                + " tls=fail result=" + ex.GetType().Name + " referer=" + (refererLength > 0 ? "yes" : "no") + " range=no ttfb="
                + (long)System.Diagnostics.Stopwatch.GetElapsedTime(started).TotalMilliseconds + "ms");
            throw new SiteHttpException(ex.Message, SiteFailureKind.NoConnection);
        }
        Downseed.Engine.WireTrace.Line("wire req=page scheme=" + (trace?.Scheme ?? "") + " host=" + Downseed.Engine.WireTrace.HostMark(trace?.Host)
            + " tls=ok status=" + (int)response.StatusCode + " http=" + response.Version.ToString()
            + " ae=" + acceptEncoding + " al=" + acceptLanguage + " ua=" + agentHead
            + " cookies=" + cookies.Count + " cookiehosts=" + (cookieHosts.Length > 0 ? cookieHosts : "none")
            + " referer=" + (refererLength > 0 ? "yes" : "no") + " range=no ttfb="
            + (long)System.Diagnostics.Stopwatch.GetElapsedTime(started).TotalMilliseconds + "ms");

        using (response)
        {
            var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var h in response.Headers) headers[h.Key.ToLowerInvariant()] = string.Join(", ", h.Value);
            foreach (var h in response.Content.Headers) headers[h.Key.ToLowerInvariant()] = string.Join(", ", h.Value);

            var status = (int)response.StatusCode;
            var readable = status is not (301 or 302 or 303 or 307 or 308);
            var body = "";
            var truncated = false;
            var unread = false;
            if (readable && response.Content is not null)
            {
                var ctType = headers.TryGetValue("content-type", out var ctv) ? ctv.ToLowerInvariant() : "";
                var textual = ctType.Length == 0 || ctType.Contains("html") || ctType.Contains("text") || ctType.Contains("xml") || ctType.Contains("json");
                if (textual)
                {
                    // A body that stops before the length it declared is the connection ending, not a page: the client
                    // raises HttpIOException, which is an IOException and not an HttpRequestException, so the two catches
                    // above never saw it. Measured 2026-12-15 against a local server that declared 2,036 bytes and sent
                    // 500: it arrived here as "unexpected error: HttpIOException" - the generic sentence, no retry, and
                    // no wire line at all, because the trace is written after the body. The film page is 164,510 bytes
                    // and its first download block starts at 79,766, so a body cut short is a page with no download
                    // link in it, reported as an unreadable page. It is a dropped connection and it is worth one more ask.
                    try
                    {
                        await using var stream = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
                        (body, truncated) = await ReadCappedAsync(stream, ct).ConfigureAwait(false);
                    }
                    catch (OperationCanceledException) when (!ct.IsCancellationRequested)
                    {
                        // The client's own timeout can fire while the body is still arriving. That is not the person
                        // pressing cancel, and letting it out as one ends the scan with no line on the screen at all.
                        Downseed.Engine.WireTrace.Line("wire page-read host=" + Downseed.Engine.WireTrace.HostMark(trace?.Host) + " path=" + Downseed.Engine.WireTrace.PathOf(trace?.ToString() ?? "")
                            + " status=" + status + " result=timeout-in-body read=" + body.Length);
                        throw new SiteHttpException("the page was still arriving when the wait ran out", SiteFailureKind.Timeout);
                    }
                    catch (IOException ex)
                    {
                        Downseed.Engine.WireTrace.Line("wire page-read host=" + Downseed.Engine.WireTrace.HostMark(trace?.Host) + " path=" + Downseed.Engine.WireTrace.PathOf(trace?.ToString() ?? "")
                            + " status=" + status + " result=short-body read=" + body.Length + " why=" + ex.GetType().Name);
                        throw new SiteHttpException("the page ended before it arrived whole", SiteFailureKind.NoConnection);
                    }
                }
                else
                {
                    // Not read. Saying so is the point: an empty Body that means "skipped" is what turns a file or a
                    // mislabelled answer into "the page is empty", which every reader above reports as markup changed.
                    unread = true;
                }
            }
            return new SiteResponse(status, headers, request.RequestUri?.ToString() ?? "", body, truncated, unread);
        }
    }

    private static async Task<(string Body, bool Truncated)> ReadCappedAsync(Stream stream, CancellationToken ct)
    {
        var buffer = new byte[64 * 1024];
        using var memory = new MemoryStream();
        var over = false;
        while (true)
        {
            var read = await stream.ReadAsync(buffer, ct).ConfigureAwait(false);
            if (read <= 0) break;
            var room = MaxBodyBytes - (int)memory.Length;
            if (read > room)
            {
                memory.Write(buffer, 0, room);
                over = true;
                break;
            }
            memory.Write(buffer, 0, read);
            if (memory.Length >= MaxBodyBytes)
            {
                over = await stream.ReadAsync(buffer.AsMemory(0, 1), ct).ConfigureAwait(false) > 0;
                break;
            }
        }
        return (System.Text.Encoding.UTF8.GetString(memory.ToArray()), over);
    }

    public void Dispose() => _client.Dispose();
}

/// <summary>
/// An answer that is not a page. <see cref="File"/> is the address when the answer was the file itself, and
/// <see cref="Why"/> is the sentence when it was something else. One of the two is always set.
/// </summary>
public sealed record NotPage(string File, string Why);

/// <summary>Bounded redirect following with loop detection, plus the challenge and truncation checks.</summary>
public sealed class Fetcher
{
    public const int MaxRedirectHops = 4;

    private readonly ISiteHttp _http;

    public Fetcher(ISiteHttp http) => _http = http;

    /// <summary>
    /// True when the answer is the site's own access check. The marker decides, not the status: a check is served
    /// with 200 as readily as with 403, and asking only about 403/429/503 answered "not a check" for a 200 one,
    /// which every caller read as "this is the real page". A plain page on a protected site carries
    /// <c>challenge-platform</c> for its ordinary script, so that word alone is not a marker.
    /// </summary>
    public static bool LooksLikeChallenge(SiteResponse r) => ChallengeEvidence(r).Length > 0;

    /// <summary>
    /// The evidence that made an answer a challenge, as a token, or empty when it was not one. A refusal has to be
    /// able to name its evidence: a page that merely carries Cloudflare's script somewhere in a 200 with a real body
    /// is not a challenge, and a detector that cannot say which marker fired is the defect rather than the site.
    /// </summary>
    /// <summary>
    /// True only when the answer carries a challenge's own marker. A cloudflare-served 403, 429 or 503 is not enough:
    /// a rate-limited request and a host having a bad minute both wear that server header, and asking a browser to
    /// clear those costs the person up to forty-five seconds to reach the same refusal the app can say at once.
    /// </summary>
    public static bool IsChallengeItself(SiteResponse r) => ChallengeOwnMarker(r).Length > 0;

    private static string ChallengeOwnMarker(SiteResponse r)
    {
        if (r.Headers.ContainsKey("cf-mitigated")) return "cf-mitigated-header";
        var head = r.Body.Length > 4000 ? r.Body[..4000] : r.Body;
        if (head.Contains("_cf_chl_opt", StringComparison.OrdinalIgnoreCase)) return "cf_chl_opt-marker";
        if (head.Contains("cf-browser-verification", StringComparison.OrdinalIgnoreCase)) return "cf-browser-verification-marker";
        if (head.Contains("just a moment", StringComparison.OrdinalIgnoreCase)) return "challenge-title-marker";
        return "";
    }

    public static string ChallengeEvidence(SiteResponse r)
    {
        if (r.Headers.ContainsKey("cf-mitigated")) return "cf-mitigated-header";
        var head = r.Body.Length > 4000 ? r.Body[..4000] : r.Body;
        if (head.Contains("_cf_chl_opt", StringComparison.OrdinalIgnoreCase)) return "cf_chl_opt-marker";
        if (head.Contains("cf-browser-verification", StringComparison.OrdinalIgnoreCase)) return "cf-browser-verification-marker";
        if (r.Status is 403 or 429 or 503)
        {
            var server = r.Headers.TryGetValue("server", out var s) ? s.ToLowerInvariant() : "";
            if (server.Contains("cloudflare") || head.Contains("just a moment", StringComparison.OrdinalIgnoreCase))
                return "status" + r.Status + "-cloudflare";
        }
        return "";
    }

    /// <summary>
    /// The one rule for a body that cannot be read as a page, asked by every place that parses a body: a body that was
    /// skipped, or a 2xx with no body at all, is not a page, and the address it came from decides whether it is the
    /// file. Written once so the five readers cannot drift into five judgements.
    /// </summary>
    public static NotPage? ReadAsPage(SiteResponse r)
    {
        var why = UnreadableAnswer(r);
        if (why is null) return null;
        return Gateway.IsFileAddress(r.Url) || IsFileAnswer(r) ? new NotPage(r.Url, "") : new NotPage("", why);
    }

    /// <summary>
    /// True when the answer is the file itself, judged by what the server called it. The address is not enough on its
    /// own: a wrapper can answer 200 with the video and no redirect, and then the wrapper's own address is the
    /// download address.
    /// </summary>
    public static bool IsFileAnswer(SiteResponse r)
    {
        var ctType = r.Headers.TryGetValue("content-type", out var v) ? v.ToLowerInvariant() : "";
        return ctType.StartsWith("video/", StringComparison.Ordinal)
            || ctType.StartsWith("audio/", StringComparison.Ordinal)
            || ctType.Contains("octet-stream", StringComparison.Ordinal)
            || ctType.Contains("application/zip", StringComparison.Ordinal)
            || ctType.Contains("application/x-", StringComparison.Ordinal);
    }

    /// <summary>
    /// The sentence for an answer that cannot be read as a page, or null when it can. The throwing path and the
    /// series reader both ask this, so the rule is written once and cannot drift between them.
    /// </summary>
    public static string? UnreadableAnswer(SiteResponse r)
    {
        if (r.BodyUnread)
        {
            var ctType = r.Headers.TryGetValue("content-type", out var v) && v.Length > 0 ? v : "no content type";
            return "the site answered HTTP " + r.Status + " with " + ctType + ", which is not a page, so it was not read";
        }
        if (r.Status is >= 200 and < 300 && r.Body.Length == 0)
            return "the site answered HTTP " + r.Status + " with an empty body, so there was no page to read";
        // JSON is readable text, so it used to reach the page reader and come out as "no link on the page looks like
        // a download page". It is an answer, just not a page.
        if (r.Status is >= 200 and < 300)
        {
            var ctType = r.Headers.TryGetValue("content-type", out var v) ? v.ToLowerInvariant() : "";
            if (ctType.Contains("json", StringComparison.Ordinal))
                return "the site answered HTTP " + r.Status + " with " + ctType + ", which is not a page";
        }
        return null;
    }

    public async Task<SiteResponse> BoundedGetAsync(string start, bool follow = true, CancellationToken ct = default)
    {
        var url = start;
        var seen = new List<string>();
        for (var i = 0; i <= MaxRedirectHops; i++)
        {
            var r = await _http.GetAsync(url, ct).ConfigureAwait(false);
            var location = r.Location;
            if (!follow || r.Status is not (301 or 302 or 303 or 307 or 308) || string.IsNullOrEmpty(location)) return r;
            if (seen.Contains(url)) throw new SiteHttpException("redirect loop", SiteFailureKind.Unclassified);
            seen.Add(url);
            url = UrlUtils.Resolve(url, location);
        }
        throw new SiteHttpException("too many redirects", SiteFailureKind.Unclassified);
    }

    public async Task<SiteResponse> GetAsync(string url, bool follow = true, CancellationToken ct = default)
    {
        var r = await BoundedGetAsync(url, follow, ct).ConfigureAwait(false);
        // The body is read by now, so this line can carry the two things the header-only line cannot: how long the
        // answer was, and whether this app judged it a challenge. A refusal with no HTTP status anywhere in the trace
        // is either the site's bot protection or this detector misfiring, and only these two numbers tell them apart.
        if (Uri.TryCreate(r.Url, UriKind.Absolute, out var seen))
        {
            // What the body actually is when it is tiny: a newline, a space and a NUL read the same in a length and
            // are three different answers. And the encodings the server chose, because an answer we asked for in an
            // encoding it would not give us is an empty body with a 200 on it.
            var firstByte = r.Body.Length is > 0 and <= 4 ? " byte=0x" + ((int)r.Body[0]).ToString("X2") : "";
            var contentEncoding = r.Headers.TryGetValue("content-encoding", out var ce) ? ce : "none";
            var transferEncoding = r.Headers.TryGetValue("transfer-encoding", out var te) ? te : "none";
            Downseed.Engine.WireTrace.Line("wire page-read host=" + Downseed.Engine.WireTrace.HostMark(seen.Host) + " path=" + Downseed.Engine.WireTrace.PathOf(r.Url)
                + " status=" + r.Status
                + " len=" + r.Body.Length + firstByte + " ce=" + contentEncoding + " te=" + transferEncoding
                + " challenge=" + (ChallengeEvidence(r) is { Length: > 0 } why ? why : "no"));
        }
        if (LooksLikeChallenge(r)) throw new SiteHttpException("anti-bot challenge", SiteFailureKind.Refused, challenged: true);
        if (r.Truncated) throw new SiteHttpException("page over the body cap", SiteFailureKind.MarkupChanged);
        var unreadable = UnreadableAnswer(r);
        if (unreadable is not null)
            throw new SiteHttpException(unreadable, SiteFailureKind.Unclassified, r.Url)
            {
                NotAPage = true,
                IsFile = Gateway.IsFileAddress(r.Url) || IsFileAnswer(r),
            };
        return r;
    }

    /// <summary>One redirect hop, not followed.</summary>
    public async Task<(string? Next, SiteResponse Response)> HopAsync(string url, CancellationToken ct = default)
    {
        var r = await GetAsync(url, follow: false, ct).ConfigureAwait(false);
        return (r.Location is { Length: > 0 } loc ? UrlUtils.Resolve(url, loc) : null, r);
    }
}

