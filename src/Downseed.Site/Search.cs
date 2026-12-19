using System.Globalization;
using System.Text.RegularExpressions;
using AngleSharp.Dom;

namespace Downseed.Site;

/// <summary>What a search card is. Measured 2026-12-12: the site marks an episode card with
/// <c>is__episode</c> and marks nothing else, so a card without it is a film.</summary>
public enum SearchKind
{
    Unknown,
    Movie,
    Episode,

    /// <summary>A series card. The series listing is a different component from the film card, and calling its
    /// cards films would be a wrong answer a screen cannot correct.</summary>
    Series,
}

/// <summary>One result card: the title the card states, its page, its poster and the tags under it.</summary>
public sealed record SearchHit(string Title, string Url, string Poster, SearchKind Kind, string Category, string Quality)
{
    public bool IsEpisode => Kind == SearchKind.Episode;

    /// <summary>
    /// The card's own genre («كوميدي», «أكشن»), as the page prints it in <c>.__genre</c>. Measured 2026-12-14: the
    /// element is on the films page, the category pages and the feeds alike; a card that does not carry one is left
    /// saying nothing. A year is not here on purpose: no page carries a year element, and a year inside a title is
    /// part of a name, not a field.
    /// </summary>
    public string Genre { get; init; } = "";

    /// <summary>
    /// The year the card itself prints in its category label - «مسلسلات رمضان 2026» says 2026 - and 0 when it prints
    /// none. Deliberately not read from the title: a year inside a name is part of the name («2001: A Space Odyssey»
    /// is not a 2001 release), so a filter built on titles would remove cards on a fact that is not a fact. A card
    /// that prints no year is 0 and stays visible under every year, which is what "only removes cards that visibly
    /// are not that year" means.
    /// </summary>
    public int Year { get; init; }

    public bool HasPoster => Poster.Length > 0;

    /// <summary>The last four-digit year a label prints, or 0. Last, because a category label ends with the year it
    /// belongs to («مسلسلات رمضان 2026») and a label that carried two would mean the newer one.</summary>
    public static int YearIn(string text)
    {
        if (string.IsNullOrEmpty(text)) return 0;
        var found = 0;
        for (var i = 0; i + 4 <= text.Length; i++)
        {
            if (!char.IsAsciiDigit(text[i]) || !char.IsAsciiDigit(text[i + 1]) || !char.IsAsciiDigit(text[i + 2])
                || !char.IsAsciiDigit(text[i + 3])) continue;
            // A year is a whole number: 12026 or 20261 is not one, and neither is a fragment of a longer digit run.
            if (i > 0 && char.IsAsciiDigit(text[i - 1])) continue;
            if (i + 4 < text.Length && char.IsAsciiDigit(text[i + 4])) continue;
            var year = int.Parse(text.AsSpan(i, 4));
            if (year is >= 1950 and <= 2100) found = year;
            i += 3;
        }
        return found;
    }
}

/// <summary>One of the page's own tabs (الكل / افلام / مسلسلات / حلقات / ممثلين).</summary>
public sealed record SearchTab(string Label, string Type, string Url, bool Active);

/// <summary>What a search page gave: the word it answered, its tabs, and its cards in the page's order.</summary>
public sealed record SearchResult(
    string Query,
    string Heading,
    string PageUrl,
    int Page,
    string ActiveType,
    IReadOnlyList<SearchTab> Tabs,
    IReadOnlyList<SearchHit> Hits)
{
    /// <summary>The site answered and matched nothing. That is an answer, not a failure.</summary>
    public bool IsEmpty => Hits.Count == 0;

    /// <summary>
    /// The page came back full, so asking for the next one is worth a request. The site renders no pager and
    /// states no total, so this is the only signal there is; a page past the end answers 200 with no cards.
    /// </summary>
    public bool MayHaveMore => Hits.Count >= SearchPage.PageSize;
}

public sealed record SearchOutcome(bool Ok, SearchResult? Result, string Message, SiteFailureKind Kind, bool Transient)
{
    public static SearchOutcome Success(SearchResult result) => new(true, result, "", SiteFailureKind.None, false);
    public static SearchOutcome Fail(string message, SiteFailureKind kind, bool transient = false) => new(false, null, message, kind, transient);
}

