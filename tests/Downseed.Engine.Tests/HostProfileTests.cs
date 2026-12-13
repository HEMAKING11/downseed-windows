using Downseed.Engine;
using Xunit;

namespace Downseed.Engine.Tests;

/// <summary>
/// The host profile is a small file that is read on every launch, so its two rules are pinned here directly,
/// with the debounce forced out of the way: the table is bounded, and one busy answer is not a measurement.
/// </summary>
public sealed class HostProfileTests
{
    private static string NewPath()
    {
        var dir = Path.Combine(Path.GetTempPath(), "downseed-hosts-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(dir);
        return Path.Combine(dir, "hosts.json");
    }

    [Fact]
    public void The_table_is_bounded_and_drops_the_host_that_has_gone_longest_unused()
    {
        var path = NewPath();
        var hosts = new HostProfiles(path);
        for (int i = 0; i < 2000; i++)
        {
            hosts.RecordProbe("edge-" + i + ".cdn.example", ranged: true, size: 1024);
            // force the write so the file reflects the table, not the debounce
            if (i % 500 == 0) hosts.Save(force: true);
        }
        hosts.Save(force: true);

        Assert.True(new FileInfo(path).Length < 200_000,
            "the host table grew to " + new FileInfo(path).Length + " bytes for 2000 hosts");

        var reloaded = new HostProfiles(path);
        // the newest hosts are the ones still known, the oldest were evicted
        Assert.True(reloaded.Ranged("edge-1999.cdn.example") is true);
        Assert.Null(reloaded.Ranged("edge-0.cdn.example"));
    }

    [Fact]
    public void One_busy_answer_is_not_written_down_as_a_ceiling()
    {
        var path = NewPath();
        var hosts = new HostProfiles(path);
        hosts.RecordProbe("edge.example", ranged: true, size: 1024);
        hosts.Save(force: true);
        Assert.Equal(ConnPolicy.Max, new HostProfiles(path).Cap("edge.example"));

        // one refusal, as one 503 in one chunk produces
        hosts.Refused("edge.example", ConnPolicy.Start);
        hosts.Save(force: true);
        Assert.Equal(ConnPolicy.Max, new HostProfiles(path).Cap("edge.example"));

        // three at the same count is a measurement, and it is written down
        hosts.Refused("edge.example", ConnPolicy.Start);
        hosts.Refused("edge.example", ConnPolicy.Start);
        hosts.Save(force: true);
        Assert.Equal(ConnPolicy.Start - 1, new HostProfiles(path).Cap("edge.example"));
    }
}
