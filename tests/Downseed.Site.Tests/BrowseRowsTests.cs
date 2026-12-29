using Downseed.Site;
using Xunit;

namespace Downseed.Site.Tests;

/// <summary>
/// The pages the site served on 2026-12-14, saved as fixtures: the films page (nine rows of twenty cards, each row
/// headed by a link to its category, no pager) and two category pages (one grid of forty, paged at
/// /category/&lt;slug&gt;/page/N/ and stating that next page itself).
///
/// The screen draws rows and nothing else, so every page here returns rows: a category page is one row with the
/// page's own heading and no more-link, which is why there is no second shape for a caller to handle.
/// </summary>
public class BrowseRowsTests
{
    private static string Fixture(string name) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Fixtures", name));

    private const string FilmsUrl = "https://myseed.tv/movies/";
    private const string CategoryUrl = "https://myseed.tv/category/foreign-movies/";

    [Fact]
    public void The_films_page_is_nine_rows_of_twenty_cards()
    {
        var page = BrowseReader.Parse(Fixture("movies-2026-12-14.html"), FilmsUrl);
        Assert.Equal(BrowseKind.Films, page.Kind);
        Assert.Equal(9, page.Rows.Count);
        Assert.All(page.Rows, row => Assert.Equal(20, row.Count));
        Assert.Equal(180, page.CardCount);
        Assert.Equal("مشاهدة وتحميل الأفلام على ماي سيد", page.Title);
        Assert.Equal(1, page.Page);
    }

    [Fact]
    public void Every_row_is_headed_by_its_own_name_and_a_link_to_its_category()
    {
        var page = BrowseReader.Parse(Fixture("movies-2026-12-14.html"), FilmsUrl);
        Assert.Equal(
            new[] { "أفلام عربية", "أفلام نتفليكس", "أفلام أجنبية", "أفلام آسيوية", "أفلام هندية",
                    "أفلام أنيميشن", "أفلام مدبلجة", "أفلام تركية", "أفلام كلاسيكية" },
            page.Rows.Select(r => r.Title));
        Assert.All(page.Rows, row => Assert.Contains("/category/", row.MoreUrl, StringComparison.OrdinalIgnoreCase));
        // Absolute and http(s), never the page's own relative href.
        Assert.All(page.Rows, row => Assert.StartsWith("https://myseed.tv/", row.MoreUrl));
    }

    [Fact]
    public void A_film_in_two_rows_is_two_answers_and_neither_row_is_thinned()
    {
        var page = BrowseReader.Parse(Fixture("movies-2026-12-14.html"), FilmsUrl);
        var everywhere = page.Rows.SelectMany(r => r.Cards).ToList();
        // 180 cards on the page, 160 different films: the rows overlap, and a page-wide dedupe would hide the
        // second category a film belongs to.
        Assert.Equal(180, everywhere.Count);
        Assert.Equal(160, everywhere.Select(h => h.Url).Distinct().Count());
        // Inside one row, though, a repeated card is one card.
        Assert.All(page.Rows, row => Assert.Equal(row.Count, row.Cards.Select(h => h.Url).Distinct().Count()));
    }

    [Fact]
    public void A_card_is_read_the_way_the_search_page_reads_one()
    {
        var page = BrowseReader.Parse(Fixture("movies-2026-12-14.html"), FilmsUrl);
        var first = page.Rows[0].Cards[0];
        Assert.Contains("فيلم", first.Title);
        Assert.Equal(SearchKind.Movie, first.Kind);
        Assert.Equal("أفلام عربية", first.Category);
        Assert.StartsWith("https://myseed.tv/", first.Url);
        Assert.NotEqual("", first.Poster);
    }

