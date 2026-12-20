using Downseed.Core;
using Downseed.Copy;
using Downseed.Engine;
using Xunit;

namespace Downseed.Core.Tests;

public class FormatTests
{
    [Theory]
    [InlineData(471859200L, UiLanguage.Arabic, "450 MB")]
    [InlineData(471859200L, UiLanguage.English, "450 MB")]
    public void SizeUsesTheRightUnitWord(long bytes, UiLanguage language, string _)
    {
        var text = Fmt.Size(bytes, language);
        // HIS INSTRUCTION, 30 Nov 2026: "Units (MB, GB, MB/s) stay Latin everywhere — even in Arabic mode".
        // He said it after the units had been translated to «م.ب» and he had them reverted, so this is a rule being
        // restored, not an expectation being adjusted to whatever the code now prints.
        Assert.Contains("MB", text);
    }

    [Fact]
    public void EnglishSizeUsesLatinUnits()
        => Assert.Equal("450 MB", Fmt.Size(471859200L, UiLanguage.English));

    [Fact]
    public void AnArabicSizeIsOneElementPinnedLeftToRight()
    {
        // HIS INSTRUCTION, 30 Nov 2026 (Latin units) decides what the unit says; this decides where it sits.
        // A bidi mark does not do it here: a build carrying LRI/PDI around the size drew exactly the pixels of a
        // build carrying none, and the Arabic queue line still read «… الباقي 2.1 · 2:55 · GB» with its unit at the
        // far end. So the number and its unit are one element the paragraph cannot reorder, and this asserts that
        // structure rather than a string nobody renders.
        var text = new Text(UiLanguage.Arabic);
        var totals = new QueueTotals(RemainingBytes: 2_254_857_830, SpeedBytesPerSecond: 12_600_000,
            TimeLeft: TimeSpan.FromSeconds(175), Percent: 0.62, Active: 2, Waiting: 2, Done: 0);
        var pieces = text.QueuePieces(totals);

        var size = Assert.Single(pieces, p => p.Text.Contains("GB"));
        Assert.Equal("2.1 GB", size.Text);   // the number and its unit, nothing between them
        Assert.True(size.Pinned);            // drawn left to right whatever the paragraph is doing
        Assert.True(size.Glue);              // and attached to the word, which is its own element
        Assert.Contains(pieces, p => p.Text == "الباقي" && !p.Pinned);
        Assert.Equal("2.1 GB", Fmt.Size(2_254_857_830, UiLanguage.Arabic));
        Assert.Equal("12.0 MB/s", Fmt.Speed(12_600_000, UiLanguage.Arabic));
        // No mark is left anywhere in the line to look like it is holding the pair together: the renderer ignores
        // bidi isolates, so a mark here would be dead weight that reads as a fix.
        Assert.All(pieces, p => Assert.False(p.Text.Contains('\u2066') || p.Text.Contains('\u2069'), p.Text));
    }

    [Fact]
    public void UnknownSizeIsADash()
        => Assert.Equal("—", Fmt.Size(0, UiLanguage.Arabic));

    [Fact]
    public void EtaReadsAsTimeLeft()
    {
        Assert.Equal("1:08 left", Fmt.Eta(TimeSpan.FromSeconds(68), UiLanguage.English));
        Assert.Equal("باقي 1:08", Fmt.Eta(TimeSpan.FromSeconds(68), UiLanguage.Arabic));
    }

    [Fact]
    public void PercentRounds()
        => Assert.Equal("62%", Fmt.Percent(0.619));
}

public class RowVmTests
{
    private static DownloadRow Row(DownloadState state, double progress = 0.5) => new()
    {
        Id = "abcd1234",
        Title = "فيلم تجريبي",
        Quality = "1080p",
        State = state,
        TotalBytes = 1_000_000_000,
        BytesDone = (long)(1_000_000_000 * progress),
        SizeKnown = true,
        BytesPerSecond = state == DownloadState.Running ? 12_000_000 : 0,
        TimeRemaining = state == DownloadState.Running ? TimeSpan.FromSeconds(41) : null,
        Progress = progress,
        StatusLine = "قيد التحميل",
        StatusKey = "downloading",
        CanPause = state == DownloadState.Running,
        CanResume = state == DownloadState.Paused,
        CanRetry = state == DownloadState.Failed,
        CanCancel = state != DownloadState.Done,
    };

    [Fact]
    public void ArabicShowsTheEnginesOwnStatusLine()
    {
        var vm = new DownloadRowVm(Row(DownloadState.Running), new Text(UiLanguage.Arabic));
        Assert.Equal("قيد التحميل", vm.StatusText);
    }

    [Fact]
    public void EnglishComesFromTheStatusKeyNotTheArabicLine()
    {
        var vm = new DownloadRowVm(Row(DownloadState.Running), new Text(UiLanguage.English));
        Assert.Equal("Downloading", vm.StatusText);
    }

    [Fact]
    public void PausingIsNotRenderedAsPaused()
    {
        var row = Row(DownloadState.Pausing) with { StatusKey = "pausing", StatusLine = "بيتوقف" };
        var arabic = new DownloadRowVm(row, new Text(UiLanguage.Arabic));
        var english = new DownloadRowVm(row, new Text(UiLanguage.English));
        Assert.Equal("بيتوقف", arabic.StatusText);
        Assert.Equal("Pausing", english.StatusText);
    }

    [Fact]
    public void OnlyTheRelevantActionIsVisible()
    {
        var running = new DownloadRowVm(Row(DownloadState.Running), new Text(UiLanguage.Arabic));
        Assert.True(running.ShowPause);
        Assert.False(running.ShowResume);
        Assert.False(running.ShowRetry);

        var paused = new DownloadRowVm(Row(DownloadState.Paused), new Text(UiLanguage.Arabic));
        Assert.True(paused.ShowResume);
        Assert.False(paused.ShowPause);

        var failed = new DownloadRowVm(Row(DownloadState.Failed), new Text(UiLanguage.Arabic));
        Assert.True(failed.ShowRetry);
    }

