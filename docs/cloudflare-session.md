# The Cloudflare session: what to build, and what would make me stop

Written 15 Dec 2026, 05:10, from the parent's briefing. This outranks the visual work.

## What is known

- The site answers every request we make with a Cloudflare managed challenge: 403 with «Just a moment...», or a
  one-byte 200, which is the same block in its soft form.
- A browser with a warm profile gets the real page. The same browser with a fresh profile gets nothing after thirty
  seconds. curl with the browser's exact User-Agent gets 403.
- So the difference is stored profile state - a cookie - and not the client type and not the User-Agent.
- Not known: whether `cf_clearance` alone, handed to `HttpClient` from the same machine, is enough. The site-chain
  agent could not test it because `cf_clearance` is HttpOnly and its browser tooling cannot export cookies.

## What is already true in this tree

- No WebView2 reference in `src/Downseed.App/Downseed.App.csproj`, but `Microsoft.Web.WebView2 1.0.3719.77` is already
  in the restored package cache as a transitive dependency of `Microsoft.WindowsAppSDK 2.7.2`. So
  `Microsoft.UI.Xaml.Controls.WebView2` and `Microsoft.Web.WebView2.Core.CoreWebView2` are reachable without adding a
  package - verify on the runner rather than assuming, because a transitive type is not a compile guarantee until it
  compiles.

## The job, in order

1. **Prove the hypothesis, and nothing else.** A hidden `WebView2` in the app opens the site, waits for the challenge
   to clear, and reads `cf_clearance` and the User-Agent back through
   `CoreWebView2.CookieManager.GetCookiesAsync`, which sees HttpOnly cookies. Then **one** request on `HttpClient` from
   the same machine carrying both, for a real page, reporting status and body size.
2. **If that request gets the real page**, build the session properly: it solves the challenge once, holds the cookie,
   re-solves when a request is refused, and never shows a browser to the person.
3. **If it does not**, stop and report. That is a different product and it does not get built on a guess.

## Rules that do not bend

- No fake solver. A challenge solver that pretends to solve is worse than a sentence that says the site is refusing
  us. The parked sentence for "cannot reach the site" is Hema's to choose and is still parked.
- Public CI: never log the cookie value, the User-Agent of the challenge page, page bodies, addresses, or `/l/` tokens.
  Log the facts that answer the question - cookie present yes/no, its length, status, body size, how long the challenge
  took to clear - and nothing that could be replayed.
- The measurement is the point. A green run that says "session started" without a real page fetched and a body size
  printed has proven nothing.

## Where it plugs in

- `src/Downseed.Site/PageFetch.cs` and `Gateway.cs` make the requests; `Fetcher` builds them. The session's cookie and
  User-Agent have to arrive where the request is built, not be pasted on afterwards.
- The one-byte-body case is already known to `PageFetch` (`response.Truncated`); a soft block must not be reported as
  "the page did not arrive whole" once the session exists - it is a refused challenge and it has its own sentence.
