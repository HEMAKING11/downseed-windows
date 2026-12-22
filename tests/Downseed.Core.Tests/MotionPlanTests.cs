using Downseed.Core;
using Xunit;

namespace Downseed.Core.Tests;

/// <summary>
/// The running row's pulse, proven where it can be proven. The Windows runner reports animations off (its session has
/// no desktop), so `Motion.Pulse` returns nothing there and no frame can show a breathing fill - main accepted this
/// test as the proof instead of a frame on 2026-12-22. What is tested is the recipe: the two opacities, the 1600ms, the
/// auto-reverse, and the three conditions that must all hold before a fill is allowed to pulse at all.
/// </summary>
public class MotionPlanTests
{
    [Fact]
    public void The_breath_is_the_one_the_style_document_describes()
    {
        Assert.Equal(0.82, MotionPlan.PulseFrom);
        Assert.Equal(1.0, MotionPlan.PulseTo);
        Assert.Equal(1600, MotionPlan.PulseMilliseconds);
        Assert.True(MotionPlan.PulseAutoReverse);
    }

    [Fact]
    public void A_fill_pulses_only_when_motion_running_and_focus_all_hold()
    {
        Assert.True(MotionPlan.ShouldPulse(motionEnabled: true, rowRunning: true, windowFocused: true));

        // The person's setting outranks the design: with animations off nothing breathes, whatever else is true.
        Assert.False(MotionPlan.ShouldPulse(motionEnabled: false, rowRunning: true, windowFocused: true));
        Assert.False(MotionPlan.ShouldPulse(motionEnabled: false, rowRunning: false, windowFocused: false));

        // A row that is not transferring must not look like it is, and neither must one behind another application.
        Assert.False(MotionPlan.ShouldPulse(motionEnabled: true, rowRunning: false, windowFocused: true));
        Assert.False(MotionPlan.ShouldPulse(motionEnabled: true, rowRunning: true, windowFocused: false));
    }

    [Fact]
    public void The_breath_never_leaves_the_fill_fully_invisible()
    {
        // A dim end below a half would read as a row that keeps disappearing; the style document's 0.82 is a breath and
        // not a blink, and this is the number a later edit must not quietly lower.
        Assert.True(MotionPlan.PulseFrom >= 0.8);
        Assert.True(MotionPlan.PulseTo > MotionPlan.PulseFrom);
    }
}