    [Fact]
    public void A_category_page_is_one_row_with_no_more_link_and_the_page_states_its_next()
    {
        var page = BrowseReader.Parse(Fixture("category-foreign-movies-2026-12-14.html"), CategoryUrl);
        Assert.Equal(BrowseKind.Category, page.Kind);
        Assert.Single(page.Rows);
        var row = page.Rows[0];
        Assert.Equal(40, row.Count);
        Assert.Equal("أفلام أجنبية", row.Title);
        Assert.Equal("", row.MoreUrl);
        Assert.Equal(PagingKind.Path, page.Paging);
        Assert.True(page.HasMore);
        Assert.Equal("https://myseed.tv/category/foreign-movies/page/2/", page.NextUrl);
    }

    [Fact]
    public void The_films_page_has_no_next_page_and_says_so()
    {
        var page = BrowseReader.Parse(Fixture("movies-2026-12-14.html"), FilmsUrl);
        // The page carries no pager at all. Nothing is built for it: an invented /movies/page/2/ is an address
        // nobody has seen answer, and the way further in is each row's own category link.
        Assert.Equal("", page.NextUrl);
        Assert.False(page.HasMore);
        Assert.Equal(PagingKind.Row, page.Paging);
    }

    [Theory]
    [InlineData("https://myseed.tv/movies/", 1)]
    [InlineData("https://myseed.tv/category/arabic-movies/", 1)]
    [InlineData("https://myseed.tv/category/arabic-movies/page/2/", 2)]
    [InlineData("https://myseed.tv/category/foreign-movies/page/278/", 278)]
    public void A_listing_address_carries_its_own_page_number(string url, int expected)
        => Assert.Equal(expected, BrowseReader.PageOf(url));

    [Theory]
    [InlineData("https://myseed.tv/movies/", BrowseKind.Films)]
    [InlineData("https://myseed.tv/series/", BrowseKind.Series)]
    [InlineData("https://myseed.tv/category/arabic-movies/", BrowseKind.Category)]
    [InlineData("https://myseed.tv/category/arabic-movies/page/2/", BrowseKind.Category)]
    [InlineData("https://myseed.tv/find/?word=hayba", BrowseKind.Search)]
    [InlineData("https://myseed.tv/find/page/2/?word=hayba", BrowseKind.Search)]
    [InlineData("https://myseed.tv/%d9%81%d9%8a%d9%84%d9%85-clayface-2026/", BrowseKind.Unknown)]
    public void A_page_kind_is_decided_from_the_address_alone(string url, BrowseKind expected)
        => Assert.Equal(expected, BrowseReader.KindOf(url));

    [Fact]
    public void A_title_page_is_not_a_listing_and_not_a_search()
    {
        Assert.False(BrowseReader.IsListing("https://myseed.tv/%d9%81%d9%8a%d9%84%d9%85-clayface-2026/"));
        Assert.False(BrowseReader.IsListing("https://myseed.tv/find/?word=hayba"));
        Assert.True(BrowseReader.IsListing("https://myseed.tv/movies/"));
        Assert.True(BrowseReader.IsListing("https://myseed.tv/category/arabic-movies/page/3/"));
    }

    [Fact]
    public void A_page_that_served_nothing_returns_no_rows_and_does_not_throw()
    {
        // A challenge page, an empty answer, or a page whose shape we do not know: the screen gets "nothing to draw"
        // and its own message, never an exception out of the reader.
        foreach (var body in new[]
                 {
                     "",
                     "   ",
                     "<html><head><title>Just a moment...</title></head><body><p>Checking your browser</p></body></html>",
                 })
        {
            var page = BrowseReader.Parse(body, CategoryUrl);
            Assert.Empty(page.Rows);
            Assert.Equal(0, page.CardCount);
            Assert.Equal(BrowseKind.Category, page.Kind);
        }
    }

