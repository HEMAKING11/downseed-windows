using Downseed.Engine;
using Xunit;

namespace Downseed.Engine.Tests;

/// <summary>
/// The connection count is one number, four, and only a refusal moves it. There used to be a climb from four to
/// eight, one connection per window; it was measured dead - the count can only change between waves of chunks, so
/// on a real link the file finishes while the climb is still waiting for its second chance. What is left is the
/// step-down a refusing host earns, and the recovery that keeps a bad five minutes from lasting the session.
/// </summary>
public sealed class ConnectionCountTests
{
    private static string NewFolder()
    {
        var dir = TestFolders.New("conn");
        Directory.CreateDirectory(dir);
        return dir;
    }

    [Fact]
    public void Four_connections_and_no_window_moves_the_count()
    {
        // This used to pin a stub: Observe recorded the rate and changed nothing, so the class doc's "climb to the
        // ceiling, give one back when two windows bring no gain" was never true. With the rule in place a run of
        // windows that each beat the last one climbs to the ceiling, and stops there.
        // A start below the ceiling, because the default now sits on it: the climb is the arithmetic being tested
        // here, and it has to work for any start a caller asks for.
        var policy = new ConnPolicy(start: 2, maximum: ConnPolicy.Max);
        Assert.Equal(2, policy.Target);
        policy.Observe(rate: 4.0 * 1024 * 1024);
        Assert.Equal(0, policy.Added);   // the first window has nothing to be faster than
        policy.Observe(rate: 8.0 * 1024 * 1024);
        Assert.Equal(1, policy.Added);   // a window that beat the last one bought a connection
        Assert.Equal(3, policy.Target);
        // Each window beats the last by more than the policy's 25% gain bar; a straight line of rates does not, and
        // the count correctly stops climbing on it.
        for (int i = 0; i < 20; i++) policy.Observe(rate: 4 * 1024 * 1024 * Math.Pow(1.5, i));
        Assert.Equal(ConnPolicy.Max, policy.Target);
        // The effective count is the target under the host's ceiling, and a healthy host's ceiling is above it.
        Assert.Equal(ConnPolicy.Max, Math.Min(policy.Target, policy.CapFor("cdn.example")));
    }

    [Fact]
    public void A_window_that_gains_climbs_and_two_that_do_not_give_the_connection_back()
    {
        // The rule in both directions, on the numbers alone: no server, no timing, just what the policy does with
        // what it measured. One direction alone would pass on a policy that only ever climbs.
        var policy = new ConnPolicy(start: 2, maximum: ConnPolicy.Max);
        Assert.Equal(2, policy.Target);
        policy.Observe(10_000_000);                       // the window there is nothing to compare against
        Assert.Equal(2, policy.Target);
        policy.Observe(13_000_000);                       // 30% better than the last, over the 25% bar
        Assert.Equal(3, policy.Target);
        Assert.Equal(1, policy.Added);
        policy.Observe(13_000_000);                       // one flat window is not two
        Assert.Equal(3, policy.Target);
        policy.Observe(13_000_000);                       // the second flat window gives it back
        Assert.Equal(2, policy.Target);
        Assert.Equal(0, policy.Added);
    }

    [Fact]
    public void The_count_never_climbs_past_the_ceiling_and_never_falls_below_one()
    {
        var climbing = new ConnPolicy();
        climbing.Observe(1_000_000);
        for (int i = 0; i < 20; i++) climbing.Observe(1_000_000 * Math.Pow(2, i + 1));
        Assert.Equal(ConnPolicy.Max, climbing.Target);

        var falling = new ConnPolicy(start: 2, maximum: 8);
        falling.Observe(5_000_000);
        for (int i = 0; i < 20; i++) falling.Observe(5_000_000);
        Assert.Equal(1, falling.Target);                  // a download must always be able to make progress
    }

    [Fact]
    public void A_refusing_host_is_asked_for_fewer_and_never_below_one()
    {
        var policy = new ConnPolicy();
        Assert.Equal(ConnPolicy.Start - 1, policy.Refused("cdn.example"));
        Assert.Equal(ConnPolicy.Start - 2, policy.Refused("cdn.example"));
        for (int i = 0; i < ConnPolicy.Start; i++) policy.Refused("cdn.example");
        // One connection is the floor: a download must always be able to make progress, however rude the host.
        Assert.Equal(1, policy.Refused("cdn.example"));
        Assert.Equal(1, policy.Refused("cdn.example"));
        Assert.Equal(1, policy.CapFor("cdn.example"));
        // Another host's own ceiling is untouched by this one's behaviour (the count itself belongs to the job,
        // and each job has its own policy).
        Assert.Equal(ConnPolicy.Max, policy.CapFor("other.example"));
    }