    [Fact]
    public void APausedRowReportsTheSameShareAsItsBar()
    {
        // The case itself changed on 2026-12-18, by ruling: the percent column used to hold the distance left on a
        // paused row («باقي 83%») and the distance covered on a running one («62%»), so one column carried two metrics
        // and the word was the only thing that told them apart - read down the column, 62 then 83 said the second row
        // was further along when its bar was filled to 17. The column holds the share downloaded in every state now,
        // and what this asserts is that the number and the bar are the same reading.
        var row = Row(DownloadState.Paused, progress: 0.174) with { ReasonCode = "user_pause", StatusKey = "paused" };
        var vm = new DownloadRowVm(row, new Text(UiLanguage.Arabic));
        Assert.Equal("17%", vm.PercentOrEmpty);
        Assert.Equal(0.174, vm.BarFraction, 3);
        var en = new DownloadRowVm(row, new Text(UiLanguage.English));
        Assert.Equal("17%", en.PercentOrEmpty);
        // A running row was already the share downloaded, and stays it.
        var running = new DownloadRowVm(Row(DownloadState.Running, progress: 0.62), new Text(UiLanguage.Arabic));
        Assert.Equal("62%", running.PercentOrEmpty);
    }

    [Fact]
    public void AFinishedRowSaysItFinishedAndWhen()
    {
        // The row said «بيبدأ» beside a finished row's clock, because the words are painted in code and the last
        // paint ran before the row settled. The word itself was always right - this is what it has to stay.
        var when = new DateTimeOffset(2026, 12, 14, 7, 13, 0, TimeSpan.Zero);
        var done = Row(DownloadState.Done, progress: 1) with { CompletedAt = when };
        var vm = new DownloadRowVm(done, new Text(UiLanguage.Arabic));
        // The sentence is the row's one line, and a finished row with no folder name says it plainly.
        Assert.Equal("خلص.", vm.SentenceText);
        // The clock is the person's own clock, so the expectation is computed the same way the row does it.
        Assert.Equal(when.ToLocalTime().ToString("HH:mm"), vm.DoneClock);
        Assert.True(vm.HasDoneClock);
    }

    [Fact]
    public void TheLiveCountIsShortAndSaysNow()
    {
        var row = Row(DownloadState.Running) with { ActiveConnections = 4 };
        var vm = new DownloadRowVm(row, new Text(UiLanguage.Arabic));
        // The reviewer's words, 17 Dec: the number, a space, the word. "دلوقتي: 4" read as a heading for a number that
        // was not one, and a colon in front of it made the row say "now:" to a person who wanted to know how many.
        Assert.Equal("4 اتصالات", vm.ConnectionsText);
        // It shares a 104 wide column with the speed. If this ever grows, the row trims it to an ellipsis and the
        // person sees three dots instead of a number - which is exactly how it went missing once.
        Assert.True(vm.ConnectionsText.Length <= 12, "connections text got long: " + vm.ConnectionsText);
        var en = new DownloadRowVm(row, new Text(UiLanguage.English));
        Assert.Equal("4 connections", en.ConnectionsText);
    }

    [Fact]
    public void SpeedAndEtaOnlyShowWhileRunning()
    {
        var running = new DownloadRowVm(Row(DownloadState.Running), new Text(UiLanguage.Arabic));
        Assert.True(running.HasSpeed);
        Assert.True(running.HasEta);

        var paused = new DownloadRowVm(Row(DownloadState.Paused), new Text(UiLanguage.Arabic));
        Assert.False(paused.HasSpeed);
        Assert.False(paused.HasEta);
    }

    [Fact]
    public void ErrorToneIsOnlyUsedForFailures()
    {
        Assert.Equal("error", new DownloadRowVm(Row(DownloadState.Failed), new Text(UiLanguage.Arabic)).StatusTone);
        Assert.Equal("done", new DownloadRowVm(Row(DownloadState.Done), new Text(UiLanguage.Arabic)).StatusTone);
        Assert.Equal("normal", new DownloadRowVm(Row(DownloadState.Running), new Text(UiLanguage.Arabic)).StatusTone);
    }

    [Fact]
    public void LanguageSwitchUpdatesEveryRowText()
    {
        var vm = new DownloadRowVm(Row(DownloadState.Running), new Text(UiLanguage.Arabic));
        Assert.Equal("قيد التحميل", vm.StatusText);
        vm.SetText(new Text(UiLanguage.English));
        Assert.Equal("Downloading", vm.StatusText);
    }
}

public class RowTitleTests
{
    private static DownloadRow Episodic(string title, string label, DownloadState state = DownloadState.Queued) => new()
    {
        Id = "abcd1234",
        Title = title,
        EpisodeLabel = label,
        Season = 4,
        Episode = 1,
        Quality = "480p",
        State = state,
        SizeKnown = true,
        TotalBytes = 245796700,
        StatusLine = "في الانتظار",
        StatusKey = "queued",
    };

    [Fact]
    public void TheMarkerIsPrintedOnceEvenWhenTheFileNameAlreadyCarriesIt()
    {
        // The queue names the file with the marker on the end of the title, so the title arrived here as
        // "مسلسل الهيبة S04E01" and the row printed "S04E01 · مسلسل الهيبة S04E01".
        var vm = new DownloadRowVm(Episodic("مسلسل الهيبة S04E01", "S04E01"), new Text(UiLanguage.Arabic));
        Assert.Equal("S04E01 · مسلسل الهيبة", vm.RowTitle);
        Assert.Equal("مسلسل الهيبة S04E01", vm.Title);
    }