    [Fact]
    public void A_heading_with_no_cards_under_it_is_not_a_row()
    {
        const string body = "<html><body><h1 class=\"__head__text\">الأفلام</h1>"
                            + "<section><h2 class=\"__head__text\"><a href=\"/category/empty/\">قسم فاضي</a></h2></section>"
                            + "<section><h2 class=\"__head__text\"><a href=\"/category/one/\">قسم فيه واحد</a></h2>"
                            + "<div class=\"item__contents\"><a class=\"movie__block\" href=\"/film/a/\"><h3>فيلم أ</h3></a></div>"
                            + "</section></body></html>";
        var page = BrowseReader.Parse(body, FilmsUrl);
        Assert.Single(page.Rows);
        Assert.Equal("قسم فيه واحد", page.Rows[0].Title);
        Assert.Equal("https://myseed.tv/category/one/", page.Rows[0].MoreUrl);
        Assert.Equal(1, page.Rows[0].Count);
    }

    [Fact]
    public void The_series_page_is_eight_rows_of_series_cards()
    {
        // A different card component from the film card: div.innov-series-card, a plain anchor, h3 and
        // .badge-quality. Measured 2026-12-14: eight rows, 111 cards, and the row's own link sits beside the
        // heading rather than inside it.
        var page = BrowseReader.Parse(Fixture("series-2026-12-14.html"), "https://myseed.tv/series/");
        Assert.Equal(BrowseKind.Series, page.Kind);
        Assert.Equal(8, page.Rows.Count);
        Assert.Equal(new[] { 15, 15, 15, 15, 15, 15, 12, 9 }, page.Rows.Select(r => r.Count).ToArray());
        Assert.Equal(111, page.CardCount);
        Assert.Equal("مسلسلات عربية", page.Rows[0].Title);
        Assert.All(page.Rows, row => Assert.Contains("/category/", row.MoreUrl, StringComparison.OrdinalIgnoreCase));
        Assert.All(page.Rows.SelectMany(r => r.Cards), card => Assert.Equal(SearchKind.Series, card.Kind));
        Assert.All(page.Rows, row => Assert.All(row.Cards, card => Assert.Equal(row.Title, card.Category)));
        // No pager on this page either, and nothing is invented for it.
        Assert.Equal("", page.NextUrl);
        Assert.Equal(PagingKind.None, page.Paging);
    }

    [Fact]
    public void A_second_page_states_its_own_next_page_and_is_still_one_row()
    {
        var page = BrowseReader.Parse(Fixture("category-foreign-movies-page2-2026-12-14.html"),
            "https://myseed.tv/category/foreign-movies/page/2/");
        Assert.Equal(2, page.Page);
        Assert.Single(page.Rows);
        Assert.Equal(40, page.Rows[0].Count);
        Assert.Equal("أفلام أجنبية", page.Rows[0].Title);
        // The site states the next page itself on every page but the last, which is why nothing is built here.
        Assert.Equal("https://myseed.tv/category/foreign-movies/page/3/", page.NextUrl);
        Assert.Equal(PagingKind.Path, page.Paging);
    }

    [Fact]
    public void No_page_leaves_a_card_outside_a_row()
    {
        // The reader keeps a card that sits outside every row under the page's own heading, so a page of a shape we
        // have not seen loses nothing. None of the four measured pages needs that: every card is in a row, and no
        // row carries the page's own heading as a title.
        foreach (var (file, url) in new[]
                 {
                     ("movies-2026-12-14.html", FilmsUrl),
                     ("series-2026-12-14.html", "https://myseed.tv/series/"),
                     ("category-foreign-movies-2026-12-14.html", "https://myseed.tv/category/foreign-movies/"),
                     ("category-foreign-movies-page2-2026-12-14.html", "https://myseed.tv/category/foreign-movies/page/2/"),
                 })
        {
            var page = BrowseReader.Parse(Fixture(file), url);
            Assert.NotEmpty(page.Rows);
            var titled = page.Rows.Count(r => r.Title == page.Title);
            // The category grid's single row IS the page heading; anything else means a leftover row was added.
            Assert.True(page.Rows.Count == 1 || titled == 0, file + " gained a leftover row");
            Assert.Equal(page.CardCount, page.Rows.Sum(r => r.Cards.Select(c => c.Url).Distinct().Count()));
        }
    }

