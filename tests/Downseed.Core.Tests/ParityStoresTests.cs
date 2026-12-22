using Downseed.Copy;
using Downseed.Core;
using Downseed.Engine;

namespace Downseed.Core.Tests;

/// <summary>
/// The pieces the Windows rows and home still lack, as model code with no window in it: favourites, the person's own
/// trail of opened titles, which queued rows are held by the concurrency limit, and the four things a row paints that
/// the phone paints and the desktop does not.
/// </summary>
public class ParityStoresTests
{
    private static string Temp(string name)
    {
        var dir = Path.Combine(Path.GetTempPath(), "downseed-tests-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        return Path.Combine(dir, name);
    }

    // ---- favourites -----------------------------------------------------------------------------

    [Fact]
    public void A_missing_file_is_an_empty_list_and_the_first_mark_writes_one()
    {
        var path = Temp("favorites.json");
        var store = new Favorites(path);
        Assert.Equal(0, store.Count);
        Assert.True(store.Toggle("https://myseed.tv/film-a/"));
        Assert.True(File.Exists(path));
    }

    [Fact]
    public void A_mark_survives_the_next_launch()
    {
        var path = Temp("favorites.json");
        new Favorites(path).Toggle("https://myseed.tv/film-a/");
        var again = new Favorites(path);
        Assert.True(again.Has("https://myseed.tv/film-a/"));
        Assert.False(again.Has("https://myseed.tv/film-b/"));
    }

    [Fact]
    public void A_second_press_takes_the_mark_off()
    {
        var store = new Favorites(Temp("favorites.json"));
        Assert.True(store.Toggle("https://myseed.tv/film-a/"));
        Assert.False(store.Toggle("https://myseed.tv/film-a/"));
        Assert.False(store.Has("https://myseed.tv/film-a/"));
    }

    [Fact]
    public void The_same_title_written_two_ways_is_one_favourite()
    {
        var store = new Favorites(Temp("favorites.json"));
        store.Toggle("https://myseed.tv/film-a/");
        Assert.True(store.Has("https://myseed.tv/film-a"));
        Assert.True(store.Has("  https://myseed.tv/film-a/  "));
    }

    [Fact]
    public void A_blank_address_is_never_a_favourite()
    {
        var store = new Favorites(Temp("favorites.json"));
        Assert.False(store.Toggle(""));
        Assert.False(store.Toggle("   "));
        Assert.Equal(0, store.Count);
    }

    [Fact]
    public void A_mark_keeps_the_name_and_the_poster_it_was_made_with()
    {
        var path = Temp("favorites.json");
        var store = new Favorites(path);
        Assert.True(store.Toggle("https://myseed.tv/film-a/", "فيلم أ", "https://myseed.tv/a.jpg"));
        var again = new Favorites(path);
        var kept = Assert.Single(again.Items);
        Assert.Equal("فيلم أ", kept.Title);
        Assert.Equal("https://myseed.tv/a.jpg", kept.Poster);
        Assert.Equal("https://myseed.tv/film-a", kept.Url);
    }

    [Fact]
    public void A_file_written_before_the_marks_carried_names_is_still_read()
    {
        // The first file this app wrote was an array of addresses. An upgrade that emptied a person's list is worse
        // than an upgrade that has no names for it: the addresses are kept, and the next press fills a name in.
        var path = Temp("favorites.json");
        File.WriteAllText(path, "[" + (char)34 + "https://myseed.tv/film-a/" + (char)34 + "," + (char)34 + "https://myseed.tv/film-b" + (char)34 + "]");
        var store = new Favorites(path);
        Assert.Equal(2, store.Count);
        Assert.True(store.Has("https://myseed.tv/film-a/"));
        Assert.Equal("", Assert.Single(store.Items, e => e.Url == "https://myseed.tv/film-b").Title);
    }

    [Fact]
    public void A_mark_never_loses_the_name_a_card_gave_it()
    {
        var path = Temp("favorites.json");
        var store = new Favorites(path);
        store.Toggle("https://myseed.tv/film-a/", "فيلم أ", "https://myseed.tv/a.jpg");
        // Off and on again from a card: the card knows the name, so the mark carries it.
        store.Toggle("https://myseed.tv/film-a/");
        store.Toggle("https://myseed.tv/film-a/", "فيلم أ", "https://myseed.tv/a.jpg");
        var kept = Assert.Single(store.Items);
        Assert.Equal("فيلم أ", kept.Title);
        Assert.Equal("https://myseed.tv/a.jpg", kept.Poster);
        // Off and on from a screen that knows only the address: the name this session already learned stays. A press
        // that knows nothing is not allowed to erase what a card taught (main, 2026-12-21).
        store.Toggle("https://myseed.tv/film-a/");
        store.Toggle("https://myseed.tv/film-a/");
        Assert.True(store.Has("https://myseed.tv/film-a/"));
        Assert.Equal("فيلم أ", Assert.Single(store.Items).Title);
        Assert.Equal("https://myseed.tv/a.jpg", Assert.Single(store.Items).Poster);
    }

    [Fact]
    public void An_unreadable_file_is_an_empty_list_not_a_crash()
    {
        var path = Temp("favorites.json");
        File.WriteAllText(path, "{ this is not json");
        var store = new Favorites(path);
        Assert.Equal(0, store.Count);
        Assert.True(store.Toggle("https://myseed.tv/film-a/"));
    }

    [Fact]
    public void The_mark_says_it_changed()
    {
        var store = new Favorites(Temp("favorites.json"));
        var changes = 0;
        store.Changed += (_, _) => changes++;
        store.Toggle("https://myseed.tv/film-a/");
        store.Toggle("https://myseed.tv/film-a/");
        Assert.Equal(2, changes);
        // Clearing an empty list is not a change, so it says nothing.
        store.Clear();
        Assert.Equal(2, changes);
        store.Toggle("https://myseed.tv/film-a/");
        store.Clear();
        Assert.Equal(4, changes);
    }

    // ---- the person's own trail ------------------------------------------------------------------

    private static RecentEntry Entry(string url, string title = "t") => new(title, url, "1080p", "movie");

    [Fact]
    public void The_newest_title_is_first()
    {
        var trail = new Recents(Temp("recent.json"));
        trail.Add(Entry("https://myseed.tv/a/"));
        trail.Add(Entry("https://myseed.tv/b/"));
        Assert.Equal("https://myseed.tv/b/", trail.Items[0].Url);
        Assert.Equal("https://myseed.tv/a/", trail.Items[1].Url);
    }

    [Fact]
    public void Opening_the_same_title_again_moves_it_up_and_does_not_double_it()
    {
        var trail = new Recents(Temp("recent.json"));
        trail.Add(Entry("https://myseed.tv/a/"));
        trail.Add(Entry("https://myseed.tv/b/"));
        trail.Add(Entry("https://myseed.tv/a/"));
        Assert.Equal(2, trail.Count);
        Assert.Equal("https://myseed.tv/a/", trail.Items[0].Url);
    }

    [Fact]
    public void The_trail_keeps_ten_and_drops_the_oldest()
    {
        var trail = new Recents(Temp("recent.json"));
        for (var i = 0; i < 14; i++) trail.Add(Entry("https://myseed.tv/" + i + "/"));
        Assert.Equal(Recents.Limit, trail.Count);
        Assert.Equal("https://myseed.tv/13/", trail.Items[0].Url);
        Assert.DoesNotContain(trail.Items, i => i.Url == "https://myseed.tv/3/");
    }

    [Fact]
    public void The_trail_survives_the_next_launch_and_can_be_cleared()
    {
        var path = Temp("recent.json");
        new Recents(path).Add(Entry("https://myseed.tv/a/"));
        var again = new Recents(path);
        Assert.Single(again.Items);
        again.Clear();
        Assert.Empty(new Recents(path).Items);
    }

    [Fact]
    public void A_title_with_no_address_is_not_a_trail_entry()
    {
        var trail = new Recents(Temp("recent.json"));
        trail.Add(Entry(""));
        trail.Add(null!);
        Assert.Equal(0, trail.Count);
    }

    // ---- which rows are held ---------------------------------------------------------------------

    [Fact]
    public void With_no_slot_taken_the_first_rows_wait_for_their_turn_and_the_rest_are_held()
    {
        var held = QueueHeld.Of(new[]
        {
            ("a", DownloadState.Queued),
            ("b", DownloadState.Queued),
            ("c", DownloadState.Queued),
            ("d", DownloadState.Queued),
        }, filesAtOnce: 2);
        Assert.Equal(new[] { "c", "d" }, held.OrderBy(x => x));
    }

    [Fact]
    public void A_running_row_takes_a_slot_from_the_ones_that_would_have_waited()
    {
        var held = QueueHeld.Of(new[]
        {
            ("run", DownloadState.Running),
            ("a", DownloadState.Queued),
            ("b", DownloadState.Queued),
        }, filesAtOnce: 2);
        Assert.Equal(new[] { "b" }, held);
    }

    [Fact]
    public void Nothing_that_is_not_queued_is_ever_held()
    {
        var held = QueueHeld.Of(new[]
        {
            ("done", DownloadState.Done),
            ("failed", DownloadState.Failed),
            ("paused", DownloadState.Paused),
        }, filesAtOnce: 1);
        Assert.Empty(held);
    }

    [Fact]
    public void A_queue_within_the_limit_holds_nothing()
    {
        Assert.Empty(QueueHeld.Of(new[] { ("a", DownloadState.Queued), ("b", DownloadState.Queued) }, filesAtOnce: 2));
    }

    // ---- the four things a row paints ------------------------------------------------------------

    private static DownloadRowVm Vm(DownloadState state, string reasonCode = "", bool sizeKnown = true)
        => new(new DownloadRow
        {
            Id = "r1",
            Title = "A film",
            Quality = "1080p",
            State = state,
            SizeKnown = sizeKnown,
            ReasonCode = reasonCode,
            ReasonArabic = reasonCode.Length > 0 ? "سبب" : "",
        }, new Text(UiLanguage.Arabic));

    [Fact]
    public void A_finished_row_says_it_finished_and_offers_to_open()
    {
        var vm = Vm(DownloadState.Done);
        Assert.True(vm.ShowCompletionMark);
        Assert.True(vm.ShowOpen);
        Assert.Equal(new Text(UiLanguage.Arabic)["row.completed"], vm.CompletionText);
        Assert.Equal(new Text(UiLanguage.Arabic)["row.open"], vm.OpenText);
    }

    [Fact]
    public void A_finished_row_whose_file_is_gone_is_a_warning_and_offers_neither()
    {
        var vm = Vm(DownloadState.Done, reasonCode: "file_gone");
        Assert.False(vm.ShowCompletionMark);
        Assert.False(vm.ShowOpen);
    }

    [Fact]
    public void A_pending_row_learns_the_size_the_page_announced()
    {
        var row = new DownloadRow { Id = "pending-1", Title = "فيلم", Quality = "1080p", State = DownloadState.Queued, SizeKnown = false };
        var vm = new DownloadRowVm(row, new Text(UiLanguage.Arabic));
        // A row that does not know the size says so; the same row with the page's number says the number.
        Assert.DoesNotContain("MB", vm.SizeText);
        vm.SetKnownSize(1_234_567);
        Assert.Contains("MB", vm.SizeText);
        // A second answer does not move a number the row already has: the page is asked once per press.
        vm.SetKnownSize(9_999_999);
        Assert.DoesNotContain("9.5", vm.SizeText);
    }

    [Fact]
    public void A_row_that_is_still_moving_is_never_called_finished()
    {
        foreach (var state in new[] { DownloadState.Running, DownloadState.Queued, DownloadState.Paused, DownloadState.Failed })
        {
            var vm = Vm(state);
            Assert.False(vm.ShowCompletionMark);
            Assert.False(vm.ShowOpen);
        }
    }

    [Fact]
    public void A_held_row_says_why_it_is_waiting()
    {
        var vm = Vm(DownloadState.Queued);
        Assert.False(vm.HasHeldReason);
        // The limit is a count, and Arabic counts by the shape of the number: two is «ملفين», not «2 ملفات». The
        // assertion is on the word the sentence really uses, because a test that looks for the digit passes on a
        // sentence nobody can read.
        vm.SetHeld(true, 2);
        Assert.True(vm.HasHeldReason);
        Assert.Contains("ملفين", vm.HeldReason);
        Assert.DoesNotContain("2", vm.HeldReason);
        vm.SetHeld(true, 3);
        Assert.Contains("3", vm.HeldReason);
        // The row's own sentence is where a person reads it, and the name the tree reads carries the same words.
        Assert.Equal(vm.HeldReason, vm.SentenceText);
        Assert.Contains(vm.HeldReason, vm.RowAccessibleName);
        vm.SetHeld(false, 2);
        Assert.False(vm.HasHeldReason);
        Assert.NotEqual(vm.HeldReason, vm.SentenceText);
    }

    [Theory]
    [InlineData(DownloadState.Running, "running")]
    [InlineData(DownloadState.Retrying, "running")]
    [InlineData(DownloadState.Verifying, "running")]
    [InlineData(DownloadState.Paused, "paused")]
    [InlineData(DownloadState.Pausing, "paused")]
    [InlineData(DownloadState.Queued, "waiting")]
    [InlineData(DownloadState.Failed, "waiting")]
    public void The_bar_is_painted_by_state(DownloadState state, string tone)
        => Assert.Equal(tone, Vm(state).BarTone);
}
