using Downseed.Core;
using Downseed.Copy;
using Downseed.Engine;
using Xunit;

namespace Downseed.Core.Tests;

public class FormatTests
{
    [Theory]
    [InlineData(471859200L, UiLanguage.Arabic, "450 ميجا")]
    [InlineData(471859200L, UiLanguage.English, "450 ميجا")]
    public void SizeUsesTheRightUnitWord(long bytes, UiLanguage language, string _)
    {
        var text = Fmt.Size(bytes, language);
        Assert.Contains(language == UiLanguage.Arabic ? "ميجا" : "MB", text);
    }

    [Fact]
    public void EnglishSizeUsesLatinUnits()
        => Assert.Equal("450 MB", Fmt.Size(471859200L, UiLanguage.English));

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
        StatusLine = "بيتحمّل",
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
        Assert.Equal("بيتحمّل", vm.StatusText);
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
        Assert.Equal("بيتحمّل", vm.StatusText);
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
        Assert.True(vm.ShowPausedBars);
        Assert.Equal("", vm.StateGlyph);
    }
}

public class RowStateWordTests
{
    private static DownloadRowVm Vm(DownloadState state, long bytesDone) => new(new DownloadRow
    {
        Id = "x", Title = "t", Quality = "480p", State = state, SizeKnown = true, TotalBytes = 1000,
        BytesDone = bytesDone, Progress = 0.0, StatusLine = "", StatusKey = "downloading",
        CanPause = state == DownloadState.Running, CanCancel = true,
    }, new Text(UiLanguage.Arabic));

    [Fact]
    public void AQueuedRowSaysItIsWaiting()
        => Assert.Equal("في الانتظار", Vm(DownloadState.Queued, 0).StateWord);

    [Fact]
    public void ARunningRowWithNoBytesSaysItIsStarting()
        => Assert.Equal("بيبدأ", Vm(DownloadState.Running, 0).StateWord);

    [Fact]
    public void ARunningRowWithBytesSaysNothing()
        => Assert.Equal("", Vm(DownloadState.Running, 500).StateWord);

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
        var vm = Vm(DownloadState.Paused, "save_path_blocked", "تعذّر إنشاء مجلد الحفظ");
        Assert.True(vm.HasReasonRegion);
        Assert.Contains("الفولدر", vm.ReasonText);
        Assert.Equal("", vm.StateWord);
    }

    [Fact]
    public void APausedRowWithoutAReasonStillSaysPaused()
    {
        var vm = Vm(DownloadState.Paused, "", "");
        Assert.False(vm.HasReasonRegion);
        Assert.NotEqual("", vm.StateWord);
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
        Assert.Contains("الفولدر", vm.ReasonText);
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
        Assert.Equal("الاتصال واقف", stalled.StateWord);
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
        // The reason is the sentence: the state word stays out of its way and the engine's own line says it.
        Assert.Equal("", interrupted.StateWord);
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
        Assert.Equal("هيرجع لوحده", vm.StateWord);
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

        // The words are the row's state, in the state column, ticking with the clock.
        Assert.Equal("السيرفر 1 من 3 · بندوّر على اللينك… 12 ثانية", vm.StateWord);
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

        // A finished row whose file is gone asks for it back instead - that is the only useful press there.
        var gone = new DownloadRowVm(new DownloadRow
        {
            Id = "y", Title = "t", Quality = "720p", State = DownloadState.Done, SizeKnown = true,
            TotalBytes = 1000, BytesDone = 1000, Progress = 1, StatusKey = "done", FinalPath = "/tmp/y.mp4",
            ReasonCode = "file_gone", ReasonArabic = "الملف مش موجود",
        }, text);
        Assert.Equal("redownload", gone.PrimaryAction);
    }
}
