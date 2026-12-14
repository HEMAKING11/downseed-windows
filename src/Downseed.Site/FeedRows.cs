using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Downseed.Site;

/// <summary>One of the homepage's late rows: which part of the page it is, and what the page says to ask for.</summary>
public sealed record FeedRowRequest(string Endpoint, string Term, string Exc, string Type = "", int PerPage = 0);

/// <summary>
/// What the row's answer was worth. <see cref="Html"/> is the cards the site sent, empty when it sent none;
/// <see cref="Requests"/> is how many times the site was asked, so a caller can prove it asked once.
/// </summary>
public sealed record FeedRowAnswer(bool Ok, string Html, int Requests, string Note = "");

/// <summary>
/// The homepage's rows that carry no cards in its HTML. The site's own bundle loads them with
/// <c>POST https://myseed.tv/&lt;endpoint&gt;/</c>, form-encoded, carrying the selected li's <c>data-term</c> as
/// <c>cat</c>, the list's <c>data-exc</c>, and the page's <c>csrf_token</c>; the answer is JSON whose <c>html</c>
/// is the cards. Measured 2026-12-14 against the site's own answers, which are the fixtures the tests read.
///
/// Three rules this holds to, because it is somebody else's server:
/// one request per row, one reload if the token is refused and never more, and no parallel asks.
/// </summary>
public static class FeedRows
{
    // The site's own names, misspelling included: a "corrected" endpoint is a row that silently stops arriving.
    public const string FilmsEndpoint = "filter__posts";
    public const string EpisodesEndpoint = "episoeds__slider";
    public const string SeriesEndpoint = "series__filter";

    private static readonly Regex TokenPattern = new("'csrf__token'\\s*:\\s*\"([^\"]+)\"", RegexOptions.Compiled);

    /// <summary>The page's own token, read from the page it belongs to. A stored one is a request the site refuses.</summary>
    public static string TokenOf(string pageHtml) => TokenPattern.Match(pageHtml) is { Success: true } m ? m.Groups[1].Value : "";

    public static string FormOf(FeedRowRequest row, string token)
    {
        var pairs = new List<string>();
        if (row.Term.Length > 0) pairs.Add("cat=" + Uri.EscapeDataString(row.Term));
        if (row.Exc.Length > 0) pairs.Add("exc=" + Uri.EscapeDataString(row.Exc));
        if (row.Type.Length > 0) pairs.Add("type=" + Uri.EscapeDataString(row.Type));
        if (row.PerPage > 0) pairs.Add("per_page=" + row.PerPage.ToString(CultureInfo.InvariantCulture));
        if (token.Length > 0) pairs.Add("csrf_token=" + Uri.EscapeDataString(token));
        return string.Join("&", pairs);
    }

    /// <summary>
    /// Ask for one row. A refused token is retried once with the token of a freshly fetched page, because the site
    /// issues it per page and a page left open goes stale; a second refusal is the answer, not a reason to loop.
    /// </summary>
    /// <summary>
    /// Ask for one row on its own. A page's rows share one <see cref="FeedSession"/> instead, so a reload is paid
    /// once for all of them rather than once per row.
    /// </summary>
    public static async Task<FeedRowAnswer> FetchAsync(ISiteHttp http, string homeUrl, string pageUrl, string pageHtml,
        FeedRowRequest row, CancellationToken ct = default)
    {
        var session = new FeedSession(http, homeUrl, pageUrl, TokenOf(pageHtml));
        return await session.FetchAsync(row, ct).ConfigureAwait(false);
    }

    internal sealed record Ask(bool Ok, string Html, bool Unauthorized, string Note)
    {
        public FeedRowAnswer ToAnswer(int requests) => new(Ok, Html, requests, Note);
    }

    internal static async Task<Ask> AskAsync(ISiteHttp http, string homeUrl, FeedRowRequest row, string token, CancellationToken ct)
    {
        var url = homeUrl.TrimEnd('/') + "/" + row.Endpoint + "/";
        var response = await http.PostAsync(url, FormOf(row, token), ct).ConfigureAwait(false);
        if (response.Status != 200) return new Ask(false, "", false, "the row's request answered " + response.Status);
        try
        {
            using var doc = JsonDocument.Parse(response.Body);
            var root = doc.RootElement;
            if (root.TryGetProperty("type", out var type) && type.GetString() == "error")
            {
                var message = root.TryGetProperty("message", out var m) ? m.GetString() ?? "" : "";
                return new Ask(false, "", message.Contains("unauthorized", StringComparison.OrdinalIgnoreCase), message);
            }
            var html = root.TryGetProperty("html", out var h) ? h.GetString() ?? "" : "";
            return new Ask(true, html, false, "");
        }
        catch (JsonException)
        {
            return new Ask(false, "", false, "the row's answer was not the JSON the site sends");
        }
    }
}

/// <summary>
/// One page's rows, asked in order with one token between them. The site issues the token per page, so a refusal
/// means the page went stale: the reload is paid once and its token serves every row after it. A page of rows is
/// therefore three asks when nothing is refused, and four calls when the first row is refused - never one reload
/// per row.
/// </summary>
public sealed class FeedSession
{
    private readonly ISiteHttp _http;
    private readonly string _homeUrl;
    private readonly string _pageUrl;
    private bool _reloaded;

    public FeedSession(ISiteHttp http, string homeUrl, string pageUrl, string token)
    {
        _http = http;
        _homeUrl = homeUrl;
        _pageUrl = pageUrl;
        Token = token;
    }

    /// <summary>The token the next row carries: the page's own, or the one a reload brought.</summary>
    public string Token { get; private set; }

    /// <summary>Every call made to the site so far, asks and reloads together.</summary>
    public int Requests { get; private set; }

    /// <summary>True once the page has been fetched again for a new token. It happens at most once per page.</summary>
    public bool Reloaded => _reloaded;

    public async Task<FeedRowAnswer> FetchAsync(FeedRowRequest row, CancellationToken ct = default)
    {
        var before = Requests;
        var answer = await FeedRows.AskAsync(_http, _homeUrl, row, Token, ct).ConfigureAwait(false);
        Requests++;
        if (!answer.Unauthorized) return answer.ToAnswer(Requests - before);
        if (_reloaded) return new FeedRowAnswer(false, "", Requests - before, "the site refused the row after the page was reloaded");

        _reloaded = true;
        var page = await _http.GetAsync(_pageUrl, ct).ConfigureAwait(false);
        Requests++;
        var fresh = FeedRows.TokenOf(page.Body);
        if (fresh.Length == 0) return new FeedRowAnswer(false, "", Requests - before, "the page carried no token to retry with");
        Token = fresh;
        answer = await FeedRows.AskAsync(_http, _homeUrl, row, Token, ct).ConfigureAwait(false);
        Requests++;
        return answer.Unauthorized
            ? new FeedRowAnswer(false, "", Requests - before, "the site refused the row's request twice")
            : answer.ToAnswer(Requests - before);
    }
}
