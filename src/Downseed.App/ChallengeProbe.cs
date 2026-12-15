#if DOWNSEED_SHOTS
using System.Diagnostics;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace Downseed.App;

/// <summary>
/// The one experiment that decides the shape of everything after it: does the site's managed challenge hand out a
/// cf_clearance cookie that a plain HttpClient on this same machine can use?
///
/// It is deliberately the smallest thing that can answer that and nothing more. A hidden WebView2 opens the site and
/// waits for the challenge to clear; the cookie and the User-Agent come back through CoreWebView2.CookieManager, which
/// is the only way to see an HttpOnly cookie; then one HttpClient request carries both and reports what came back.
///
/// It writes numbers, never content: whether the cookie arrived and how long it is (not the value), the status of the
/// request, and the size of the body. The value of cf_clearance is a credential and it does not belong in a log that a
/// public CI run keeps.
///
/// It is compiled only under the shots harness, so no release build can reach it.
/// </summary>
internal static class ChallengeProbe
{
    public static async Task RunAsync(Grid host, string dir, string url, Action<string> log)
    {
        Directory.CreateDirectory(dir);
        var notes = new List<string>();
        void Note(string line)
        {
            notes.Add(line);
            File.WriteAllLines(Path.Combine(dir, "challenge-notes.txt"), notes);
            log("challenge: " + line);
        }

        var clock = Stopwatch.StartNew();
        var web = new Microsoft.UI.Xaml.Controls.WebView2
        {
            Width = 320,
            Height = 240,
            Opacity = 0,
            IsHitTestVisible = false,
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Top,
        };
        host.Children.Add(web);

        var navigations = new List<string>();
        try
        {
            await web.EnsureCoreWebView2Async();
            web.CoreWebView2.NavigationCompleted += (_, e) =>
                navigations.Add("navigation " + (e.IsSuccess ? "ok" : "failed") + " status=" + (int)(e.WebErrorStatus));
            Note("webview ready at " + clock.ElapsedMilliseconds + "ms");
        }
        catch (Exception ex)
        {
            Note("webview did not start: " + ex.GetType().Name + " " + ex.Message);
            return;
        }

        var ua = web.CoreWebView2.Settings.UserAgent;
        Note("user agent length=" + ua.Length + " engine=webview2");

        web.CoreWebView2.Navigate(url);
        var cleared = false;
        Microsoft.Web.WebView2.Core.CoreWebView2Cookie? clearance = null;
        for (var waited = 0; waited < 90; waited++)
        {
            await Task.Delay(500);
            try
            {
                var cookies = await web.CoreWebView2.CookieManager.GetCookiesAsync(url);
                clearance = cookies.FirstOrDefault(c => string.Equals(c.Name, "cf_clearance", StringComparison.OrdinalIgnoreCase));
                if (clearance is not null) { cleared = true; break; }
            }
            catch (Exception ex)
            {
                Note("cookie read failed at " + clock.ElapsedMilliseconds + "ms: " + ex.GetType().Name);
                break;
            }
        }

        Note("challenge cleared=" + cleared + " after=" + clock.ElapsedMilliseconds + "ms navigations=" + navigations.Count);
        if (navigations.Count > 0) Note("last " + navigations[^1]);
        if (clearance is null)
        {
            Note("no cf_clearance cookie came out of the cookie manager, so there is nothing to hand to HttpClient");
            return;
        }
        Note("cf_clearance present, value length=" + clearance.Value.Length);

        // One request, from this machine, with the cookie and the browser's own User-Agent. The handler keeps no
        // cookie jar of its own: what is being tested is exactly this cookie, not a session the client invented.
        try
        {
            using var handler = new System.Net.Http.HttpClientHandler { UseCookies = false, AllowAutoRedirect = true };
            using var client = new System.Net.Http.HttpClient(handler);
            using var request = new System.Net.Http.HttpRequestMessage(System.Net.Http.HttpMethod.Get, url);
            request.Headers.TryAddWithoutValidation("User-Agent", ua);
            request.Headers.TryAddWithoutValidation("Cookie", "cf_clearance=" + clearance.Value);
            request.Headers.TryAddWithoutValidation("Accept", "text/html,application/xhtml+xml");
            var started = clock.ElapsedMilliseconds;
            using var response = await client.SendAsync(request);
            var body = await response.Content.ReadAsByteArrayAsync();
            Note("http status=" + (int)response.StatusCode + " bytes=" + body.Length
                 + " took=" + (clock.ElapsedMilliseconds - started) + "ms");
            // The first bytes tell a challenge page from a page: «<!DOCTYPE» or «<html» opens a real one, and a
            // challenge opens with the same tag, so what is checked is whether the body carries the marker the
            // challenge page carries. The marker is a constant, not content from the site.
            var head = System.Text.Encoding.UTF8.GetString(body, 0, Math.Min(body.Length, 4096));
            var looksLikeChallenge = head.Contains("Just a moment", StringComparison.OrdinalIgnoreCase)
                                     || head.Contains("cf-challenge", StringComparison.OrdinalIgnoreCase);
            Note("body looks like a challenge page=" + looksLikeChallenge);
        }
        catch (Exception ex)
        {
            Note("http request failed: " + ex.GetType().Name + " " + ex.Message);
        }
        finally
        {
            host.Children.Remove(web);
        }
    }
}
#endif
