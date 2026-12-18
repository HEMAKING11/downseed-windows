using System.Runtime.InteropServices.WindowsRuntime;
using Downseed.Site;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace Downseed.App;

/// <summary>
/// The site's access check, handed to the person instead of answered for them.
///
/// A challenge exists to establish that somebody is there. The app cannot establish that, so it does not try: this opens
/// a real window, at a size a person can read, showing the site's own page, and waits. When they say they are done - or
/// close the window - it reads the clearance they earned from the cookie store once and hands it to the session, so the
/// row can go on. It never clicks, never types, never runs a script in the page, and never polls for a cookie: nothing
/// happens until the person says it did.
///
/// One hand-off per host per session. A second challenge on a host that has already been handed off is a failure with
/// its reason, not a second window: two windows is a loop, and a loop is how a person ends up clearing the same check
/// all evening.
/// </summary>
internal static class ChallengeHandoff
{
    private static readonly HashSet<string> HandedOff = new(StringComparer.OrdinalIgnoreCase);

    public static bool AlreadyHandedOff(string url) => HandedOff.Contains(HostOf(url));

    /// <summary>
    /// Opens the page for the person, waits for them to finish, then returns what the cookie store holds for that host -
    /// or null when they closed it without earning anything. Presence and length may be logged; the value never is.
    /// </summary>
    /// <param name="closeAfter">
    /// Zero in the app: the window stays until the person presses «خلصت» or closes it. A fixture run passes a short
    /// window so the runner is not left holding an open window forever; nothing else about the flow changes.
    /// </param>
    public static async Task<ChallengeAnswer?> ShowAsync(string url, Action<string> log, string titleLabel, string doneLabel, string stillPath = "", TimeSpan closeAfter = default)
    {
        var host = HostOf(url);
        if (host.Length == 0) return null;
        if (!HandedOff.Add(host))
        {
            log("challenge handoff: already handed off this host in this session");
            return null;
        }

        var done = new TaskCompletionSource<ChallengeAnswer?>(TaskCreationOptions.RunContinuationsAsynchronously);
        var window = new Window { Title = titleLabel };
        var web = new WebView2 { HorizontalAlignment = HorizontalAlignment.Stretch, VerticalAlignment = VerticalAlignment.Stretch };
        var finished = new Button
        {
            // The label comes from the catalogue, passed in by the shell: no Arabic literal lives outside Text.cs.
            Content = doneLabel,
            HorizontalAlignment = HorizontalAlignment.Center,
            Margin = new Thickness(0, 8, 0, 8),
            Padding = new Thickness(24, 8, 24, 8),
        };
        var panel = new Grid { Background = new SolidColorBrush(Microsoft.UI.Colors.Black) };
        panel.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        panel.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        Grid.SetRow(web, 0);
        Grid.SetRow(finished, 1);
        panel.Children.Add(web);
        panel.Children.Add(finished);
        window.Content = panel;

        async Task FinishAsync()
        {
            ChallengeAnswer? answer = null;
            try
            {
                var cookies = await web.CoreWebView2.CookieManager.GetCookiesAsync(url);
                foreach (var cookie in cookies)
                {
                    if (!string.Equals(cookie.Name, "cf_clearance", StringComparison.OrdinalIgnoreCase)) continue;
                    answer = new ChallengeAnswer("cf_clearance", cookie.Value, web.CoreWebView2.Settings.UserAgent, host);
                    log("challenge handoff: clearance read, length=" + cookie.Value.Length);
                    break;
                }
                if (answer is null) log("challenge handoff: finished with no clearance");
            }
            catch (Exception ex)
            {
                log("challenge handoff: cookie read failed " + ex.GetType().Name);
            }
            done.TrySetResult(answer);
        }

        // The page, not a guess: the first still was a black rectangle with the button under it, because 1.5 seconds
        // after Navigate the WebView in a new window had not painted yet. The event is attached before the navigation -
        // attached afterwards it missed the arrival entirely and reported "did not arrive" on a page that had loaded.
        var arrived = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        _ = Task.Delay(15000).ContinueWith(_ => arrived.TrySetResult(false), TaskScheduler.Default);

        async Task ShootAsync(string path)
        {
            try
            {
                var ok = await arrived.Task.ConfigureAwait(true);
                log("challenge handoff: navigation " + (ok ? "arrived" : "did not arrive") + ", taking the still");
                await Task.Delay(700);
                var bitmap = new Microsoft.UI.Xaml.Media.Imaging.RenderTargetBitmap();
                await bitmap.RenderAsync(panel);
                var pixels = await bitmap.GetPixelsAsync();
                // GetFileFromPathAsync needs a file that already exists: without this the very first still threw and
                // the window was never photographed at all.
                File.WriteAllBytes(path, Array.Empty<byte>());
                var file = await Windows.Storage.StorageFile.GetFileFromPathAsync(path);
                using var stream = await file.OpenAsync(Windows.Storage.FileAccessMode.ReadWrite);
                var encoder = await Windows.Graphics.Imaging.BitmapEncoder.CreateAsync(
                    Windows.Graphics.Imaging.BitmapEncoder.PngEncoderId, stream);
                encoder.SetPixelData(Windows.Graphics.Imaging.BitmapPixelFormat.Bgra8,
                    Windows.Graphics.Imaging.BitmapAlphaMode.Premultiplied,
                    (uint)bitmap.PixelWidth, (uint)bitmap.PixelHeight, 96, 96, pixels.ToArray());
                await encoder.FlushAsync();
                log("challenge handoff: window still written");
            }
            catch (Exception ex) { log("challenge handoff: still failed " + ex.GetType().Name); }
        }

        // The blank window has two possible causes and they need different fixes: the page never loaded, or it loaded and
        // the capture does not carry its pixels. Lengths and a boolean separate them; the words themselves are page text
        // and never go into a log that a public run uploads.
        async Task ProbeAsync(string when)
        {
            try
            {
                var title = await web.CoreWebView2.ExecuteScriptAsync("document.title");
                var text = await web.CoreWebView2.ExecuteScriptAsync("document.body ? document.body.innerText.length : -1");
                log("challenge probe " + when + ": titleLength=" + (title ?? "null")
                    + " bodyText=" + (text ?? "null") + " arrived=" + arrived.Task.IsCompleted);
            }
            catch (Exception ex) { log("challenge probe " + when + " failed " + ex.GetType().Name); }
        }

        finished.Click += async (_, _) =>
        {
            await FinishAsync();
            window.Close();
        };
        window.Closed += async (_, _) =>
        {
            // A closed window is an answer too: either they finished and pressed the button, or they gave up. The read is
            // the same, and it is the only read - nothing here polls.
            if (!done.Task.IsCompleted) await FinishAsync();
        };

        window.Activate();
        // The browser exists before anything is asked of it. The previous attempt attached the navigation handler here,
        // before EnsureCoreWebView2Async, and CoreWebView2 was still null - the whole hand-off died on a null reference
        // and the window sat there until the job killed it.
        try { await web.EnsureCoreWebView2Async(); }
        catch (Exception ex)
        {
            log("challenge handoff: the browser did not start " + ex.GetType().Name);
            window.Close();
            return null;
        }
        web.CoreWebView2.NavigationCompleted += (_, e) =>
        {
            log("challenge handoff: navigation " + (e.IsSuccess ? "ok" : "failed") + " status=" + (int)e.WebErrorStatus);
            // Only a success counts: a first navigation that failed set the flag false, and the still was then taken as
            // if the page had never arrived - on a page that loaded on the second attempt.
            if (e.IsSuccess) arrived.TrySetResult(true);
            // The second still, two seconds after the page arrived: if this one has the page and the timer's does not, the
            // capture was early; if both are blank, the page never painted at all.
            if (e.IsSuccess && stillPath.Length > 0)
            {
                var late = window.DispatcherQueue.CreateTimer();
                late.Interval = TimeSpan.FromSeconds(2);
                late.IsRepeating = false;
                late.Tick += async (_, _) =>
                {
                    try { late.Stop(); } catch { }
                    await ProbeAsync("2s after navigation");
                    await ShootAsync(stillPath.EndsWith(".png", StringComparison.OrdinalIgnoreCase)
                        ? stillPath[..^4] + "-b.png" : stillPath + "-b");
                };
                late.Start();
            }
        };
        if (closeAfter > TimeSpan.Zero)
        {
            // Only a fixture run gets here. The timer lives on the window's own dispatcher, so the close happens where
            // the window lives; the first attempt used a background continuation and the window never closed.
            var timer = window.DispatcherQueue.CreateTimer();
            timer.Interval = closeAfter;
            timer.IsRepeating = false;
            timer.Tick += async (_, _) =>
            {
                log("challenge handoff: fixture timer fired, reading then closing");
                try { timer.Stop(); } catch { }
                // The still goes here, while the window is certainly still open: taken from a closed window, RenderAsync
                // throws ArgumentException, which is exactly what the last run recorded.
                await ProbeAsync("at the timer");
                if (stillPath.Length > 0) await ShootAsync(stillPath);
                // Read first, close second: the Closed handler alone did not complete the wait, and a fixture run must
                // not depend on an event that a killed process never gets to.
                await FinishAsync();
                window.Close();
            };
            timer.Start();
            log("challenge handoff: window shown, fixture close in " + (int)closeAfter.TotalSeconds + "s");
        }
        web.CoreWebView2.Navigate(url);
        return await done.Task.ConfigureAwait(false);
    }

    private static string HostOf(string url)
        => Uri.TryCreate(url, UriKind.Absolute, out var at) ? at.Host : "";
}
