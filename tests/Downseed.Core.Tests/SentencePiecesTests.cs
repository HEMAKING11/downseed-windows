using Downseed.Core;
using Xunit;

namespace Downseed.Core.Tests;

/// <summary>
/// The row's sentence, cut into the three runs direction B draws it from. The defect these pin down was on a frame:
/// «أُلغي. الملف ناقص (MB 4.5)» - the unit before the number, because the isolate the catalogue wraps a value in does not
/// survive this renderer. The value is its own element now, so these are the numbers a picture would otherwise have to
/// prove: what is before the value, what the value is, and what is after it.
/// </summary>
public class SentencePiecesTests
{
    [Fact]
    public void A_size_inside_a_sentence_is_its_own_run_with_its_brackets()
    {
        var (before, value, after) = DownloadRowVm.SplitAroundValue("أُلغي. الملف ناقص (4.5 MB) ولن يكمل وحده.");
        Assert.Equal("أُلغي. الملف ناقص ", before);
        Assert.Equal("(4.5 MB)", value);
        Assert.Equal(" ولن يكمل وحده.", after);
    }

    [Fact]
    public void The_isolate_the_catalogue_adds_is_dropped()
    {
        var (before, value, after) = DownloadRowVm.SplitAroundValue("أُلغي. الملف ناقص (\u20664.5 MB\u2069) ولن يكمل وحده.");
        Assert.Equal("أُلغي. الملف ناقص ", before);
        Assert.Equal("(4.5 MB)", value);
        Assert.Equal(" ولن يكمل وحده.", after);
    }

    [Fact]
    public void A_sentence_with_no_value_is_one_run()
    {
        var (before, value, after) = DownloadRowVm.SplitAroundValue("ينتظر دوره في القائمة.");
        Assert.Equal("ينتظر دوره في القائمة.", before);
        Assert.Equal("", value);
        Assert.Equal("", after);
    }

    [Fact]
    public void A_full_stop_after_the_value_belongs_to_the_sentence()
    {
        var (before, value, after) = DownloadRowVm.SplitAroundValue("لا تحميل خارج وقت الجدولة. يبدأ 22:00.");
        Assert.Equal("لا تحميل خارج وقت الجدولة. يبدأ ", before);
        Assert.Equal("22:00", value);
        Assert.Equal(".", after);
    }

    [Fact]
    public void A_value_that_opens_the_sentence_leaves_nothing_before_it()
    {
        var (before, value, after) = DownloadRowVm.SplitAroundValue("17 محاولة فشلت.");
        Assert.Equal("", before);
        Assert.Equal("17", value);
        Assert.Equal(" محاولة فشلت.", after);
    }

    [Fact]
    public void A_latin_run_of_words_and_numbers_stays_together()
    {
        var (_, value, _) = DownloadRowVm.SplitAroundValue("انتهى. الملف في D:\\Downseed\\Film 2026.mkv.");
        Assert.StartsWith("D:\\Downseed\\Film 2026.mkv", value);
    }
}