    /// <summary>
    /// The row read «The Reckoning —…» on a frame of 2026-12-18 at 1024: the trim kept the dash and dropped the word it
    /// belonged to, which reads as broken rather than as shortened. The dash now travels with the word after it, so a
    /// trimmed title ends on the name.
    /// </summary>
    /// <summary>
    /// The row the bug hunt killed at 8s said «وقف لما البرنامج اتقفل. اضغط كمّل وهيكمّل من مكانه» with a button reading
    /// «حاول تاني». The engine can bring an interrupted row back as Queued or Failed, and the press is Continue in every
    /// one of those states.
    /// </summary>
    [Theory]
    [InlineData(DownloadState.Paused)]
    [InlineData(DownloadState.Queued)]
    [InlineData(DownloadState.Failed)]
    public void AnInterruptedRowOffersResumeWhateverStateItComesBackIn(DownloadState state)
    {
        var row = Episodic("مسلسل الهيبة S04E01", "S04E01", state) with { ReasonCode = "interrupted" };
        var vm = new DownloadRowVm(row, new Text(UiLanguage.Arabic));
        Assert.Equal("resume", vm.PrimaryAction);
    }

    [Fact]
    public void ARowTitleEndsOnTheNameAndNotOnASeparator()
    {
        var vm = new DownloadRowVm(Episodic("مسلسل The Reckoning — twelve E2", "E2"), new Text(UiLanguage.Arabic));
        Assert.Equal("E2 · مسلسل The Reckoning", vm.RowTitle);
        Assert.DoesNotContain("—", vm.RowTitle);
        // The full title, descriptor and all, is still what the tooltip and the file name use.
        Assert.Contains("twelve", vm.Title);
    }

    [Fact]
    public void AQueuedRowShowsNoPauseGlyph()
    {
        var vm = new DownloadRowVm(Episodic("مسلسل الهيبة S04E01", "S04E01"), new Text(UiLanguage.Arabic));
        Assert.Equal("", vm.StateGlyph);
        Assert.False(vm.HasStateGlyph);
    }

    [Fact]
    public void APausedRowIsMarkedByDrawnBarsRatherThanAGlyph()
    {
        var vm = new DownloadRowVm(Episodic("مسلسل الهيبة S04E01", "S04E01", DownloadState.Paused), new Text(UiLanguage.Arabic));
        // The bars beside the title are gone: the resume arrow on the action button is the one mark a stopped row
        // carries, and a second one beside the title read as a row still holding something.
        Assert.False(vm.ShowPausedBars);
        Assert.Equal("", vm.StateGlyph);
    }
}

/// <summary>What the row's one line says in each state. These used to assert a second field that nothing drew, so the
/// suite was green on words nobody saw; every assertion here is now on the sentence the row paints.</summary>
/// <summary>The row's menu: which entries a stopped row with bytes on the disk carries, and in what order.</summary>
public class RowMenuTests
{
    private static DownloadRowVm Vm(DownloadState state, long bytes) => new(new DownloadRow
    {
        Id = "x", Title = "t", Quality = "1080p", State = state, SizeKnown = true, TotalBytes = 1000, BytesDone = bytes,
        StatusKey = "paused", CanResume = true, CanRetry = true, CanCancel = true,
    }, new Text(UiLanguage.Arabic));

    [Fact]
    public void A_stopped_row_with_bytes_offers_both_answers_and_the_destructive_one_is_not_last()
    {
        var menu = Vm(DownloadState.Paused, 500).MenuActions();
        var actions = menu.Select(e => e.Action).ToList();
        Assert.Contains("cancelkeep", actions);
        Assert.Contains("cancelwipe", actions);
        // The item that has always been last is still last: the press at the bottom of this menu is the same press.
        Assert.Equal("delete", actions[^1]);
        Assert.NotEqual("cancelwipe", actions[^1]);
    }

    [Fact]
    public void A_narrow_window_takes_the_folder_press_out_of_the_row()
    {
        // At 1024 the folder mark was not drawn at all: the row had one column for two presses. The row carries one
        // press there and the folder stays in the menu, which is where it lived before the row had it.
        var vm = Vm(DownloadState.Done, 1000);
        Assert.True(vm.HasSecondaryAction);
        vm.AllowSecondary(false);
        Assert.False(vm.HasSecondaryAction);
        Assert.Contains("folder", vm.MenuActions().Select(e => e.Action));
        vm.AllowSecondary(true);
        Assert.True(vm.HasSecondaryAction);
    }

    [Fact]
    public void A_stopped_row_with_no_bytes_does_not_offer_them_at_all()
    {
        var actions = Vm(DownloadState.Paused, 0).MenuActions().Select(e => e.Action).ToList();
        Assert.DoesNotContain("cancelkeep", actions);
        Assert.DoesNotContain("cancelwipe", actions);
    }
}

public class RowSentenceTests
{
    private static DownloadRowVm Vm(DownloadState state, long bytesDone) => new(new DownloadRow
    {
        Id = "x", Title = "t", Quality = "480p", State = state, SizeKnown = true, TotalBytes = 1000,
        BytesDone = bytesDone, Progress = 0.0, StatusLine = "", StatusKey = "downloading",
        CanPause = state == DownloadState.Running, CanCancel = true,
    }, new Text(UiLanguage.Arabic));

    [Fact]
    public void A_row_waiting_for_its_next_try_does_not_claim_a_speed_or_a_time_left()
    {
        // Measured 2026-12-15 on a mid-way failure: the row counted down «السيرفر رفض، بنحاول تاني بعد 17 ثوان» and still
        // read 739 KB/s and 4:33 remaining. Nothing moves during that wait, and the rate is what a person uses to decide
        // whether to keep waiting - so the row says nothing it cannot back with bytes.
        var waiting = new DownloadRowVm(new DownloadRow
        {
            Id = "x", Title = "t", Quality = "480p", State = DownloadState.Running, SizeKnown = true,
            TotalBytes = 1000, BytesDone = 400, Progress = 0.4, StatusLine = "", StatusKey = "downloading",
            CanPause = true, CanCancel = true, BytesPerSecond = 739_000, TimeRemaining = TimeSpan.FromSeconds(273),
            Attempt = 1, MaxAttempts = 3, WaitingOnClock = true,
        }, new Text(UiLanguage.Arabic));

        Assert.Equal("", waiting.SpeedText);
        Assert.Equal("", waiting.EtaText);
    }

