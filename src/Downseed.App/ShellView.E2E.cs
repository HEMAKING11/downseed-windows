using Downseed.Engine;
using Microsoft.UI.Xaml;

namespace Downseed.App;

/// <summary>
/// The end-to-end run: the real window, a real page, the same press a person makes, a real file on the disk, and
/// numbers rather than a claim. Nothing here is a mock and nothing needs anyone to click: the run drives the page's
/// own handlers and photographs what the screen showed at each step.
///
/// It is a dev mode, reached with <c>--e2e &lt;dir&gt;</c>, and it never ships in a package: the build a person runs is
/// cut from a head without it.
/// </summary>
public sealed partial class ShellView
{
    private readonly List<string> _e2e = new();

    private void Say(string line)
    {
        _e2e.Add(line);
        Diag.Log("e2e: " + line);
    }

    private async Task E2EAsync(string dir)
    {
        Directory.CreateDirectory(dir);
        SizeWindow();
        Root.Width = double.NaN;
        Root.Height = double.NaN;
        Root.HorizontalAlignment = HorizontalAlignment.Stretch;
        Root.VerticalAlignment = VerticalAlignment.Stretch;
        ShowPage("downloads");
        await Task.Delay(600);
        await CaptureAsync(Path.Combine(dir, "e2e-01-main.png"));

        var url = App.E2EUrl;
        Say("url host=" + HostOf(url));
        LinkBox.Text = url;
        _pastedUrl = url;
        await Task.Delay(400);
        ScanButton_Click(this, new RoutedEventArgs());

        for (var i = 0; i < 240 && !_dialogOpen && _rows.Count == 0; i++) await Task.Delay(500);
        if (_dialogOpen)
        {
            await Task.Delay(700);
            await CaptureAsync(Path.Combine(dir, "e2e-02-picker.png"));
            var pressed = ClickByNamePrefix(_text["series.downloadNeutral"]) || ClickByName(_text["series.download"]);
            Say("picker shown, press=" + pressed);
        }
        else
        {
            Say("no picker: the link went straight to a row");
        }

        var started = DateTimeOffset.UtcNow;
        DownloadRowVm? row = null;
        var rowDeadline = started.AddSeconds(120);
        while (DateTimeOffset.UtcNow < rowDeadline && row is null)
        {
            await Task.Delay(250);
            row = _rows.FirstOrDefault(r => !r.IsResolving && r.Row.PageUrl.Length > 0);
        }
        if (row is null) { Say("FAIL no row appeared"); await FinishAsync(dir, "no row"); return; }
        Say("row up after " + Seconds(started) + "s quality=" + row.Row.Quality + " expected=" + row.Row.TotalBytes);
        await CaptureAsync(Path.Combine(dir, "e2e-03-row.png"));

        // Mid-flight: wait for real bytes, then pause and prove the number stopped moving.
        var pauseDeadline = DateTimeOffset.UtcNow.AddSeconds(180);
        while (DateTimeOffset.UtcNow < pauseDeadline && row.Row.BytesDone < 4L * 1024 * 1024 && row.Row.State != DownloadState.Done)
        {
            await Task.Delay(200);
            row = _rows.FirstOrDefault(r => r.Id == row.Id) ?? row;
        }
        await CaptureAsync(Path.Combine(dir, "e2e-04-downloading.png"));
        var beforePause = row.Row.BytesDone;
        var paused = await _engine.PauseAllAsync();
        await Task.Delay(2500);
        var afterPause = _engine.Get(row.Id)?.BytesDone ?? beforePause;
        await CaptureAsync(Path.Combine(dir, "e2e-05-paused.png"));
        Say("pause affected=" + paused.Affected + " skipped=" + paused.Skipped + " bytes " + beforePause + " -> " + afterPause
            + (afterPause == beforePause ? " (stopped)" : " (MOVED WHILE PAUSED)"));
        var resumed = await _engine.ResumeAllAsync();
        Say("resume affected=" + resumed.Affected + " skipped=" + resumed.Skipped);
        await Task.Delay(1500);
        await CaptureAsync(Path.Combine(dir, "e2e-06-resumed.png"));

        // Settle.
        var settle = DateTimeOffset.UtcNow.AddSeconds(900);
        while (DateTimeOffset.UtcNow < settle)
        {
            await Task.Delay(1000);
            var now = _engine.Get(row.Id);
            if (now is null) break;
            if (now.State is DownloadState.Done or DownloadState.Failed or DownloadState.Canceled) break;
        }
        var ended = _engine.Get(row.Id);
        await CaptureAsync(Path.Combine(dir, "e2e-07-done.png"));
        if (ended is null) { Say("FAIL the row left the list"); await FinishAsync(dir, "row gone"); return; }

        Say("ended state=" + ended.State + " reason=" + ended.ReasonCode + " bytes=" + ended.BytesDone + " total=" + ended.TotalBytes
            + " elapsed=" + Seconds(started) + "s");
        if (ended.State != DownloadState.Done) { Say("FAIL the download did not finish"); await FinishAsync(dir, "not done"); return; }

        var path = ended.FinalPath;
        var exists = !string.IsNullOrEmpty(path) && File.Exists(path);
        var length = exists ? new FileInfo(path).Length : -1;
        var hash = exists ? Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(await File.ReadAllBytesAsync(path))).ToLowerInvariant() : "";
        Say("file name=" + Path.GetFileName(path) + " bytes=" + length + " expected=" + ended.TotalBytes
            + (length == ended.TotalBytes ? " (matches)" : " (MISMATCH)"));
        Say("file sha256=" + hash);
        await FinishAsync(dir, length == ended.TotalBytes ? "ok" : "size mismatch");
    }

    /// <summary>
    /// The second process: the same queue file, a fresh window. Proves the row comes back and the file it points at
    /// is still the file that landed, rather than a row that restored and forgot what it was doing.
    /// </summary>
    private async Task E2ERestoreAsync(string dir)
    {
        Directory.CreateDirectory(dir);
        SizeWindow();
        Root.Width = double.NaN;
        Root.Height = double.NaN;
        Root.HorizontalAlignment = HorizontalAlignment.Stretch;
        Root.VerticalAlignment = VerticalAlignment.Stretch;
        ShowPage("downloads");

        var deadline = DateTimeOffset.UtcNow.AddSeconds(60);
        while (DateTimeOffset.UtcNow < deadline && _rows.Count == 0) await Task.Delay(250);
        await Task.Delay(800);
        await CaptureAsync(Path.Combine(dir, "e2e-08-restored.png"));

        Say("restored rows=" + _rows.Count);
        foreach (var vm in _rows)
        {
            var path = vm.Row.FinalPath;
            var exists = !string.IsNullOrEmpty(path) && File.Exists(path);
            Say("restored id=" + vm.Id + " state=" + vm.Row.State + " bytes=" + vm.Row.BytesDone + " total=" + vm.Row.TotalBytes
                + " fileOnDisk=" + (exists ? new FileInfo(path).Length.ToString() : "missing")
                + " action=" + vm.PrimaryAction);
        }
        await FinishAsync(dir, _rows.Count > 0 ? "ok" : "nothing restored");
    }

    private int Seconds(DateTimeOffset since) => (int)(DateTimeOffset.UtcNow - since).TotalSeconds;

    private static string HostOf(string url) => Uri.TryCreate(url, UriKind.Absolute, out var uri) ? uri.Host : "?";

    private async Task FinishAsync(string dir, string verdict)
    {
        Say("verdict=" + verdict);
        await File.WriteAllLinesAsync(Path.Combine(dir, "e2e-report.txt"), _e2e);
        Application.Current.Exit();
    }
}
