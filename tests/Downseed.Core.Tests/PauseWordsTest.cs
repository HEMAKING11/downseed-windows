using Downseed.Core;
using Downseed.Copy;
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
        Assert.Equal("وقّفته. هيكمّل من مكانه.", vm.SentenceText);
        Assert.True(vm.HasSentence);
    }
}

public class StateGlyphTests
{
    private static DownloadRowVm Vm(DownloadState state)
        => new(new DownloadRow { Id = "x", Title = "t", Quality = "1080p", State = state, Progress = 0.5, SizeKnown = true },
               new Text(UiLanguage.Arabic));

    [Theory]
    [InlineData(DownloadState.Failed, "\uE783")]
    [InlineData(DownloadState.Verifying, "\uE895")]
    [InlineData(DownloadState.Done, "\uE73E")]
    public void EachStateHasItsGlyph(DownloadState state, string glyph)
    {
        Assert.Equal(glyph, Vm(state).StateGlyph);
        Assert.True(Vm(state).HasStateGlyph);
    }

    [Fact]
    public void APausedRowIsDrawnNotAGlyph()
    {
        // The icon font's pause is two thin bars that read as «00» at the head of a row, so the glyph slot stays
        // empty. The bars beside the title went too: the action button already carries the resume arrow, and a second
        // pause mark next to the title read as a row that was still holding something.
        Assert.Equal("", Vm(DownloadState.Paused).StateGlyph);
        Assert.False(Vm(DownloadState.Paused).ShowPausedBars);
        Assert.False(Vm(DownloadState.Running).ShowPausedBars);
    }

    [Fact]
    public void AQueuedRowCarriesNoStateGlyph()
    {
        // A pause symbol at the head of a row that has not started reads as a state it is not in, and at 16px
        // the two bars read as two zeroes.
        Assert.Equal("", Vm(DownloadState.Queued).StateGlyph);
        Assert.False(Vm(DownloadState.Queued).HasStateGlyph);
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

public class RowMarkerTests
{
    private static DownloadRowVm Vm(DownloadRow row) => new(row, new Text(UiLanguage.Arabic));

    [Fact]
    public void TheEpisodeMarkerLeadsTheTitle()
    {
        var vm = Vm(new DownloadRow { Id = "x", Title = "مسلسل الهيبة", Quality = "1080p", State = DownloadState.Running, EpisodeLabel = "S04E01" });
        Assert.StartsWith("S04E01", vm.RowTitle);
        Assert.True(vm.HasMarker);
    }

    [Fact]
    public void TheMarkerComesFromSeasonAndEpisodeWhenThereIsNoLabel()
    {
        var vm = Vm(new DownloadRow { Id = "x", Title = "مسلسل الهيبة", Quality = "1080p", State = DownloadState.Running, Season = 2, Episode = 7 });
        Assert.StartsWith("S02E07", vm.RowTitle);
    }

    [Fact]
    public void AFilmHasNoMarker()
    {
        var vm = Vm(new DownloadRow { Id = "x", Title = "فيلم Clayface", Quality = "1080p", State = DownloadState.Running });
        Assert.Equal("فيلم Clayface", vm.RowTitle);
        Assert.False(vm.HasMarker);
    }
}
