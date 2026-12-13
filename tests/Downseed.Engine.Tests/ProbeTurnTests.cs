using Downseed.Engine;
using Xunit;

namespace Downseed.Engine.Tests;

/// <summary>
/// The host's probe turn. One row at a time may ask a parked host, and the turn is handed on when that row ends
/// with a busy answer. Every other ending has to hand it on too, or the host keeps a turn nobody can use.
/// </summary>
public class ProbeTurnTests
{
    [Fact]
    public void AProbeTurnWhoseRowEndedBadly_IsTakenBackByTime()
    {
        var breaker = new BusyBreaker();
        var t0 = DateTimeOffset.UtcNow;
        const string host = "127.0.0.1";

        Assert.True(breaker.TryTakeProbe(host, "row-a", t0, out _));

        // Row A took the turn and then ended with something that is not a busy answer: a drop, a refusal, a
        // stall, a range loss, or the person removing the row. Nothing calls ReleaseProbe on those paths, and
        // the turn has no expiry, so an hour later the second row on the same host is still refused.
        var anHourLater = t0.AddHours(1);
        var allowed = breaker.TryTakeProbe(host, "row-b", anHourLater, out var wait);

        Assert.True(allowed,
            "an hour after the row holding the probe turn ended without releasing it, no other row on the host "
            + "may ask it: the turn has no expiry, so every other row on that host waits " + wait.TotalSeconds
            + "s and is pushed back again, for ever, with no bytes moving anywhere");
    }

    [Fact]
    public void AHostThatHealed_ForgetsTheTurnItWasHolding()
    {
        var breaker = new BusyBreaker();
        var t0 = DateTimeOffset.UtcNow;
        Assert.True(breaker.TryTakeProbe("127.0.0.1", "row-a", t0, out _));
        breaker.Healed("127.0.0.1");
        Assert.True(breaker.TryTakeProbe("127.0.0.1", "row-b", t0, out _),
            "a host that answered with a byte still refuses the next row the turn");
    }
}