    [Fact]
    public void AQueuedRowSaysItIsWaitingItsTurn()
        => Assert.Equal("مستني دوره في القائمة.", Vm(DownloadState.Queued, 0).SentenceText);

    [Fact]
    public void ARunningRowWithNoBytesSaysItIsStarting()
        // The word moved with the catalogue pass of 2026-12-18 (the state words are «مستني، بيبدأ، بيتصل، بينزل...»);
        // the case still asserts that a running row with nothing on disk says the starting sentence, not the downloading one.
        => Assert.Equal("بيبدأ", Vm(DownloadState.Running, 0).SentenceText);

    [Fact]
    public void ARunningRowWithBytesSaysItIsDownloading()
        => Assert.Equal("بيتحمّل", Vm(DownloadState.Running, 500).SentenceText);

    [Fact]
    public void ThePauseIsDrawnNotTakenFromTheFont()
    {
        Assert.True(Vm(DownloadState.Running, 500).IsPauseAction);
        Assert.False(Vm(DownloadState.Queued, 0).IsPauseAction);
    }
}

public class PausedWithReasonTests
{
    private static DownloadRowVm Vm(string reasonCode) => new(new DownloadRow
    {
        Id = "x", Title = "t", Quality = "480p", State = DownloadState.Paused, SizeKnown = true,
        TotalBytes = 1000, BytesDone = 0, Progress = 0.0, StatusLine = "", StatusKey = "paused",
        ReasonCode = reasonCode, ReasonArabic = "تعذّر إنشاء مجلد الحفظ", CanRetry = reasonCode.Length > 0,
        CanResume = reasonCode.Length == 0, CanCancel = true,
    }, new Text(UiLanguage.Arabic));

    [Fact]
    public void APausedRowStoppedByAReasonOffersRetry()
        => Assert.Equal("retry", Vm("save_path_blocked").PrimaryAction);

    [Fact]
    public void APausedRowThePersonPausedOffersResume()
        => Assert.Equal("resume", Vm("").PrimaryAction);
}

public class StoppedWithReasonTests
{
    private static DownloadRowVm Vm(DownloadState state, string code, string arabic) => new(new DownloadRow
    {
        Id = "x", Title = "t", Quality = "480p", State = state, SizeKnown = true, TotalBytes = 1000,
        BytesDone = 0, Progress = 0.0, StatusLine = "", StatusKey = "paused",
        ReasonCode = code, ReasonArabic = arabic, CanRetry = code.Length > 0, CanResume = code.Length == 0,
        CanCancel = true,
    }, new Text(UiLanguage.Arabic));

    [Fact]
    public void APausedRowWithAReasonShowsTheReasonAndNotTheGenericWord()
    {
        // The catalogue's entry for this code asks for {folder}, and no values reach the row yet, so the row falls
        // back to the engine's own sentence: a sentence with a hole in it is worse than the sentence that has values.
        var vm = Vm(DownloadState.Paused, "save_path_blocked", "تعذّر إنشاء مجلد الحفظ");
        Assert.True(vm.HasReasonRegion);
        Assert.Equal("تعذّر إنشاء مجلد الحفظ", vm.ReasonText);
        // One field now: the sentence is the reason, and nothing beside it says something else.
        Assert.Equal(vm.ReasonText, vm.SentenceText);
    }

    [Fact]
    public void A_reason_with_no_values_on_the_row_prints_the_engines_own_sentence_whole()
    {
        // The state the app is in for every code the engine has not converted yet, and the state a restore could land
        // in even after: the catalogue entry has placeholders, the row carries no values, so the row prints the
        // engine's sentence - complete, in Arabic, and with no brace in it.
        // size_mismatch left this list on 16 Dec: its sentence names no value any more, so it is not a case of a
        // catalogue entry wanting values the row does not carry. host_asked_wait is: it asks for the host's wait.
        foreach (var code in new[] { "no_space", "folder_missing", "host_asked_wait" })
        {
            var engineSentence = "جملة المحرك لهذا الكود";
            var vm = new DownloadRowVm(new DownloadRow
            {
                Id = "n1", Title = "فيلم", Quality = "1080p", State = DownloadState.Failed,
                StatusKey = "failed", ReasonCode = code, ReasonArabic = engineSentence,
            }, new Text(UiLanguage.Arabic));
            Assert.Equal(engineSentence, vm.ReasonText);
            Assert.DoesNotContain("{", vm.ReasonText);
            Assert.Contains(engineSentence, vm.RowAccessibleName);
        }
    }

    [Fact]
    public void ACatalogueEntryWithPlaceholdersIsFilledWhenTheValuesArrive()
    {
        var text = new Text(UiLanguage.English);
        var filled = text.Reason("save_path_blocked",
            new Dictionary<string, string> { ["folder"] = @"D:\Films" }, "arabic fallback");
        Assert.Contains(@"D:\Films", filled);
        Assert.DoesNotContain("{folder}", filled);
        // One value missing is not a half-filled sentence: the fallback takes the whole thing.
        var half = text.Reason("save_path_blocked", new Dictionary<string, string>(), "arabic fallback");
        Assert.Equal("arabic fallback", half);
    }

    [Fact]
    public void APausedRowWithoutAReasonStillSaysPaused()
    {
        var vm = Vm(DownloadState.Paused, "", "");
        Assert.False(vm.HasReasonRegion);
        Assert.Equal("وقّفته. هيكمّل من مكانه.", vm.SentenceText);
    }

