using Downseed.Core;
using Downseed.Copy;
using Downseed.Engine;
using Xunit;

namespace Downseed.Core.Tests;

/// <summary>
/// Two cancelled rows that look identical and are not. Both kept their bytes; in one the chunk map tiles the file and a
/// press continues it, in the other it does not and a press would only promise what the engine cannot do. The row reads
/// its answer from the engine's own fact, so the sentence and the press cannot disagree with what a press will do.
/// </summary>
public class CancelledRowPressTests
{
    private static DownloadRowVm Vm(bool canResume, long bytesDone = 4_718_592)
        => new(new DownloadRow
        {
            Id = "c", Title = "t", Quality = "1080p", State = DownloadState.Canceled, StatusKey = "canceled",
            SizeKnown = true, TotalBytes = 40_000_248, BytesDone = bytesDone,
            CanResume = canResume, Resume = canResume ? ResumeState.Possible : ResumeState.Impossible,
        }, new Text(UiLanguage.Arabic));

    [Fact]
    public void ACancelledRowThePressCanContinueSaysSoAndOffersThePress()
    {
        var vm = Vm(canResume: true);
        // The size is wrapped in a left-to-right isolate by the catalogue, so it is spelled with them here: the
        // characters are invisible, and an expected string without them is a different string.
        Assert.Equal("اتلغى. الملف ناقص (\u20664.5 MB\u2069). مش هيكمّل لوحده — دوس كمّل.", vm.SentenceText);
        Assert.True(vm.ShowResume);
        // The press a person sees is the row's primary action, drawn from the same fact.
        Assert.Equal("resume", vm.PrimaryAction);
        Assert.True(vm.HasPrimaryAction);
        Assert.Contains(vm.MenuActions(), e => e.Action == "resume");
    }

    [Fact]
    public void ACancelledRowThePressCannotContinueKeepsItsSentenceAndOffersNoPress()
    {
        var vm = Vm(canResume: false);
        Assert.Equal("اتلغى. الملف ناقص (\u20664.5 MB\u2069) ومش هيكمّل لوحده.", vm.SentenceText);
        Assert.False(vm.ShowResume);
        Assert.Equal("", vm.PrimaryAction);
        Assert.False(vm.HasPrimaryAction);
        Assert.DoesNotContain(vm.MenuActions(), e => e.Action == "resume");
        // And no restart pair either: the engine's restart refuses a cancelled row, so those two items would be two
        // controls that can only be refused.
        Assert.DoesNotContain(vm.MenuActions(), e => e.Action is "restartkeep" or "restartover");
    }

    [Fact]
    public void ACancelledRowWithNothingOnTheDiskNamesNoSize()
    {
        var vm = Vm(canResume: false, bytesDone: 0);
        Assert.Equal("اتلغى. ومفيش حاجة نزلت.", vm.SentenceText);
        Assert.False(vm.ShowResume);
    }
}
