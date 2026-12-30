using Downseed.Copy;
using Downseed.Site;
using Xunit;

namespace Downseed.Core.Tests;

/// <summary>
/// The browse screen's state machine: one listing address in, the rows it carries out. What is asserted here is the
/// shape the screen depends on - the rows keep their headings, the next page is the one the page itself named, and the
/// films page says its way further in is the row rather than a button under the list.
/// </summary>
public class BrowsePaneTests
{
    private const string FilmsUrl = "https://example.test/movies/";
    private const string CategoryUrl = "https://example.test/category/foreign/";

    // Deliberately not a shape any pattern would produce: a builder that appended "page/2/" to the address would
    // pass a test whose next page looked like the built one, which is how the old MoreAsync went unnoticed.
    private const string CategoryNext = "https://example.test/browse/foreign-films-2?from=next";

    /// <summary>
    /// A workflow that answers the browse door from a queue, in the order the answers were written, and records every
    /// address it was asked for. The recording is here rather than on the shared fake: the fake belongs to the site
    /// lane now, and what a pane test needs to know about an address is the pane's business.
    /// </summary>
    private static FakeSiteWorkflow Site(out List<string> asked, params Func<string, Task<BrowsePage>>[] answers)
    {
        var queue = new Queue<Func<string, Task<BrowsePage>>>(answers);
        var seen = new List<string>();
        asked = seen;
        return new FakeSiteWorkflow
        {
            OnBrowse = (url, _) =>
            {
                seen.Add(url);
                return queue.Count > 0
                    ? queue.Dequeue()(url)
                    : throw new InvalidOperationException("nothing was queued for " + url);
            },
        };
    }

    private static FakeSiteWorkflow Site(params Func<string, Task<BrowsePage>>[] answers) => Site(out _, answers);

    private static Func<string, Task<BrowsePage>> Answers(BrowsePage page) => _ => Task.FromResult(page);

    private static Func<string, Task<BrowsePage>> Throws(Exception ex) => _ => throw ex;

    private static BrowseRow Row(string title, string moreUrl, int cards, SearchKind kind = SearchKind.Movie) =>
        new(title, moreUrl, Enumerable.Range(0, cards)
            .Select(i => new SearchHit(title + " " + i, "https://example.test/p/" + title + "/" + i, "", kind, "", "1080p"))
            .ToList());

    private static BrowsePage FilmsPage() => new(
        FilmsUrl, BrowseKind.Films, "أفلام أجنبية", 1, "",
        new[] { Row("أفلام أجنبية", "https://example.test/category/foreign/", 20), Row("أفلام عربية", "https://example.test/category/arabic/", 20) },
        PagingKind.Row);

    private static BrowsePage CategoryPage(string url = CategoryUrl, string next = CategoryNext) => new(
        url, BrowseKind.Category, "أفلام أجنبية", BrowseReader.PageOf(url), next,
        new[] { Row("", "", 40) },
        next.Length > 0 ? PagingKind.Path : PagingKind.None);

    [Fact]
    public async Task The_films_page_keeps_its_rows_their_headings_and_their_own_links()
    {
        var site = Site(out var asked, Answers(FilmsPage()));
        var pane = new BrowsePane(site);

        await pane.LoadAsync(FilmsUrl);

        Assert.Equal(SearchPhase.Results, pane.Phase);
        Assert.Equal(BrowseKind.Films, pane.Kind);
        Assert.Equal("أفلام أجنبية", pane.Title);
        Assert.Equal(2, pane.Rows.Count);
        Assert.Equal("أفلام أجنبية", pane.Rows[0].Title);
        Assert.Equal(20, pane.Rows[0].Count);
        Assert.Equal("https://example.test/category/foreign/", pane.Rows[0].MoreUrl);
        Assert.Equal("أفلام عربية", pane.Rows[1].Title);
        Assert.Equal(new[] { FilmsUrl }, asked);
    }

    [Fact]
    public async Task The_films_page_offers_no_next_page_and_says_the_row_is_the_way_in()
    {
        var site = Site(Answers(FilmsPage()));
        var pane = new BrowsePane(site);

        await pane.LoadAsync(FilmsUrl);

        Assert.False(pane.HasMore);
        Assert.Equal(PagingKind.Row, pane.Paging);
        Assert.All(pane.Rows, row => Assert.True(row.HasMoreUrl));
    }

    [Fact]
    public async Task A_category_page_states_its_own_next_address()
    {
        var site = Site(Answers(CategoryPage()));
        var pane = new BrowsePane(site);

        await pane.LoadAsync(CategoryUrl);

        Assert.True(pane.HasMore);
        Assert.Equal(PagingKind.Path, pane.Paging);
        Assert.Equal(1, pane.Page);
        Assert.Equal(BrowseKind.Category, pane.Kind);
    }

