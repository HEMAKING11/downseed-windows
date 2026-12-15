using Downseed.Core;
using Downseed.Copy;
using Downseed.Engine;
using Xunit;

namespace Downseed.Core.Tests;

public class RowSizeColumnTests
{
    private static DownloadRowVm Vm(DownloadState state, string reason)
        => new(new DownloadRow
        {
            Id = "x", Title = "t", Quality = "720p", State = state, Progress = 0.5, SizeKnown = true,
            TotalBytes = 3_221_225_472, ReasonArabic = reason,
        }, new Text(UiLanguage.Arabic));

    [Fact]
    public void ARowWithAReasonDoesNotDrawTheSize()
    {
        // The reason spans five columns and the size column is one of them, so both were drawn on top of each other.
        // Reported from a frame on 2026-12-15: «الحجم لسه مش معروف» under «اضغط استئناف وهيكمّل».
        var vm = Vm(DownloadState.Paused, "ما قفلت البرنامج");
        Assert.True(vm.HasReasonRegion);
        Assert.False(vm.ShowSize);
    }

    [Fact]
    public void ARowWithoutAReasonDrawsTheSize()
    {
        var vm = Vm(DownloadState.Running, "");
        Assert.False(vm.HasReasonRegion);
        Assert.True(vm.ShowSize);
    }

    [Fact]
    public void TheSizeIsStillInTheRowsOwnName()
    {
        // Hiding a number from the row is not hiding it from the person: the accessible name keeps it.
        var vm = Vm(DownloadState.Paused, "ما قفلت البرنامج");
        Assert.Contains(vm.SizeText, vm.RowAccessibleName);
    }
}
