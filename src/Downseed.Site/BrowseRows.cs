using System.Globalization;
using AngleSharp.Dom;
using AngleSharp.Html.Parser;

namespace Downseed.Site;

/// <summary>What kind of page an address is, decided from the address alone. <see cref="Unknown"/> means "not a
/// listing and not a search", which is a title page: a caller with a pane draws nothing for it.</summary>
public enum BrowseKind
{
    Unknown = 0,
    Films,
    Series,
    Category,
    Search,

    /// <summary>
    /// The home feed, the most-watched feed and the recently-added feed. One kind, because the three carry the same
    /// rows and the same cards and differ only in the heading the page prints: the screen shows that heading, and a
    /// second kind would be a second name for the same shape.
    /// </summary>
    Feed,
}

/// <summary>
/// How a listing gets to its next page. <see cref="Path"/>: the page itself carries the address
/// (<c>rel="next"</c>), and <see cref="BrowsePage.NextUrl"/> holds it. <see cref="Row"/>: the page has no pager at
/// all; each row's own category link is the way further in, which is what the films page is. <see cref="None"/>:
/// there is nowhere to go from here.
/// </summary>
public enum PagingKind
{
    None = 0,
    Path,
    Row,
}

/// <summary>One row of a browse page: the heading the page gave it, the category that heading links to, and the
/// cards under it, in the page's own order.</summary>
public sealed record BrowseRow(string Title, string MoreUrl, IReadOnlyList<SearchHit> Cards)
{
    /// <summary>
    /// The site's own name for the row's widget, when the page states one (<c>data-widget-id</c>). The feed's rows are
    /// not the same kind of thing - it carries an episodes row and a films row under their own headings - and the page
    /// names each one: "movies__widget-2", "episodes__widget-2". Read so a screen can take the films row by the site's
    /// own name instead of by matching words in a heading.
    /// </summary>
    public string Widget { get; init; } = "";

    public int Count => Cards.Count;
}

/// <summary>
/// A browse page as the screen draws it: its rows in the page's order, its page number, and the one address it
/// states for the next page. Every page returns rows - a category page is one row with no more-link - so a screen
/// has one path and no special case.
/// </summary>
public sealed record BrowsePage(
    string Url,
    BrowseKind Kind,
    string Title,
    int Page,
    string NextUrl,
    IReadOnlyList<BrowseRow> Rows,
    PagingKind Paging,
    /// <summary>The filter lists the page itself carries, one per row that has one. Empty on a page with none, and
    /// the choices in them are the site's own words and terms - see <see cref="FeedFilters"/>.</summary>
    IReadOnlyList<FeedFilterList>? Filters = null)
{
    /// <summary>The filter lists, never null, so a caller has one shape to read.</summary>
    public IReadOnlyList<FeedFilterList> RowFilters => Filters ?? Array.Empty<FeedFilterList>();

    /// <summary>True when the page itself states a next page. The films page never does.</summary>
    public bool HasMore => NextUrl.Length > 0;

    /// <summary>How many cards the page holds, rows and all.</summary>
    public int CardCount => Rows.Sum(r => r.Cards.Count);

    public static BrowsePage Empty(string url) =>
        new(url, BrowseReader.KindOf(url), "", BrowseReader.PageOf(url), "", Array.Empty<BrowseRow>(), PagingKind.None);
}

/// <summary>
/// A browse page's rows, read from the page itself.
///
/// Measured on the live site (2026-12-14, both pages saved as fixtures):
///
///   /movies/        nine rows, twenty cards each, every row headed by h2.__head__text carrying a link to that
///                   row's own category. No pager anywhere on the page.
///   /category/x/    one grid of forty cards, no row headings, and <c>rel="next"</c> at
///                   /category/x/page/N/ - the page states its own next address, so nothing is built here.
///
/// The cards are the component the search page already reads, so one card is read by <see cref="SearchPage"/>
/// rather than by a second reader here. What is new is the row: a card belongs to the row whose heading sits above
/// it, and a film that appears in two rows appears twice, because two rows are two answers. Deduplicating across the
/// page would hide the second category, which is the one thing a row is for.
/// </summary>
public static class BrowseReader
{
    /// <summary>Cards the site puts in one browse row. Measured: twenty on every row of the films page.</summary>
    public const int RowSize = 20;

    /// <summary>Cards the site puts on one category page. Measured: forty, on two different categories.</summary>
    public const int CategoryPageSize = 40;

    private static readonly HtmlParser Parser = new();

    public static BrowsePage Parse(string html, string pageUrl)
    {
        if (string.IsNullOrWhiteSpace(html)) return BrowsePage.Empty(pageUrl);
        var filters = FeedFilters.Read(html);
        return Parse(Parser.ParseDocument(html), pageUrl, filters);
    }

    public static BrowsePage Parse(IDocument doc, string pageUrl) => Parse(doc, pageUrl, Array.Empty<FeedFilterList>());

