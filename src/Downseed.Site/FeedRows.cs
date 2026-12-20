using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using AngleSharp.Dom;
using AngleSharp.Html.Parser;

namespace Downseed.Site;

/// <summary>One of the homepage's late rows: which part of the page it is, and what the page says to ask for.</summary>
/// <summary>
/// One row's request, with the names the site's own script sends. <paramref name="Key"/> is the choice's own
/// <c>data-key</c> («rating__imdb» and the like): the site's request carries it beside <c>cat</c>, and without it the
/// server answers its default list - or its unauthorized body - instead of the choice that was pressed.
/// </summary>
public sealed record FeedRowRequest(string Endpoint, string Term, string Exc, string Type = "", int PerPage = 0, string Key = "");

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
        if (row.Key.Length > 0) pairs.Add("key=" + Uri.EscapeDataString(row.Key));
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

    /// <summary>The first 200 characters of an answer on one line, so a log line stays a line.</summary>
    private static string Head(string body)
    {
        var flat = (body ?? "").Replace("\r", " ").Replace("\n", " ");
        return flat.Length <= 200 ? flat : flat.Substring(0, 200) + "…";
    }

    internal sealed record Ask(bool Ok, string Html, bool Unauthorized, string Note)
    {
        public FeedRowAnswer ToAnswer(int requests) => new(Ok, Html, requests, Note);
    }

    /// <summary>
    /// Where one row's request and the first of its answer go. A filter press that returns the same cards as before is
    /// not a naming problem: it is a request whose answer has to be read. Main asked for the call itself - the address,
    /// the status and the start of the answer - and this is the only place that has all three (2026-12-20).
    /// </summary>
    public static Action<string>? Diagnostic;

    internal static async Task<Ask> AskAsync(ISiteHttp http, string homeUrl, FeedRowRequest row, string token, CancellationToken ct)
    {
        var url = homeUrl.TrimEnd('/') + "/" + row.Endpoint + "/";
        var response = await http.PostAsync(url, FormOf(row, token), ct).ConfigureAwait(false);
        Diagnostic?.Invoke("filter: post " + url + " term=" + row.Term + " exc=" + row.Exc + " type=" + row.Type
            + " status=" + response.Status + " body=" + Head(response.Body));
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

/// <summary>One entry in a row's own filter list, as the page prints it.</summary>
public sealed record FeedFilterItem(string Label, string Term, string Key, bool Selected);

/// <summary>
/// A row's filter list, taken from the page that draws the row. The site ships it in the row's own header -
/// <c>div.list__sub__cats</c> with <c>id="&lt;kind&gt;__filter"</c>, the list's <c>data-exc</c> or <c>data-ppp</c>, and one
/// <c>li[data-term]</c> per choice carrying its own label - so the choices are the site's words and the terms are the
/// site's terms, never a list this app invents. Measured 2026-12-14 on /main: episodes 13 choices, series 11, films
/// with <c>data-ppp="10"</c> instead of <c>data-exc</c>.
/// </summary>
public sealed record FeedFilterList(string RowTitle, string Kind, string Endpoint, string Type, string Exc, int PerPage,
    IReadOnlyList<FeedFilterItem> Items)
{
    /// <summary>The request that asks this row for one of its own choices.</summary>
    public FeedRowRequest Request(FeedFilterItem item) => new(Endpoint, item.Term, Exc, Type, PerPage, item.Key);
}

/// <summary>
/// The filter lists a page carries, in the page's order. Only the three the site actually ships are read, and each
/// one names its endpoint from its own id: a list whose id names nothing known is skipped rather than guessed at,
/// because a guessed endpoint is a row that silently stops arriving.
/// </summary>
public static class FeedFilters
{
    private static readonly HtmlParser Parser = new();

    public static IReadOnlyList<FeedFilterList> Read(string pageHtml)
    {
        if (string.IsNullOrWhiteSpace(pageHtml)) return Array.Empty<FeedFilterList>();
        using var doc = Parser.ParseDocument(pageHtml);
        var lists = new List<FeedFilterList>();
        foreach (var list in doc.QuerySelectorAll("div.list__sub__cats"))
        {
            var id = list.GetAttribute("id") ?? "";
            const string suffix = "__filter";
            if (!id.EndsWith(suffix, StringComparison.Ordinal)) continue;
            var kind = id[..^suffix.Length];
            var (endpoint, type) = kind switch
            {
                "movies" => (FeedRows.FilmsEndpoint, ""),
                "episodes" => (FeedRows.EpisodesEndpoint, "episodes"),
                "series" => (FeedRows.SeriesEndpoint, "series"),
                _ => ("", ""),
            };
            if (endpoint.Length == 0) continue;

            var items = new List<FeedFilterItem>();
            foreach (var li in list.QuerySelectorAll("li[data-term]"))
            {
                var term = li.GetAttribute("data-term") ?? "";
                if (term.Length == 0) continue;
                var label = Html.Collapse(li.QuerySelector("span")?.TextContent ?? li.TextContent);
                if (label.Length == 0) continue;
                items.Add(new FeedFilterItem(label, term, li.GetAttribute("data-key") ?? "",
                    li.ClassList.Contains("selected")));
            }
            if (items.Count == 0) continue;

            var perPage = 0;
            if (int.TryParse(list.GetAttribute("data-ppp") ?? "", NumberStyles.Integer, CultureInfo.InvariantCulture, out var ppp))
                perPage = ppp;

            // The row's own heading, from the header block the list sits in; the filter button repeats it when a
            // page has no heading above the list.
            var head = list.ParentElement;
            while (head is not null && !head.ClassList.Contains("main__head")) head = head.ParentElement;
            var title = Html.Collapse(head?.QuerySelector("h2.__head__text")?.TextContent
                                      ?? list.QuerySelector(".filter__bttn b")?.TextContent ?? "");

            lists.Add(new FeedFilterList(title, kind, endpoint, type, list.GetAttribute("data-exc") ?? "", perPage, items));
        }
        return lists;
    }
}

/// <summary>The cards a row's answer carries, read by the same reader every other card on the site is read by.</summary>
public static class FeedCards
{
    private static readonly HtmlParser Parser = new();

    public static IReadOnlyList<SearchHit> Read(string html, string pageUrl)
    {
        if (string.IsNullOrWhiteSpace(html)) return Array.Empty<SearchHit>();
        using var doc = Parser.ParseDocument(html);
        return SearchPage.ReadCards(doc, pageUrl);
    }
}
