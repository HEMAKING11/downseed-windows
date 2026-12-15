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
    private static bool? _enabled;

    /// <summary>Whether motion may run. Read once from the system, and re-read when the system says it changed.</summary>
    public static bool Enabled
    {
        get
        {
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