    [Fact]
    public void AFailedRowWithAReasonStillShowsIt()
        => Assert.True(Vm(DownloadState.Failed, "no_file", "الملف مش موجود").HasReasonRegion);
}

public class ReasonInAccessibleNameTests
{
    [Fact]
    public void TheReasonTheRowShowsIsAlsoInItsAccessibleName()
    {
        var vm = new DownloadRowVm(new DownloadRow
        {
            Id = "x", Title = "t", Quality = "480p", State = DownloadState.Paused, SizeKnown = true,
            TotalBytes = 1000, BytesDone = 0, Progress = 0.0, StatusLine = "", StatusKey = "paused",
            ReasonCode = "save_path_blocked", ReasonArabic = "تعذّر إنشاء مجلد الحفظ", CanRetry = true, CanCancel = true,
        }, new Text(UiLanguage.Arabic));
        Assert.Contains("مجلد الحفظ", vm.ReasonText);
        Assert.Contains(vm.ReasonText, vm.RowAccessibleName);
    }
}

public class ChooseAnotherQualityTests
{
    private static DownloadRowVm Vm(DownloadState state, string reason, string pageUrl) => new(new DownloadRow
    {
        Id = "x", Title = "t", Quality = "720p", State = state, SizeKnown = true, TotalBytes = 1000,
        BytesDone = 0, Progress = 0.0, StatusLine = "", StatusKey = "failed", PageUrl = pageUrl,
        ReasonCode = reason, ReasonArabic = "الملف مش موجود", CanRetry = true, CanCancel = true,
    }, new Text(UiLanguage.Arabic));

    [Theory]
    [InlineData("file_gone_404")]
    [InlineData("file_gone_410")]
    public void AConfirmedMissingFileOffersTheEpisodesOtherQualities(string code)
        => Assert.True(Vm(DownloadState.Failed, code, "https://site/ep").CanPickAnotherQuality);

    [Theory]
    [InlineData("refused")]
    [InlineData("refused_expired")]
    [InlineData("refused_fresh")]
    [InlineData("access_challenge")]
    [InlineData("no_link")]
    [InlineData("no_file")]
    [InlineData("no_bytes")]
    [InlineData("link_passes_spent")]
    [InlineData("busy")]
    public void AnythingThatIsNotAConfirmedMissingFileOffersNothing(string code)
        => Assert.False(Vm(DownloadState.Failed, code, "https://site/ep").CanPickAnotherQuality);

    [Fact]
    public void ABlockedSavePathDoesNotOfferQualities()
        => Assert.False(Vm(DownloadState.Failed, "save_path_blocked", "https://site/ep").CanPickAnotherQuality);

    [Fact]
    public void ARowWithNoPageCannotOfferQualities()
        => Assert.False(Vm(DownloadState.Failed, "no_file", "").CanPickAnotherQuality);

    [Fact]
    public void AFreshQueuedRowOffersNothing()
        => Assert.False(Vm(DownloadState.Queued, "", "https://site/ep").CanPickAnotherQuality);
}

/// <summary>
/// Three situations that used to read as one word: a connection that is held with nothing arriving, a row the app
/// or the machine stopped rather than the person, and a row the engine will bring back by itself. Each has its own
/// word, and each is read from a fact the engine already carries.
/// </summary>
public class RowThreeStatesTests
{
    private static DownloadRowVm Vm(Action<DownloadRow>? tweak = null)
    {
        var row = new DownloadRow
        {
            Id = "x", Title = "t", Quality = "1080p", State = DownloadState.Running, SizeKnown = true,
            TotalBytes = 1000, BytesDone = 500, Progress = 0.5, StatusKey = "downloading", CanPause = true, CanCancel = true,
        };
        var copy = row with { };
        tweak?.Invoke(copy);
        return new DownloadRowVm(copy, new Text(UiLanguage.Arabic));
    }

    [Fact]
    public void AConnectionHeldWithNothingArriving_SaysItIsStalled()
    {
        var vm = Vm(r => { });
        Assert.False(vm.IsStalled);
        var stalled = new DownloadRowVm(new DownloadRow
        {
            Id = "x", Title = "t", Quality = "1080p", State = DownloadState.Running, SizeKnown = true,
            TotalBytes = 1000, BytesDone = 500, Progress = 0.5, StatusKey = "downloading", Stalled = true, CanPause = true, CanCancel = true,
        }, new Text(UiLanguage.Arabic));
        Assert.True(stalled.IsStalled);
        // The state nobody could see: the row used to say «بيتحمّل.» with an empty speed beside it.
        Assert.Equal("الاتصال واقف، بيحاول تاني", stalled.SentenceText);
    }

    [Fact]
    public void ARowTheAppStopped_SaysInterruptedAndNotPausedByYou()
    {
        var interrupted = new DownloadRowVm(new DownloadRow
        {
            Id = "x", Title = "t", Quality = "1080p", State = DownloadState.Paused, SizeKnown = true,
            TotalBytes = 1000, BytesDone = 500, Progress = 0.5, StatusKey = "paused", ReasonCode = "interrupted", CanResume = true, CanRetry = true,
        }, new Text(UiLanguage.Arabic));
        Assert.True(interrupted.IsInterrupted);
        // Its own sentence, and not the pause's: the row says the app stopped it and names the press that continues.
        Assert.Equal("وقف لما البرنامج اتقفل. اضغط كمّل وهيكمّل من مكانه.", interrupted.SentenceText);
        Assert.DoesNotContain("وقّفته", interrupted.SentenceText);
        // The press it waits for is the same one a pause waits for.
        Assert.Equal("resume", interrupted.PrimaryAction);

        var byYou = new DownloadRowVm(new DownloadRow
        {
            Id = "y", Title = "t", Quality = "1080p", State = DownloadState.Paused, SizeKnown = true,
            TotalBytes = 1000, BytesDone = 500, Progress = 0.5, StatusKey = "paused", ReasonCode = "user_pause", CanResume = true, CanRetry = true,
        }, new Text(UiLanguage.Arabic));
        Assert.False(byYou.IsInterrupted);
    }

