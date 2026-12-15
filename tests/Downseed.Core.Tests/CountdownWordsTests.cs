using Downseed.Copy;
using Xunit;

namespace Downseed.Core.Tests;

/// <summary>
/// The wait a retrying row counts down, said the way Arabic says a number of seconds.
///
/// The copy catalogue and the engine each own a renderer for this, and they cannot call each other: Copy does not
/// reference Engine. Two renderers for one sentence is how a row and its screen reader end up saying different
/// things, so this holds them together - the catalogue's answer is compared to the engine's own, second by second,
/// and the zero case is pinned because it is the one the sentence cannot cover with a fixed «بعد».
/// </summary>
public sealed class CountdownWordsTests
{
    [Theory]
    [InlineData("0", "دلوقتي")]
    [InlineData("1", "بعد ثانية واحدة")]
    [InlineData("2", "بعد ثانيتين")]
    [InlineData("3", "بعد 3 ثوان")]
    [InlineData("10", "بعد 10 ثوان")]
    [InlineData("11", "بعد 11 ثانية")]
    [InlineData("90", "بعد 90 ثانية")]
    public void Arabic_says_a_wait_the_way_the_engine_says_it(string seconds, string expected)
    {
        Assert.Equal(expected, Fmt.Countdown(seconds, arabic: true));
    }

    [Theory]
    [InlineData("0", "now")]
    [InlineData("1", "in 1 second")]
    [InlineData("7", "in 7 seconds")]
    public void English_says_the_same_wait(string seconds, string expected)
    {
        Assert.Equal(expected, Fmt.Countdown(seconds, arabic: false));
    }

    [Fact]
    public void The_numbers_match_the_engine_second_by_second()
    {
        // The engine's own renderer, without the «بعد» this one carries: same words, same digits.
        for (var n = 1; n <= 30; n++)
        {
            var mine = Fmt.Countdown(n.ToString(System.Globalization.CultureInfo.InvariantCulture), arabic: true);
            Assert.Equal("بعد " + Downseed.Engine.Arabic.Seconds(n), mine);
        }
    }

    [Fact]
    public void A_value_that_is_not_a_number_says_nothing()
    {
        // Not the raw value: a sentence that cannot say the wait says only what it knows.
        Assert.Equal("", Fmt.Countdown("", arabic: true));
        Assert.Equal("", Fmt.Countdown("soon", arabic: true));
        Assert.Equal("", Fmt.Countdown("-4", arabic: true));
        Assert.Equal("", Fmt.Countdown("soon", arabic: false));
    }

    [Theory]
    [InlineData("0")]
    [InlineData("1")]
    [InlineData("2")]
    [InlineData("3")]
    [InlineData("10")]
    [InlineData("11")]
    [InlineData("90")]
    [InlineData("")]
    [InlineData("soon")]
    public void The_sentence_reads_whole_with_every_value(string value)
    {
        // The shape the row actually uses: the value carries its own «بعد», so the sentence is the same for every
        // wait - and with no wait at all it must lose the space that was in front of the placeholder.
        var sentence = "بنحاول تاني {countdown}.";
        var said = Fmt.Countdown(value, arabic: true);
        var filled = said.Length == 0 ? "بنحاول تاني." : sentence.Replace("{countdown}", said);
        Assert.DoesNotContain("  ", filled);
        Assert.DoesNotContain(" .", filled);
        Assert.DoesNotContain("{", filled);
        Assert.StartsWith("بنحاول تاني", filled);
    }
}