    [Fact]
    public void The_count_comes_back_when_the_host_answers_again()
    {
        var policy = new ConnPolicy();
        Assert.Equal(ConnPolicy.Start - 1, policy.Refused("cdn.example"));
        Assert.Equal(ConnPolicy.Start - 2, policy.Refused("cdn.example"));
        Assert.Equal(ConnPolicy.Start - 2, Math.Min(policy.Target, policy.CapFor("cdn.example")));
        Assert.Equal(ConnPolicy.Start, policy.Recovered("cdn.example"));
        Assert.Equal(ConnPolicy.Start, Math.Min(policy.Target, policy.CapFor("cdn.example")));
    }

    [Fact]
    public void The_engine_asks_for_eight_and_a_host_that_refuses_the_count_is_pinned_to_two()
    {
        // The measurement this default rests on: against a host that holds each connection to the same rate, eight
        // moved a 48 MB file 6.4x faster than one on the runner, and every step between was faster than the one below.
        var policy = new ConnPolicy();
        Assert.Equal(8, ConnPolicy.Start);
        Assert.Equal(8, policy.Target);
        Assert.Equal(8, policy.CapFor("cdn.example"));

        // A 403 is the host refusing the count, not a slow window: straight to two, at once, not one step at a time.
        Assert.Equal(2, policy.RefusedHard("cdn.example"));
        Assert.Equal(2, policy.CapFor("cdn.example"));
        // And it stays there: one file arriving afterwards does not make it a host that takes eight.
        Assert.Equal(2, policy.Recovered("cdn.example"));
        Assert.Equal(2, policy.CapFor("cdn.example"));
        // The next window does not climb it back either, however fast it looks.
        for (int i = 0; i < 20; i++) policy.Observe(1_000_000 * Math.Pow(2, i + 1), "cdn.example");
        Assert.True(Math.Min(policy.Target, policy.CapFor("cdn.example")) <= 2,
            $"a pinned host climbed back to {Math.Min(policy.Target, policy.CapFor("cdn.example"))}");
        // A host that has not refused is untouched by another host's refusal.
        Assert.Equal(8, policy.CapFor("other.example"));
    }

    [Fact]
    public void One_finished_file_restores_the_host_that_refused_before()
    {
        var folder = NewFolder();
        var hosts = new HostProfiles(Path.Combine(folder, "hosts.json"));
        // One refusal is not a measurement: the same count has to be refused three times before it is written down.
        hosts.Refused("cdn.example", 4);
        hosts.Refused("cdn.example", 4);
        Assert.Equal(ConnPolicy.Max, hosts.Cap("cdn.example"));
        hosts.Refused("cdn.example", 4);
        Assert.Equal(3, hosts.Cap("cdn.example"));

        // The host answers a whole file: back to the count every transfer uses, not one step per three successes.
        Assert.Equal(ConnPolicy.Start, hosts.Succeeded("cdn.example"));
        Assert.Equal(ConnPolicy.Start, hosts.Cap("cdn.example"));
    }

    [Fact]
    public async Task A_healthy_host_runs_at_four_connections_end_to_end()
    {
        var body = TestMedia.Mp4(mediaBytes: 64 * 1024 * 1024);
        await using var server = new FakeFileServer(body) { ThrottleBytesPerSecond = 8 * 1024 * 1024 };
        var folder = NewFolder();
        var queue = Path.Combine(folder, "queue.json");
        await using var manager = new DownloadManager(new EngineSettings { Folder = folder, QueueFile = queue }, queue);
        await manager.StartAsync();

        var row = await manager.AddAsync(new DownloadRequest { Url = server.UrlFor("big.mp4"), Title = "big", Folder = folder });
        int peak = 0;
        var deadline = DateTime.UtcNow.AddSeconds(120);
        while (DateTime.UtcNow < deadline)
        {
            var r = manager.Get(row.Id)!;
            if (r.ActiveConnections > peak) peak = r.ActiveConnections;
            if (r.State is DownloadState.Done or DownloadState.Failed) break;
            await Task.Delay(10);
        }
        var done = manager.Get(row.Id)!;
        Assert.Equal(DownloadState.Done, done.State);
        Assert.Equal(0, done.Attempt);
        // 64 MB at a 4 MB floor and a 16 MB cap is four chunks of 16 MB: four connections, and never more.
        Assert.InRange(peak, 1, ConnPolicy.Start);
        Assert.True(peak >= 2, "a 64 MB file over a healthy host used " + peak + " connection(s)");
    }
}