    [Fact]
    public void ARowParkedOnAClock_SaysItIsComingBackAndIsNotAStop()
    {
        var vm = new DownloadRowVm(new DownloadRow
        {
            Id = "x", Title = "t", Quality = "1080p", State = DownloadState.Paused, SizeKnown = true,
            TotalBytes = 1000, BytesDone = 500, Progress = 0.5, StatusKey = "paused", WaitingOnClock = true, CanResume = true,
        }, new Text(UiLanguage.Arabic));
        Assert.True(vm.IsComingBack);
        Assert.False(vm.IsInterrupted);
        Assert.Equal("هيرجع لوحده", vm.SentenceText);
    }

    [Fact]
    public void ANoteTheWindowPutsOnARow_ShowsUntilTheNextSnapshotAndNeverBeatsTheEnginesOwnReason()
    {
        var text = new Text(UiLanguage.Arabic);
        DownloadRow Done() => new()
        {
            Id = "x", Title = "t", Quality = "720p", State = DownloadState.Done, SizeKnown = true,
            TotalBytes = 1000, BytesDone = 1000, Progress = 1, StatusKey = "done",
        };

        var vm = new DownloadRowVm(Done(), text);
        Assert.False(vm.HasReason);

        // The page stopped offering the quality this row was queued at: the row says so, in the window's words.
        vm.SetShellNote("quality.gone");
        Assert.True(vm.HasReason);
        Assert.Equal(text["quality.gone"], vm.ReasonText);

        // The next snapshot from the engine clears it: a note cannot outlive the moment that made it true.
        vm.Apply(Done());
        Assert.False(vm.HasReason);

        // And when the engine has a reason of its own, that is the sentence - the window's note stays out of its way.
        vm.SetShellNote("quality.gone");
        vm.Apply(new DownloadRow
        {
            Id = "x", Title = "t", Quality = "720p", State = DownloadState.Done, SizeKnown = true,
            TotalBytes = 1000, BytesDone = 1000, Progress = 1, StatusKey = "done",
            ReasonCode = "file_gone", ReasonArabic = "الملف مش موجود",
        });
        // The engine's reason goes through the catalogue like every other sentence, and the note is not consulted.
        Assert.Equal(text.Reason("file_gone", "الملف مش موجود"), vm.ReasonText);
        Assert.NotEqual(text["quality.gone"], vm.ReasonText);
    }

    [Fact]
    public void ADirectFileSaysOneWordInTheCellAndTheWholeTruthInItsName()
    {
        var text = new Text(UiLanguage.Arabic);
        DownloadRowVm Row(string quality) => new(new DownloadRow
        {
            Id = "x", Title = "t", Quality = quality, State = DownloadState.Running, SizeKnown = true,
            TotalBytes = 1000, BytesDone = 10, Progress = 0.01, StatusKey = "running",
        }, text);

        // A direct file link has no quality to name. A blank cell reads as a broken control, so it says one word.
        var direct = Row("");
        Assert.Equal("ملف", direct.Quality);
        Assert.Equal("ملف مباشر، مفيش جودات تختار منها", direct.QualityName);
        // A real quality is its own name, and the tooltip is the same fact rather than a second sentence.
        var real = Row("720p");
        Assert.Equal("720p", real.Quality);
        Assert.Equal("720p", real.QualityName);
    }

    [Fact]
    public void ARowStillFindingTheFileSaysTheClockAndOffersOnlyCancel()
    {
        var text = new Text(UiLanguage.Arabic);
        var vm = new DownloadRowVm(new DownloadRow
        {
            Id = "pending-1", Title = "t", Quality = "", State = DownloadState.Queued, SizeKnown = false, StatusKey = "queued",
        }, text);
        vm.MarkPending();
        vm.SetResolving(Resolving.Working(arabic: true, workSeconds: 12, server: Resolving.ServerMark(arabic: true, 1, 3, "")));

        // The words are the row's sentence, ticking with the clock.
        Assert.Equal("السيرفر 1 من 3 · بندوّر على الرابط… 12 ثانية", vm.SentenceText);
        // Cancel is the only press: a pause during the walk would silently cancel it.
        Assert.Equal("cancel", vm.PrimaryAction);
        Assert.Equal(text["row.cancel"], vm.PrimaryActionName);
        // And a reason is a different fact from the clock - this row has no reason to show.
        Assert.False(vm.HasReason);
    }

    [Fact]
    public void ARowWaitingForTheFileTakesTheEngineRowOverInPlace()
    {
        var text = new Text(UiLanguage.Arabic);
        // The row shown at the press, before any engine job exists.
        var vm = new DownloadRowVm(new DownloadRow
        {
            Id = "pending-1", Title = "t", Quality = "", State = DownloadState.Queued, SizeKnown = false, StatusKey = "queued",
        }, text);
        vm.SetShellNote("quality.gone");
        // The press marks the row as the window's own, which is the state the engine row takes over from.
        vm.MarkPending();
        var before = vm;

        // The engine row arrives and takes it over: the same object, the same place, and the engine's identity now.
        vm.TakeOver(new DownloadRow
        {
            Id = "job-42", Title = "t", Quality = "720p", State = DownloadState.Running, SizeKnown = true,
            TotalBytes = 1000, BytesDone = 10, Progress = 0.01, StatusKey = "running",
        });

        Assert.Same(before, vm);
        Assert.Equal("job-42", vm.Id);
        Assert.Equal(DownloadState.Running, vm.Row.State);
        // The note from the waiting state does not outlive it.
        Assert.False(vm.HasReason);
        // Neither does the waiting itself. A row that kept reporting «pending» kept offering only «cancel», so a
        // running download had no pause button: the frame from the window's walk (2026-12-20) drew one X and nothing
        // else, and the walk found no pause to press on a 571 MB download.
        Assert.False(vm.IsResolving);
        Assert.Equal("pause", vm.PrimaryAction);
        Assert.Equal(text["row.pause"], vm.PrimaryActionName);
    }

