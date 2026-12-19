using System.Text.Json.Nodes;
using Downseed.Engine;
using Xunit;

namespace Downseed.Engine.Tests;

/// <summary>
/// The chunk plan is decided once, when the file starts, and the connection count never re-cuts it afterwards. This
/// is the guard for raising the ceiling: a plan re-cut at resume asks for the tail of a part it already holds, and
/// the wire shows a resume that costs more than what was missing (measured on a branch that raised the count: 3.54 MB
/// fetched for 1.93 MB missing, 1.83x). The setting at resume is a different number on purpose.
/// </summary>
public sealed class ResumePlanTests
{
    private static async Task<DownloadRow> WaitFor(DownloadManager manager, string id, Func<DownloadRow, bool> match, int seconds = 180)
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

    [Fact]
    public async Task A_resume_at_a_different_connection_count_does_not_re_cut_the_plan()
    {
        // Sized so the pause cannot race the finish. The fixture used to be 8 MB at 4 MB/s with the pause taken at
        // 5 MB: two seconds of transfer and less than one second between the pause and the end, so on a loaded runner
        // the row finished first and the test then failed on numbers that were right for a finished file. At 32 MB and
        // 2 MB/s the pause is taken with thirteen seconds of file still to come, and the assertions below refuse a run
        // where the row had already finished - so a race fails loudly instead of passing for the wrong reason.
        var body = TestMedia.Mp4(mediaBytes: 32 * 1024 * 1024);
        await using var server = new FakeFileServer(body) { ThrottleBytesPerSecond = 2 * 1024 * 1024 };
        var folder = TestFolders.New("resume-plan");
        Directory.CreateDirectory(folder);
        var queue = Path.Combine(folder, "queue.json");

        long claimed;
        string id;
        {
            await using var first = new DownloadManager(
                new EngineSettings { Folder = folder, QueueFile = queue, ConnectionsPerFile = 8 }, queue);
            await first.StartAsync();
            var row = await first.AddAsync(new DownloadRequest { Url = server.UrlFor("movie.mp4"), Title = "movie.mp4", Folder = folder });
            id = row.Id;
            var deadline = DateTime.UtcNow.AddSeconds(90);
            while (DateTime.UtcNow < deadline && first.Get(id)!.BytesDone < 6 * 1024 * 1024) await Task.Delay(25);
            var atPause = first.Get(id)!;
            Assert.True(atPause.State == DownloadState.Running,
                "the row was " + atPause.State + " when the pause was pressed, so the pause proved nothing about a transfer in flight");
            await first.PauseAsync(id);
            await WaitFor(first, id, r => r.State is DownloadState.Paused, 60);
            await first.ShutdownAsync();
            claimed = JsonNode.Parse(File.ReadAllText(queue))!["jobs"]![0]!["bytes"]!.GetValue<long>();
            Assert.True(claimed > 0 && claimed < body.Length,
                "the record claims " + claimed + " of " + body.Length + ", which is not a paused transfer");
        }

        // The person comes back with a different number in Settings. The plan already on the disk is the plan.
        long servedBefore = Interlocked.Read(ref server.ServedBytes);
        await using var second = new DownloadManager(
            new EngineSettings { Folder = folder, QueueFile = queue, ConnectionsPerFile = 2 }, queue);
        await second.StartAsync();
        var restored = second.Rows.Single();
        Assert.Equal(claimed, restored.BytesDone);

        await second.ResumeAsync(id);
        var done = await WaitFor(second, id, r => r.State is DownloadState.Done or DownloadState.Failed);
        Assert.Equal(DownloadState.Done, done.State);

        long served = Interlocked.Read(ref server.ServedBytes) - servedBefore;
        Assert.True(served <= body.Length - claimed + 1024 * 1024,
            "the resume fetched " + served + " for the " + (body.Length - claimed) + " that were missing"
            );
        Assert.Equal(Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(body)),
                     Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(await File.ReadAllBytesAsync(done.FinalPath))));
    }
}
