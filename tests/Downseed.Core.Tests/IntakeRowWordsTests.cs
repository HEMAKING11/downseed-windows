using Downseed.Core;
using Downseed.Engine;
using Xunit;

namespace Downseed.Core.Tests;

/// <summary>
/// The words on a row that came from a pasted file link and met a page. The engine wraps that stop in its
/// bad-copy code, whose sentence talks about kept bytes and a resume; a link with no page behind it has neither,
/// so the row has to say the plain thing instead.
/// </summary>
public class IntakeRowWordsTests
{
    private static DownloadRow Row(string pageUrl, string reasonArabic) => new()
    {
        Id = "r1",
        Title = "movie.mp4",
        Quality = "",
        State = DownloadState.Paused,
        PageUrl = pageUrl,
        ReasonCode = "bad_copy_kept",
        ReasonArabic = reasonArabic,
    };

    private const string EngineSentence =
        "متوقف: النسخة لم تجتز الفحص (أعاد الخادم صفحة ويب لا ملفًا) والبايتات محفوظة في C:\\out؛ «استئناف» يعيد المحاولة على نفس البايتات";

    [Fact]
    public void APastedLinkThatMetAPageSaysItPlainly()
    {
        var vm = new DownloadRowVm(Row("", EngineSentence), new Text(UiLanguage.Arabic));
        Assert.Equal("الخادم رجّع صفحة ويب بدل الملف.", vm.ReasonText);
    }

    [Fact]
    public void TheSameRowInEnglishSaysItInEnglish()
    {
        var vm = new DownloadRowVm(Row("", EngineSentence), new Text(UiLanguage.English));
        Assert.Equal("The server sent a web page instead of the file.", vm.ReasonText);
    }

    [Fact]
    public void ARowWithAPageBehindItKeepsTheEnginesOwnSentence()
    {
        var vm = new DownloadRowVm(Row("https://example.test/episode/1", EngineSentence), new Text(UiLanguage.Arabic));
        Assert.NotEqual("الخادم رجّع صفحة ويب بدل الملف.", vm.ReasonText);
        Assert.True(vm.ReasonText.Length > 0);
    }
}
