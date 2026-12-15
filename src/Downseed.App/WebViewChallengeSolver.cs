using Downseed.Site;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace Downseed.App;

/// <summary>
/// The site's access check, cleared by the app's own browser and never shown to anyone.
///
/// The site layer asks for this only when a response has actually carried the challenge's own marker, so a plain page
/// never pays for a browser being started. When it is asked, a WebView2 that is 1 pixel and invisible opens the address,
/// waits for the check to clear, and hands back the cookie and the User-Agent it used - the cookie read through
/// CoreWebView2.CookieManager, which is the only way to see an HttpOnly one.
///
/// If it cannot clear the check, it says so by returning nothing, and the person gets the refusal sentence instead of a
/// spinner. It never retries itself: one ask, one answer.
/// </summary>
internal sealed class WebViewChallengeSolver : IChallengeSolver
{
    private readonly Grid _host;
    private readonly Action<string> _log;

    public WebViewChallengeSolver(Grid host, Action<string> log)
    {
        _host = host;
        _log = log;
    }

    public async Task<ChallengeAnswer?> SolveAsync(string url, CancellationToken ct)
    {
        // The browser has to be made on the UI thread, and the fetch that asked is not on it.
        var done = new TaskCompletionSource<ChallengeAnswer?>(TaskCreationOptions.RunContinuationsAsynchronously);
        var queued = _host.DispatcherQueue.TryEnqueue(async () =>
        {
            try
            {
                done.TrySetResult(await ClearAsync(url, ct));
            }
            catch (Exception ex)
            {
                _log("challenge: solver threw " + ex.GetType().Name);
                done.TrySetResult(null);
            }
        });
        if (!queued)
        {
            _log("challenge: no dispatcher to run the browser on");
            return null;
        }
        return await done.Task.ConfigureAwait(false);
    }

    private async Task<ChallengeAnswer?> ClearAsync(string url, CancellationToken ct)
    {
        var web = new Microsoft.UI.Xaml.Controls.WebView2
        {
            Width = 1,
            Height = 1,
            Opacity = 0,
            IsHitTestVisible = false,
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Top,
        };
        _host.Children.Add(web);
        try
        {
            await web.EnsureCoreWebView2Async();
            var userAgent = web.CoreWebView2.Settings.UserAgent;
            web.CoreWebView2.Navigate(url);
            // Forty-five seconds is the whole budget. A check that has not cleared in that time is a site saying no,
            // and the person is waiting on the other end of it.
            for (var waited = 0; waited < 90; waited++)
            {
                ct.ThrowIfCancellationRequested();
                await Task.Delay(500, ct);
                try
                {
                    var cookies = await web.CoreWebView2.CookieManager.GetCookiesAsync(url);
                    foreach (var cookie in cookies)
                    {
                        if (!string.Equals(cookie.Name, "cf_clearance", StringComparison.OrdinalIgnoreCase)) continue;
                        // Presence and length only: the value is a credential.
                        _log("challenge: cleared after " + (waited * 500) + "ms, cf_clearance length=" + cookie.Value.Length);
                        return new ChallengeAnswer("cf_clearance", cookie.Value, userAgent,
                            Uri.TryCreate(url, UriKind.Absolute, out var host) ? host.Host : "");
                    }
                }
                catch (Exception ex)
                {
                    _log("challenge: cookie read failed " + ex.GetType().Name);
                    return null;
                }
            }
            _log("challenge: did not clear within 45s");
            return null;
        }
        finally
        {
            // Closing the control is what ends its browser process. Removing it from the tree only unhooks it from
            // layout: the CoreWebView2 and the msedgewebview2 processes behind it stay alive until the control is
            // closed, and a solver that leaves one behind per solve leaves hundreds of megabytes per solve behind.
            _host.Children.Remove(web);
            try { web.Close(); }
            catch (Exception ex) { _log("challenge: close failed " + ex.GetType().Name); }
        }
    }
}
