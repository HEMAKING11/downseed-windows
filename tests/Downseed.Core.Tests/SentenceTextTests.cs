using Downseed.Copy;
using Downseed.Engine;
using Xunit;

namespace Downseed.Core.Tests;

/// <summary>
/// One sentence per row: f(State, Code), read from one field.
///
/// The defects this pins are the ones measured on 2026-12-15: a row that said «ملغى» with «النت قطع، بنحاول تاني» under
/// it, a row that put the server's mark on the end of a sentence, and a row whose two halves came from two different
/// snapshots. A code that does not belong to the state cannot print, and the state's own sentence answers instead.
/// </summary>
public sealed class SentenceTextTests
{
    private static DownloadRowVm Row(DownloadState state, string code = "", long bytes = 0, string folder = "", int? retryIn = null) =>
        new(new DownloadRow
        {
            Id = "r1",
            Title = "film.mp4",
            Quality = "1080p",
            State = state,
            StatusKey = state switch
            {
                DownloadState.Queued => "queued",
                DownloadState.Running => "downloading",
                DownloadState.Verifying => "verifying",
                DownloadState.Paused => "paused",
                DownloadState.Retrying => "retrying",
                DownloadState.Done => "done",
                DownloadState.Canceled => "canceled",
                _ => "failed",
            },
            ReasonCode = code,
            ReasonArabic = code.Length > 0 ? "نص المحرك" : "",
            BytesDone = bytes,
            FolderName = folder,
            SizeKnown = true,
            TotalBytes = 1000,
        }, new Text(UiLanguage.Arabic));

    [Fact]
    public void A_row_with_a_countdown_draws_the_phrase_once_and_not_twice()
    {
        // The row is what a person reads, and the row is where the doubled word would have shown: the template said
        // «بنحاول تاني بعد {countdown}» and the value it was handed already began with «بعد». A test that only read the
        // templates would have passed on the catalogue and said nothing about the screen.
        var row = new DownloadRowVm(new DownloadRow
        {
            Id = "r9", Title = "film.mp4", Quality = "1080p", State = DownloadState.Failed,
            StatusKey = "failed", ReasonCode = "busy", ReasonArabic = "نص المحرك",
            NoteValues = new Dictionary<string, string> { ["countdown"] = "17" },
            SizeKnown = true, TotalBytes = 1000,
        }, new Text(UiLanguage.Arabic));

        Assert.Contains("بعد 17 ثانية", row.SentenceText);
        Assert.DoesNotContain("بعد بعد", row.SentenceText);
    }

    [Fact]
    public void A_cancelled_row_with_no_bytes_does_not_print_an_empty_size()
    {
        // A cancelled row is restored without its note, and one cancelled before its first byte read
        // «أُلغي. اللي نزل فضل على الجهاز (—).» after a restart.
        var row = Row(DownloadState.Canceled, bytes: 0);
        Assert.Equal("أُلغي، ولم ينزل شيء.", row.SentenceText);
        Assert.DoesNotContain("—", row.SentenceText);
    }

    [Fact]
    public void A_cancelled_row_says_it_was_cancelled_and_nothing_about_retrying()
    {
        // The exact defect: a cancelled row carried the retrying sentence of the moment it was cancelled.
        var row = Row(DownloadState.Canceled, code: "", bytes: 4096);
        Assert.Contains("أُلغي", row.SentenceText);
        Assert.DoesNotContain("بنحاول", row.SentenceText);
    }

    [Fact]
    public void A_finished_row_names_the_folder_it_is_in()
    {
        var row = Row(DownloadState.Done, folder: "Downseed");
        Assert.Equal("انتهى. الملف في Downseed.", row.SentenceText);
    }

    [Fact]
    public void A_finished_row_with_no_folder_or_a_long_one_says_only_that_it_finished()
    {
        Assert.Equal("انتهى.", Row(DownloadState.Done, folder: "").SentenceText);
        Assert.Equal("انتهى.", Row(DownloadState.Done, folder: new string('x', 40)).SentenceText);
    }

    [Theory]
    [InlineData(DownloadState.Queued, 0L, "ينتظر دوره في القائمة.")]
    // A running row with nothing on disk has not started downloading, and says so: «بيتحمّل.» beside an empty track was
    // the sentence for a row that had not begun.
    // The word itself moved with the catalogue pass of 2026-12-18: the row's state words are «مستني، بيبدأ، بيتصل،
    // بينزل...» now, so a running row with nothing on disk says «بيبدأ». What the case asserts has not changed.
    [InlineData(DownloadState.Running, 0L, "يبدأ")]
    [InlineData(DownloadState.Running, 4096L, "يُحمّل")]
    [InlineData(DownloadState.Verifying, 4096L, "يُحمّل، ويتأكد أن الملف سليم.")]
    [InlineData(DownloadState.Paused, 4096L, "أوقفته. سيكمل من مكانه.")]
    public void Each_state_says_its_own_sentence(DownloadState state, long bytes, string expected)
    {
        Assert.Equal(expected, Row(state, bytes: bytes).SentenceText);
    }

    [Fact]
    public void ASizeInsideAnArabicSentenceKeepsItsNumberInFrontOfItsUnit()
    {
        // Measured on the still of 87083b5: the sentence drew «الملف ناقص (MB 4.5)» and the space row drew «GB 1.0»,
        // because a number and a Latin unit inside an Arabic paragraph are two runs and the paragraph places the unit
        // first. The size column beside it read «4.5 MB» correctly, so the row and its sentence disagreed on screen.
        var text = new Text(UiLanguage.Arabic);
        var said = text.Say("sentence.canceled", ("size", Fmt.Size(4_718_592, UiLanguage.Arabic)));

        Assert.Contains("\u20664.5 MB\u2069", said);
        // The isolate is invisible: the sentence a person reads is unchanged.
        Assert.Contains("أُلغي. الملف ناقص (", said.Replace("\u2066", "").Replace("\u2069", ""));
        // English is left alone: its paragraph runs the other way and needs nothing.
        var english = new Text(UiLanguage.English).Say("sentence.canceled", ("size", Fmt.Size(4_718_592, UiLanguage.English)));
        // Ordinal, not xUnit's culture-aware Contains: a bidi control is ignorable to a culture compare, so
        // DoesNotContain would find it in every string.
        Assert.False(english.Contains('\u2066'));
    }

    [Fact]
    public void A_row_with_a_code_says_the_code_s_sentence_and_not_the_state_s()
    {
        var row = Row(DownloadState.Failed, code: "no_file");
        Assert.Contains("لا يوجد ملف", row.SentenceText);
        Assert.NotEqual("وقفنا.", row.SentenceText);
    }
}
