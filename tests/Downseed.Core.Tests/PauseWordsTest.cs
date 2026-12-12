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
