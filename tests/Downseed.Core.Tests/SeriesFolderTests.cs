using Downseed.Core;
using Xunit;

namespace Downseed.Core.Tests;

/// <summary>
/// The engine builds a row's folder as base plus the series, and a row reports the finished folder back. Asking
/// for a second quality with that folder and the same series asks for the series inside the series - proved
/// against the engine itself, not argued. These pin the translation that avoids it.
/// </summary>
public sealed class SeriesFolderTests
{
    [Fact]
    public void The_series_leaf_is_stripped_and_the_group_passed_so_the_engine_builds_it_once()
    {
        var (folder, group) = SeriesFolder.For(@"C:\Videos\Show", "Show", "Show");
        Assert.Equal(@"C:\Videos", folder);
        Assert.Equal("Show", group);
        Assert.Equal(@"C:\Videos" + "\\" + "Show", folder + "\\" + group);
    }

    [Fact]
    public void A_series_name_that_was_sanitised_still_matches()
    {
        var (folder, group) = SeriesFolder.For(@"/v/Show_ One", "Show: One", "Show_ One");
        Assert.Equal("/v", folder);
        Assert.Equal("Show: One", group);
    }

    [Fact]
    public void A_row_outside_its_series_folder_keeps_its_own_destination_and_appends_nothing()
    {
        var (folder, group) = SeriesFolder.For(@"C:\Elsewhere\Mixed", "Show", "Show");
        Assert.Equal(@"C:\Elsewhere\Mixed", folder);
        Assert.Equal("", group);
    }

    [Fact]
    public void A_film_keeps_its_folder_and_passes_no_group()
    {
        var (folder, group) = SeriesFolder.For(@"C:\Videos", "", "Series");
        Assert.Equal(@"C:\Videos", folder);
        Assert.Equal("", group);
    }

    [Fact]
    public void A_row_with_no_folder_is_left_to_the_caller()
    {
        var (folder, group) = SeriesFolder.For("", "Show", "Show");
        Assert.Equal("", folder);
        Assert.Equal("Show", group);
    }

    [Fact]
    public void A_trailing_separator_changes_nothing()
    {
        var (folder, group) = SeriesFolder.For(@"C:\Videos\Show\", "Show", "Show");
        Assert.Equal(@"C:\Videos", folder);
        Assert.Equal("Show", group);
    }

    [Fact]
    public void A_sibling_that_merely_shares_the_letters_is_not_stripped()
    {
        var (folder, group) = SeriesFolder.For(@"C:\Videos\Show2", "Show", "Show");
        Assert.Equal(@"C:\Videos\Show2", folder);
        Assert.Equal("", group);
    }
}
