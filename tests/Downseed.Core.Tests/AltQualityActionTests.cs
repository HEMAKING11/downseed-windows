using Downseed.Core;
using Downseed.Engine;
using Xunit;

namespace Downseed.Core.Tests;

/// <summary>
/// The row's one visible action. A file that is gone as a fact cannot be retried into existence, so the action
/// offered there is the episode's other qualities - and it is offered only where the engine established the fact.
/// </summary>
public sealed class AltQualityActionTests
{
    private static DownloadRowVm Vm(DownloadState state, string reason, string pageUrl = "https://example.invalid/ep/1")
        => new(new DownloadRow
        {
            Id = "x",
            Title = "t",
            Quality = "1080p",
            State = state,
            ReasonCode = reason,
            PageUrl = pageUrl,
            SizeKnown = true,
        }, new Text(UiLanguage.Arabic));

    [Theory]
    [InlineData(DownloadState.Failed, "file_gone_404")]
    [InlineData(DownloadState.Failed, "file_gone_410")]
    [InlineData(DownloadState.Paused, "file_gone_404")]
    public void A_dead_file_offers_another_quality_as_its_one_action(DownloadState state, string reason)
    {
        var vm = Vm(state, reason);
        Assert.True(vm.CanPickAnotherQuality);
        Assert.Equal("quality", vm.PrimaryAction);
        Assert.True(vm.HasPrimaryAction);
        Assert.Equal("\uE8AB", vm.PrimaryGlyph);
        Assert.Equal(new Text(UiLanguage.Arabic)["row.chooseQuality"], vm.PrimaryActionName);
    }

    [Theory]
    [InlineData(DownloadState.Failed, "no_file")]
    [InlineData(DownloadState.Failed, "link_expired")]
    [InlineData(DownloadState.Paused, "save_path_blocked")]
    [InlineData(DownloadState.Paused, "network")]
    public void Every_other_stop_still_offers_a_retry(DownloadState state, string reason)
    {
        var vm = Vm(state, reason);
        Assert.False(vm.CanPickAnotherQuality);
        Assert.Equal("retry", vm.PrimaryAction);
    }

    [Fact]
    public void A_dead_file_with_no_page_to_ask_offers_a_retry_because_there_is_nowhere_to_look()
    {
        var vm = Vm(DownloadState.Failed, "file_gone_404", pageUrl: "");
        Assert.False(vm.CanPickAnotherQuality);
        Assert.Equal("retry", vm.PrimaryAction);
    }

    [Fact]
    public void The_rest_of_the_row_actions_are_unchanged()
    {
        Assert.Equal("pause", Vm(DownloadState.Running, "").PrimaryAction);
        Assert.Equal("resume", Vm(DownloadState.Paused, "").PrimaryAction);
        Assert.Equal("", Vm(DownloadState.Done, "").PrimaryAction);
        Assert.Equal("redownload", new DownloadRowVm(new DownloadRow
        {
            Id = "x",
            Title = "t",
            Quality = "1080p",
            State = DownloadState.Done,
            ReasonCode = "file_gone",
            ReasonArabic = "الملف مش موجود",
            PageUrl = "https://example.invalid/ep/1",
            FinalPath = "/nowhere/gone.mkv",
        }, new Text(UiLanguage.Arabic)).PrimaryAction);
    }
}
