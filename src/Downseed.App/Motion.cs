using Downseed.Core;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media.Animation;
using Windows.UI.ViewManagement;

namespace Downseed.App;

/// <summary>
/// The one gate every animation in this window asks before it runs.
///
/// The style document allows a wider motion set than it used to - hover, press, entrance, the group's spring, the
/// running row's pulse - but the person's own setting outranks all of it: with animations turned off in Windows, nothing
/// moves. That is not a preference about taste, it is an accessibility setting, and a build that animates anyway is
/// telling someone their setting was ignored.
/// </summary>
internal static class Motion
{
    // The durations the style document allows, in one place: 90 press, 120 hover, 150 reveal, 200 surface, 250 row,
    // 300 page. A call site that writes its own number is a duration nobody can review, and two of them drifting apart
    // is how a screen starts feeling different from the one beside it. The check in tools/motion-check.py refuses a
    // duration literal at a call site for exactly that reason.
    public static readonly TimeSpan Press = TimeSpan.FromMilliseconds(90);
    public static readonly TimeSpan Hover = TimeSpan.FromMilliseconds(120);
    public static readonly TimeSpan Reveal = TimeSpan.FromMilliseconds(150);
    /// <summary>
    /// Direction A's change of light: the page's own tint when the poster behind it changes (its document, §4b). 168 is
    /// the document's number, and it sits between Reveal and Surface because a colour arriving under the content is
    /// neither a hover nor a surface appearing.
    /// </summary>
    public static readonly TimeSpan Tint = TimeSpan.FromMilliseconds(168);
    public static readonly TimeSpan Surface = TimeSpan.FromMilliseconds(200);
    public static readonly TimeSpan Exit = TimeSpan.FromMilliseconds(150);
    public static readonly TimeSpan RowEnter = TimeSpan.FromMilliseconds(250);
    public static readonly TimeSpan PageDetail = TimeSpan.FromMilliseconds(300);
    public static readonly TimeSpan PulseSpan = TimeSpan.FromMilliseconds(1600);
    public static readonly TimeSpan Sweep = TimeSpan.FromSeconds(1.4);

    /// <summary>The enter curve: fast out of the gate, calm into place.</summary>
    public static CubicEase EnterEase() => new() { EasingMode = EasingMode.EaseOut };

    /// <summary>
    /// The running row's pulse: the fill's own opacity between 0.82 and 1.0, linear, forever. It is the only looping
    /// animation the style document allows and the only one bounded by more than the person's setting: running rows
    /// only, and nothing at all when Windows says no motion. The caller decides which rows are running; this decides
    /// whether motion may run at all, and returns nothing when it may not - so a call site cannot forget the gate.
    /// </summary>
    public static Storyboard? Pulse(FrameworkElement target)
    {
        if (!Enabled || target is null) return null;
        // The numbers come from Downseed.Core.MotionPlan, which is where a test can read them without a window: the
        // runner reports animations off, so this method can never be seen breathing there (main, 2026-12-22).
        var breathe = new DoubleAnimation
        {
            From = MotionPlan.PulseFrom,
            To = MotionPlan.PulseTo,
            Duration = new Duration(TimeSpan.FromMilliseconds(MotionPlan.PulseMilliseconds)),
            AutoReverse = MotionPlan.PulseAutoReverse,
            RepeatBehavior = RepeatBehavior.Forever,
        };
        Storyboard.SetTarget(breathe, target);
        Storyboard.SetTargetProperty(breathe, "Opacity");
        var story = new Storyboard();
        story.Children.Add(breathe);
        return story;
    }

    private static bool? _enabled;

    /// <summary>
    /// The harness's own switch, and nothing else: the runner's Windows reports animations off, so a still of the pulse
    /// cannot be taken there without it. It is never set by the app, and the line that turns it on says so in the log.
    /// </summary>
    internal static bool ForceForShots { get; set; }

    /// <summary>Whether motion may run. Read once from the system, and re-read when the system says it changed.</summary>
    public static bool Enabled
    {
        get
        {
            if (ForceForShots) return true;
            if (_enabled is { } known) return known;
            try
            {
                var settings = new UISettings();
                _enabled = settings.AnimationsEnabled;
                try { settings.AnimationsEnabledChanged += (_, _) => _enabled = settings.AnimationsEnabled; }
                catch (Exception ex) { Diag.Log("motion: change notice unavailable " + ex.GetType().Name); }
            }
            catch (Exception ex)
            {
                // A settings read that fails must not animate: the safe answer is to stay still.
                Diag.Log("motion: settings unavailable " + ex.GetType().Name);
                _enabled = false;
            }
            return _enabled ?? false;
        }
    }
}
