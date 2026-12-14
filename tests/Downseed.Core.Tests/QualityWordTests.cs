using Downseed.Core;
using Downseed.Copy;
using Downseed.Engine;
using Xunit;

namespace Downseed.Core.Tests;

/// <summary>
/// The quality cell says one of two things: the quality the person chose, or - only for a pasted file address - that
/// there were no qualities to choose from. A row that came from a page was labelled "a direct file link, no qualities
/// to choose from" while the picker in front of it had just listed three, which is the screen contradicting itself.
/// </summary>
public class QualityWordTests
{
    private static DownloadRowVm Vm(DownloadRow row)
    {
        var vm = new DownloadRowVm(row, new Text(UiLanguage.Arabic));
        return vm;
    }

    private static DownloadRow Row(string quality = "", string pageUrl = "") => new()
    {
        Id = "r1",
        Title = "film",
        State = DownloadState.Queued,
        Quality = quality,
        PageUrl = pageUrl,
        Folder = "/downloads",
    };

    [Fact]
    public void A_row_that_came_from_a_page_never_claims_there_were_no_qualities()
    {
        var vm = Vm(Row(pageUrl: "https://myseed.tv/film/"));

        Assert.Equal("", vm.QualityName);
        Assert.Equal("", vm.Quality);
    }

    [Fact]
    public void A_row_still_resolving_says_nothing_about_qualities()
    {
        var vm = Vm(Row());
        vm.MarkPending();

        Assert.Equal("", vm.QualityName);
        Assert.Equal("", vm.Quality);
    }

    [Fact]
    public void A_pasted_file_address_still_says_it_is_a_direct_file()
    {
        var vm = Vm(Row());

        Assert.Equal(new Text(UiLanguage.Arabic)["row.directFileFull"], vm.QualityName);
        Assert.Equal(new Text(UiLanguage.Arabic)["row.directFile"], vm.Quality);
    }

    [Fact]
    public void A_chosen_quality_is_what_the_row_says()
    {
        var vm = Vm(Row(quality: "480p", pageUrl: "https://myseed.tv/film/"));

        Assert.Equal("480p", vm.QualityName);
        Assert.Equal("480p", vm.Quality);
    }
}
