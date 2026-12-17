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
    public static async Task<ChallengeAnswer?> ShowAsync(string url, Action<string> log)
    {
        var host = HostOf(url);
        if (host.Length == 0) return null;
        if (!HandedOff.Add(host))
        {
            log("challenge handoff: already handed off this host in this session");
            return null;
        }

        var done = new TaskCompletionSource<ChallengeAnswer?>(TaskCreationOptions.RunContinuationsAsynchronously);
        var window = new Window { Title = "Downseed" };
        var web = new WebView2 { HorizontalAlignment = HorizontalAlignment.Stretch, VerticalAlignment = VerticalAlignment.Stretch };
        var finished = new Button
        {
            Content = "خلصت",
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
        try { await web.EnsureCoreWebView2Async(); }
        catch (Exception ex)
        {
            log("challenge handoff: the browser did not start " + ex.GetType().Name);
            window.Close();
            return null;
        }
        web.CoreWebView2.Navigate(url);
        return await done.Task.ConfigureAwait(false);
    }

    private static string HostOf(string url)
        => Uri.TryCreate(url, UriKind.Absolute, out var at) ? at.Host : "";
}
