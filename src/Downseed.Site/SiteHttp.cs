using System.Net;
using System.Net.Http.Headers;

namespace Downseed.Site;

public sealed class SiteHttpException : Exception
{
    public SiteHttpException(string message, SiteFailureKind kind) : base(message) => Kind = kind;
    public SiteFailureKind Kind { get; }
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
    Unclassified,
}

/// <summary>One response. Body is read only for html/text/json/xml, capped, and Truncated says the page went on past the cap.</summary>
public sealed record SiteResponse(
    int Status,
    IReadOnlyDictionary<string, string> Headers,
    string Url,
    string Body = "",
    bool Truncated = false)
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
    public const int TimeoutMs = 12000;

    private readonly HttpClient _client;
    private readonly CookieContainer _cookies;
    private readonly string _userAgent;
    private string? _referer;

    public SiteHttp(string userAgent = "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/131.0.0.0 Safari/537.36")
    {
        _userAgent = userAgent;
        _cookies = new CookieContainer();
        var handler = new HttpClientHandler
        {
            AllowAutoRedirect = false,
            UseCookies = true,
            CookieContainer = _cookies,
            AutomaticDecompression = DecompressionMethods.All,
        };
        _client = new HttpClient(handler) { Timeout = TimeSpan.FromMilliseconds(TimeoutMs) };
        _client.DefaultRequestHeaders.UserAgent.ParseAdd(_userAgent);
        _client.DefaultRequestHeaders.Accept.ParseAdd("text/html,application/xhtml+xml,application/xml;q=0.9,*/*;q=0.8");
        _client.DefaultRequestHeaders.AcceptLanguage.ParseAdd("ar,en;q=0.8");
    }

    public void SetReferer(string referer) => _referer = referer;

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
        HttpResponseMessage response;
        try
        {
            response = await _client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
        }
        catch (TaskCanceledException) when (!ct.IsCancellationRequested)
        {
            throw new SiteHttpException("timeout", SiteFailureKind.Timeout);
        }
        catch (HttpRequestException ex)
        {
            throw new SiteHttpException(ex.Message, SiteFailureKind.NoConnection);
        }

        using (response)
        {
            var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var h in response.Headers) headers[h.Key.ToLowerInvariant()] = string.Join(", ", h.Value);
            foreach (var h in response.Content.Headers) headers[h.Key.ToLowerInvariant()] = string.Join(", ", h.Value);

            var status = (int)response.StatusCode;
            var readable = status is not (301 or 302 or 303 or 307 or 308);
            var body = "";
            var truncated = false;
            if (readable && response.Content is not null)
            {
                var ctType = headers.TryGetValue("content-type", out var ctv) ? ctv.ToLowerInvariant() : "";
                var textual = ctType.Length == 0 || ctType.Contains("html") || ctType.Contains("text") || ctType.Contains("xml") || ctType.Contains("json");
                if (textual)
                {
                    await using var stream = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
                    (body, truncated) = await ReadCappedAsync(stream, ct).ConfigureAwait(false);
                }
            }
            return new SiteResponse(status, headers, request.RequestUri?.ToString() ?? "", body, truncated);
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

/// <summary>Bounded redirect following with loop detection, plus the challenge and truncation checks.</summary>
public sealed class Fetcher
{
    public const int MaxRedirectHops = 4;

    private readonly ISiteHttp _http;

    public Fetcher(ISiteHttp http) => _http = http;

    public static bool LooksLikeChallenge(SiteResponse r)
    {
        if (r.Status is not (403 or 429 or 503)) return false;
        var server = r.Headers.TryGetValue("server", out var s) ? s.ToLowerInvariant() : "";
        var head = r.Body.Length > 4000 ? r.Body[..4000].ToLowerInvariant() : r.Body.ToLowerInvariant();
        return r.Headers.ContainsKey("cf-mitigated") || server.Contains("cloudflare") || head.Contains("just a moment");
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
        if (LooksLikeChallenge(r)) throw new SiteHttpException("anti-bot challenge", SiteFailureKind.Refused);
        if (r.Truncated) throw new SiteHttpException("page over the body cap", SiteFailureKind.MarkupChanged);
        return r;
    }

    /// <summary>One redirect hop, not followed.</summary>
    public async Task<(string? Next, SiteResponse Response)> HopAsync(string url, CancellationToken ct = default)
    {
        var r = await GetAsync(url, follow: false, ct).ConfigureAwait(false);
        return (r.Location is { Length: > 0 } loc ? UrlUtils.Resolve(url, loc) : null, r);
    }
}

