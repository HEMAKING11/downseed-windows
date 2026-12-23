using Downseed.Core;
using Xunit;

namespace Downseed.Core.Tests;

/// <summary>
/// Main's frame of 2026-12-23 read «مسلسل Bad Monkey الموسم الثاني الحلقة 4 الرابعة مترجمة»: the episode named twice,
/// and a feminine adjective the next card would answer with a masculine one. One form, and one adjective that agrees
/// with the noun it describes.
/// </summary>
public class TitleTextTests
{
    [Fact]
    public void TheNumberKeepsItsPlaceAndTheWordForItGoes()
        => Assert.Equal("مسلسل Bad Monkey الموسم الثاني الحلقة 4 مترجمة",
            TitleText.Tidy("مسلسل Bad Monkey الموسم الثاني الحلقة 4 الرابعة مترجمة", isEpisode: true));

    [Fact]
    public void AFilmStaysMasculine()
        => Assert.Equal("فيلم Clayface 2026 مترجم", TitleText.Tidy("فيلم Clayface 2026 مترجم", isEpisode: false));

    [Fact]
    public void AnEpisodeIsFeminineEvenWhenThePageWroteItMasculine()
        => Assert.Equal("مسلسل The Reckoning الحلقة 7 مترجمة", TitleText.Tidy("مسلسل The Reckoning الحلقة 7 مترجم", isEpisode: true));

    [Fact]
    public void TheAdjectiveIsWrittenOnceHoweverManyTimesThePageWroteIt()
        => Assert.Equal("فيلم X مترجم", TitleText.Tidy("فيلم X مترجم مترجم مترجم", isEpisode: false));

    [Fact]
    public void ATitleWithNoAdjectiveIsLeftAlone()
        => Assert.Equal("مسلسل Good Daughter", TitleText.Tidy("مسلسل Good Daughter", isEpisode: false));

    [Fact]
    public void ATitleItDoesNotRecogniseKeepsThePagesOwnWords()
        => Assert.Equal("فيلم 6 ساعات 2026", TitleText.Tidy("فيلم 6 ساعات 2026", isEpisode: false));

    [Fact]
    public void AnEmptyTitleStaysEmpty()
        => Assert.Equal("", TitleText.Tidy("", isEpisode: false));

    [Fact]
    public void ArabicDigitsAreNotTurnedIntoAnything()
        => Assert.Equal("مسلسل X الحلقة ٤ مترجمة", TitleText.Tidy("مسلسل X الحلقة ٤ الرابعة مترجمة", isEpisode: true));

    [Fact]
    public void AFilmWhoseTitleMentionsAnEpisodeStaysMasculine()
        => Assert.Equal("فيلم الحلقة الأخيرة مترجم", TitleText.Tidy("فيلم الحلقة الأخيرة مترجم", isEpisode: false));

    [Fact]
    public void AnEpisodeWrittenWithoutTheAlefIsStillFeminine()
        => Assert.Equal("مسلسل X حلقه 3 مترجمة", TitleText.Tidy("مسلسل X حلقه 3 مترجم", isEpisode: true));

    [Fact]
    public void TheNumberAndTheWordForItLeaveOneSpaceAndNotTwo()
    {
        // The substitution writes a space where it removed the ordinal word, and the collapse after it is what keeps a
        // title from carrying two in a row (main, 2026-12-23, the defect hunter read TitleText.cs:38).
        foreach (var isEpisode in new[] { true, false })
        {
            var tidy = TitleText.Tidy("مسلسل X الحلقة 3 الثالثة مترجم", isEpisode);
            Assert.DoesNotContain("  ", tidy);
            Assert.Equal("مسلسل X الحلقة 3 مترجم" + (isEpisode ? "ة" : ""), tidy);
        }
    }
}
