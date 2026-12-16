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
        Assert.True(Door.Allowed("https://m.myseed.tv/watch/12345"));

    [Fact]
    public void A_subdomain_of_the_site_is_allowed() =>
        Assert.True(Door.Allowed("https://cdn.myseed.tv/watch/12345"));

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
