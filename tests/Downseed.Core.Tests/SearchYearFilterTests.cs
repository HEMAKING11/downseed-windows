using Downseed.Core;
using Downseed.Site;
using Xunit;

namespace Downseed.Core.Tests;

/// <summary>
/// The year filter over the cards already on screen.
///
/// The site has no year parameter - its search form carries word and type only - so the filter cannot be a query. It
/// is a filter over facts the cards print themselves, and the two promises it has to keep are the ones that make it
/// honest: it only ever removes cards that visibly are not that year, and when it removes everything the screen can
/// say so instead of going blank.
/// </summary>
public class SearchYearFilterTests
{
    private static SearchHitRow Card(string title, int year) =>
        new(title, "https://example.test/" + title, "", "movie", year > 0 ? "مسلسلات رمضان " + year : "أفلام", "", "1080p",
            false, year);

    private static SearchPane PaneWith(params SearchHitRow[] cards)
    {
        var pane = new SearchPane(new FakeSiteWorkflow());
        // The pane fills its results from an answer; this is the same list it would hold after one.
        var field = typeof(SearchPane).GetField("_results", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!;
        ((List<SearchHitRow>)field.GetValue(pane)!).AddRange(cards);
        return pane;
    }

    [Fact]
    public void A_year_removes_only_the_cards_that_print_a_different_one()
    {
        var pane = PaneWith(Card("a", 2026), Card("b", 2024), Card("c", 0));
        pane.SetYearFilter(2026);
        var visible = pane.VisibleResults.Select(r => r.Title).ToArray();
        // The card that prints no year is not "visibly not 2026", so it stays: the filter may not remove what it
        // cannot judge.
        Assert.Equal(new[] { "a", "c" }, visible);
        Assert.False(pane.FilteredToNothing);
    }

    [Fact]
    public void When_every_card_is_filtered_out_the_screen_has_its_own_fact_to_say_so()
    {
        var pane = PaneWith(Card("a", 2024), Card("b", 2025));
        pane.SetYearFilter(2026);
        Assert.Empty(pane.VisibleResults);
        Assert.True(pane.FilteredToNothing, "an empty list under a filter must not read as a search that found nothing");
    }

    [Fact]
    public void The_control_offers_only_years_the_results_print()
    {
        var pane = PaneWith(Card("a", 2026), Card("b", 2024), Card("c", 2026), Card("d", 0));
        Assert.Equal(new[] { 2026, 2024 }, pane.Years);
        // And choosing every year again gives the whole list back.
        pane.SetYearFilter(2026);
        pane.SetYearFilter(0);
        Assert.Equal(4, pane.VisibleResults.Count);
    }
}