/// <summary>
/// The site's own search, read from the page it serves. Measured 2026-12-12:
///
/// - The form is a plain GET, no token: <c>/find/?word=&lt;q&gt;&amp;type=</c>. The tabs are the same address with
///   <c>type=movies</c>, <c>type=series</c>, <c>type=episodes</c>, <c>type=actors</c>; empty means "الكل".
/// - Paging is the PATH, not a parameter: <c>/find/page/2/?word=&lt;q&gt;</c>. <c>?page=2</c> answers **404**, so it
///   must never be used. The site renders no pager of its own (<c>div.paginate</c> is empty) and states no total,
///   so a full page (24 cards) is the only sign there may be more. A page past the end is HTTP 200 with no cards
///   and the site's own "لا يوجد نتائج." - measured for Clayface page 2 and الهيبة page 9. So paging stops when a
///   page comes back empty, never by counting.
/// - Only films and episodes come back. <c>type=movies</c> and <c>type=episodes</c> work; <c>type=series</c>
///   answered 0 cards for "مسلسل", "الهيبة", "بيت بابا" and "عالم افتراضي", and <c>type=actors</c> answered 0 for
///   an actor's own name. A series is reached through its episodes, never as a series card.
/// - Arabic diacritics break the match: "الهَيْبَة" answered 0 cards where "الهيبة" answered 24. So a query is
///   cleaned before it is sent (<see cref="Clean"/>), which is the one thing this class does to the words.
/// - A page with no results is still HTTP 200, with the site's own note "لا يوجد نتائج." where the cards go.
/// </summary>
public static class SearchPage
{
    /// <summary>Cards the site puts on one page. Measured: 24 on every query tried, paged or not.</summary>
    public const int PageSize = 24;

    /// <summary>The path the search lives at, and the path a later page lives at.</summary>
    public const string SearchPath = "/find/";

    private static readonly Regex Diacritics = new("[\\u064B-\\u0652\\u0670\\u06D6-\\u06ED\\u0640]", RegexOptions.Compiled);
    private static readonly Regex Spaces = new("\\s+", RegexOptions.Compiled);
    private static readonly Regex PagePath = new("/find/page/(\\d+)/", RegexOptions.Compiled | RegexOptions.IgnoreCase);

    /// <summary>
    /// The words to send: Arabic diacritics, the tatweel and extra spaces removed, nothing else touched.
    /// Measured: the site matches "الهيبة" and does not match "الهَيْبَة", so the marks are dropped before the
    /// request rather than after an empty answer.
    /// </summary>
    public static string Clean(string? word)
    {
        var text = Diacritics.Replace(word ?? "", "");
        return Spaces.Replace(text, " ").Trim();
    }

    /// <summary>The address to ask, built the way the site's own tabs and pager are built.</summary>
    public static string UrlFor(string siteUrl, string word, string type = "", int page = 1)
    {
        var baseUrl = UrlUtils.BaseUrl(siteUrl);
        var path = page > 1 ? SearchPath + "page/" + page.ToString(CultureInfo.InvariantCulture) + "/" : SearchPath;
        var url = baseUrl + path + "?word=" + Uri.EscapeDataString(Clean(word));
        if (type.Length > 0) url += "&type=" + Uri.EscapeDataString(type);
        return url;
    }

    /// <summary>The page number the address names: 1 for <c>/find/</c>, N for <c>/find/page/N/</c>.</summary>
    public static int PageOf(string url)
    {
        var match = PagePath.Match(UrlUtils.Path(url) + "/");
        return match.Success && int.TryParse(match.Groups[1].Value, out var page) && page > 0 ? page : 1;
    }

    /// <summary>The word the address asked for, as it was written in the link.</summary>
    public static string QueryOf(string url)
    {
        var query = Uri.TryCreate(url, UriKind.Absolute, out var uri) ? uri.Query : "";
        foreach (var pair in query.TrimStart('?').Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            var at = pair.IndexOf('=');
            if (at <= 0) continue;
            if (!pair[..at].Equals("word", StringComparison.OrdinalIgnoreCase)) continue;
            try { return Uri.UnescapeDataString(pair[(at + 1)..].Replace('+', ' ')); }
            catch (UriFormatException) { return pair[(at + 1)..]; }
        }
        return "";
    }

    public static SearchResult Parse(string html, string pageUrl) => Parse(Html.Parse(html), pageUrl);

    public static SearchResult Parse(IDocument doc, string pageUrl)
    {
        var heading = Html.Collapse(doc.QuerySelector("h1.__head__text")?.TextContent);
        var tabs = ReadTabs(doc, pageUrl);
        var active = tabs.FirstOrDefault(t => t.Active)?.Type ?? TypeOf(pageUrl);
        var hits = ReadHits(doc, pageUrl);
        return new SearchResult(QueryOf(pageUrl), heading, pageUrl, PageOf(pageUrl), active, tabs, hits);
    }

    // ---- tabs -----------------------------------------------------------------------------

