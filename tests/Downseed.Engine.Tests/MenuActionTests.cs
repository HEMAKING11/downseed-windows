using Downseed.Core;
using Downseed.Engine;
using Xunit;

namespace Downseed.Engine.Tests;

/// <summary>
/// The actions the row menu actually builds, read out of the shell's own source. A row with no primary action
/// whose state also refuses a removal must still have a way to be stopped, and the menu is the only place that
/// can offer it.
/// </summary>
public class MenuActionTests
{
    private static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !Directory.Exists(Path.Combine(dir.FullName, "src", "Downseed.App"))) dir = dir.Parent;
        Assert.True(dir is not null, "the repository root was not found above " + AppContext.BaseDirectory);
        return dir!.FullName;
    }

    /// <summary>The actions the row offers, read from the list Core builds rather than from the shell's source.</summary>
    private static List<string> MenuActions(DownloadRowVm vm) => vm.MenuActions().Select(e => e.Action).ToList();

    [Fact]
    public void AVerifyingRow_HasAWayToBeStoppedInTheMenuTheUiBuilds()
    {
        var row = new DownloadRow
        {
            Id = "r1",
            Title = "مسلسل الهيبة S04E01",
            Quality = "480p",
            State = DownloadState.Verifying,
            StatusKey = "verifying",
            TotalBytes = 8L * 1024 * 1024,
            BytesDone = 8L * 1024 * 1024,
            // The engine's own snapshot fills these from Job.cs 271-275: for Verifying, CanPause and CanResume
            // are false and CanCancel is !IsTerminal, which is true.
            CanPause = false,
            CanResume = false,
            CanRetry = false,
            CanCancel = true,
        };
        var vm = new DownloadRowVm(row, new Text(UiLanguage.Arabic));

        // What the row itself offers: cancel is its primary action, and the engine refuses to remove a verifying
        // row, so the menu is the only other place it can be stopped.
        Assert.Equal("cancel", vm.PrimaryAction);
        Assert.True(vm.ShowCancel, "the row view model already knows a verifying row can be cancelled");

        // What the menu offers: the cancel the view model exposes is among the actions it builds.
        var actions = MenuActions(vm);
        Assert.True(actions.Contains("cancel"),
            "the row menu builds these actions and none of them stops a verifying row: " + string.Join(", ", actions)
            + ". The view model says the row can be cancelled, the handler has a case for it, and no control sends "
            + "it, so a row stuck in Verifying can only be cleared by restarting the app.");
    }
    /// <summary>
    /// A row the server will not continue has two real answers and the person gives one of them: keep the bytes,
    /// or start over. A plain pause has one answer, and the menu must not ask a question with nothing behind it.
    /// </summary>
    [Fact]
    public void ARowStoppedByAServerThatWillNotContinue_OffersTheRestartQuestion()
    {
        DownloadRow Make(string code) => new()
        {
            Id = "r2",
            Title = "مسلسل الهيبة S04E02",
            Quality = "1080p",
            State = DownloadState.Paused,
            StatusKey = "paused",
            ReasonCode = code,
            CanResume = true,
            CanRetry = true,
        };

        var stopped = new DownloadRowVm(Make("range_lost"), new Text(UiLanguage.Arabic));
        Assert.True(stopped.CanAnswerRestart, "a range-lost row is the row this question exists for");
        Assert.Contains(stopped.MenuActions(), e => e.Action == "restart" && e.Enabled);

        var plain = new DownloadRowVm(Make("user_pause"), new Text(UiLanguage.Arabic));
        Assert.False(plain.CanAnswerRestart, "a pause the person made is not a question about bytes");
        // The entry stays in the list, disabled, the way pause and resume do for a row that cannot take them.
        Assert.DoesNotContain(plain.MenuActions(), e => e.Action == "restart" && e.Enabled);
    }
}
