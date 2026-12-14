using System.Reflection;
using Downseed.Engine;
using Xunit;

namespace Downseed.Engine.Tests;

/// <summary>
/// Connections per file: a setting the person can set, clamped, and only ever a ceiling. The policy keeps the last
/// word on the way down, because a host that refuses four connections is asked for three, then two, then one.
/// </summary>
public sealed class ConnectionsOverrideTests
{
    private static string NewFolder()
    {
        var dir = TestFolders.New("conn");
        Directory.CreateDirectory(dir);
        return dir;
    }

    private static async Task<DownloadRow> WaitFor(DownloadManager manager, string id, Func<DownloadRow, bool> match, int seconds = 90)
    {
        var deadline = DateTime.UtcNow.AddSeconds(seconds);
        DownloadRow? last = null;
        while (DateTime.UtcNow < deadline)
        {
            last = manager.Get(id);
            if (last is not null && match(last)) return last;
            await Task.Delay(25);
        }
        throw new TimeoutException("the row never reached the expected state: " + (last?.StatusKey ?? "missing"));
    }

    private static object JobOf(DownloadManager manager, string id)
    {
        var field = typeof(DownloadManager).GetField("_jobs", BindingFlags.NonPublic | BindingFlags.Instance)!;
        foreach (var j in (System.Collections.IEnumerable)field.GetValue(manager)!)
            if (j is not null && (string)j.GetType().GetProperty("Id")!.GetValue(j)! == id) return j;
        throw new InvalidOperationException("no job for row " + id);
    }

    private static int PeakOf(DownloadManager manager, string id) =>
        (int)JobOf(manager, id).GetType().GetProperty("PeakConnections")!.GetValue(JobOf(manager, id))!;

    /// <summary>A file big enough to be split into several chunks, so the count can actually be reached.</summary>
    private static async Task<(DownloadState State, int Peak)> Download(int connections)
    {
        var body = TestMedia.Mp4(mediaBytes: 20 * 1024 * 1024);
        await using var server = new FakeFileServer(body);
        var folder = NewFolder();
        var queue = Path.Combine(folder, "queue.json");
        var settings = new EngineSettings { Folder = folder, QueueFile = queue, ConnectionsPerFile = connections };
        await using var manager = new DownloadManager(settings, queue);
        await manager.StartAsync();

        var row = await manager.AddAsync(new DownloadRequest { Url = server.UrlFor("film.mp4"), Title = "film", Folder = folder });
        var done = await WaitFor(manager, row.Id, r => r.State is DownloadState.Done or DownloadState.Failed);
        return (done.State, PeakOf(manager, row.Id));
    }

    [Fact]
    public async Task One_connection_means_one_connection()
    {
        var (state, peak) = await Download(1);
        Assert.Equal(DownloadState.Done, state);
        Assert.Equal(1, peak);
    }

    [Fact]
    public async Task The_setting_is_a_ceiling_the_download_never_exceeds()
    {
        foreach (int asked in new[] { 2, 3 })
        {
            var (state, peak) = await Download(asked);
            Assert.Equal(DownloadState.Done, state);
            Assert.True(peak <= asked, "asked for " + asked + " connections and used " + peak);
            Assert.True(peak >= 1);
        }
    }

    [Fact]
    public async Task A_setting_above_the_clamp_is_clamped_not_obeyed()
    {
        // The ceiling is eight now, not four: the person may ask for anything up to eight, and nine is asked for as
        // eight rather than obeyed or ignored.
        var (state, peak) = await Download(9);
        Assert.Equal(DownloadState.Done, state);
        Assert.True(peak <= 8, "a setting of 9 was obeyed: " + peak + " connections");
        Assert.True(peak > 1, "a setting of 9 was ignored instead of being held at the ceiling: " + peak);
    }

    [Fact]
    public async Task Zero_leaves_the_policy_alone_and_the_download_still_lands()
    {
        var (state, peak) = await Download(0);
        Assert.Equal(DownloadState.Done, state);
        Assert.True(peak >= 1);
    }
}
