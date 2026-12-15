using Downseed.Core;
using Xunit;

namespace Downseed.Core.Tests;

/// <summary>
/// What the paste field has to accept, as a contract.
///
/// The rule lives in the window today - one <c>Uri.TryCreate(..., Absolute)</c> and an http/https scheme check - and
/// it is wrong in both directions: it refuses a bare host ("m.myseed.tv/movie/123", which is what a browser's
/// address bar shows) and a link a chat app wrapped in quotes, and it accepts one with a trailing comma from the
/// sentence it was copied out of, which then fetches an address that does not exist and reports the page as not
/// found. This test is the contract for the small normaliser that should replace that inline check; it is skipped
/// until the rule moves into Core, so the tree stays green and the contract is not forgotten.
///
/// When the normaliser lands (a static method that takes the raw field text and returns an address or null), delete
/// the Skip, point Accepted at it, and this becomes the test for the fix.
/// </summary>
public class LinkShapeTests
{
    /// <summary>The rule, wherever it lives. It moved into Core on 2026-12-15, and this is the contract it meets.</summary>
    private static bool AcceptedByTheWindowToday(string text) => LinkShape.Read(text) is not null;

    [Theory]
    [InlineData("https://m.myseed.tv/movie/123", true)]
    [InlineData("  https://m.myseed.tv/movie/123  ", true)]
    [InlineData("https://m.myseed.tv/movie/123\n", true)]
    [InlineData("m.myseed.tv/movie/123", true)]              // no scheme: what a browser's address bar shows
    [InlineData("www.myseed.tv/movie/123", true)]
    // A trailing comma is stripped, not refused: main's rule is that the field reads the link the person meant, and
    // the link he meant is the one before the comma. Accepting the comma fetched an address that does not exist;
    // refusing it would be the other wrong answer.
    [InlineData("https://m.myseed.tv/movie/123,", true)]
    [InlineData("\"https://m.myseed.tv/movie/123\"", true)]   // quoted by the chat app it was copied from
    [InlineData("<https://m.myseed.tv/movie/123>", true)]
    [InlineData("https://m.myseed.tv/مسلسل/123", true)]        // Arabic in the path
    [InlineData("https://", false)]
    [InlineData("   ", false)]
    public void A_link_is_read_whatever_shape_it_arrives_in(string text, bool shouldBeReadable)
    {
        Assert.Equal(shouldBeReadable, AcceptedByTheWindowToday(text));
    }
}
