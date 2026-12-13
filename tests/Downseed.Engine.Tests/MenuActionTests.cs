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

    /// <summary>The action strings ShowRowMenu wires up, taken from its own body.</summary>
    private static List<string> MenuActions()
    {
        var source = File.ReadAllText(Path.Combine(RepoRoot(), "src", "Downseed.App", "ShellView.xaml.cs"));
        var start = source.IndexOf("private void ShowRowMenu(", StringComparison.Ordinal);
        Assert.True(start >= 0, "ShowRowMenu was not found in the shell source");
        var end = source.IndexOf("private void ", start + 10, StringComparison.Ordinal);
        var body = source[start..(end < 0 ? source.Length : end)];
        var actions = new List<string>();
        foreach (var line in body.Split('\n'))
        {
            if (!line.Contains("Add(_text[", StringComparison.Ordinal)) continue;
            var quoted = line.Split('"');
            // Add(_text["key"], "action", ...) -> the second quoted string is the action
            if (quoted.Length >= 4) actions.Add(quoted[3]);
        }
        return actions;
    }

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

        // What the row itself offers: no primary action, and the engine refuses to remove a verifying row.
        Assert.Equal("", vm.PrimaryAction);
        Assert.True(vm.ShowCancel, "the row view model already knows a verifying row can be cancelled");

        // What the menu offers. The cancel the view model exposes is not among the actions it builds, so the
        // one affordance that would stop this row is unreachable.
        var actions = MenuActions();
        Assert.True(actions.Contains("cancel"),
            "the row menu builds these actions and none of them stops a verifying row: " + string.Join(", ", actions)
            + ". The view model says the row can be cancelled, the handler has a case for it, and no control sends "
            + "it, so a row stuck in Verifying can only be cleared by restarting the app.");
    }
}
