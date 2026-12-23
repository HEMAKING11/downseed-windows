using Downseed.Core;
using Downseed.Copy;
using Xunit;

namespace Downseed.Core.Tests;

/// <summary>
/// Arabic counts take four shapes and the header had two. These are the four ranges, in both languages, plus
/// the rate that must vanish when it is zero.
/// </summary>
public class CountWordsTests
{
    private static readonly Text Ar = new(UiLanguage.Arabic);
    private static readonly Text En = new(UiLanguage.English);

    [Theory]
    [InlineData(0, "لا توجد تحميلات")]
    [InlineData(1, "تحميل واحد")]
    [InlineData(2, "تحميلين")]
    [InlineData(3, "3 تحميلات")]
    [InlineData(10, "10 تحميلات")]
    [InlineData(11, "11 تحميل")]
    [InlineData(200, "200 تحميل")]
    public void ArabicDownloadsUseTheRightFormForTheCount(int count, string phrase)
        => Assert.Equal(phrase, Ar.DownloadCount(count));

    [Theory]
    [InlineData(0, "no downloads")]
    [InlineData(1, "1 download")]
    [InlineData(2, "2 downloads")]
    public void EnglishDownloadsCountPlainly(int count, string phrase)
        => Assert.Equal(phrase, En.DownloadCount(count));

    [Theory]
    [InlineData(1, "واحد شغال")]
    [InlineData(2, "اتنين شغالين")]
    [InlineData(4, "4 شغالين")]
    [InlineData(12, "12 شغال")]
    public void ArabicActiveUsesTheRightFormForTheCount(int count, string phrase)
        => Assert.Equal(phrase, Ar.ActiveCount(count, 0));

    [Fact]
    public void ARateOfZeroIsNotPrinted()
    {
        Assert.Equal("واحد شغال", Ar.ActiveCount(1, 0));
        // HIS INSTRUCTION, 30 Nov 2026: the rate suffix is Latin in both languages.
        Assert.DoesNotContain("/s", Ar.ActiveCount(1, 0));
        Assert.Equal("1 active", En.ActiveCount(1, 0));
        Assert.DoesNotContain("/s", En.ActiveCount(1, 0));
    }

    [Fact]
    public void ALiveRateIsPrintedAfterTheWords()
    {
        // HIS INSTRUCTION, 30 Nov 2026: units stay Latin in Arabic screens too (MB, GB, MB/s).
        Assert.Contains("MB", Ar.ActiveCount(1, 12_600_000));
        // The same instruction covers the rate: "/s", never "/ث".
        Assert.EndsWith("/s", Ar.ActiveCount(1, 12_600_000));
        Assert.EndsWith("/s", En.ActiveCount(2, 12_600_000));
    }
}

/// <summary>
/// The finished season's receipt, and the episode count inside it: Arabic takes four shapes for a counted noun, and the
/// header said «12 من 12» over a full bar instead of saying what the season produced.
/// </summary>
public class SeasonReceiptTests
{
    private static readonly Text Ar = new(UiLanguage.Arabic);
    private static readonly Text En = new(UiLanguage.English);

    [Theory]
    [InlineData(1, "حلقة واحدة")]
    [InlineData(2, "حلقتين")]
    [InlineData(3, "3 حلقات")]
    [InlineData(10, "10 حلقات")]
    [InlineData(11, "11 حلقة")]
    [InlineData(30, "30 حلقة")]
    public void ArabicEpisodeCountsTakeTheRightForm(int count, string phrase)
        => Assert.Equal(phrase, Ar.EpisodeCount(count));

    [Fact]
    public void TheReceiptSaysWhatTheSeasonProduced()
    {
        var line = Ar.SeasonReceipt(30, 42L * 1024 * 1024 * 1024);
        Assert.StartsWith("انتهى الموسم", line);
        Assert.Contains("30 حلقة", line);
        Assert.Contains("GB", line);
        // The reading it replaced: a count of finished rows over the group's own bar.
        Assert.DoesNotContain("من", line);
    }

    [Fact]
    public void TheReceiptInEnglish()
    {
        var line = En.SeasonReceipt(2, 1024L * 1024 * 1024);
        Assert.StartsWith("Season finished", line);
        Assert.Contains("2 episodes", line);
        Assert.Contains("GB", line);
    }

    [Fact]
    public void AReceiptWithNoKnownSizeSaysOnlyTheEpisodes()
    {
        var line = Ar.SeasonReceipt(12, 0);
        Assert.Equal("انتهى الموسم · 12 حلقة", line);
    }
}

/// <summary>
/// The library's top line is its own state, not its page name: the sidebar already says which page this is. The count
/// takes Arabic's four shapes, and the size is what a person with a full drive is asking about.
/// </summary>
public class LibraryTitleTests
{
    private static readonly Text Ar = new(UiLanguage.Arabic);
    private static readonly Text En = new(UiLanguage.English);

    [Fact]
    public void TheLineSaysHowManyFilesAndHowMuchDisk()
    {
        var line = Ar.LibraryTitle(12, 4L * 1024 * 1024 * 1024);
        Assert.StartsWith("12 ملف", line);
        Assert.Contains("GB", line);
        Assert.Contains(" · ", line);
        // The word it replaced: the page's own name, which the sidebar already carries.
        Assert.DoesNotContain("المكتبة", line);
    }

    [Theory]
    [InlineData(0, "لا توجد ملفات")]
    [InlineData(1, "ملف واحد")]
    [InlineData(2, "ملفين")]
    [InlineData(3, "3 ملفات")]
    [InlineData(10, "10 ملفات")]
    [InlineData(11, "11 ملف")]
    public void ArabicFileCountsTakeTheRightForm(int count, string phrase)
        => Assert.Equal(phrase, Ar.LibraryTitle(count, 0));

    [Fact]
    public void EnglishCountsAndNoSize()
    {
        Assert.Equal("1 file", En.LibraryTitle(1, 0));
        Assert.Equal("12 files", En.LibraryTitle(12, 0));
        Assert.Equal("no files", En.LibraryTitle(0, 0));
    }

    // When a row in the list says its file is gone, the line has to say that the number counts the files that are still
    // there - otherwise two rows sit under «ملف واحد» and neither is wrong on its own. Main's wording, 2026-12-22.
    [Theory]
    [InlineData(1, "ملف واحد موجود")]
    [InlineData(2, "ملفين موجودين")]
    [InlineData(3, "3 ملفات موجودة")]
    [InlineData(12, "12 ملف موجود")]
    public void ArabicSaysPresentWhenSomethingIsMissing(int count, string phrase)
        => Assert.StartsWith(phrase, Ar.LibraryTitle(count, 0, anyMissing: true));

    [Fact]
    public void ThePresentWordIsOnlyThereWhenSomethingIsMissing()
    {
        Assert.StartsWith("ملف واحد موجود", Ar.LibraryTitle(1, 1_500_000_000, anyMissing: true));
        Assert.DoesNotContain("موجود", Ar.LibraryTitle(1, 1_500_000_000));
        Assert.StartsWith("1 file on device", En.LibraryTitle(1, 1_500_000_000, anyMissing: true));
        Assert.StartsWith("2 files on device", En.LibraryTitle(2, 3_000_000_000, anyMissing: true));
        Assert.Equal("1 file", En.LibraryTitle(1, 0));
    }
}
