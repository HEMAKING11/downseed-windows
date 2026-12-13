using System.Diagnostics;
using Interop.UIAutomationClient;

namespace Downseed.AnnounceProbe;

/// <summary>
/// A UIA client that counts live-region announcements. It starts the app, attaches to its window, subscribes to
/// LiveRegionChanged across the window's subtree, and prints every event it receives with the element's name. The
/// app raises the event; only a client can say whether it arrived, and this is that client.
///
/// Usage: AnnounceProbe &lt;exe&gt; [--expect N] -- &lt;app args...&gt;
/// Exit code 0 when the count matches the expectation, 1 otherwise.
/// </summary>
internal static class Program
{
    private const int UIA_LiveRegionChangedEventId = 20024;

    private static int Main(string[] args)
    {
        var expect = 2;
        var exe = "";
        var appArgs = new List<string>();
        var afterSeparator = false;
        for (var i = 0; i < args.Length; i++)
        {
            if (afterSeparator) { appArgs.Add(args[i]); continue; }
            if (args[i] == "--") { afterSeparator = true; continue; }
            if (args[i] == "--expect" && i + 1 < args.Length) { expect = int.Parse(args[++i]); continue; }
            if (exe.Length == 0) { exe = args[i]; continue; }
            appArgs.Add(args[i]);
        }
        if (exe.Length == 0)
        {
            Console.WriteLine("usage: AnnounceProbe <exe> [--expect N] -- <app args...>");
            return 2;
        }

        var start = new ProcessStartInfo(exe) { UseShellExecute = false };
        foreach (var a in appArgs) start.ArgumentList.Add(a);
        using var app = Process.Start(start);
        if (app is null) { Console.WriteLine("probe: the app did not start"); return 2; }

        var automation = new CUIAutomation8();
        var condition = automation.CreatePropertyCondition(
            UIA_PropertyIds.UIA_ProcessIdPropertyId, app.Id);
        IUIAutomationElement? window = null;
        for (var i = 0; i < 150 && window is null; i++)
        {
            Thread.Sleep(200);
            window = automation.GetRootElement().FindFirst(TreeScope.TreeScope_Children, condition);
        }
        if (window is null)
        {
            Console.WriteLine("probe: the window never appeared to a UIA client");
            try { app.Kill(); } catch { }
            return 2;
        }

        var handler = new Handler();
        automation.AddAutomationEventHandler(
            UIA_LiveRegionChangedEventId, window, TreeScope.TreeScope_Subtree, null, handler);
        Console.WriteLine("probe: listening for LiveRegionChanged");

        if (!app.WaitForExit(180_000)) { try { app.Kill(); } catch { } }
        Thread.Sleep(600);
        automation.RemoveAutomationEventHandler(
            UIA_LiveRegionChangedEventId, window, handler);

        string[] seen;
        lock (handler.Seen) seen = handler.Seen.ToArray();
        Console.WriteLine($"probe: app exit code {app.ExitCode}");
        Console.WriteLine($"probe: events={seen.Length} expected={expect}");
        foreach (var name in seen) Console.WriteLine("  " + (name.Length > 0 ? name : "(no name)"));
        return seen.Length == expect ? 0 : 1;
    }

    private sealed class Handler : IUIAutomationEventHandler
    {
        public readonly List<string> Seen = new();

        public void HandleAutomationEvent(IUIAutomationElement sender, int eventId)
        {
            var name = "";
            try { name = sender.CurrentName ?? ""; } catch { }
            lock (Seen) Seen.Add(name);
        }
    }
}