    [Fact]
    public async Task More_opens_the_address_the_page_named_and_builds_nothing_itself()
    {
        var site = Site(out var asked,
            Answers(CategoryPage()),
            Answers(new BrowsePage(CategoryNext, BrowseKind.Category, "أفلام أجنبية", 2, "", new[] { Row("", "", 5) }, PagingKind.None)));
        var pane = new BrowsePane(site);
        await pane.LoadAsync(CategoryUrl);

        await pane.MoreAsync();

        // The second address asked for is the one the page stated, character for character.
        Assert.Equal(new[] { CategoryUrl, CategoryNext }, asked);
        Assert.DoesNotContain(asked, a => a.Contains("/find/", StringComparison.Ordinal));
        Assert.Equal(2, pane.Rows.Count);
        Assert.Equal(45, pane.Rows.Sum(r => r.Count));
        Assert.False(pane.HasMore);
        Assert.Equal(SearchPhase.Results, pane.Phase);
    }

    [Fact]
    public async Task More_does_nothing_when_the_page_stated_no_next_address()
    {
        var site = Site(Answers(FilmsPage()));
        var pane = new BrowsePane(site);
        await pane.LoadAsync(FilmsUrl);

        await pane.MoreAsync();

        Assert.Equal(1, site.BrowseCalls);
        Assert.Equal(2, pane.Rows.Count);
    }

    [Fact]
    public async Task A_page_with_no_rows_is_no_results_not_a_failure()
    {
        var site = Site(Answers(BrowsePage.Empty(CategoryUrl)));
        var pane = new BrowsePane(site);

        await pane.LoadAsync(CategoryUrl);

        Assert.Equal(SearchPhase.NoResults, pane.Phase);
        Assert.Empty(pane.Rows);
        Assert.Equal(SiteReason.None, pane.ReasonCode);
        Assert.False(pane.HasMore);
    }

    [Fact]
    public async Task A_refusal_keeps_the_sites_own_sentence()
    {
        var site = Site(Throws(new SiteHttpException("the site answered with its placeholder page", SiteFailureKind.Refused, CategoryUrl)));
        var pane = new BrowsePane(site);

        await pane.LoadAsync(CategoryUrl);

        Assert.Equal(SearchPhase.Refused, pane.Phase);
        Assert.Equal(SiteReason.Refused, pane.ReasonCode);
        Assert.Empty(pane.Rows);
    }

    [Fact]
    public async Task Any_other_failure_offers_a_retry_of_the_same_address()
    {
        var site = Site(out var asked,
            Throws(new SiteHttpException("the connection dropped", SiteFailureKind.NoConnection, CategoryUrl)),
            Answers(CategoryPage()));
        var pane = new BrowsePane(site);

        await pane.LoadAsync(CategoryUrl);
        Assert.Equal(SearchPhase.Failed, pane.Phase);

        await pane.RetryAsync();

        Assert.Equal(SearchPhase.Results, pane.Phase);
        Assert.Equal(CategoryUrl, asked[1]);
        Assert.Single(pane.Rows);
    }

    [Fact]
    public async Task A_newer_load_makes_the_older_answer_land_nowhere()
    {
        var slow = new TaskCompletionSource<BrowsePage>();
        var site = Site(_ => slow.Task, Answers(CategoryPage()));
        var pane = new BrowsePane(site);

        var first = pane.LoadAsync(FilmsUrl);
        await pane.LoadAsync(CategoryUrl);
        slow.SetResult(FilmsPage());
        await first;

        // The second load is the one on screen, whatever order the answers arrive in.
        Assert.Equal(CategoryUrl, pane.Url);
        Assert.Equal(BrowseKind.Category, pane.Kind);
        Assert.Single(pane.Rows);
        Assert.Equal(SearchPhase.Results, pane.Phase);
    }

    [Fact]
    public async Task The_kind_of_listing_is_known_before_the_page_answers()
    {
        var slow = new TaskCompletionSource<BrowsePage>();
        var site = Site(_ => slow.Task);
        var pane = new BrowsePane(site);

        var load = pane.LoadAsync(FilmsUrl);

        Assert.True(pane.Busy);
        Assert.Equal(BrowseKind.Films, pane.Kind);
        Assert.Equal(1, pane.Page);

        slow.SetResult(FilmsPage());
        await load;
    }