    public static BrowsePage Parse(IDocument doc, string pageUrl, IReadOnlyList<FeedFilterList> filters)
    {
        if (doc is null) return BrowsePage.Empty(pageUrl);
        var kind = KindOf(pageUrl);
        var page = PageOf(pageUrl);
        var heading = Html.Collapse(doc.QuerySelector("h1.__head__text")?.TextContent);
        var all = SearchPage.ReadCards(doc, pageUrl);
        var next = NextUrlOf(doc, pageUrl, kind);
        var paging = PagingFor(kind, next);

        // One walk in document order: a heading starts a row, and every card after it belongs to it until the next
        // heading. Measured on the feeds 2026-12-14, several rows share one wrapper (their cards sit in sliders), so
        // "the first ancestor holding cards" is the whole slider strip and a row would take its neighbours' cards -
        // which is how /main's six rows read as three.
        var rows = new List<BrowseRow>();
        var loose = new List<SearchHit>();
        string rowTitle = "";
        string rowMore = "";
        string rowWidget = "";
        List<SearchHit>? current = null;
        var seenInRow = new HashSet<string>(StringComparer.Ordinal);

        void CloseRow()
        {
            if (current is null) return;
            var cards = current;
            current = null;
            // A row with no cards in the page's HTML is still a row when the page puts a filter list under it: its
            // cards arrive from its own endpoint, and the screen draws the heading and the list until they do.
            // Dropping it is how /main's series row disappeared and took eleven choices with it.
            if (cards.Count == 0 && !filters.Any(f => f.RowTitle == rowTitle)) return;
            var title = rowTitle;
            // A series card states no category of its own; the row it sits in is the answer, and the screen shows one
            // tag per card the same way on every page.
            var filled = cards.Select(c => c.Category.Length == 0 && title.Length > 0 ? c with { Category = title } : c).ToList();
            rows.Add(new BrowseRow(title, rowMore, filled) { Widget = rowWidget });
        }

        // The episodes row's card is the anchor itself (a.episode__item), not a box around one: without it in this
        // list the row's 24 cards were never read and the row was dropped as empty.
        foreach (var node in doc.QuerySelectorAll("h2.__head__text, div.item__contents, div.innov-series-card, a.episode__item"))
        {
            if (node.LocalName.Equals("h2", StringComparison.OrdinalIgnoreCase))
            {
                CloseRow();
                // The films page puts the row's link inside its heading; the series listing puts it beside the
                // heading, as a sibling. Both are the row's own link, never guessed from the row's name.
                var more = node.QuerySelector("a[href]") ?? node.ParentElement?.QuerySelector("a[href]");
                var moreUrl = more is null ? "" : UrlUtils.Resolve(pageUrl, more.GetAttribute("href") ?? "");
                rowTitle = Html.Collapse(node.TextContent);
                rowMore = UrlUtils.IsHttp(moreUrl) ? moreUrl : "";
                // The heading sits inside the row's own widget section, and that section is where the page states what
                // the row is. No attribute, no name: a row is never named from its heading's words.
                rowWidget = node.Closest("[data-widget-id]")?.GetAttribute("data-widget-id") ?? "";
                seenInRow = new HashSet<string>(StringComparer.Ordinal);
                current = new List<SearchHit>();
                continue;
            }

            var hit = SearchPage.ReadCard(node, pageUrl);
            if (hit is null) continue;
            if (current is null)
            {
                // A card before any heading: the page put it outside every row. Kept, never dropped.
                if (loose.All(h => h.Url != hit.Url)) loose.Add(hit);
                continue;
            }
            if (seenInRow.Add(hit.Url)) current.Add(hit);
        }
        CloseRow();

        // A page with no row headings is a grid: its cards are one row with the page's own heading and no more-link,
        // so the screen draws the same thing it draws for a row and needs no second shape.
        if (rows.Count == 0)
        {
            var one = Dedupe(all);
            var single = one.Count == 0 ? Array.Empty<BrowseRow>() : new[] { new BrowseRow(heading, "", one) };
            return new BrowsePage(pageUrl, kind, heading, page, next, single, paging, filters);
        }

        // Cards that sit outside every row. The measured pages have none; this is a page shape we have not seen. They
        // are kept under the page's own heading rather than dropped: a card the page served that the screen never
        // shows is the worse of the two errors.
        var leftovers = Dedupe(loose.Where(h => rows.All(r => r.Cards.All(c => c.Url != h.Url))).ToList());
        if (leftovers.Count > 0) rows.Add(new BrowseRow(heading, "", leftovers));

        return new BrowsePage(pageUrl, kind, heading, page, next, rows, paging, filters);
    }

