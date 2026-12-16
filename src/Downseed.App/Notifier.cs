using System;

namespace Downseed.App;

/// <summary>
/// A finished download, said outside the window.
///
/// Through the Windows App SDK's notification manager, which is the path an unpackaged app has to take: the toast is
/// registered against the AUMID the installer's Start Menu shortcut carries, and if that registration is refused - no
/// shortcut, notifications off in Windows, a locked-down policy - the same sentence goes out as a tray balloon instead.
/// The fallback is the tray hint's own code path, so it is exercised on a machine where the toast works too.
/// </summary>
internal static class Notifier
{
    private static bool _registered;
    private static bool _registrationFailed;

    /// <summary>Set by the window: the tray balloon, used when a toast cannot be shown.</summary>
    public static Action<string, string>? Fallback { get; set; }

    /// <summary>False when Windows refused to register this app for notifications at all.</summary>
    public static bool Available => _registered && !_registrationFailed;

    public static void Register()
    {
        try
        {
            Microsoft.Windows.AppNotifications.AppNotificationManager.Default.Register();
            _registered = true;
            Diag.Log("notify: registered");
        }
        catch (Exception ex)
        {
            _registrationFailed = true;
            Diag.Log("notify: registration failed " + ex.GetType().Name + " " + ex.Message);
        }
    }

    /// <summary>
    /// One notification. Never throws: a message that cannot be delivered must not break the row that finished.
    /// </summary>
    public static void Show(string title, string body)
    {
        if (!Available)
        {
            Fallback?.Invoke(title, body);
            return;
        }
        try
        {
            var xml = "<toast><visual><binding template=\"ToastGeneric\"><text>"
                      + System.Security.SecurityElement.Escape(title) + "</text><text>"
                      + System.Security.SecurityElement.Escape(body) + "</text></binding></visual></toast>";
            Microsoft.Windows.AppNotifications.AppNotificationManager.Default.Show(
                new Microsoft.Windows.AppNotifications.AppNotification(xml));
            Diag.Log("notify: shown");
        }
        catch (Exception ex)
        {
            Diag.Log("notify: show failed " + ex.GetType().Name + " " + ex.Message);
            Fallback?.Invoke(title, body);
        }
    }
}