    [Fact]
    public async Task A_series_card_reaches_the_screen_as_the_word_series()
    {
        // The shell opens the series screen on this word, so it is asserted here rather than left to the reader's own
        // tests: it is the one value the browse screen passes on that a screen acts on.
        var site = Site(Answers(new BrowsePage("https://example.test/series/", BrowseKind.Series, "مسلسلات", 1, "",
            new[] { Row("مسلسلات أجنبية", "", 3, SearchKind.Series) }, PagingKind.None)));
        var pane = new BrowsePane(site);

        await pane.LoadAsync("https://example.test/series/");

        Assert.Equal("series", pane.Rows[0].Rows[0].Kind);
        Assert.Equal(BrowseKind.Series, pane.Kind);
    }

    [Fact]
    public async Task The_saved_films_page_reaches_the_screen_as_nine_rows_with_a_link_each()
    {
        // The two layers meeting on a page the site actually served, not on a shape this test made up: the reader is
        // the site lane's and its own tests cover it, but what the screen does with its output is asserted here.
        var fixture = Path.Combine(RepoRoot(), "tests", "Downseed.Site.Tests", "Fixtures", "movies-2026-12-14.html");
        Assert.True(File.Exists(fixture), "the films fixture is missing: " + fixture);
        var site = Site(Answers(BrowseReader.Parse(File.ReadAllText(fixture), "https://myseed.tv/movies/")));
        var pane = new BrowsePane(site);

        await pane.LoadAsync("https://myseed.tv/movies/");

        Assert.Equal(SearchPhase.Results, pane.Phase);
        Assert.Equal(9, pane.Rows.Count);
        Assert.All(pane.Rows, row => Assert.Equal(20, row.Count));
        Assert.All(pane.Rows, row => Assert.True(row.HasMoreUrl));
        Assert.Equal(PagingKind.Row, pane.Paging);
        Assert.False(pane.HasMore);
    }

    private static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "src", "Downseed.Site", "BrowseRows.cs")))
            dir = dir.Parent;
        Assert.NotNull(dir);
        return dir!.FullName;
    }
}

/// <summary>
/// The chips on a browse row: the choices are the page's own list, and pressing one re-asks that row alone and puts the
/// answer back where the row stood. Nothing here decides what a genre is called - the labels come from the page - and
/// nothing reloads the page, because a reload would lose the other rows' state and the user's place in it.
/// </summary>
public class BrowseRowFilterTests
{
    private const string MainUrl = "https://example.test/main/";

    private static BrowseRow Row(string title, params string[] cards) =>
        new(title, "", cards.Select((c, i) => new SearchHit(c, "https://example.test/p/" + i, "", SearchKind.Movie, "", "1080p")).ToList());

    private static FeedFilterList Filter(string rowTitle, params string[] labels) => new(
        rowTitle, "movies", FeedRows.FilmsEndpoint, "", "2496", 10,
        labels.Select((l, i) => new FeedFilterItem(l, "term-" + i, "key-" + i, i == 0)).ToList());

    private static BrowsePage Page() => new(
        MainUrl, BrowseKind.Feed, "الرئيسية", 1, "",
        new[] { Row("أفلام أجنبية", "A", "B"), Row("مسلسلات", "C") },
        PagingKind.None,
        new[] { Filter("أفلام أجنبية", "الكل", "أكشن", "كوميدي") });

    [Fact]
    public async Task A_row_carries_the_choices_the_page_gave_it_and_nothing_else()
    {
        var pane = new BrowsePane(new FakeSiteWorkflow { OnBrowse = (_, _) => Task.FromResult(Page()) });

        await pane.LoadAsync(MainUrl);

        Assert.Equal(new[] { "الكل", "أكشن", "كوميدي" }, pane.Rows[0].Choices.Select(c => c.Label));
        Assert.Empty(pane.Rows[1].Choices);
        Assert.Equal("", pane.Rows[0].ChosenLabel);
    }

    [Fact]
    public async Task Pressing_a_choice_narrows_that_row_in_place_and_asks_the_site_nothing()
    {
        // Main's decision, 2026-12-20: the site refuses this row's filter (HTTP 200 with «unauthorized request», even
        // with the token its own page carries), so a chosen chip filters what is already loaded and the row says so.
        // The site is not asked at all, and the row that was not pressed keeps its cards in its own place.
        var site = new FakeSiteWorkflow
        {
            OnBrowse = (_, _) => Task.FromResult(Page()),
            OnFeedRow = (_, _) => throw new InvalidOperationException("the filter must not ask the site"),
        };
        var pane = new BrowsePane(site);
        await pane.LoadAsync(MainUrl);
        var other = pane.Rows[1];
        var before = pane.Rows[0].Rows.Count;

        await pane.ApplyFilterAsync("أفلام أجنبية", pane.Rows[0].Choices[1]);

        Assert.Null(site.LastFeedRequest);
        Assert.Equal("أكشن", pane.Rows[0].ChosenLabel);
        Assert.True(pane.Rows[0].LocalFilter);
        Assert.Equal(before, pane.Rows[0].Unfiltered.Count);
        Assert.Equal(other.Rows.Count, pane.Rows[1].Rows.Count);
        Assert.Equal("مسلسلات", pane.Rows[1].Title);

        // A second press filters the whole row again, not what the first press left.
        await pane.ApplyFilterAsync("أفلام أجنبية", pane.Rows[0].Choices[0]);
        Assert.Equal(before, pane.Rows[0].Rows.Count);
    }