    [Fact]
    public void The_home_feed_carries_the_five_rows_the_page_has()
    {
        // Measured 2026-12-14, corrected the same night. This test used to assert three rows and sixty cards, and its
        // comment said the episodes row carried no card in the HTML. That was wrong: the row carries 24 cards, each
        // one an anchor (a.episode__item) rather than a box, and the reader's walk did not look for that shape - so
        // the row was dropped as empty and its thirteen choices reached no chip row. The same walk dropped the
        // series row, which has no inline cards but does have a list, so it is now kept and drawn with its heading
        // and its list until its own answer arrives. انمي is the sixth heading and stays out: no cards and no list.
        var page = BrowseReader.Parse(Fixture("feed-main-2026-12-14.html"), "https://myseed.tv/main/");
        Assert.Equal(BrowseKind.Feed, page.Kind);
        Assert.Equal(5, page.Rows.Count);
        Assert.Equal(new[] { "احدث الحلقات", "الافلام", "المسلسلات", "عروض المصارعة", "جديد ماي سيد" },
            page.Rows.Select(r => r.Title));
        Assert.Equal(new[] { 24, 10, 0, 10, 40 }, page.Rows.Select(r => r.Count));
        Assert.Equal(84, page.CardCount);
        Assert.Equal("https://myseed.tv/movies/", page.Rows[1].MoreUrl);
        Assert.Equal(PagingKind.None, page.Paging);
        Assert.Equal("", page.NextUrl);
    }

    [Theory]
    [InlineData("feed-trend-2026-12-14.html", "https://myseed.tv/trend/", "الأفلام والمسلسلات الأكثر مشاهدة على ماي سيد")]
    [InlineData("feed-recently-2026-12-14.html", "https://myseed.tv/recently/", "أحدث الإضافات على ماي سيد")]
    public void The_two_feeds_without_rows_are_one_grid_under_the_page_heading(string file, string url, string title)
    {
        var page = BrowseReader.Parse(Fixture(file), url);
        Assert.Equal(BrowseKind.Feed, page.Kind);
        Assert.Single(page.Rows);
        Assert.Equal(title, page.Rows[0].Title);
        Assert.Equal(40, page.Rows[0].Count);
        Assert.Equal("", page.Rows[0].MoreUrl);
        Assert.Equal(PagingKind.None, page.Paging);
        // Both carry episode cards as well as film cards, and each card says which it is.
        Assert.Contains(page.Rows[0].Cards, c => c.Kind == SearchKind.Episode);
        Assert.Contains(page.Rows[0].Cards, c => c.Kind == SearchKind.Movie);
    }

    [Fact]
    public void A_feed_address_is_a_listing_and_a_title_page_is_not()
    {
        Assert.Equal(BrowseKind.Feed, BrowseReader.KindOf("https://myseed.tv/main/"));
        Assert.Equal(BrowseKind.Feed, BrowseReader.KindOf("https://m.myseed.tv/trend/"));
        Assert.Equal(BrowseKind.Feed, BrowseReader.KindOf("https://myseed.tv/recently/"));
        Assert.True(BrowseReader.IsListing("https://myseed.tv/recently/"));
    }

    [Fact]
    public void The_search_page_keeps_its_own_paging_rule()
    {
        var body = Fixture("search-movies-2026-12-12.html");
        var page = BrowseReader.Parse(body, "https://myseed.tv/find/?word=hayba");
        Assert.Equal(BrowseKind.Search, page.Kind);
        Assert.True(page.Rows.Count >= 1);
        // /find/page/N/?word= - the path, never ?page=N, which answers 404 on this site.
        Assert.Contains("/find/page/2/", page.NextUrl);
        Assert.Contains("word=", page.NextUrl);
        Assert.Equal(PagingKind.Path, page.Paging);
    }
}

