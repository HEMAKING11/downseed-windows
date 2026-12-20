using Downseed.Core;
using Xunit;

namespace Downseed.Core.Tests;

/// <summary>
/// The door: a page from a site the app does not read is refused with one sentence and nothing created for it; a file
/// address from anywhere still gets through, because the engine fetches it directly.
/// </summary>
public class DoorTests
{
    [Fact]
    public void A_page_from_the_site_is_allowed() =>
        Assert.True(Door.Allowed("https://arabseed.com/main"));

    [Fact]
    public void A_subdomain_of_the_site_is_allowed() =>
        Assert.True(Door.Allowed("https://cdn.arabseed.com/watch/12345"));

    [Fact]
    public void A_page_from_the_old_mirror_is_turned_into_the_site()
    {
        // Main's decision 2026-12-20: the mirror is written in the site's own rows and text, so a pasted address from
        // it is normalised rather than refused. The path is kept; the host is the one the app reads.
        Assert.Equal("https://arabseed.com/main/", Door.Normalize("https://m.myseed.tv/main/"));
        Assert.Equal("https://arabseed.com/watch/12345", Door.Normalize("https://myseed.tv/watch/12345"));
        Assert.Equal("https://arabseed.com/watch/1", Door.Normalize("https://cdn.myseed.tv/watch/1"));
        Assert.True(Door.Allowed(Door.Normalize("https://m.myseed.tv/watch/12345")));
        // The feed's own cards: every card on arabseed.com/main links to myseed.sbs, so a press on a real card was
        // refused at the door and made no row at all until this host was known (the window's walk, 2026-12-20).
        Assert.Equal("https://arabseed.com/مسلسل-ورود-وذنوب-الموسم-الثاني-الحلقة-14/",
            Door.Normalize("https://myseed.sbs/مسلسل-ورود-وذنوب-الموسم-الثاني-الحلقة-14/"));
        Assert.True(Door.Allowed(Door.Normalize("https://myseed.sbs/watch/12345")));
        Assert.True(Door.Allowed(Door.Normalize("https://www.myseed.sbs/watch/12345")));
    }

    [Fact]
    public void An_address_from_anywhere_else_is_left_alone() =>
        Assert.Equal("https://example.com/watch/1", Door.Normalize("https://example.com/watch/1"));

    [Fact]
    public void A_page_from_another_site_is_refused() =>
        Assert.False(Door.Allowed("https://example.com/watch/12345"));

    [Fact]
    public void A_file_address_from_another_site_is_allowed() =>
        Assert.True(Door.Allowed("https://files.example.com/movie.mp4"));

    [Fact]
    public void An_empty_address_is_refused() => Assert.False(Door.Allowed(""));

    [Fact]
    public void The_refusal_has_one_sentence_of_its_own() =>
        Assert.Equal("link.unsupported", Door.Refused);
}
