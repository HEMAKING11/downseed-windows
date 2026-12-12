using Downseed.Core;
using Downseed.Engine;
using Xunit;

namespace Downseed.Core.Tests;
public class PauseWords
{
    [Fact]
    public void PausedRowSaysItIsPaused()
    {
        var row = new DownloadRow { Id = "x", Title = "t", Quality = "1080p", State = DownloadState.Paused, Progress = 0.5, SizeKnown = true };
        var vm = new DownloadRowVm(row, new Text(UiLanguage.Arabic));
        Assert.Equal("متوقف مؤقتًا", vm.StateWord);
        Assert.True(vm.HasStateWord);
    }
}

public class StateGlyphTests
{
    private static DownloadRowVm Vm(DownloadState state)
        => new(new DownloadRow { Id = "x", Title = "t", Quality = "1080p", State = state, Progress = 0.5, SizeKnown = true },
               new Text(UiLanguage.Arabic));

    [Theory]
    [InlineData(DownloadState.Failed, "\uE783")]
    [InlineData(DownloadState.Paused, "\uE769")]
    [InlineData(DownloadState.Queued, "\uE823")]
    [InlineData(DownloadState.Verifying, "\uE895")]
    [InlineData(DownloadState.Done, "\uE73E")]
    public void EachStateHasItsGlyph(DownloadState state, string glyph)
    {
        Assert.Equal(glyph, Vm(state).StateGlyph);
        Assert.True(Vm(state).HasStateGlyph);
    }

    [Fact]
    public void ARunningRowCarriesNoStateGlyph()
    {
        Assert.Equal("", Vm(DownloadState.Running).StateGlyph);
        Assert.False(Vm(DownloadState.Running).HasStateGlyph);
    }

    [Fact]
    public void OnlyAFailureIsColoured()
    {
        Assert.Equal("error", Vm(DownloadState.Failed).StateGlyphTone);
        Assert.Equal("normal", Vm(DownloadState.Paused).StateGlyphTone);
        Assert.Equal("muted", Vm(DownloadState.Queued).StateGlyphTone);
    }
}