/// <summary>
/// The workflow's door to a browse page: what it returns on an answer, and what it throws on everything else. The
/// screen has to be able to tell "the site said no" from "there is nothing here", so those are different outcomes
/// and not two ways of saying empty.
/// </summary>
public class ReadBrowseTests
{
    private static SiteWorkflow Workflow(Func<PageFetch> answer)
    {
        var search = new FakeSearchClient(answer);
        // The browse read touches only the search client's fetch; the other two are wired because the workflow takes
        // them, and neither is called.
        return new SiteWorkflow(new SiteClient(), new SeriesClient(), search, new[] { TimeSpan.Zero });
    }

    private sealed class FakeSearchClient : ISearchClient
    {
        public Task<string> PostFeedRowAsync(string pageUrl, FeedRowRequest row, CancellationToken ct = default) =>
            throw new NotSupportedException("these tests do not re-ask a feed row");

        private readonly Func<PageFetch> _answer;
        public FakeSearchClient(Func<PageFetch> answer) => _answer = answer;
        public Task<SearchOutcome> SearchAsync(string word, string type = "", int page = 1, CancellationToken ct = default)
            => Task.FromResult(SearchOutcome.Fail("not used", SiteFailureKind.Unclassified));
        public Task<SearchOutcome> NextPageAsync(SearchResult page, CancellationToken ct = default)
            => Task.FromResult(SearchOutcome.Fail("not used", SiteFailureKind.Unclassified));
        public Task<SearchOutcome> ReadAsync(string url, CancellationToken ct = default)
            => Task.FromResult(SearchOutcome.Fail("not used", SiteFailureKind.Unclassified));
        public Task<PageFetch> FetchAsync(string url, TimeSpan[]? retryDelays = null, CancellationToken ct = default)
            => Task.FromResult(_answer());
    }

    private static string Fixture(string name) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Fixtures", name));

    private static PageFetch Answered(string body, string url) =>
        new(new SiteResponse(200, new Dictionary<string, string> { ["content-type"] = "text/html" }, url, body), url, null);

    [Fact]
    public async Task A_page_that_answered_comes_back_as_rows()
    {
        var url = "https://myseed.tv/movies/";
        var page = await Workflow(() => Answered(Fixture("movies-2026-12-14.html"), url)).ReadBrowseAsync(url);
        Assert.Equal(9, page.Rows.Count);
        Assert.Equal(180, page.CardCount);
    }

    [Fact]
    public async Task A_refusal_is_thrown_with_its_kind_so_the_screen_can_say_the_site_said_no()
    {
        var url = "https://myseed.tv/category/foreign-movies/";
        var failure = PageFetch.Fail("blocked by the site's anti-bot challenge", SiteFailureKind.Refused, false, 1, Array.Empty<string>());
        var thrown = await Assert.ThrowsAsync<SiteHttpException>(() => Workflow(() => failure).ReadBrowseAsync(url));
        Assert.Equal(SiteFailureKind.Refused, thrown.Kind);
    }

    [Fact]
    public async Task An_empty_listing_with_a_heading_is_an_answer_and_not_an_exception()
    {
        var url = "https://myseed.tv/category/foreign-movies/page/278/";
        const string empty = "<html><body><h1 class=\"__head__text\">أفلام أجنبية</h1></body></html>";
        var page = await Workflow(() => Answered(empty, url)).ReadBrowseAsync(url);
        Assert.Empty(page.Rows);
        Assert.Equal("أفلام أجنبية", page.Title);
    }

    [Fact]
    public async Task A_page_with_no_heading_and_no_cards_is_not_a_browse_page()
    {
        var url = "https://myseed.tv/movies/";
        const string maintenance = "<html><body><p>الموقع تحت الصيانة</p></body></html>";
        var thrown = await Assert.ThrowsAsync<SiteHttpException>(() => Workflow(() => Answered(maintenance, url)).ReadBrowseAsync(url));
        Assert.Equal(SiteFailureKind.MarkupChanged, thrown.Kind);
    }
}

