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
            TitleText.Tidy("مسلسل Bad Monkey الموسم الثاني الحلقة 4 الرابعة مترجمة"));

    [Fact]
    public void AFilmStaysMasculine()
        => Assert.Equal("فيلم Clayface 2026 مترجم", TitleText.Tidy("فيلم Clayface 2026 مترجم"));

    [Fact]
    public void AnEpisodeIsFeminineEvenWhenThePageWroteItMasculine()
        => Assert.Equal("مسلسل The Reckoning الحلقة 7 مترجمة", TitleText.Tidy("مسلسل The Reckoning الحلقة 7 مترجم"));

    [Fact]
    public void TheAdjectiveIsWrittenOnceHoweverManyTimesThePageWroteIt()
        => Assert.Equal("فيلم X مترجم", TitleText.Tidy("فيلم X مترجم مترجم مترجم"));

    [Fact]
    public void ATitleWithNoAdjectiveIsLeftAlone()
        => Assert.Equal("مسلسل Good Daughter", TitleText.Tidy("مسلسل Good Daughter"));

    [Fact]
    public void ATitleItDoesNotRecogniseKeepsThePagesOwnWords()
        => Assert.Equal("فيلم 6 ساعات 2026", TitleText.Tidy("فيلم 6 ساعات 2026"));

    [Fact]
    public void AnEmptyTitleStaysEmpty()
        => Assert.Equal("", TitleText.Tidy(""));

    [Fact]
    public void ArabicDigitsAreNotTurnedIntoAnything()
        => Assert.Equal("مسلسل X الحلقة ٤ مترجمة", TitleText.Tidy("مسلسل X الحلقة ٤ الرابعة مترجمة"));
}
