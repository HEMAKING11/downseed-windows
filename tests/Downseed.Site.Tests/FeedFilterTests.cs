using Downseed.Site;
using Xunit;

namespace Downseed.Site.Tests;

/// <summary>
/// The row's own filter list, read from the page that draws the row. The fixture is the site's answer for /main on
/// 2026-12-14, so every label and every term below is the site's own, not a list this app made up.
/// </summary>
public class FeedFilterTests
{
    private static string Main => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Fixtures", "feed-main-2026-12-14.html"));

    [Fact]
    public void ThePageCarriesThreeFilterListsOneForEachRowThatHasOne()
    {
        var lists = FeedFilters.Read(Main);
        // The page's own order, which is the order the screen draws the rows in.
        Assert.Equal(new[] { "episodes", "movies", "series" }, lists.Select(l => l.Kind).ToArray());
    }

    [Fact]
    public void EachListNamesTheEndpointItsOwnIdBelongsTo()
    {
        var lists = FeedFilters.Read(Main);
        Assert.All(lists, l => Assert.NotEmpty(l.Endpoint));
        // The site's own names, misspelling included: the episodes endpoint is «episoeds__slider» on its server.
        Assert.Equal("episoeds__slider", lists.Single(l => l.Kind == "episodes").Endpoint);
        Assert.Equal("series__filter", lists.Single(l => l.Kind == "series").Endpoint);
        Assert.Equal("filter__posts", lists.Single(l => l.Kind == "movies").Endpoint);
        Assert.Equal("episodes", lists.Single(l => l.Kind == "episodes").Type);
        Assert.Equal("series", lists.Single(l => l.Kind == "series").Type);
        Assert.Equal("", lists.Single(l => l.Kind == "movies").Type);
    }

    [Fact]
    public void TheChoicesAreTheSitesOwnWordsAndTerms()
    {
        var episodes = FeedFilters.Read(Main).Single(l => l.Kind == "episodes");
        Assert.Equal("احدث الحلقات", episodes.RowTitle);
        Assert.Equal("2496", episodes.Exc);
        Assert.Equal(13, episodes.Items.Count);
        Assert.True(episodes.Items[0].Selected);
        Assert.Equal("احدث الحلقات", episodes.Items[0].Label);
        Assert.Equal("الاعلي تقييما IMDb", episodes.Items[1].Label);
        Assert.Equal("rating__imdb", episodes.Items[1].Key);
        Assert.Equal("مسلسلات نتفليكس", episodes.Items[4].Label);
        Assert.Equal("136792", episodes.Items[4].Term);
        Assert.Single(episodes.Items, i => i.Selected);
    }

    [Fact]
    public void AFilmsListCarriesItsPageSizeInsteadOfAnExclusion()
    {
        // Measured 2026-12-14: the films list has data-ppp="10" where the other two carry data-exc.
        var films = FeedFilters.Read(Main).Single(l => l.Kind == "movies");
        Assert.Equal(10, films.PerPage);
        Assert.Equal("", films.Exc);
        var request = films.Request(films.Items[0]);
        Assert.Equal("filter__posts", request.Endpoint);
        Assert.Equal(10, request.PerPage);
        Assert.Equal(films.Items[0].Term, request.Term);
    }

    [Fact]
    public void AListWhoseIdNamesNoEndpointIsSkippedRatherThanGuessed()
    {
        const string page = "<div class=\"main__head\"><h2 class=\"__head__text\">صف</h2>"
            + "<div class=\"list__sub__cats\" id=\"widgets__filter\"><ul><li data-term=\"9\"><span>حاجة</span></li></ul></div></div>";
        Assert.Empty(FeedFilters.Read(page));
        Assert.Empty(FeedFilters.Read(""));
    }
}

/// <summary>
/// The step from the page to the screen: a row's filter list has to reach that row and no other. The bug this guards
/// against is quiet - the lists are read correctly and simply never attach, so the films row has chips and the two
/// rows beside it have none, and nothing on the page says anything is missing.
/// </summary>
public class BrowseRowFilterAttachmentTests
{
    private static string Main => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Fixtures", "feed-main-2026-12-14.html"));

    private static BrowsePage Page() => BrowseReader.Parse(Main, "https://myseed.tv/main/");

    [Fact]
    public void EveryRowThatHasAListOnThePageCarriesItOnTheScreen()
    {
        var page = Page();
        var withLists = page.RowFilters.Select(f => f.RowTitle).ToArray();
        Assert.Equal(3, withLists.Length);

        var carried = page.Rows.Where(r => page.RowFilters.Any(f => f.RowTitle == r.Title)).Select(r => r.Title).ToArray();
        // The three rows whose headings the page puts a list under, named as the page names them.
        Assert.Equal(new[] { "احدث الحلقات", "الافلام", "المسلسلات" }, carried);
    }

    [Fact]
    public void TheEpisodesRowsCardsAreRead()
    {
        var page = Page();
        var episodes = page.Rows.Single(r => r.Title == "احدث الحلقات");
        // The page carries 24 episode cards inline; before this fix the row was dropped and none of them reached
        // the screen.
        Assert.Equal(24, episodes.Cards.Count);
        Assert.All(episodes.Cards, c => Assert.True(c.IsEpisode));
    }

    [Fact]
    public void ARowThatHasNoListOnThePageCarriesNone()
    {
        var page = Page();
        var carrying = page.Rows.Where(r => page.RowFilters.Any(f => f.RowTitle == r.Title)).Select(r => r.Title).ToList();
        Assert.DoesNotContain("عروض المصارعة", carrying);
        Assert.DoesNotContain("انمي", carrying);
    }
}
