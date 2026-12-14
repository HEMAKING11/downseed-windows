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

    private sealed class FakeSource : IBrowseSource
    {
        private readonly Queue<Func<string, Task<BrowsePage>>> _answers = new();

        public List<string> Asked { get; } = new();

        public void Then(Func<string, Task<BrowsePage>> answer) => _answers.Enqueue(answer);

        public void Then(BrowsePage page) => Then(_ => Task.FromResult(page));

        public void ThenThrow(Exception ex) => Then(_ => throw ex);

        public Task<BrowsePage> ReadBrowseAsync(string url, CancellationToken ct = default)
        {
            Asked.Add(url);
            if (_answers.Count == 0) throw new InvalidOperationException("nothing was queued for " + url);
            return _answers.Dequeue()(url);
        }
    }

    private static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "src", "Downseed.Site", "BrowseRows.cs")))
            dir = dir.Parent;
        Assert.NotNull(dir);
        return dir!.FullName;
    }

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
        var source = new FakeSource();
        source.Then(FilmsPage());
        var pane = new BrowsePane(source);

        await pane.LoadAsync(FilmsUrl);

        Assert.Equal(SearchPhase.Results, pane.Phase);
        Assert.Equal(BrowseKind.Films, pane.Kind);
        Assert.Equal("أفلام أجنبية", pane.Title);
        Assert.Equal(2, pane.Rows.Count);
        Assert.Equal("أفلام أجنبية", pane.Rows[0].Title);
        Assert.Equal(20, pane.Rows[0].Count);
        Assert.Equal("https://example.test/category/foreign/", pane.Rows[0].MoreUrl);
        Assert.Equal("أفلام عربية", pane.Rows[1].Title);
        Assert.Equal(1, source.Asked.Count);
    }

    [Fact]
    public async Task The_films_page_offers_no_next_page_and_says_the_row_is_the_way_in()
    {
        var source = new FakeSource();
        source.Then(FilmsPage());
        var pane = new BrowsePane(source);

        await pane.LoadAsync(FilmsUrl);

        Assert.False(pane.HasMore);
        Assert.Equal(PagingKind.Row, pane.Paging);
        Assert.All(pane.Rows, row => Assert.True(row.HasMoreUrl));
    }

    [Fact]
    public async Task A_category_page_states_its_own_next_address()
    {
        var source = new FakeSource();
        source.Then(CategoryPage());
        var pane = new BrowsePane(source);

        await pane.LoadAsync(CategoryUrl);

        Assert.True(pane.HasMore);
        Assert.Equal(PagingKind.Path, pane.Paging);
        Assert.Equal(1, pane.Page);
        Assert.Equal(BrowseKind.Category, pane.Kind);
    }

    [Fact]
    public async Task More_opens_the_address_the_page_named_and_builds_nothing_itself()
    {
        var source = new FakeSource();
        source.Then(CategoryPage());
        source.Then(new BrowsePage(CategoryNext, BrowseKind.Category, "أفلام أجنبية", 2, "", new[] { Row("", "", 5) }, PagingKind.None));
        var pane = new BrowsePane(source);
        await pane.LoadAsync(CategoryUrl);

        await pane.MoreAsync();

        // The second address asked for is the one the page stated, character for character.
        Assert.Equal(new[] { CategoryUrl, CategoryNext }, source.Asked);
        Assert.DoesNotContain(source.Asked, a => a.Contains("/find/", StringComparison.Ordinal));
        Assert.Equal(2, pane.Rows.Count);
        Assert.Equal(45, pane.Rows.Sum(r => r.Count));
        Assert.False(pane.HasMore);
        Assert.Equal(SearchPhase.Results, pane.Phase);
    }

    [Fact]
    public async Task More_does_nothing_when_the_page_stated_no_next_address()
    {
        var source = new FakeSource();
        source.Then(FilmsPage());
        var pane = new BrowsePane(source);
        await pane.LoadAsync(FilmsUrl);

        await pane.MoreAsync();

        Assert.Single(source.Asked);
        Assert.Equal(2, pane.Rows.Count);
    }

    [Fact]
    public async Task A_page_with_no_rows_is_no_results_not_a_failure()
    {
        var source = new FakeSource();
        source.Then(BrowsePage.Empty(CategoryUrl));
        var pane = new BrowsePane(source);

        await pane.LoadAsync(CategoryUrl);

        Assert.Equal(SearchPhase.NoResults, pane.Phase);
        Assert.Empty(pane.Rows);
        Assert.Equal("", pane.Message);
        Assert.False(pane.HasMore);
    }

    [Fact]
    public async Task A_refusal_keeps_the_sites_own_sentence()
    {
        var source = new FakeSource();
        source.ThenThrow(new SiteHttpException("the site answered with its placeholder page", SiteFailureKind.Refused, CategoryUrl));
        var pane = new BrowsePane(source);

        await pane.LoadAsync(CategoryUrl);

        Assert.Equal(SearchPhase.Refused, pane.Phase);
        Assert.Contains("placeholder", pane.Message);
        Assert.Empty(pane.Rows);
    }

    [Fact]
    public async Task Any_other_failure_offers_a_retry_of_the_same_address()
    {
        var source = new FakeSource();
        source.ThenThrow(new SiteHttpException("the connection dropped", SiteFailureKind.NoConnection, CategoryUrl));
        source.Then(CategoryPage());
        var pane = new BrowsePane(source);

        await pane.LoadAsync(CategoryUrl);
        Assert.Equal(SearchPhase.Failed, pane.Phase);

        await pane.RetryAsync();

        Assert.Equal(SearchPhase.Results, pane.Phase);
        Assert.Equal(CategoryUrl, source.Asked[1]);
        Assert.Single(pane.Rows);
    }

    [Fact]
    public async Task A_newer_load_makes_the_older_answer_land_nowhere()
    {
        var slow = new TaskCompletionSource<BrowsePage>();
        var source = new FakeSource();
        source.Then(_ => slow.Task);
        source.Then(CategoryPage());
        var pane = new BrowsePane(source);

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
        var source = new FakeSource();
        source.Then(_ => slow.Task);
        var pane = new BrowsePane(source);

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
        var source = new FakeSource();
        source.Then(new BrowsePage("https://example.test/series/", BrowseKind.Series, "مسلسلات", 1, "",
            new[] { Row("مسلسلات أجنبية", "", 3, SearchKind.Series) }, PagingKind.None));
        var pane = new BrowsePane(source);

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
        var source = new FakeSource();
        source.Then(BrowseReader.Parse(File.ReadAllText(fixture), "https://myseed.tv/movies/"));
        var pane = new BrowsePane(source);

        await pane.LoadAsync("https://myseed.tv/movies/");

        Assert.Equal(SearchPhase.Results, pane.Phase);
        Assert.Equal(9, pane.Rows.Count);
        Assert.All(pane.Rows, row => Assert.Equal(20, row.Count));
        Assert.All(pane.Rows, row => Assert.True(row.HasMoreUrl));
        Assert.Equal(PagingKind.Row, pane.Paging);
        Assert.False(pane.HasMore);
    }
}
