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
        // One server per episode: three concurrent downloads off one fixture server was the server's limit,
        // not the engine's, and the thing under test here is the file name in one folder.
        using var one = new FakeRangeServer { Total = 2L * 1024 * 1024, DelayPerChunkMs = 5 };
        using var two = new FakeRangeServer { Total = 2L * 1024 * 1024, DelayPerChunkMs = 5 };
        using var three = new FakeRangeServer { Total = 2L * 1024 * 1024, DelayPerChunkMs = 5 };
        var urls = new[] { one.Url, two.Url, three.Url };
        var root = NewRoot();
        var folder = Path.Combine(root, "out");
        Directory.CreateDirectory(folder);
        await using var manager = new DownloadManager(
            // One connection per job: the fixture server answers one connection at a time, and the thing under
            // test is the file name in one folder, not the segmented path.
            new EngineSettings { Folder = folder, FilesAtOnce = 3, Connections = 1 }, Path.Combine(root, "queue.json"));
        await manager.StartAsync();

        // The same show, the same folder, three episodes named the way the dialog names them.
        for (var i = 1; i <= 3; i++) await manager.AddAsync(Episode(urls[i - 1], folder, i));
        await WaitUntil(() => manager.Rows.All(r => r.State is DownloadState.Done or DownloadState.Failed
                                                   or DownloadState.Canceled or DownloadState.Paused), 60000);
        var states = string.Join(", ", manager.Rows.Select(r => r.EpisodeLabel + "=" + r.State
            + (r.ReasonCode.Length > 0 ? "(" + r.ReasonCode + ")" : "")));
        var finished = manager.Rows.Count(r => r.State == DownloadState.Done);
        var seriesFolder = Path.Combine(folder, "مسلسل الهيبة");
        var files = Directory.Exists(seriesFolder) ? Directory.GetFiles(seriesFolder).Length : 0;
        await manager.ShutdownAsync();

        Assert.True(finished == 3, "three episodes of one show did not all finish: " + states);
        Assert.True(files == 3, "three finished episodes left " + files + " file(s) in the series folder: " + states);
    }
}