    [Fact]
    public async Task A_row_with_no_list_ignores_the_press_rather_than_asking_the_site_anything()
    {
        var asked = 0;
        var site = new FakeSiteWorkflow
        {
            OnBrowse = (_, _) => Task.FromResult(Page()),
            OnFeedRow = (_, _) => { asked++; return Task.FromResult<IReadOnlyList<SearchHit>>(Array.Empty<SearchHit>()); },
        };
        var pane = new BrowsePane(site);
        await pane.LoadAsync(MainUrl);

        await pane.ApplyFilterAsync("مسلسلات", new FeedFilterItem("أكشن", "term-1", "key-1", false));

        Assert.Equal(0, asked);
        Assert.Equal(2, pane.Rows.Count);
    }

    [Fact]
    public void ALocalFilterMatchesACardsOwnWordsAndSaysWhenNothingDoes()
    {
        var card = new SearchHitRow("مسلسل حب اسود الحلقة 56", "u", "", "episode", "مسلسلات", "دراما تركية", "720p", true);
        // The label's generic words are dropped, so «مسلسلات تركية» asks about «تركية» - which this card carries.
        Assert.True(BrowsePane.MatchesLocally(card, "مسلسلات تركية"));
        // A word the card does not carry matches nothing, and the row will say so instead of keeping the card.
        Assert.False(BrowsePane.MatchesLocally(card, "مسلسلات هندية"));
        // A chip with no word of its own is «الكل»: nothing is hidden.
        Assert.True(BrowsePane.MatchesLocally(card, "الكل"));
    }

    /// <summary>
    /// Direction E's line under a section's name: Arabic counts agree with the noun in four forms (main's rule,
    /// 2026-12-30 08:13) - the singular for one with no number, the dual for two with no number, the plural with the
    /// number from three to ten, and the bare singular with the number from eleven up. A section with no cards prints no
    /// line at all.
    /// </summary>
    [Fact]
    public void ASectionsLineCountsItsOwnNounInFourForms()
    {
        var text = new Text(UiLanguage.Arabic);
        Assert.Equal("فيلم", Row(SearchKind.Movie, 1).CountedLine(text));
        Assert.Equal("فيلمان", Row(SearchKind.Movie, 2).CountedLine(text));
        Assert.Equal("5 أفلام", Row(SearchKind.Movie, 5).CountedLine(text));
        Assert.Equal("12 فيلم", Row(SearchKind.Movie, 12).CountedLine(text));
        Assert.Equal("حلقة", Row(SearchKind.Episode, 1).CountedLine(text));
        Assert.Equal("حلقتان", Row(SearchKind.Episode, 2).CountedLine(text));
        Assert.Equal("8 حلقات", Row(SearchKind.Episode, 8).CountedLine(text));
        Assert.Equal("12 حلقة", Row(SearchKind.Episode, 12).CountedLine(text));
        Assert.Equal("10 مسلسلات", Row(SearchKind.Series, 10).CountedLine(text));
        Assert.Equal("مسلسلان", Row(SearchKind.Series, 2).CountedLine(text));
        var mixed = new BrowseRowView("مختلط", "", new[] { Card(SearchKind.Movie, 0), Card(SearchKind.Series, 1) }, null);
        Assert.Equal("عملان", mixed.CountedLine(text));
        Assert.Equal("", new BrowseRowView("فاضي", "", System.Array.Empty<SearchHitRow>(), null).CountedLine(text));
    }

    private static BrowseRowView Row(SearchKind kind, int count) =>
        new("قسم", "", System.Linq.Enumerable.Range(0, count).Select(i => Card(kind, i)).ToList(), null);

    private static SearchHitRow Card(SearchKind kind, int index) =>
        new("t" + index, "https://example.test/x" + index, "", kind.ToString().ToLowerInvariant(), "", "", "",
            kind == SearchKind.Episode, 0);
}
