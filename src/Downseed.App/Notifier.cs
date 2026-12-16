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

    /// <summary>
    /// The identity a toast is delivered under. An unpackaged app has no manifest and therefore no AUMID, and a toast
    /// from an app with no identity is dropped by the shell without a word - which is the failure mode that makes a
    /// notification feature look finished and do nothing. The value is set on the process before anything registers,
    /// and it is the same value the installer's Start Menu shortcut carries.
    /// </summary>
    public const string Aumid = "HEMAKING11.Downseed";

    [System.Runtime.InteropServices.DllImport("shell32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
    private static extern int GetCurrentProcessExplicitAppUserModelID(out IntPtr appId);

    [System.Runtime.InteropServices.DllImport("shell32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
    private static extern int SetCurrentProcessExplicitAppUserModelID(string appId);

    /// <summary>The identity this process is running under, after making sure it has one.</summary>
    public static string EnsureAumid()
    {
        try
        {
            var hr = GetCurrentProcessExplicitAppUserModelID(out var existing);
            if (hr == 0 && existing != IntPtr.Zero)
            {
                var current = System.Runtime.InteropServices.Marshal.PtrToStringUni(existing) ?? "";
                if (current.Length > 0)
                {
                    Diag.Log("notify: aumid=" + current + " source=process");
                    return current;
                }
            }
            Diag.Log("notify: setting aumid=" + Aumid);
            var set = SetCurrentProcessExplicitAppUserModelID(Aumid);
            Diag.Log("notify: aumid=" + Aumid + " source=set hr=" + set);
            return Aumid;
        }
        catch (Exception ex)
        {
            Diag.Log("notify: aumid failed " + ex.GetType().Name + " " + ex.Message);
            return "";
        }
    }

    /// <summary>
    /// Whether Windows would refuse a notification right now: full-screen, presentation mode, quiet hours or a
    /// focus session. The shell knows and this app does not, so it is asked rather than assumed - and the answer is
    /// what the Settings row says instead of leaving a switch that looks on.
    /// </summary>
    [System.Runtime.InteropServices.DllImport("shell32.dll")]
    private static extern int SHQueryUserNotificationState(out int state);

    /// <summary>1 not present, 2 busy, 3 full-screen, 4 presentation, 5 accepts, 6 quiet hours, 7 app.</summary>
    public static int NotificationState()
    {
        try { return SHQueryUserNotificationState(out var state) == 0 ? state : -1; }
        catch { return -1; }
    }

    /// <summary>True when the system would drop a notification right now.</summary>
    public static bool Quiet => NotificationState() is 1 or 2 or 3 or 4 or 6;

    /// <summary>Set by the window: the press that means "leave the machine on".</summary>
    public static Action? KeepRequested { get; set; }

    /// <summary>
    /// The countdown toast, with the one press that stops it. The tray carries the same press, because the toast is a
    /// channel the OS can refuse and the tray is the one this app owns.
    /// </summary>
    public static void ShowStay(string title, string body, string stayLabel)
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
                      + System.Security.SecurityElement.Escape(body) + "</text></binding></visual><actions><action content=\""
                      + System.Security.SecurityElement.Escape(stayLabel) + "\" arguments=\"keepon|\"/></actions></toast>";
            Microsoft.Windows.AppNotifications.AppNotificationManager.Default.Show(
                new Microsoft.Windows.AppNotifications.AppNotification(xml));
            Diag.Log("notify: countdown shown");
        }
        catch (Exception ex)
        {
            Diag.Log("notify: countdown failed " + ex.GetType().Name);
            Fallback?.Invoke(title, body);
        }
    }

    /// <summary>Set by the window: the tray balloon, used when a toast cannot be shown.</summary>
    public static Action<string, string>? Fallback { get; set; }

    /// <summary>False when Windows refused to register this app for notifications at all.</summary>
    public static bool Available => _registered && !_registrationFailed;

    public static void Register()
    {
        // Identity first: registering without one succeeds and delivers nothing.
        EnsureAumid();
        Diag.Log("notify: registering");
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
    /// <summary>
    /// The actions on a finished download's toast: open the file, or the folder it landed in. The arguments carry the
    /// path, so the handler does not have to guess which row the toast was about.
    /// </summary>
    public static void ShowDone(string title, string body, string filePath, string folderPath, string openFile, string openFolder)
    {
        if (!Available)
        {
            Fallback?.Invoke(title, body);
            return;
        }
        Diag.Log("notify: showing done");
        try
        {
            var actions = "";
            if (filePath.Length > 0 && openFile.Length > 0)
                actions += "<action content=\"" + System.Security.SecurityElement.Escape(openFile)
                           + "\" arguments=\"" + System.Security.SecurityElement.Escape(BuildAction("openfile", filePath)) + "\"/>";
            if (folderPath.Length > 0 && openFolder.Length > 0)
                actions += "<action content=\"" + System.Security.SecurityElement.Escape(openFolder)
                           + "\" arguments=\"" + System.Security.SecurityElement.Escape(BuildAction("openfolder", folderPath)) + "\"/>";
            var xml = "<toast><visual><binding template=\"ToastGeneric\"><text>"
                      + System.Security.SecurityElement.Escape(title) + "</text><text>"
                      + System.Security.SecurityElement.Escape(body) + "</text></binding></visual>"
                      + (actions.Length > 0 ? "<actions>" + actions + "</actions>" : "")
                      + "</toast>";
            Microsoft.Windows.AppNotifications.AppNotificationManager.Default.Show(
                new Microsoft.Windows.AppNotifications.AppNotification(xml));
            Diag.Log("notify: done shown");
        }
        catch (Exception ex)
        {
            Diag.Log("notify: done failed " + ex.GetType().Name + " " + ex.Message);
            Fallback?.Invoke(title, body);
        }
    }

    /// <summary>
    /// What a press on a toast's action does. The path comes from the toast's own arguments, so a press opens the file
    /// that finished and not whatever row happens to be selected now.
    /// </summary>
    /// <summary>
    /// The argument string a toast action carries. One function, used by the toast that is shown and by the probe that
    /// presses it: an argument the probe builds differently from the toast would prove nothing about the toast.
    /// </summary>
    public static string BuildAction(string verb, string path) => verb + "|" + path;

    /// <summary>
    /// What a press resolves to: the verb and the target it acts on. Separated from the launch so the decision can be
    /// proven on a machine where launching a media file is not something a job should do.
    /// </summary>
    public static (string Verb, string Target) Resolve(string arguments)
    {
        var at = arguments.IndexOf('|');
        if (at < 0) return ("", "");
        var verb = arguments[..at];
        var path = arguments[(at + 1)..];
        if (path.Length == 0) return (verb, "");
        var target = verb == "openfolder" ? System.IO.Path.GetDirectoryName(path) ?? path : path;
        return (verb, target);
    }

    public static void Handle(string arguments)
    {
        try
        {
            var (verb, target) = Resolve(arguments);
            if (verb == "keepon") { KeepRequested?.Invoke(); return; }
            Diag.Log("notify: action=" + verb + " len=" + target.Length);
            if (target.Length == 0) return;
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(target) { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            Diag.Log("notify: action failed " + ex.GetType().Name + " " + ex.Message);
        }
    }

    public static void Show(string title, string body)
    {
        if (!Available)
        {
            Fallback?.Invoke(title, body);
            return;
        }
        Diag.Log("notify: showing");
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
