using Downseed.Core;
using Xunit;

namespace Downseed.Core.Tests;

public class FileIntakeTests
{
    [Theory]
    [InlineData("https://example.test/media/movie.mp4")]
    [InlineData("http://127.0.0.1:8080/file.mkv")]
    [InlineData("https://example.test/a/b/EPISODE.MP4?token=abc")]
    [InlineData("  https://example.test/x/y.webm  ")]
    public void AMediaLinkIsTakenAsAFile(string url)
        => Assert.True(FileIntake.IsDirectFile(url), url + " should be a file link");

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("/media/movie.mp4")]
    [InlineData("file:///C:/media/movie.mp4")]
    [InlineData("javascript:alert(1)")]
    [InlineData("https://example.test/series/season-1/")]
    [InlineData("https://example.test/watch.php?id=5")]
    [InlineData("https://example.test/page.html")]
    [InlineData("not a url")]
    public void EverythingElseIsNotTakenAsAFile(string url)
        => Assert.False(FileIntake.IsDirectFile(url), url + " must not take the file path");

    [Fact]
    public void TheRowsNameComesFromTheLinksOwnPath()
        => Assert.Equal("movie.mp4", FileIntake.TitleFor("https://example.test/media/movie.mp4?token=abc"));

    [Fact]
    public void ANameThatIsNotAFilesNameIsNotInvented()
        => Assert.Equal("", FileIntake.TitleFor("https://example.test/watch.php?id=5"));
}
