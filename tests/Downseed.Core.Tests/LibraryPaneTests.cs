using Downseed.Copy;
using Downseed.Core;
using Downseed.Engine;

namespace Downseed.Core.Tests;

/// <summary>
/// The library model: newest first, filterable, and honest about a record whose file has gone. No window, no
/// engine: the files and the disk check are handed in.
/// </summary>
public class LibraryPaneTests
{
    private static readonly DateTimeOffset Base = new(2026, 12, 1, 12, 0, 0, TimeSpan.Zero);

    private static CompletedFile File(string title, string quality, long size, int daysAgo,
        string group = "", int season = 0, int episode = 0, string label = "")
        => new()
        {
            Path = @"C:\Downloads\Downseed\" + title + ".mp4",
            Title = title,
            Quality = quality,
            Size = size,
            CompletedAt = Base.AddDays(-daysAgo),
            GroupKey = group,
            Season = season,
            Episode = episode,
            EpisodeLabel = label,
        };

    private static LibraryPane Pane(params CompletedFile[] files)
    {
        var pane = new LibraryPane(new Text(UiLanguage.Arabic));
        pane.SetFiles(files, _ => true);
        return pane;
    }

    [Fact]
    public void Newest_comes_first()
    {
        var pane = Pane(File("old", "720p", 100, 5), File("new", "1080p", 200, 1), File("middle", "480p", 50, 3));
        Assert.Equal(new[] { "new", "middle", "old" }, pane.Rows.Select(r => r.Title));
    }

    [Fact]
    public void A_series_episode_reads_as_its_series_and_label()
    {
        var pane = Pane(File("ep", "720p", 100, 1, group: "الهيبة", season: 4, episode: 7, label: "S04E07"));
        Assert.Equal("الهيبة · S04E07", pane.Rows[0].Title);
    }

    [Fact]
    public void A_file_without_a_title_falls_back_to_its_name()
    {
        var pane = Pane(new CompletedFile { Path = @"C:\x\fixture.bin", CompletedAt = Base });
        Assert.Equal("fixture.bin", pane.Rows[0].Title);
    }

    [Fact]
    public void The_detail_carries_quality_size_and_date()
    {
        var pane = Pane(File("film", "1080p", 1024L * 1024 * 300, 1));
        var detail = pane.Rows[0].Detail;
        Assert.Contains("1080p", detail);
        Assert.Contains("2026-11-30", detail);
        Assert.Contains("ميجا", detail);
    }

    [Fact]
    public void A_missing_file_stays_in_the_list_and_says_so()
    {
        var pane = new LibraryPane(new Text(UiLanguage.Arabic));
        var gone = File("gone", "720p", 100, 1);
        pane.SetFiles(new[] { gone, File("here", "720p", 100, 2) }, path => path != gone.Path);

        Assert.Equal(2, pane.Rows.Count);
        Assert.False(pane.Rows.Single(r => r.Title == "gone").OnDisk);
        Assert.True(pane.Rows.Single(r => r.Title == "here").OnDisk);
        Assert.Equal(1, pane.MissingCount);
        Assert.Contains("مش موجود", pane.Rows.Single(r => r.Title == "gone").Detail);
    }

    [Fact]
    public void A_disk_check_that_throws_counts_as_missing()
    {
        var pane = new LibraryPane(new Text(UiLanguage.Arabic));
        pane.SetFiles(new[] { File("x", "720p", 1, 1) }, _ => throw new IOException("no drive"));
        Assert.False(pane.Rows[0].OnDisk);
    }

    [Fact]
    public void The_filter_matches_the_title_the_series_the_quality_and_the_file_name()
    {
        var pane = Pane(
            File("الحلقة", "720p", 100, 1, group: "الهيبة", label: "S04E07"),
            File("Clayface", "1080p", 200, 2),
            File("other", "480p", 50, 3));

        pane.SetFilter("هيبة");
        Assert.Single(pane.Rows);

        pane.SetFilter("1080");
        Assert.Single(pane.Rows);

        pane.SetFilter("clay");
        Assert.Single(pane.Rows);

        pane.SetFilter("S04E07");
        Assert.Single(pane.Rows);
    }

    [Fact]
    public void The_filter_ignores_case_and_spaces()
    {
        var pane = Pane(File("Clayface", "1080p", 200, 1));
        pane.SetFilter("  CLAY  ");
        Assert.Single(pane.Rows);
    }

    [Fact]
    public void A_filter_that_matches_nothing_says_so_with_its_own_sentence()
    {
        var pane = Pane(File("Clayface", "1080p", 200, 1));
        pane.SetFilter("zzz");
        Assert.True(pane.IsEmpty);
        Assert.Equal(new Text(UiLanguage.Arabic)["library.emptyFilter"], pane.EmptyText);
    }

    [Fact]
    public void An_empty_library_has_its_own_sentence()
    {
        var pane = Pane();
        Assert.True(pane.IsEmpty);
        Assert.Equal(new Text(UiLanguage.Arabic)["library.empty"], pane.EmptyText);
    }

    [Fact]
    public void The_header_counts_what_is_shown_not_what_is_stored()
    {
        var pane = Pane(File("a", "720p", 1, 1), File("b", "720p", 1, 2));
        Assert.Contains("2", pane.HeaderText);
        pane.SetFilter("a");
        Assert.Contains("1", pane.HeaderText);
    }

    [Fact]
    public void Changing_the_language_changes_the_sentences_and_the_size_unit()
    {
        var pane = Pane(File("film", "1080p", 1024L * 1024 * 300, 1));
        pane.SetText(new Text(UiLanguage.English));
        Assert.Contains("MB", pane.Rows[0].Detail);
        pane.SetFilter("zzz");
        Assert.Equal(new Text(UiLanguage.English)["library.emptyFilter"], pane.EmptyText);
    }

    [Fact]
    public void The_same_filter_twice_does_not_rebuild()
    {
        var pane = Pane(File("a", "720p", 1, 1));
        var changes = 0;
        pane.Changed += (_, _) => changes++;
        pane.SetFilter("a");
        pane.SetFilter("a");
        Assert.Equal(1, changes);
    }

    [Fact]
    public void A_refresh_reports_itself()
    {
        var pane = Pane(File("a", "720p", 1, 1));
        var changes = 0;
        pane.Changed += (_, _) => changes++;
        pane.SetFiles(new[] { File("b", "720p", 1, 1) }, _ => true);
        Assert.Equal(1, changes);
    }
}
