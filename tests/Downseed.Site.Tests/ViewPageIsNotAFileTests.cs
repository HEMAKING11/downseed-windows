using Downseed.Site;
using Xunit;

namespace Downseed.Site.Tests;

/// <summary>
/// A file host's view page ends in the file's own name, so an extension test alone calls it a file. Nitroflare's
/// /view/ABC/Jinx.2026.1080p.mkv passed that test and the engine would have downloaded the page's HTML and called
/// it a film. A view page is never a file.
/// </summary>
public class ViewPageIsNotAFileTests
{
    [Theory]
    [InlineData("https://nitroflare.com/view/1A2B3C4D5E6F/Jinx.2026.1080p.WEB-DL.mkv")]
    [InlineData("https://rapidgator.net/file/abc123/Clayface.2026.720p.mp4")]
    [InlineData("https://usersdrive.com/view/xyz/video.mp4")]
    public void AViewPageIsNeverAFile(string url)
        => Assert.False(Gateway.IsFileAddress(url));

    [Theory]
    [InlineData("https://cdnnc01.cdn.makeup/files/film-1080.mp4")]
    [InlineData("https://d.arabseed.top/dl/movie.mkv")]
    [InlineData("http://127.0.0.1:8099/files/film-1080.mp4")]
    public void ADirectLinkIsAFile(string url)
        => Assert.True(Gateway.IsFileAddress(url));
}
