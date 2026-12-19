using Downseed.Copy;
using Xunit;

namespace Downseed.Core.Tests;

/// <summary>
/// A card title with Arabic and Latin in it, made one piece.
///
/// Measured on the series screen's frame of 2026-12-19: the site writes «مسلسل Sheriff Country الموسم الثاني مترجم» and
/// the card drew «Sheriff مسلسل Country» - the Latin run split around the Arabic word. An isolate around the Latin run
/// is what stops it, and it must leave everything that already read correctly exactly as it was.
/// </summary>
public class TitleBidiTests
{
    [Fact]
    public void ALatin_run_inside_an_arabic_title_becomes_one_isolated_piece()
    {
        var text = Text.IsolateLatinRuns("مسلسل Sheriff Country الموسم الثاني مترجم");
        Assert.Equal("مسلسل \u2066Sheriff Country\u2069 الموسم الثاني مترجم", text);
    }

    [Fact]
    public void An_arabic_title_with_no_latin_is_untouched()
    {
        const string plain = "مسلسل سكرة الحب";
        Assert.Equal(plain, Text.IsolateLatinRuns(plain));
    }

    [Fact]
    public void ALatin_title_is_untouched()
    {
        // DirectionOf already lays a Latin title out left-to-right, so there is nothing to re-order and nothing to add:
        // an isolate here would only put characters into the accessibility tree that a reader has to hear.
        const string latin = "The Institute";
        Assert.Equal(latin, Text.IsolateLatinRuns(latin));
    }

    [Fact]
    public void Digits_and_a_year_inside_an_arabic_title_are_one_piece_too()
    {
        Assert.Equal("مسلسل \u2066NCIS 24\u2069 الموسم الثالث", Text.IsolateLatinRuns("مسلسل NCIS 24 الموسم الثالث"));
    }
}