/// <summary>
/// The genre a card states, and the year it does not. The feeds print <c>.__genre</c> on the card («كوميدي»), and the
/// reader carries it; no page carries a year element at all, so there is nothing to carry and nothing is read out of
/// a title.
/// </summary>
public class CardGenreTests
{
    private static string Fixture(string name) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Fixtures", name));

    [Fact]
    public void A_feed_card_carries_the_genre_the_page_prints()
    {
        var page = BrowseReader.Parse(Fixture("feed-trend-2026-12-14.html"), "https://myseed.tv/trend/");
        var cards = page.Rows.SelectMany(r => r.Cards).ToList();
        Assert.Contains(cards, c => c.Genre.Length > 0);
        Assert.Contains(cards, c => c.Genre == "كوميدي");
    }

    [Fact]
    public void The_films_page_carries_a_genre_too()
    {
        // Measured: .__genre is on the films page and the category pages, not only on the feeds. The first card of the
        // first row states «أكشن».
        var page = BrowseReader.Parse(Fixture("movies-2026-12-14.html"), "https://myseed.tv/movies/");
        Assert.Equal("أكشن", page.Rows[0].Cards[0].Genre);
    }

    [Fact]
    public void A_card_with_no_genre_element_says_nothing_rather_than_guessing()
    {
        const string body = "<html><body><h1 class=\"__head__text\">قسم</h1>"
                            + "<div class=\"item__contents\"><a class=\"movie__block\" href=\"/film/a/\" title=\"فيلم أ 2025\">"
                            + "<h3>فيلم أ 2025</h3></a></div></body></html>";
        var page = BrowseReader.Parse(body, "https://myseed.tv/movies/");
        var card = page.Rows[0].Cards[0];
        Assert.Equal("", card.Genre);
        Assert.Equal("فيلم أ 2025", card.Title);
    }

    [Fact]
    public void No_year_is_read_out_of_a_title()
    {
        // "فيلم Vitoria 2025 مترجم" carries a year in its name. There is no year field on the page, and the reader must
        // not mine one out of the text: that would be a guess wearing a field's clothes.
        var page = BrowseReader.Parse(Fixture("feed-trend-2026-12-14.html"), "https://myseed.tv/trend/");
        var card = page.Rows.SelectMany(r => r.Cards).First(c => c.Title.Contains("2025"));
        Assert.Equal("فيلم Vitoria 2025 مترجم", card.Title);   // the year stays part of the name
        // The card now carries a year - taken from its category label, which is the only place the page prints one - and
        // the promise this test exists for is unchanged: the year in the name is not the year the card is given. This
        // used to be asserted by reflection over the record's property names, which said "no such field exists"; what it
        // meant was "the name is never mined for one", and that is what is checked now, on the card itself.
        Assert.Equal(0, card.Year);
        Assert.DoesNotContain("2025", card.Category);
    }

    [Fact]
    public void Each_row_carries_the_name_the_page_gives_it()
    {
        // The feed's rows are not the same kind of thing: it carries an episodes row and a films row, and the page says
        // which is which in its own markup. A film's page takes its shelf from the films row (main, 2026-12-29), and it
        // does that by this name rather than by matching words in a heading - «احدث الحلقات» under a film was the frame
        // that made the rule.
        var page = BrowseReader.Parse(Fixture("feed-main-2026-12-14.html"), "https://myseed.tv/main/");
        var widgets = page.Rows.Select(r => r.Widget).ToList();
        Assert.Contains("movies__widget-2", widgets);
        Assert.Contains("episodes__widget-2", widgets);
        var films = page.Rows.First(r => r.Widget.StartsWith("movies", StringComparison.Ordinal));
        Assert.True(films.Cards.Count > 0);
        // And the row that carries episodes is not the films row, so a page taking the films row cannot land on it.
        Assert.DoesNotContain("الحلقات", films.Widget);
    }
}
