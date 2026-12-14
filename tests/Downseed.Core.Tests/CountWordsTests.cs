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
    [InlineData(0, "مفيش تحميلات")]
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
        // The same instruction covers the rate: "/s", never "/ث". In Arabic the whole token sits inside one
        // isolate so the unit cannot come away from its number, so the line ends with the mark that closes it.
        Assert.EndsWith("/s\u2069", Ar.ActiveCount(1, 12_600_000));
        Assert.EndsWith("/s", En.ActiveCount(2, 12_600_000));
    }
}
