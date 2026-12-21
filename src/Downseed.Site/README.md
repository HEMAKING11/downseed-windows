# Downseed.Site

The site: one transport, one page-fetch rule, and a reader per page type. Returns records and failure kinds, never a
sentence for a person.

## Inputs and outputs

- In: a URL (a page, a search, a listing, a season request), and `ISiteHttp` for transport.
- Out: records (`SearchResult`, `BrowsePage`, `SeriesResult`, `SeasonOutcome`, `QualityLink`, `ScanResult`) or a
  `SiteFailureKind`. A failure is a kind, not a message: `Core/SiteReason` turns it into a catalogue key.

## The files

| File | What it owns |
|---|---|
| `SiteHttp.cs` | The only transport. Headers, redirects, TLS, timeouts, the challenge marker, `WireTrace` lines. |
| `PageFetch.cs` | **The one place a page is fetched.** A fault is retried, an answer is not. Every reader asks here. |
| `Gateway.cs` | The download page's servers, walked to a direct address. |
| `Search.cs`, `SearchClient.cs` | Search results and the address a search builds. |
| `BrowseRows.cs`, `FeedRows.cs` | The home feed, the listings, and the AJAX a feed row's filter asks for. |
| `Series.cs`, `SeasonLoad.cs`, `SeriesClient.cs` | Seasons, episodes, and the season request. |
| `Listing.cs` | A page that lists titles instead of being one. |
| `Discovery.cs`, `Scraper.cs`, `Html.cs`, `Titles.cs`, `UrlUtils.cs`, `Poster.cs` | The reading helpers: what a link is, what a quality is, what a title is. |
| `ManualGate.cs` | A page that needs a person (a captcha-shaped check) is surfaced, not faked. |
| `ChallengeSession.cs` | The site's access check: at most one solver and one answer per session. **No production solver is registered** (`docs/DEAD-CODE.md` section 2). |
| `BatchGuard.cs`, `PlaceholderPage.cs` | Rate limiting and the "not a page" answer. |
| `SiteWorkflow.cs` | The facade the window calls, and the cache of links already read for a page. |

## Changing it safely

- Every reader has a saved page under `tests/Downseed.Site.Tests/Fixtures` and a test that reads it. Add the page, then the
  reader, then the test: `dotnet test tests/Downseed.Site.Tests` runs in three seconds and needs no network.
- A new failure kind is a new member of `SiteFailureKind` **and** a new row in `Core/SiteReason.For` **and** a catalogue
  key. The switch is exhaustive by convention, not by the compiler.
- Do not write a file, open a window, or format a sentence here. The layer above owns all three.

## Traps

- The layer references `Downseed.Engine` for one type: `WireTrace`. Nothing else crosses.
- `ChallengeSession` is a socket with no plug today; do not build a feature on the assumption that a check will be solved.
