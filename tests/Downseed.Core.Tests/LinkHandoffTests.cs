using Downseed.Core;
using Xunit;

namespace Downseed.Core.Tests;

public class LinkHandoffTests
{
    [Theory]
    [InlineData("https://example.test/a/b.mp4", "https://example.test/a/b.mp4")]
    [InlineData("--open \"https://example.test/x\"", "https://example.test/x")]
    [InlineData("C:\\Apps\\Downseed.exe https://example.test/y?t=1", "https://example.test/y?t=1")]
    public void TheFirstWebAddressIsTheLink(string commandLine, string expected)
        => Assert.Equal(expected, LinkHandoff.FirstLink(commandLine));

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("--shot C:\\temp\\a.png")]
    [InlineData("C:\\media\\movie.mp4")]
    [InlineData("file:///C:/Windows/System32/calc.exe")]
    [InlineData("javascript:alert(1)")]
    [InlineData("ms-settings:privacy")]
    [InlineData("https://user:secret@example.test/file.mp4")]
    [InlineData("https://user@example.test/file.mp4")]
    [InlineData("https:///no-host/file.mp4")]
    public void NothingElseIsALink(string commandLine)
        => Assert.Equal("", LinkHandoff.FirstLink(commandLine));

    [Theory]
    [InlineData("https://example.test/a b.mp4")]
    [InlineData("https://example.test/a\tb.mp4")]
    [InlineData("https://example.test/a\u0000b.mp4")]
    [InlineData("https://user:pass@example.test/a.mp4")]
    [InlineData("ftp://example.test/a.mp4")]
    public void AValueWithNoBusinessBeingOpenedIsNotAccepted(string value)
        => Assert.Equal("", LinkHandoff.Safe(value));

    [Fact]
    public void AnAbsurdlyLongAddressIsNotALink()
        => Assert.Equal("", LinkHandoff.Safe("https://example.test/" + new string('a', LinkHandoff.MaxLength)));

    [Theory]
    [InlineData("", "", "https://example.test/x", HandoffFill.Fill)]
    [InlineData("", "", "", HandoffFill.Ignore)]
    [InlineData("", "", "https://user:pass@example.test/x", HandoffFill.Ignore)]
    [InlineData("https://example.test/x", "", "https://example.test/x", HandoffFill.Ignore)]
    [InlineData("https://example.test/x", "https://example.test/x", "https://example.test/y", HandoffFill.Fill)]
    [InlineData("what i was typing", "", "https://example.test/y", HandoffFill.Ask)]
    [InlineData("what i was typing", "https://example.test/x", "https://example.test/y", HandoffFill.Ask)]
    public void AnArrivingLinkNeverOverwritesThePersonsOwnWordsWithoutAsking(
        string boxText, string lastHandoff, string arriving, HandoffFill expected)
        => Assert.Equal(expected, LinkHandoff.Decide(boxText, lastHandoff, arriving));
}