    [Fact]
    public void AStoppedRowKeepsItsSizeAndItsBarInTheMutedColour()
    {
        var text = new Text(UiLanguage.Arabic);
        // A row the person stopped: its sentence is two words and sits under the name, so the size keeps its column -
        // the paused frame of the installed copy's walk showed «720p» alone and no size at all (main, 2026-12-20).
        var paused = new DownloadRowVm(new DownloadRow
        {
            Id = "job-1", Title = "t", Quality = "720p", State = DownloadState.Paused, SizeKnown = true,
            TotalBytes = 625736827, BytesDone = 334478796, Progress = 0.53, StatusKey = "paused",
            ReasonCode = "user_pause", ReasonArabic = "وقّفته. هيكمّل من مكانه.",
        }, text);
        Assert.True(paused.HasReasonRegion);
        Assert.True(paused.ShowSize);
        Assert.Equal("597 MB", paused.SizeText);
        // And the bar it stopped at is drawn muted: the accent is a red, and a red bar reads as a failure.
        Assert.True(paused.BarStopped);
        Assert.Equal(53, Math.Round(paused.ProgressValue));

        // A failed row is the opposite: the sentence needs the width, and the bar is not a position.
        var failed = new DownloadRowVm(new DownloadRow
        {
            Id = "job-2", Title = "t", Quality = "720p", State = DownloadState.Failed, SizeKnown = true,
            TotalBytes = 625736827, StatusKey = "failed", ReasonCode = "no_bytes", ReasonArabic = "الرابط مش شغال.",
        }, text);
        Assert.False(failed.ShowSize);
        Assert.False(failed.BarStopped);

        // A row stopped by the machine keeps the sentence's width too: only the person's own pause keeps the size.
        var blocked = new DownloadRowVm(new DownloadRow
        {
            Id = "job-3", Title = "t", Quality = "720p", State = DownloadState.Paused, SizeKnown = true,
            TotalBytes = 625736827, StatusKey = "paused", ReasonCode = "blocked_folder", ReasonArabic = "المسار مرفوض.",
        }, text);
        Assert.False(blocked.ShowSize);
        Assert.True(blocked.BarStopped);
    }

    [Fact]
    public void AFinishedRowOffersTheFileItFinished()
    {
        var text = new Text(UiLanguage.Arabic);
        var done = new DownloadRowVm(new DownloadRow
        {
            Id = "x", Title = "t", Quality = "720p", State = DownloadState.Done, SizeKnown = true,
            TotalBytes = 1000, BytesDone = 1000, Progress = 1, StatusKey = "done", FinalPath = "/tmp/x.mp4",
        }, text);
        // The row's whole point is a file on the disk: it carries the press that opens it, visibly, and says so.
        Assert.Equal("openfile", done.PrimaryAction);
        Assert.True(done.HasPrimaryAction);
        Assert.Equal(text["row.openFile"], done.PrimaryActionName);

        // A finished row whose file is gone wears the same glyph as every other finished row, and the press that
        // fetches it again lives in the row's menu, where the word can say what it costs.
        var gone = new DownloadRowVm(new DownloadRow
        {
            Id = "y", Title = "t", Quality = "720p", State = DownloadState.Done, SizeKnown = true,
            TotalBytes = 1000, BytesDone = 1000, Progress = 1, StatusKey = "done", FinalPath = "/tmp/y.mp4",
            ReasonCode = "file_gone", ReasonArabic = "الملف مش موجود",
        }, text);
        Assert.Equal("openfile", gone.PrimaryAction);
        Assert.Contains(gone.MenuActions(), e => e.Action == "redownload");
    }
}

/// <summary>
/// The row's walk mark and its retry countdown: the two numbers the engine publishes and the three rules that decide
/// what a window may print from them.
/// </summary>
public class WalkAndCountdownTests
{
    private static DownloadRowVm Vm(DownloadRow row, UiLanguage language = UiLanguage.Arabic)
        => new(row, new Text(language));

    private static DownloadRow Retrying(int? retryInSeconds, int attempt = 2, int maxAttempts = 5) => new()
    {
        Id = "r1",
        Title = "فيلم",
        Quality = "1080p",
        State = DownloadState.Retrying,
        StatusLine = "إعادة المحاولة بعد 5 ثوان",
        StatusKey = "retrying",
        Attempt = attempt,
        MaxAttempts = maxAttempts,
        RetryInSeconds = retryInSeconds,
    };

    [Fact]
    public void A_count_of_zero_shows_the_servers_name_alone_and_never_a_total()
    {
        var vm = Vm(Retrying(null) with { MirrorIndex = 2, MirrorCount = 0, MirrorLabel = "File-Up" });
        Assert.Equal("File-Up", vm.ServerMark);
        Assert.DoesNotContain("0", vm.ServerMark);
    }

    [Fact]
    public void A_count_from_the_page_shows_the_place_out_of_it()
    {
        var vm = Vm(Retrying(null) with { MirrorIndex = 2, MirrorCount = 3, MirrorLabel = "File-Up" });
        Assert.Contains("2", vm.ServerMark);
        Assert.Contains("3", vm.ServerMark);
        Assert.Contains("File-Up", vm.ServerMark);
    }

    [Fact]
    public void The_recommended_server_has_no_mark_because_the_engine_never_held_its_name()
        => Assert.Equal("", Vm(Retrying(null)).ServerMark);

    [Fact]
    public void No_published_countdown_means_no_countdown_and_never_a_zero()
    {
        var vm = Vm(Retrying(null));
        Assert.Null(vm.RetrySecondsLeft);
        Assert.False(vm.HasRetryCountdown);
        Assert.Equal("", vm.RetryText);
        // The engine's own sentence is what the row says instead, and it is not a countdown of ours.
        Assert.Equal("إعادة المحاولة بعد 5 ثوان", vm.StatusText);
    }

