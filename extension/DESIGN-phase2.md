# Phase two: the site-side resolver

Status: first slice built (mark, panel, resolution, handoff). Series pages and the install guidance are not built. Phase one (the opener) is in `extension/` and proven; this note is the starting point for
the next run, written from the live site rather than from the app's code.

## The goal

On a film's own page on the site, one press should list the qualities with their real sizes and start the file -
without the app, without copying a link, and without a second tab. The download lands in whatever the person's
browser hands it to, which on his machine is IDM, so this phase resolves and hands over; it does not download.

## What the site actually looks like (measured 2026-12-27, myseed.sbs)

Film page -> `/download/` page. On that page:

- Quality tabs: `div.download__box[data-quality="1080|720|480"]`, text `تحميل بجودة 1080p`.
- One panel per quality: `div.tab__inner[data-quality]`, containing
  - `.as-download-quality-head` -> `h3` (the quality), `.as-download-quality-meta` with spans `1.68 GB` and
    `3 سيرفرات`,
  - `ul.downloads__links__list > li > a.download__item` -> `h4` server name, `p` sub-line; the default server carries
    `as-recommended-server`.
- Each server link is `/l/<base64url>` on the site's own origin, decoding to a first hop on a file host.

The walk from a server link to the file, as measured by hand:

    /l/<b64>  ->  https://<site>/category/dl/?r=<id>  ->  that page's «تحميل» link  ->  https://<file host>/d/<token>/<name>

The middle page needs the site's own cookies; the file host needs `Referer: <site origin>/` and answers 403 without
it (and 403 with the file host's own origin, so the referer cannot be derived from the file address).

## The UX decision

One small mark on the film page, not a toolbar.

- A single compact pill (the Downseed glyph, nothing else) sits at the edge of the film's own download block. It is
  quiet at rest, uses the site's own dark surface and accent, and does not move anything the site laid out.
- Pressing it opens a small panel: one row per quality, its stated size, and one press that starts it. No second
  page, no second tab, no scrolling to the download page.
- The panel is anchored to the page's quality block when it exists, and falls back to a fixed pill when it does not -
  so a layout change costs the anchor, not the feature.
- Nothing is injected next to individual links, and nothing looks like an ad: one mark, one panel.

Why this shape: he is already on the film page when he decides. The site's download page is a detour the app exists
to remove, and a row of buttons on the page would break the layout the site owns and look like an advert.

## How it resolves

From the content script on the film page, all of it same-origin, so the site's cookies ride along by themselves:

1. `fetch(<film page>/download/)` - the quality tabs, the per-quality sizes and the server lists come from that HTML.
2. On a press, `fetch` the chosen server's `/l/<b64>` with `redirect: "follow"` and read the landing page; follow its
   «تحميل» link the same way; the last hop is the file address on the file host.
3. Hand the file address and the referer (`<site origin>/`) to the opener's existing handoff, unchanged - the marker,
   the block rule, the probe gate and the browser download all stay exactly as phase one built them.

Nothing is hard-coded to a host: the site address is whatever page the person is on, the file host comes out of the
walk, and the referer is that page's own origin.

## The IDM question, which decides whether this works for him

The opener starts the download as a navigation, so the browser's own request carries the referer. A download manager
that cancels that download and re-requests the URL starts a fresh request of its own and will not carry our header -
so the referer does not survive a plain grab. Making it survive means giving IDM the referer explicitly, which needs
IDM's link transmitter (its COM interface) through a small native messaging host. That is a decision for this phase,
and it must be tested on his machine: there is no Windows or IDM in the environment the extension was built in.

## What is left to build

1. The content script and the panel (film page + `/download/` page, one mark, one panel, sizes per quality).
2. The resolver: the three-hop walk above, with the same refusal rules as the opener (a page answer is never handed
   over, a failure says why in Arabic, nothing is downloaded that the person did not press).
3. The states to prove on real pages: a film with one quality, a series with episodes, a page whose layout differs,
   a slow page, a page where the site changed under us, and a walk that dies halfway.
4. Frames and a short video of the real flow, not a mock.
