namespace Downseed.Core;

/// <summary>
/// The numbers and the rule of the app's only looping animation: the running row's fill, breathing between 0.82 and
/// 1.0 at 1600ms. They live here, in the project a test can run without a window, because the runner cannot show the
/// pulse: its session reports animations off, so a frame of a breathing fill is impossible there and a still of a fill
/// that is not breathing proves nothing. What can be proven is the recipe itself - the numbers, and the three
/// conditions the style document puts on it.
///
/// The window builds its storyboard from these; the rule is asked before it builds one at all.
/// </summary>
public static class MotionPlan
{
    /// <summary>The dim end of the breath, as an opacity the fill is drawn at.</summary>
    public const double PulseFrom = 0.82;

    /// <summary>The bright end: the fill at full opacity, which is what it is at rest.</summary>
    public const double PulseTo = 1.0;

    /// <summary>One half of the breath. The style document's 1600ms.</summary>
    public const int PulseMilliseconds = 1600;

    /// <summary>The breath returns: 0.82 to 1.0 and back, forever, with no easing of its own.</summary>
    public const bool PulseAutoReverse = true;

    /// <summary>
    /// Whether a fill may pulse. Three conditions, all of them the style document's, and all of them required: the
    /// person's own setting allows motion, the row is actually transferring, and the window is the one being looked at.
    /// A pulse behind another application is motion nobody is watching; a pulse on a paused row is a row that looks
    /// busy while nothing is moving.
    /// </summary>
    public static bool ShouldPulse(bool motionEnabled, bool rowRunning, bool windowFocused) =>
        motionEnabled && rowRunning && windowFocused;
}