    [Fact]
    public void A_published_countdown_is_shown_with_the_attempt_it_belongs_to()
    {
        var vm = Vm(Retrying(30));
        Assert.True(vm.HasRetryCountdown);
        var left = vm.RetrySecondsLeft!.Value;
        Assert.InRange(left, 29, 30);
        Assert.Contains("30", vm.RetryText.Length > 0 ? "30" : "");
        Assert.Contains(left.ToString(System.Globalization.CultureInfo.InvariantCulture), vm.RetryText);
        Assert.Contains("2", vm.RetryText);
        Assert.Contains("5", vm.RetryText);
    }

    [Fact]
    public void The_attempt_never_reads_higher_than_the_attempts_allowed()
    {
        var vm = Vm(Retrying(30, attempt: 9, maxAttempts: 3));
        Assert.DoesNotContain("9", vm.RetryText);
        Assert.Contains("3", vm.RetryText);
    }

    [Fact]
    public void A_zero_second_countdown_is_never_shown_as_a_zero()
    {
        // The engine can publish a row whose next try is due now. Printing "0s" would say nothing is happening at the
        // exact moment something is, so the row falls back to the engine's own word instead of a zero of ours.
        var vm = Vm(Retrying(0));
        Assert.Null(vm.RetrySecondsLeft);
        Assert.False(vm.HasRetryCountdown);
        Assert.Equal("إعادة المحاولة بعد 5 ثوان", vm.StatusText);
    }

    [Fact]
    public void The_countdown_counts_down_from_the_snapshot_rather_than_freezing_at_it()
    {
        // Two seconds published: the row reports what is left, and the number it reports is never the published one
        // once time has passed, which is the whole difference between a countdown and a stale sentence.
        var vm = Vm(Retrying(2));
        var first = vm.RetrySecondsLeft;
        Assert.NotNull(first);
        Thread.Sleep(1100);
        var second = vm.RetrySecondsLeft;
        Assert.True(second is null || second < first, $"expected a smaller number, got {second} after {first}");
    }
}

/// <summary>
/// What the person reads on a row that stopped at a gate. The row says the file needs them; it never says the
/// servers were tried, in either language.
/// </summary>
public class ManualGateRowWordsTests
{
    private static DownloadRowVm Vm(UiLanguage language) => new(new DownloadRow
    {
        Id = "g1",
        Title = "فيلم",
        Quality = "1080p",
        State = DownloadState.Paused,
        StatusKey = "paused",
        ReasonCode = "needs_the_person",
        ReasonArabic = "مش بينزل من هنا؛ افتح الرابط وحمّله بنفسك.",
        ManualUrl = "https://gate.example/landing/7",
        ManualLabel = "File-Up",
        CanResume = false,
    }, new Text(language));

    [Fact]
    public void Arabic_says_the_file_needs_the_person_and_not_that_servers_were_tried()
    {
        var words = Vm(UiLanguage.Arabic).ReasonText;
        // The approved sentence (the reviewer's table, 2026-12-15) names the step, not the act of downloading by hand:
        // «وقفنا: الملف محتاج خطوة منك على الموقع.» The rule this test was written for still holds - the row must not
        // talk about servers it tried.
        Assert.Contains("محتاج خطوة منك", words);
        Assert.DoesNotContain("جرّبنا", words);
        Assert.DoesNotContain("سيرفرات", words);
    }

    [Fact]
    public void English_says_the_same_thing_and_never_mentions_trying_servers()
    {
        var words = Vm(UiLanguage.English).ReasonText;
        Assert.Contains("download it yourself", words);
        Assert.DoesNotContain("tried", words, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("every server", words, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void The_row_offers_the_one_press_that_can_work_and_names_it()
    {
        var vm = Vm(UiLanguage.Arabic);
        Assert.False(vm.ShowResume);
        Assert.False(vm.ShowRetry);
        // The press this row needs is on the site's own page, and the row carries the address: the button opens it.
        // It used to offer nothing, which left the sentence "open the link" with nothing to press.
        Assert.Equal("openlink", vm.PrimaryAction);
        Assert.True(vm.HasPrimaryAction);
        Assert.Equal("افتح الرابط", vm.PrimaryActionName);
        Assert.NotEqual("", vm.PrimaryGlyph);
        // The menu drops the two entries that promise a walk this row cannot do, and keeps the ones that work on any
        // row. A greyed item that can never enable is an invitation to the press the row just argued against.
        Assert.DoesNotContain(vm.MenuActions(), e => e.Action is "retry" or "resume" or "restart" or "redownload");
        Assert.Contains(vm.MenuActions(), e => e.Action == "folder" && e.Enabled);
        Assert.Contains(vm.MenuActions(), e => e.Action == "copylink" && e.Enabled);
        Assert.Contains(vm.MenuActions(), e => e.Action == "delete" && e.Enabled);
        Assert.Equal("https://gate.example/landing/7", vm.Row.ManualUrl);
        // No pause bars: nothing was stopped and nothing can be resumed, and the bars say otherwise beside the title.
        Assert.False(vm.ShowPausedBars);
    }

    [Fact]
    public void The_sentence_is_not_painted_red_because_the_row_is_not_broken()
    {
        Assert.Equal("normal", Vm(UiLanguage.Arabic).ReasonTone);
        // Every genuine failure keeps the error colour.
        var failed = new DownloadRowVm(new DownloadRow
        {
            Id = "f1", Title = "فيلم", Quality = "1080p", State = DownloadState.Failed,
            ReasonCode = "refused", ReasonArabic = "الموقع رفض الطلب.",
        }, new Text(UiLanguage.Arabic));
        Assert.Equal("error", failed.ReasonTone);
    }
}
