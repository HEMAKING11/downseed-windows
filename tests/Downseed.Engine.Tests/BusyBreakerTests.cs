using Downseed.Engine;
using Xunit;

namespace Downseed.Engine.Tests;

/// <summary>
/// The queue's count of busy stops. A per-row budget cannot bound a queue: forty rows at six looks each is two
/// hundred and forty requests at a host that is simply down, which is how a site ends up refusing the app.
/// </summary>
public sealed class BusyBreakerTests
{
    private static string NewFolder()
    {
        var dir = Path.Combine(Path.GetTempPath(), "downseed-busy-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(dir);
        return dir;
    }

    private static async Task<DownloadRow?> FindAsync(DownloadManager manager, string id) =>
        await Task.FromResult(manager.Get(id));

    [Fact]
    public void A_turn_that_was_never_used_expires_so_one_bad_row_cannot_freeze_the_host()
    {
        var breaker = new BusyBreaker();
        var now = DateTimeOffset.Now;

        // A row takes the turn and then ends badly - a drop, a stall, a refusal, a pause, a removal. Nothing
        // released it, so before this the turn was held for ever and every other row on the host was pushed
        // back every beat with no traffic at all, even after the host came back.
        Assert.True(breaker.TryTakeProbe("cdn.example", "row-a", now, out _));
        Assert.False(breaker.TryTakeProbe("cdn.example", "row-b", now.AddSeconds(BusyBreaker.ProbeWaitSeconds + 1), out _));

        // A turn is one request, and no request can still be running long after its own send bound. The bound
        // is asserted as a number, so a lease that is effectively infinite fails here instead of quietly
        // passing because the test asked for the same constant the code uses.
        Assert.True(BusyBreaker.ProbeLeaseSeconds <= 120,
            "the turn lease is " + BusyBreaker.ProbeLeaseSeconds + "s: a turn that never expires freezes the host");
        Assert.True(breaker.TryTakeProbe("cdn.example", "row-b", now.AddSeconds(120), out _));
    }

    [Fact]
    public void A_row_that_ends_hands_its_turn_back_to_the_queue()
    {
        var breaker = new BusyBreaker();
        var now = DateTimeOffset.Now;

        Assert.True(breaker.TryTakeProbe("cdn.example", "row-a", now, out _));
        // Only the holder can hand the turn back: a row that never had it must not be able to steal it.
        breaker.ReleaseProbeIfHeld("cdn.example", "row-b");
        Assert.False(breaker.TryTakeProbe("cdn.example", "row-b", now.AddSeconds(1), out _));

        breaker.ReleaseProbeIfHeld("cdn.example", "row-a");
        Assert.True(breaker.TryTakeProbe("cdn.example", "row-b", now.AddSeconds(BusyBreaker.ProbeWaitSeconds + 1), out _));
    }

    [Fact]
    public void The_hosts_count_is_shared_by_every_row_on_it_and_a_byte_clears_it()
    {
        var breaker = new BusyBreaker();
        var now = DateTimeOffset.Now;
        for (int i = 0; i < BusyBreaker.ParkStops - 1; i++) breaker.NoteStop("cdn.example");
        Assert.Equal(BusyBreaker.ParkStops - 1, breaker.StopsOn("cdn.example"));
        Assert.Equal(BusyBreaker.ParkStops, breaker.NoteStop("cdn.example"));
        Assert.Equal(0, breaker.StopsOn("other.example"));

        // One probe at a time, one beat per host: the second row asking is told to wait, not to ask.
        Assert.True(breaker.TryTakeProbe("cdn.example", "row-a", now, out _));
        Assert.False(breaker.TryTakeProbe("cdn.example", "row-b", now, out var wait));
        Assert.True(wait > TimeSpan.Zero);
        breaker.ReleaseProbe("cdn.example");
        Assert.False(breaker.TryTakeProbe("cdn.example", "row-b", now, out var beat));
        Assert.True(beat > TimeSpan.Zero, "the beat must hold even after the turn is handed on");
        Assert.True(breaker.TryTakeProbe("cdn.example", "row-b", now.AddSeconds(BusyBreaker.ProbeWaitSeconds), out _));

        // A byte arrived: the host is answering, so everything remembered about it is history.
        breaker.Healed("cdn.example");
        Assert.Equal(0, breaker.StopsOn("cdn.example"));
        Assert.False(breaker.Knows("cdn.example"));
    }

    [Fact]
    public void The_shared_rung_climbs_and_every_row_on_the_host_waits_for_the_same_moment()
    {
        var breaker = new BusyBreaker();
        var now = DateTimeOffset.Now;
        var first = breaker.RungAt("cdn.example", now, RetryLadder.BusyDelays);
        var second = breaker.RungAt("cdn.example", now, RetryLadder.BusyDelays);
        Assert.Equal(first, second);   // one wave, not one per row
        Assert.True(first > now);

        var next = breaker.RungAt("cdn.example", first, RetryLadder.BusyDelays);
        Assert.True(next > first, "the rung climbs once it is used");
    }

    [Fact]
    public async Task Forty_rows_against_a_refusing_host_are_bounded_by_the_queue_not_by_the_rows()
    {
        var body = TestMedia.Mp4(mediaBytes: 64 * 1024);
        await using var server = new FakeFileServer(body) { RefuseWithStatus = 429, RefuseCount = int.MaxValue };
        var folder = NewFolder();
        var queue = Path.Combine(folder, "queue.json");
        await using var manager = new DownloadManager(new EngineSettings { Folder = folder, FilesAtOnce = 5, QueueFile = queue }, queue);
        await manager.StartAsync();

        var ids = new List<string>();
        for (int i = 0; i < 40; i++)
        {
            var row = await manager.AddAsync(new DownloadRequest { Url = server.UrlFor($"film-{i}.mp4"), Title = $"film {i}", Folder = folder });
            ids.Add(row.Id);
        }

        await Task.Delay(8000);
        int early = Volatile.Read(ref server.Requests);
        await Task.Delay(14000);
        int late = Volatile.Read(ref server.Requests) - early;
        int total = Volatile.Read(ref server.Requests);

        // The first look each row takes is unavoidable: forty rows are forty first requests. What must not
        // happen is the queue spending a per-row allowance on top of that, which is what bans an app.
        Assert.True(total <= 40 + 20, $"the host was asked {total} times by forty rows");
        Assert.True(late <= 8, $"the host was asked {late} times in the last 14 s by rows it had already refused");

        // And the rows are parked, not silently failed: the person still has forty rows with their press.
        int parked = ids.Select(id => manager.Get(id)).Count(r => r is not null && r.State == DownloadState.Paused);
        Assert.True(parked >= 30, $"only {parked} of the forty rows are parked");
        var one = manager.Get(ids[0])!;
        Assert.Equal("host_busy_parked", one.ReasonCode);
        Assert.True(one.CanResume);
    }
}
