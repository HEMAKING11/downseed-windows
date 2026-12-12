using System.Diagnostics;
using Downseed.Engine;
using Xunit;

namespace Downseed.Core.Tests;

/// <summary>
/// The gate: a row may say «عندك», and a row may say done, only when a real file is on disk at the recorded
/// length. Everything here is driven the way the batch dialog drives the engine.
/// </summary>
public class DiskTruthTests
{
    private static string NewRoot()
    {
        var root = Path.Combine(Path.GetTempPath(), "gate-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(root);
        return root;
    }

    private static string Esc(string s) => s.Replace("\\", "\\\\").Replace("\"", "\\\"");

    /// <summary>What the batch dialog sends: the show's title with the episode marker, the label the row shows.</summary>
    private static DownloadRequest Episode(string url, string folder, int number, long size = 0)
        => new()
        {
            Url = url,
            PageUrl = "http://127.0.0.1/selary/series-season-4/episode-" + number,
            Title = "مسلسل الهيبة S04E0" + number,
            Quality = "480p",
            Folder = folder,
            GroupKey = "مسلسل الهيبة",
            Season = 4,
            Episode = number,
            EpisodeLabel = "S04E0" + number,
            ExpectedSize = size,
        };

    private static async Task<bool> WaitUntil(Func<bool> condition, int milliseconds)
    {
        var sw = Stopwatch.StartNew();
        while (sw.ElapsedMilliseconds < milliseconds)
        {
            if (condition()) return true;
            await Task.Delay(50);
        }
        return condition();
    }

    /// <summary>
    /// A record with no recorded length is not a claim about any file: it used to answer for whatever happened
    /// to sit at its path, so a 12-byte stub read as the episode he already has.
    /// </summary>
    [Fact]
    public async Task ARecordWithNoRecordedSize_DoesNotClaimAnyFileAtItsPath()
    {
        var root = NewRoot();
        var folder = Path.Combine(root, "out");
        Directory.CreateDirectory(folder);
        var queue = Path.Combine(root, "queue.json");
        var path = Path.Combine(folder, "episode-4.mp4");
        File.WriteAllBytes(path, new byte[12]);
        File.WriteAllText(queue, "{\"version\":2,\"jobs\":[],\"history\":[{\"id\":\"old1\",\"name\":\"episode-4\",\"title\":\"Episode 4\","
            + "\"destDir\":\"" + Esc(folder) + "\",\"finalPath\":\"" + Esc(path) + "\",\"status\":\"done\",\"quality\":\"480p\","
            + "\"pageUrl\":\"http://127.0.0.1/selary/series-season-4/episode-4\",\"groupKey\":\"مسلسل الهيبة\",\"season\":4,"
            + "\"episodeLabel\":\"S04E04\",\"episode\":4,\"completedAt\":\"2026-12-12T09:00:00+02:00\"}]}");

        await using var manager = new DownloadManager(
            new EngineSettings { Folder = folder, FilesAtOnce = 1, Connections = 2 }, queue);
        await manager.StartAsync();
        var have = manager.FindCompletedByPage("http://127.0.0.1/selary/series-season-4/episode-4", 4);
        await manager.ShutdownAsync();

        Assert.True(have is null,
            "a record with no recorded length claims the 12-byte stub at " + path + " as the episode, so the list says «عندك» for a file that is not the episode");
    }

    /// <summary>
    /// Three episodes of one show, named the way the dialog names them: one folder, three files, three finishes.
    /// Without the episode marker in the name all three resolve to one name and one of them is lost.
    /// </summary>
    [Fact]
    public async Task ThreeEpisodesOfOneShow_AllFinishInOneFolder()
    {
        // One episode per manager, one manager after another: the fixture servers all answer on 127.0.0.1, so
        // three of them at once look like one host to the engine's per-host budget, and the thing under test
        // here is the file name in one folder, not the connection budget.
        using var server = new FakeRangeServer { Total = 2L * 1024 * 1024, DelayPerChunkMs = 2 };
        var root = NewRoot();
        var folder = Path.Combine(root, "out");
        Directory.CreateDirectory(folder);
        var queue = Path.Combine(root, "queue.json");
        var states = new List<string>();

        for (var i = 1; i <= 3; i++)
        {
            await using var manager = new DownloadManager(
                new EngineSettings { Folder = folder, FilesAtOnce = 1, Connections = 1 }, queue);
            await manager.StartAsync();
            var row = await manager.AddAsync(Episode(server.Url, folder, i));
            await WaitUntil(() => manager.Get(row.Id)!.State is DownloadState.Done or DownloadState.Failed
                                   or DownloadState.Canceled or DownloadState.Paused, 60000);
            var done = manager.Get(row.Id)!;
            states.Add("S04E0" + i + "=" + done.State + (done.ReasonCode.Length > 0 ? "(" + done.ReasonCode + ")" : ""));
            await manager.ShutdownAsync();
        }

        var seriesFolder = Path.Combine(folder, "مسلسل الهيبة");
        var files = Directory.Exists(seriesFolder) ? Directory.GetFiles(seriesFolder) : Array.Empty<string>();
        var summary = string.Join(", ", states);

        Assert.True(states.All(x => x.EndsWith("=Done", StringComparison.Ordinal)),
            "three episodes of one show did not all finish: " + summary);
        Assert.True(files.Length == 3,
            "three finished episodes left " + files.Length + " file(s) in the series folder: " + summary
            + " -> " + string.Join(" | ", files.Select(Path.GetFileName)));
    }
}