    private static List<SearchTab> ReadTabs(IDocument doc, string pageUrl)
    {
        var tabs = new List<SearchTab>();
        foreach (var anchor in doc.QuerySelectorAll("ul.search__types a[href], .search__type a[href]"))
        {
            var url = UrlUtils.Resolve(pageUrl, anchor.GetAttribute("href") ?? "");
            if (!UrlUtils.IsHttp(url)) continue;
            var label = Html.Collapse(anchor.TextContent);
            if (label.Length == 0) continue;
            if (tabs.Any(t => t.Label == label && t.Type == TypeOf(url))) continue;
            tabs.Add(new SearchTab(label, TypeOf(url), url, Html.HasClass(anchor, "active")));
        }
        return tabs;
    }

    private static string TypeOf(string url)
    {
        var query = Uri.TryCreate(url, UriKind.Absolute, out var uri) ? uri.Query : "";
        foreach (var pair in query.TrimStart('?').Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            var at = pair.IndexOf('=');
            if (at <= 0) continue;
            if (!pair[..at].Equals("type", StringComparison.OrdinalIgnoreCase)) continue;
            var value = pair[(at + 1)..];
            try { return Uri.UnescapeDataString(value); }
            catch (UriFormatException) { return value; }
        }
        return "";
    }

    // ---- cards ----------------------------------------------------------------------------

    private static List<SearchHit> ReadHits(IDocument doc, string pageUrl) => ReadCards(doc, pageUrl);

    /// <summary>
    /// The cards inside one part of a page, read by the page's own rules. A browse row is a part of a page, so
    /// the row reader asks here instead of holding a second copy of the selectors.
    /// </summary>
    public static List<SearchHit> ReadCards(AngleSharp.Dom.IParentNode scope, string pageUrl)
    {
        var hits = new List<SearchHit>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        // Two card components, in the page's own order. Measured 2026-12-14: search, the films page, every category
        // page and the three feeds use div.item__contents with a.movie__block; the series listing uses
        // div.innov-series-card with a plain anchor, h3 and .badge-quality. One reader, because a caller holding a
        // card should not have to know which of the two the page chose.
        // Four card components, one reader: the two the pages carry in their own HTML and the two the homepage rows
        // bring in a late answer - a.episode__item for the episodes row and div.series__box for the series row.
        foreach (var card in scope.QuerySelectorAll("div.item__contents, div.innov-series-card, div.series__box, a.episode__item"))
        {
            var hit = ReadCard(card, pageUrl);
            if (hit is null || !seen.Add(hit.Url)) continue;
            hits.Add(hit);
        }
        return hits;
    }

    /// <summary>One card, or null when it is not a card the app can use. The row reader needs this shape: it walks a
    /// page in document order and hands over one element at a time, so it cannot ask for a whole scope.</summary>
    public static SearchHit? ReadCard(AngleSharp.Dom.IElement card, string pageUrl)
    {
        // The episodes row's card is the anchor itself, not a box around it, so it is read before the anchor search.
        if (card.LocalName == "a" && card.ClassList.Contains("episode__item"))
        {
            var episodeUrl = UrlUtils.Resolve(pageUrl, card.GetAttribute("href") ?? "");
            if (!UrlUtils.IsHttp(episodeUrl)) return null;
            var episodeTitle = Html.Collapse(card.GetAttribute("title"));
            if (episodeTitle.Length == 0) episodeTitle = Html.Collapse(card.QuerySelector("img")?.GetAttribute("alt"));
            if (episodeTitle.Length == 0) episodeTitle = UrlUtils.TitleFromUrl(episodeUrl);
            return new SearchHit(
                episodeTitle,
                episodeUrl,
                PosterOf(card, pageUrl),
                SearchKind.Episode,
                Html.Collapse(card.QuerySelector(".post__category")?.TextContent),
                Html.Collapse(card.QuerySelector(".__quality")?.TextContent))
            {
                Genre = Html.Collapse(card.QuerySelector(".__genre")?.TextContent),
                Year = SearchHit.YearIn(Html.Collapse(card.QuerySelector(".post__category")?.TextContent)),
            };
        }

        if (card.ClassList.Contains("innov-series-card") || card.ClassList.Contains("series__box"))
        {
            var seriesAnchor = card.QuerySelector("a[href]");
            if (seriesAnchor is null) return null;
            var seriesUrl = UrlUtils.Resolve(pageUrl, seriesAnchor.GetAttribute("href") ?? "");
            if (!UrlUtils.IsHttp(seriesUrl)) return null;
            var seriesTitle = Html.Collapse(card.QuerySelector("h3")?.TextContent);
            if (seriesTitle.Length == 0) seriesTitle = Html.Collapse(card.QuerySelector("img")?.GetAttribute("alt"));
            if (seriesTitle.Length == 0) seriesTitle = UrlUtils.TitleFromUrl(seriesUrl);
            return new SearchHit(
                seriesTitle,
                seriesUrl,
                PosterOf(card, pageUrl),
                SearchKind.Series,
                Html.Collapse(card.QuerySelector(".post__category")?.TextContent),
                Html.Collapse(card.QuerySelector(".badge-quality, .__quality")?.TextContent))
            {
                Genre = Html.Collapse(card.QuerySelector(".__genre")?.TextContent),
                Year = SearchHit.YearIn(Html.Collapse(card.QuerySelector(".post__category")?.TextContent)),
            };
        }

        var anchor = card.QuerySelector("a.movie__block[href]") ?? card.QuerySelector("a[href]");
        if (anchor is null) return null;
        var url = UrlUtils.Resolve(pageUrl, anchor.GetAttribute("href") ?? "");
        if (!UrlUtils.IsHttp(url)) return null;

        var title = Html.Collapse(anchor.GetAttribute("title"));
        if (title.Length == 0) title = Html.Collapse(card.QuerySelector("h3")?.TextContent);
        if (title.Length == 0) title = Html.Collapse(anchor.QuerySelector("img")?.GetAttribute("alt"));
        if (title.Length == 0) title = UrlUtils.TitleFromUrl(url);

        return new SearchHit(
            title,
            url,
            PosterOf(card, pageUrl),
            KindOf(card),
            Html.Collapse(card.QuerySelector(".post__category")?.TextContent),
            Html.Collapse(card.QuerySelector(".__quality")?.TextContent))
        {
            Genre = Html.Collapse(card.QuerySelector(".__genre")?.TextContent),
            Year = SearchHit.YearIn(Html.Collapse(card.QuerySelector(".post__category")?.TextContent)),
        };
    }

