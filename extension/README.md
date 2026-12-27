# Downseed Link Opener

The browser half of the app's «تحميل خارجي» path. It ships inside the app's install folder and is loaded unpacked
into Chrome or Edge.

## Why it exists

The app resolves a file's own address on the site's server. That server refuses the address without the site's
referer, which the app's own engine sends and a browser cannot. So the app hands the address to the browser with one
extra query parameter carrying the referer, and this extension takes it from there.

## The handoff contract (what the app produces)

    <file's own absolute URL> + one query parameter named `__downseed`
    value = base64url (no padding) of UTF-8 JSON: {"v":1,"r":"<referer>","n":"<file name>"}

- Use `&` instead of `?` when the file URL already has a query string. Every other byte of the address stays as is.
- `r` is the referer the app's engine sends for that link (`QualityLink.Referer`), verbatim.
- `n` is optional; without it the name comes from `Content-Disposition` or the URL.

## What it does with it

1. A static network rule (`rules.json`) blocks any main-frame navigation carrying `__downseed=` before it reaches the
   network, so the file host is never asked for that address by the tab itself.
2. The tab is put on `handoff.html`, and the extension strips the parameter and probes the clean address: a ranged
   read of the first kilobyte, carrying the referer, through a session rule scoped to that one address.
3. An answer that is HTML or text is refused. Nothing is handed to the download manager, so a page can never be saved
   under a film's name.
4. A real file answer is downloaded by pointing the tab at the clean address with the referer attached. A navigation
   that becomes a download commits no page, so the tab stays on the status page and no player tab appears. The file
   lands in `Downloads/Downseed/`.
5. When the download completes, the referer rule is dropped.

Nothing is hard-coded to a domain: the extension reads the address and the referer out of the app's own link format.

## Install (what the app's guidance dialog walks a person through)

1. Copy the `extension` folder out of the app's install folder (the app does this) - the user only needs its path.
2. Open `chrome://extensions` (Chrome) or `edge://extensions` (Edge).
3. Turn on **Developer mode**.
4. Press **Load unpacked** and choose the `extension` folder.

The extension's own `help.html` (opened from its toolbar button) shows the same steps in Arabic.

## What is built

- The opener (phase one): the app's handoff, the block rule, the probe gate, the download with the referer, the status
  page. Proven on a real 1.8 GB address.
- The panel (phase two): a 36px mark on the site's own pages - anchored inside the download block when there is one, a
  fixed pill otherwise - opening a panel with the film's name and its qualities as the page states them (size and
  server count). Two levels for series: the episode list with a jump field, then an episode's qualities with a back
  step. Every state in Arabic with an English line: reading, none found, resolving, downloading with a bar and a
  percentage, saved, refused, failed. Help inside the panel.
- Nothing is injected on a page that is not the site's.

## Tests

`tests/link-opener/` drives a real Chrome with the extension loaded against a fixture host that refuses a request
without the referer the way the real host does:

    node tests/link-opener/run.mjs

It checks the bytes on disk, the headers on the wire, that the marked address never reaches the host, that an HTML
answer creates no download, that a 403 creates none, and that a signed query string survives untouched.

    node tests/link-opener/panel.mjs    # the panel's whole lifecycle, one quality, and a page whose markup changed
    node tests/link-opener/site.mjs --page "<film or episode url>"   # the real site
    node tests/link-opener/record.mjs   # records the real flow to flow.mp4
