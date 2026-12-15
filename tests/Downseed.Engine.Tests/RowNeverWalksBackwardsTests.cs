using Downseed.Engine;
using Xunit;

namespace Downseed.Engine.Tests;

/// <summary>
/// A download screen's worst moment is a number that goes backwards on a transfer that is fine.
///
/// Measured by the walker 2026-12-15: a healthy row walked 196 MB, 200 MB, then 0% and 2%. The wire proved the file
/// was fetched once, so nothing was reloaded - the plan was rebuilt under the row and the row took its progress from
/// the plan instead of from the bytes it already had. These two tests pin the rule that closes it: the number a row
/// shows is the highest it has reached, and it falls only where the bytes themselves are given up.
/// </summary>
public sealed class RowNeverWalksBackwardsTests
{
    [Fact]
    public void A_replan_under_a_row_does_not_take_its_progress_back_to_zero()
    {
        var job = new Job(new DownloadRequest { Url = "https://example.invalid/film.mp4", Title = "film.mp4" }, TestFolders.New("no-backwards"));
        job.State = DownloadState.Running;
        job.Total = 200_000_000;
        job.SizeKnown = true;
        // The bytes are on the disk, which is the only place the number is allowed to come from.
        job.Chunks.Add(new Chunk(0, 199_999_999, 200_000_000));
        job.BytesDone = 196_000_000;
        job.BytesDone = 200_000_000;

        // What a plan does when it decides to start the part again: it writes its own zero over the row.
        job.BytesDone = 0;

        // The repair is where the wrong number came from: a re-plan counts what is on the disk (Recount), and the row
        // is whole again. This is the rule as it stands on 2026-12-15 - the shown number is the bytes the row holds,
        // and the floor that used to sit over the answer was taken out because it kept climbing over a dead socket.
        job.Recount();

        var row = job.Snapshot(DateTimeOffset.UtcNow);
        Assert.Equal(200_000_000, row.BytesDone);
        Assert.Equal(1.0, row.Progress, 3);
    }

    [Fact]
    public void Giving_the_bytes_up_is_the_one_thing_that_takes_the_number_back()
    {
        var job = new Job(new DownloadRequest { Url = "https://example.invalid/film.mp4", Title = "film.mp4" }, TestFolders.New("no-backwards"));
        job.State = DownloadState.Running;
        job.Total = 200_000_000;
        job.SizeKnown = true;
        job.BytesDone = 196_000_000;
        job.RecordedBytes = 196_000_000;

        // A part that was deleted, cut short, or belongs to a version the server no longer has: the bytes are gone,
        // so the number goes with them, and so does the record's memory of them.
        job.ForgetBytes();

        var row = job.Snapshot(DateTimeOffset.UtcNow);
        Assert.Equal(0, row.BytesDone);
        Assert.Equal(0, job.RecordedBytes);
        Assert.Equal(0.0, row.Progress, 3);
    }

    [Fact]
    public async Task A_dropped_connection_never_reports_less_than_the_row_already_had()
    {
        var folder = TestFolders.New("no-backwards");
        var body = TestMedia.Mp4(mediaBytes: 256 * 1024);
        var queue = Path.Combine(folder, "queue.json");
        await using var server = new FakeFileServer(body) { ThrottleBytesPerSecond = 256 * 1024 };
        await using var manager = new DownloadManager(new EngineSettings { Folder = folder, QueueFile = queue }, queue);
        await manager.StartAsync();

        var backwards = new List<string>();
        long highest = 0;
        manager.RowChanged += (_, row) =>
        {
            if (row.State is DownloadState.Done or DownloadState.Failed or DownloadState.Canceled) return;
            if (row.BytesDone < highest)
                lock (backwards) backwards.Add(highest + " -> " + row.BytesDone + " while " + row.State);
            if (row.BytesDone > highest) highest = row.BytesDone;
        };

        var row = await manager.AddAsync(new DownloadRequest
        {
            Url = server.UrlFor("film.mp4"), Title = "film", Folder = folder, ExpectedSize = body.Length,
        });

        await WaitFor(manager, row.Id, r => r.BytesDone > 0, 60);
        server.Dead = true;
        await WaitFor(manager, row.Id, r => r.State == DownloadState.Retrying, 60);
        server.Dead = false;
        await WaitFor(manager, row.Id, r => r.State == DownloadState.Done, 180);

        List<string> seen;
        lock (backwards) seen = backwards.ToList();
        Assert.True(seen.Count == 0, "the row went backwards: " + string.Join(" | ", seen));
    }

    private static async Task<DownloadRow> WaitFor(DownloadManager manager, string id, Func<DownloadRow, bool> match, int seconds)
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
}
