using Downseed.Core;
using Downseed.Copy;
using Downseed.Engine;
using Xunit;

namespace Downseed.Core.Tests;

/// <summary>
/// The retry glyph's tone, and the switch the before/after pair uses. The colour itself lives in the converter
/// and is asserted with it; what matters here is that only a retry row asks for it, and that the switch can take
/// it away for one frame.
/// </summary>
public sealed class RetryToneTests
{
    private static DownloadRowVm Vm(DownloadState state, string reason = "")
        => new(new DownloadRow { Id = "x", Title = "t", Quality = "1080p", State = state, ReasonCode = reason }, new Text(UiLanguage.Arabic));

    [Fact]
    public void A_failed_row_asks_for_the_primary_tone()
    {
        RowTone.Suppressed = false;
        var vm = Vm(DownloadState.Failed, "network");
        Assert.Equal("retry", vm.PrimaryAction);
        Assert.Equal("primary", vm.PrimaryGlyphTone);
    }

    [Fact]
    public void Every_other_row_asks_for_nothing()
    {
        RowTone.Suppressed = false;
        Assert.Equal("", Vm(DownloadState.Running).PrimaryGlyphTone);
        Assert.Equal("", Vm(DownloadState.Done).PrimaryGlyphTone);
        Assert.Equal("", Vm(DownloadState.Paused).PrimaryGlyphTone);
    }

    [Fact]
    public void The_switch_takes_it_away_for_one_frame_and_gives_it_back()
    {
        var vm = Vm(DownloadState.Failed, "network");
        try
        {
            RowTone.Suppressed = true;
            Assert.Equal("", vm.PrimaryGlyphTone);
        }
        finally
        {
            RowTone.Suppressed = false;
        }
        Assert.Equal("primary", vm.PrimaryGlyphTone);
    }
}