    private static SearchKind KindOf(IElement card)
    {
        var blob = Html.ClassBlob(card) + " " + Html.ClassBlob(card.QuerySelector("a.movie__block") ?? card);
        if (blob.Contains("is__episode", StringComparison.Ordinal)) return SearchKind.Episode;
        if (blob.Contains("is__series", StringComparison.Ordinal)) return SearchKind.Movie;
        // Measured: a film card carries no marker at all, so "not an episode" is the film answer here.
        return card.QuerySelector("a.movie__block") is null ? SearchKind.Unknown : SearchKind.Movie;
    }

    private static string PosterOf(IElement card, string pageUrl)
    {
        var image = card.QuerySelector("img");
        if (image is null) return "";
        foreach (var attribute in new[] { "src", "data-src", "data-lazy-src", "data-original" })
        {
            var raw = image.GetAttribute(attribute);
            if (string.IsNullOrWhiteSpace(raw)) continue;
            var url = UrlUtils.Resolve(pageUrl, raw.Trim());
            if (UrlUtils.IsHttp(url)) return url;
        }
        return "";
    }

    // ---- fetching -------------------------------------------------------------------------

    /// <summary>One GET, then <see cref="Parse(IDocument, string)"/>, with the episode scan's failure vocabulary.</summary>
    public static async Task<SearchOutcome> ReadAsync(ISiteHttp http, string url, CancellationToken ct, TimeSpan[]? retryDelays = null)
    {
        var fetched = await PageFetching.FetchAsync(http, url, ct, retryDelays).ConfigureAwait(false);
        // The fetch says "a file, not a page"; this reader says which page it wanted, which is what a person reads.
        if (!fetched.Ok)
            return fetched.WasAFile
                ? SearchOutcome.Fail("the address is a file, not a search page", SiteFailureKind.Unclassified)
                : fetched.Failure!;
        try
        {
            var result = Parse(Html.Parse(fetched.Response!.Body), fetched.PageUrl);
            // A search page always states its heading and its tabs. A 200 without them is some other page
            // (a maintenance page, a redirect home), and calling that "no results" would be a wrong sentence.
            if (result.Heading.Length == 0 && result.Tabs.Count == 0)
                return SearchOutcome.Fail("the answer is not a search page", SiteFailureKind.MarkupChanged);
            return SearchOutcome.Success(result);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (SiteHttpException ex)
        {
            return SearchOutcome.Fail(ex.Message, ex.Kind, transient: ex.Kind is SiteFailureKind.Timeout or SiteFailureKind.NoConnection);
        }
        catch (PageTooDeepException)
        {
            return SearchOutcome.Fail("the page is nested too deeply to read safely", SiteFailureKind.MarkupChanged);
        }
        catch (Exception ex)
        {
            return SearchOutcome.Fail("unexpected error: " + ex.GetType().Name + ": " + ex.Message, SiteFailureKind.Unclassified);
        }
    }

    private static SiteFailureKind KindOf(int status) => status switch
    {
        403 or 429 or 503 => SiteFailureKind.Refused,
        404 => SiteFailureKind.NotFound,
        _ => SiteFailureKind.Unclassified,
    };
}