    /// <summary>What kind of page an address is. Decided from the address, never from the page's contents.</summary>
    public static BrowseKind KindOf(string url)
    {
        var path = UrlUtils.Path(url ?? "").TrimEnd('/');
        if (path.Length == 0) return BrowseKind.Unknown;
        if (path.StartsWith("/find", StringComparison.OrdinalIgnoreCase)) return BrowseKind.Search;
        // Measured 2026-12-14: /main carries six titled rows and 60 cards; /trend and /recently are one grid each
        // (40 and 42 cards) under the page's own heading. Same card component on all three.
        foreach (var feed in new[] { "/main", "/trend", "/recently" })
            if (path.Equals(feed, StringComparison.OrdinalIgnoreCase)) return BrowseKind.Feed;
        if (path.EndsWith("/movies", StringComparison.OrdinalIgnoreCase)) return BrowseKind.Films;
        if (path.EndsWith("/series", StringComparison.OrdinalIgnoreCase)) return BrowseKind.Series;
        if (path.Contains("/category/", StringComparison.OrdinalIgnoreCase)) return BrowseKind.Category;
        return BrowseKind.Unknown;
    }

    /// <summary>Whether the address is a listing (films, series, a category) rather than a search or a title page.</summary>
    public static bool IsListing(string url) =>
        KindOf(url) is BrowseKind.Films or BrowseKind.Series or BrowseKind.Category or BrowseKind.Feed;

    /// <summary>
    /// The page number an address names: 1 for the plain address, N for /page/N/. The site pages listings by the
    /// path; the search page keeps its own rule in <see cref="SearchPage.PageOf"/>.
    /// </summary>
    public static int PageOf(string url)
    {
        var path = UrlUtils.Path(url ?? "").TrimEnd('/');
        var marker = path.LastIndexOf("/page/", StringComparison.OrdinalIgnoreCase);
        if (marker >= 0 && int.TryParse(path[(marker + 6)..], NumberStyles.Integer, CultureInfo.InvariantCulture, out var page) && page > 0)
            return page;
        return 1;
    }

    /// <summary>
    /// The next page, as the page itself states it: the <c>rel="next"</c> link, resolved and checked to be an
    /// http(s) address. Nothing is built from a pattern here - the films page carries no pager at all, and a
    /// category that has run out of pages states nothing.
    /// </summary>
    private static string NextUrlOf(IDocument doc, string pageUrl, BrowseKind kind)
    {
        if (kind == BrowseKind.Search)
        {
            // The search page states no next page: the site renders an empty pager there, and its paging is a path
            // the app already knows and uses (SearchPage.UrlFor). Reused rather than rebuilt.
            var page = SearchPage.PageOf(pageUrl);
            var word = SearchPage.QueryOf(pageUrl);
            if (word.Length == 0) return "";
            return SearchPage.UrlFor(UrlUtils.BaseUrl(pageUrl), word, ActiveTypeOf(doc), page + 1);
        }
        var link = doc.QuerySelector("link[rel~=next][href]") ?? doc.QuerySelector("a[rel~=next][href]");
        if (link is null) return "";
        var url = UrlUtils.Resolve(pageUrl, link.GetAttribute("href") ?? "");
        return UrlUtils.IsHttp(url) ? url : "";
    }

    private static string ActiveTypeOf(IDocument doc)
    {
        foreach (var tab in doc.QuerySelectorAll("a[href]"))
        {
            var classes = Html.ClassBlob(tab).ToLowerInvariant();
            if (!classes.Contains("active")) continue;
            var href = tab.GetAttribute("href") ?? "";
            if (!href.Contains("find", StringComparison.OrdinalIgnoreCase)) continue;
            var type = TypeOf(href);
            if (type.Length > 0) return type;
        }
        return "";
    }

    private static string TypeOf(string url)
    {
        var query = Uri.TryCreate(url, UriKind.Absolute, out var uri) ? uri.Query : "";
        foreach (var pair in query.TrimStart('?').Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            var at = pair.IndexOf('=');
            if (at > 0 && pair[..at].Equals("type", StringComparison.OrdinalIgnoreCase))
                return Uri.UnescapeDataString(pair[(at + 1)..]);
        }
        return "";
    }

    private static PagingKind PagingFor(BrowseKind kind, string nextUrl) => kind switch
    {
        // The films page has no pager: its way further in is each row's own category link.
        BrowseKind.Films => PagingKind.Row,
        BrowseKind.Series => nextUrl.Length > 0 ? PagingKind.Path : PagingKind.None,
        BrowseKind.Category => nextUrl.Length > 0 ? PagingKind.Path : PagingKind.None,
        BrowseKind.Search => nextUrl.Length > 0 ? PagingKind.Path : PagingKind.None,
        // No feed page carries a pager: nothing to follow, and nothing is built for one.
        BrowseKind.Feed => PagingKind.None,
        _ => PagingKind.None,
    };

    /// <summary>One row's cards with a repeated address kept once. Across rows nothing is deduplicated: two rows are
    /// two answers, and thinning one of them would hide the category it exists for.</summary>
    private static List<SearchHit> Dedupe(IEnumerable<SearchHit> hits)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var kept = new List<SearchHit>();
        foreach (var hit in hits)
            if (seen.Add(hit.Url)) kept.Add(hit);
        return kept;
    }
}
