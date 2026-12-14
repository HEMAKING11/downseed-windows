using AngleSharp.Html.Parser;
using Downseed.Site;
using Xunit;

namespace Downseed.Site.Tests;

/// <summary>
/// The card reader and the genre it fills, proved together.
///
/// They are one test on purpose. The four card shapes arrived from one lane and the genre from another, and a field
/// that exists but is never filled is invisible: two separate tests would let one be deleted and the other keep
/// passing while every result quietly carried an empty genre. Here the same answer is read once and both facts are
/// asked of the same hits, so removing either half breaks this test.
/// </summary>
public class CardShapeGenreTests
{
    // The two shapes the homepage rows bring in a late answer: an episode anchor and a series box. Both carry the
    // genre the site prints on the card, which is the only place the app can get it.
    private const string LateAnswer = """
        <div class="row">
          <a class="episode__item" href="/episode/one/" title="الحلقة الأولى">
            <img src="/img/one.webp" alt="الحلقة الأولى" />
            <span class="post__category">مسلسلات</span>
            <span class="__quality">1080p</span>
            <span class="__genre">دراما</span>
          </a>
          <div class="series__box">
            <a href="/series/two/"><img src="/img/two.webp" alt="مسلسل اثنين" /></a>
            <h3>مسلسل اثنين</h3>
            <span class="badge-quality">720p</span>
            <span class="__genre">جريمة</span>
          </div>
        </div>
        """;

    [Fact]
    public void Both_late_card_shapes_are_read_and_each_one_carries_its_genre()
    {
        var doc = new HtmlParser().ParseDocument(LateAnswer);

        var hits = SearchPage.ReadCards(doc.Body!, "https://myseed.tv/main/");

        Assert.Equal(2, hits.Count);
        Assert.Contains(hits, h => h.Url == "https://myseed.tv/episode/one/");
        Assert.Contains(hits, h => h.Url == "https://myseed.tv/series/two/");

        // The same hits, not another read: a genre that arrives on a card nothing displays is the bug this asks about.
        Assert.All(hits, h => Assert.False(string.IsNullOrWhiteSpace(h.Genre)));
        Assert.Equal("دراما", hits.Single(h => h.Url == "https://myseed.tv/episode/one/").Genre);
        Assert.Equal("جريمة", hits.Single(h => h.Url == "https://myseed.tv/series/two/").Genre);
    }
}
