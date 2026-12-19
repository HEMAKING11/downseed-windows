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
    public void ACancelledRowShowsWhatArrivedNotWhatWasAllocated()
    {
        // Measured on the fixture 2026-12-19: cancelled at 4,718,592 of 40,000,000, and the part file on the disk is
        // the whole 40,000,000 because it was allocated. The frame then read 38.1 MB in the size column beside a
        // sentence naming 4.5 MB, which is two sizes for one thing and neither of them is wrong.
        var vm = new DownloadRowVm(new DownloadRow
        {
            Id = "c", Title = "t", Quality = "1080p", State = DownloadState.Canceled, StatusKey = "canceled",
            SizeKnown = true, TotalBytes = 40_000_000, BytesDone = 4_718_592,
        }, new Text(UiLanguage.Arabic));

        Assert.Equal(Fmt.Size(4_718_592, UiLanguage.Arabic), vm.SizeText);
        Assert.NotEqual(Fmt.Size(40_000_000, UiLanguage.Arabic), vm.SizeText);
        // The sentence names the same bytes, so the row and its sentence agree.
        Assert.Contains(vm.SizeText, vm.SentenceText);
    }

    [Fact]
    public void ACancelledRowThatNeverReceivedAByteKeepsTheSizeThePersonChose()
    {
        // Nothing arrived, so there is no other true number to put there; the sentence already says nothing came.
        var vm = new DownloadRowVm(new DownloadRow
        {
            Id = "c", Title = "t", Quality = "1080p", State = DownloadState.Canceled, SizeKnown = true,
            TotalBytes = 40_000_000, BytesDone = 0,
        }, new Text(UiLanguage.Arabic));

        Assert.Equal(Fmt.Size(40_000_000, UiLanguage.Arabic), vm.SizeText);
    }

    [Fact]
    public void APausedRowStillShowsTheSizeOfTheDownload()
    {
        // The rule is the cancelled row's alone: a pause is a download that will finish, so its column is its size.
        var vm = new DownloadRowVm(new DownloadRow
        {
            Id = "p", Title = "t", Quality = "1080p", State = DownloadState.Paused, SizeKnown = true,
            TotalBytes = 40_000_000, BytesDone = 4_718_592,
        }, new Text(UiLanguage.Arabic));

        Assert.Equal(Fmt.Size(40_000_000, UiLanguage.Arabic), vm.SizeText);
    }

    [Fact]
    public void TheSizeIsStillInTheRowsOwnName()
    {
        // Hiding a number from the row is not hiding it from the person: the accessible name keeps it.
        var vm = Vm(DownloadState.Paused, "ما قفلت البرنامج");
        Assert.Contains(vm.SizeText, vm.RowAccessibleName);
    }
}
