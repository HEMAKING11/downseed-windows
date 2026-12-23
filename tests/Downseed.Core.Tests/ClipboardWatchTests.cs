using Downseed.Core;
using Xunit;

namespace Downseed.Core.Tests;

/// <summary>
/// The clipboard rule with no window and no clipboard: what the watcher may start by itself, and the three things it
/// must not do - offer a paragraph, offer a page from a site the app cannot read, offer the same link twice.
/// </summary>
public sealed class ClipboardWatchTests
{
    private const string Site = "https://arabseed.com/main";

    [Fact]
    public void A_page_from_the_site_is_offered() => Assert.Equal(Site, ClipboardWatch.Decide(Site, null, watching: true));

    [Fact]
    public void A_direct_file_address_is_offered() =>
        Assert.Equal("https://cdn.example.test/film.mp4", ClipboardWatch.Decide("https://cdn.example.test/film.mp4", null, watching: true));

    [Fact]
    public void A_page_from_another_site_is_not_offered() =>
        Assert.Null(ClipboardWatch.Decide("https://example.test/watch/1", null, watching: true));

    [Fact]
    public void A_paragraph_or_a_list_is_not_offered()
    {
        Assert.Null(ClipboardWatch.Decide("شوف الفيلم ده\n" + Site, null, watching: true));
        Assert.Null(ClipboardWatch.Decide("the film is at " + Site, null, watching: true));
        Assert.Null(ClipboardWatch.Decide("", null, watching: true));
        Assert.Null(ClipboardWatch.Decide(null, null, watching: true));
    }

    [Fact]
    public void Nothing_is_offered_when_the_watch_is_off() =>
        Assert.Null(ClipboardWatch.Decide(Site, null, watching: false));

    [Fact]
    public void The_same_link_is_not_offered_twice()
    {
        Assert.Null(ClipboardWatch.Decide(Site, Site, watching: true));
        Assert.Equal(Site, ClipboardWatch.Decide(Site, "https://arabseed.com/other", watching: true));
    }

    [Fact]
    public void A_link_the_queue_already_holds_is_not_offered() =>
        Assert.Null(ClipboardWatch.Decide(Site, null, watching: true, known: new[] { Site, "https://cdn.example.test/x.mp4" }));
}
