using Downseed.Core;
using Xunit;

namespace Downseed.Core.Tests;

/// <summary>
/// The release tag is written by a person, so every shape it has taken is a test: a check that cannot read a tag
/// must say "no answer" rather than call the build old or new, and a two-digit part is compared as a number.
/// </summary>
public sealed class UpdateCheckTests
{
    [Theory]
    [InlineData("v0.3.1", 0, 3, 1)]
    [InlineData("0.3.1", 0, 3, 1)]
    [InlineData("V0.3.1", 0, 3, 1)]
    [InlineData("release-1.2.3", 1, 2, 3)]
    [InlineData("0.4", 0, 4, 0)]
    [InlineData("2", 2, 0, 0)]
    [InlineData(" v0.10.0 ", 0, 10, 0)]
    public void A_tag_names_its_version(string tag, int major, int minor, int build)
    {
        var parsed = UpdateCheck.Parse(tag);
        Assert.NotNull(parsed);
        Assert.Equal(new Version(major, minor, build), parsed);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData(null)]
    [InlineData("latest")]
    [InlineData("v")]
    public void A_tag_with_no_version_is_no_answer(string? tag) => Assert.Null(UpdateCheck.Parse(tag));

    [Fact]
    public void A_higher_release_is_newer()
        => Assert.True(UpdateCheck.IsNewer("v0.3.1", new Version(0, 3, 0)));

    [Fact]
    public void The_same_version_is_not_newer()
        => Assert.False(UpdateCheck.IsNewer("v0.3.0", new Version(0, 3, 0)));

    [Fact]
    public void An_older_release_is_not_newer()
        => Assert.False(UpdateCheck.IsNewer("v0.2.9", new Version(0, 3, 0)));

    [Fact]
    public void A_two_digit_part_is_a_number_not_a_letter()
        => Assert.True(UpdateCheck.IsNewer("v0.3.10", new Version(0, 3, 9)));

    [Fact]
    public void A_tag_that_names_no_version_is_not_a_newer_release()
        => Assert.False(UpdateCheck.IsNewer("nightly", new Version(0, 3, 0)));
}
