using AngleSharp.Html.Parser;
using Downseed.Site;
using Xunit;

namespace Downseed.Site.Tests;

/// <summary>
/// The year a card prints, and the years it must not be given.
///
/// There is no year element on any page: the year a card shows is the year inside its category label («مسلسلات رمضان
/// 2026»). So the only honest source is that label, and the rule the filter needs is "only removes cards that visibly
/// are not that year" - which means a card that prints no year keeps no year here rather than borrowing one from its
/// name.
/// </summary>
public class CardYearTests
{
    private const string Cards = """
        <div class="row">
          <div class="item__contents">
            <a href="/one/" class="movie__block" title="مسلسل الهيبة"><img src="/one.webp" alt="one" /></a>
            <div class="post__category">مسلسلات رمضان 2026</div>
            <div class="__quality">1080p</div>
          </div>
          <div class="item__contents">
            <a href="/two/" class="movie__block" title="فيلم بلا سنة"><img src="/two.webp" alt="two" /></a>
            <div class="post__category">أفلام أجنبية</div>
            <div class="__quality">720p</div>
          </div>
          <div class="item__contents">
            <a href="/three/" class="movie__block" title="2001: A Space Odyssey"><img src="/three.webp" alt="three" /></a>
            <div class="post__category">أفلام كلاسيكية</div>
            <div class="__quality">1080p</div>
          </div>
        </div>
        """;

    [Fact]
    public void A_card_takes_the_year_its_category_prints_and_no_year_from_its_name()
    {
        var doc = new HtmlParser().ParseDocument(Cards);
        var hits = SearchPage.ReadCards(doc, "https://example.test/find/?word=x");

        Assert.Equal(3, hits.Count);
        Assert.Equal(2026, hits[0].Year);          // from «مسلسلات رمضان 2026»
        Assert.Equal(0, hits[1].Year);             // nothing printed: not a different year, so it stays visible
        Assert.Equal(0, hits[2].Year);             // a year inside a name is part of the name
    }

    [Theory]
    [InlineData("مسلسلات رمضان 2026", 2026)]
    [InlineData("أفلام 2025", 2025)]
    [InlineData("أفلام 2025 و2026", 2026)]     // the newer of two, because a label that carries two means the newer
    [InlineData("أفلام", 0)]
    [InlineData("", 0)]
    [InlineData("12026", 0)]                   // a longer digit run is not a year
    [InlineData("20261", 0)]
    [InlineData("قبل 1940", 0)]                // outside the range a catalogue could print
    public void A_year_is_a_whole_four_digit_number_in_range(string label, int expected)
        => Assert.Equal(expected, SearchHit.YearIn(label));
}
