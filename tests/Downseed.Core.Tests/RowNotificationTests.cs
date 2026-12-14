using System.Reflection;
using Downseed.Core;
using Downseed.Engine;
using Xunit;

namespace Downseed.Core.Tests;

/// <summary>
/// What a row announces when its snapshot changes. The row used to announce every property it has on every
/// update: thirty rows at a few updates a second, each one re-evaluating a binding for a cell that had not
/// moved. The invariant these tests hold is the other direction: a property that changed is always announced,
/// and one that did not is never announced.
/// </summary>
public class RowNotificationTests
{
    private static DownloadRow Row(DownloadState state, double progress = 0.5, string reason = "", string reasonArabic = "") => new()
    {
        Id = "abcd1234",
        Title = "مسلسل تجريبي S01E03",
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
        ReasonCode = reason,
        ReasonArabic = reasonArabic,
        CanPause = state == DownloadState.Running,
        CanResume = state == DownloadState.Paused,
        CanRetry = state == DownloadState.Failed,
        CanCancel = state != DownloadState.Done,
        EpisodeLabel = "S01E03",
        Episode = 3,
        Season = 1,
        PosterUrl = "https://example.test/p.jpg",
        Folder = @"C:\Users\ibrahem\Downloads\Downseed",
    };

    /// <summary>Every public value the row shows, by name. Row and Id are identity, not state.</summary>
    private static Dictionary<string, object?> Values(DownloadRowVm vm) =>
        typeof(DownloadRowVm)
            .GetProperties(BindingFlags.Public | BindingFlags.Instance)
            .Where(p => p.GetIndexParameters().Length == 0 && p.Name != nameof(DownloadRowVm.Row))
            .ToDictionary(p => p.Name, p => p.GetValue(vm));

    private static void AssertAnnouncedExactlyWhatMoved(DownloadRowVm vm, DownloadRow next)
    {
        var raised = new List<string>();
        void Listen(object? sender, System.ComponentModel.PropertyChangedEventArgs e) => raised.Add(e.PropertyName ?? "");
        vm.PropertyChanged += Listen;
        try
        {
            var before = Values(vm);
            vm.Apply(next);
            var after = Values(vm);
            var moved = before.Keys
                .Where(k => !Equals(before[k], after[k]))
                .OrderBy(k => k, StringComparer.Ordinal)
                .ToList();
            Assert.Equal(moved, raised.Distinct().OrderBy(k => k, StringComparer.Ordinal).ToList());
        }
        finally
        {
            vm.PropertyChanged -= Listen;
        }
    }

    [Fact]
    public void ProgressMovingAnnouncesTheNumbersAndNotTheTitle()
    {
        var vm = new DownloadRowVm(Row(DownloadState.Running), new Text(UiLanguage.Arabic));
        AssertAnnouncedExactlyWhatMoved(vm, Row(DownloadState.Running, progress: 0.9) with { BytesPerSecond = 20_000_000 });
    }

    [Fact]
    public void FailingAnnouncesTheReasonAndTheState()
    {
        var vm = new DownloadRowVm(Row(DownloadState.Running), new Text(UiLanguage.Arabic));
        AssertAnnouncedExactlyWhatMoved(vm, Row(DownloadState.Failed, progress: 0.4, reason: "network", reasonArabic: "انقطع الاتصال."));
    }

    [Fact]
    public void FinishingAnnouncesTheCompletionAndThePrimaryAction()
    {
        var vm = new DownloadRowVm(Row(DownloadState.Running), new Text(UiLanguage.Arabic));
        AssertAnnouncedExactlyWhatMoved(vm, Row(DownloadState.Done, progress: 1) with
        {
            CompletedAt = new DateTimeOffset(2026, 12, 13, 21, 4, 0, TimeSpan.FromHours(2)),
            FinalPath = @"C:\Users\ibrahem\Downloads\Downseed\S01E03.mkv",
        });
    }

    [Fact]
    public void ResumingAPausedRowAnnouncesTheStateWords()
    {
        var vm = new DownloadRowVm(Row(DownloadState.Paused, progress: 0.2), new Text(UiLanguage.Arabic));
        AssertAnnouncedExactlyWhatMoved(vm, Row(DownloadState.Running, progress: 0.2));
    }

    [Fact]
    public void AnUpdateThatChangesNothingAnnouncesNothing()
    {
        var row = Row(DownloadState.Running);
        var vm = new DownloadRowVm(row, new Text(UiLanguage.Arabic));
        var raised = 0;
        vm.PropertyChanged += (_, _) => raised++;

        vm.Apply(row);
        vm.Apply(row);

        Assert.Equal(0, raised);
    }

    [Fact]
    public void SwitchingLanguageAnnouncesTheSentencesThatChangedAndNotTheTitle()
    {
        var vm = new DownloadRowVm(Row(DownloadState.Running), new Text(UiLanguage.Arabic));
        var raised = new List<string>();
        vm.PropertyChanged += (_, e) => raised.Add(e.PropertyName ?? "");

        vm.SetText(new Text(UiLanguage.English));

        Assert.Contains(nameof(DownloadRowVm.StatusText), raised);
        Assert.Contains(nameof(DownloadRowVm.EtaText), raised);
        Assert.DoesNotContain(nameof(DownloadRowVm.Title), raised);
        Assert.Equal("Downloading", vm.StatusText);
    }
}
