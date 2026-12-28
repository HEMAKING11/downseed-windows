# Downseed Link Opener

Downseed as a browser extension: a Manifest V3 extension for Chrome and Edge that searches the site, browses it, opens
a title, lists every quality with its size, and hands the chosen file to the browser's own downloader. Its own
project, its own version, no dependency on the app's build.

It came out of the app's repo (`extension/` on branch `backend/manual-servers`, commit `289921a`). The app still
ships its own copy; this project is the standalone one and the app's folder is cut over to it only after a build from
here is proven to load and run on its own.

## The app page

Click the toolbar icon, then «افتح التطبيق»: `app.html` is the whole thing in one window.

- **Search** the site's own search, with the site's tabs (الكل / أفلام / مسلسلات / حلقات).
- **Browse** «أضيف حديثًا» and «الأفلام» as grids of posters; a click opens a title.
- **A title** shows its poster, its download page, and every quality the page states with the size the page states for
  it, and the servers under each quality. Nothing is resolved to build that list: the sizes are the page's own words.
- **A download** is one click on «نزّل» beside the site's own direct server: the extension resolves that server to the
  file's address, then hands the address to the browser with the referer attached. The browser downloads it. Closing
  this page does not stop it, and the file is a normal file in `Downloads/Downseed/`.
- Servers that belong to other hosts (frdl.io, usersdrive, nitroflare) are shown with «افتحه»: they are not ours to
  automate, and the extension says so instead of pretending.

The site's address is discovered, never pinned: the extension asks `arabseed.com`, follows the redirect, and uses
whatever domain answers. Search paths, card markup, quality blocks and the file host's own steps are read from what the
site serves today.

## The handoff (what the browser download rides on)

The site's file server refuses a direct link unless the site's referer comes with it, and a page cannot set a Referer
header. So the address is opened with one extra query parameter:

    <file's own URL> + ?__downseed=<base64url of {"v":1,"r":"<referer>","n":"<file name>"}>

(use `&` instead of `?` when the address already has a query string; every other byte stays as it is)

The extension takes that over:

1. `rules.json` blocks any main-frame navigation carrying `__downseed=` before it reaches the network, so the tab
   itself never asks the file host for the marked address.
2. The tab is put on `handoff.html`, the parameter is stripped, and the clean address is probed: a ranged read of the
   first kilobyte with the referer attached by a session rule scoped to that one address.
3. An answer that is HTML or text is refused. Nothing reaches the download manager, so a verification page can never
   be saved under a film's name.
4. A real file answer is downloaded by pointing the tab at the clean address with the referer attached. The file
   lands in `Downloads/Downseed/`.

Nothing is tied to a domain: the address and the referer both come out of the app's own link format.

## What it refuses to do

- Save an answer that is a page, whatever it is called and whatever the address ends in.
- Touch a navigation that has no `__downseed=` mark, or one whose payload is not `v:1`.
- Act on a link that is not one of our file shapes (media and archive extensions only).
- Work on a page that is not the site's: the panel is only injected where the site's own markup says so.

## Layout

    extension/        the loadable folder - the only thing that goes into the zip, byte for byte what a browser loads
      app.html/js/css   the app page: search, browse, a title, its qualities
      site.js           the site client: discovery, search, listing, title, qualities, the walk to the file address
      background.js     the worker: the handoff, the referer rule, the probe that refuses a page
      handoff.html      the status page a handoff lands on
      popup.html/js     the toolbar: open the app, or search straight into it
      help.html         what it does, in Arabic
    build.ps1         builds dist/downseed-link-opener-<version>.zip from extension/
    verify-load.ps1   loads that zip in a real browser and proves the worker runs and a handoff saves
    verify-app.ps1    drives the app page end to end against the live site and watches the browser download the file
    install.html      the Arabic install page handed out with the zip
    tests/            the browser-driven tests inherited from the app repo
    dist/             build output (not committed)

One folder for the loadable extension and everything else beside it: the folder a person points the browser at has to
be the same folder the build packages, so it is not nested inside a src/ tree and nothing is generated into it.

## Build

    pwsh -File build.ps1

Output: `dist/downseed-link-opener-<version>.zip` plus `dist/install.html`.

The zip holds the runtime files only - no markdown, no `.gitignore`, no `_metadata/` (the browser writes that itself
the first time it loads the folder). `manifest.json` sits at the zip's root, so unzipping gives exactly one folder to
point the browser at. The script reads the zip back, prints its entries, its size and its sha256, and stops if the
manifest names a file that is not in `extension/`.

There is no `.crx`. Chrome and Edge refuse to install a crx from outside their stores on Windows and macOS (only a
policy-managed machine can), so a packed crx would add a file nobody can install and a signing key to keep safe. The
zip is the distributable.

## Version

The version lives in `extension/manifest.json` and nowhere else.

To release: edit `version` there, run `build.ps1`. The zip's name, the folder inside it and the number the popup shows
all follow. This project's version is independent of the app's: 2.0.0 is the extension version it was lifted at, and
it moves on its own from here.

## Verify

    pwsh -File verify-load.ps1 -Zip dist/downseed-link-opener-2.1.0.zip
    pwsh -File verify-app.ps1  -Zip dist/downseed-link-opener-2.1.0.zip

Needs Windows with Edge. It checks that no Downseed app is installed on the machine, extracts the zip to a temp folder,
loads that folder unpacked in Edge on a fresh profile, and prints one line per fact: the service worker's target and
state, what the worker answers when asked (its own manifest version), a screenshot of the extension's own popup page,
a loopback handoff that has to be saved, and an HTML answer that has to save nothing. The lines and the frames land in
`proof/`.

`verify-app.ps1` needs the live site and a few hundred megabytes of runner bandwidth: it opens the app page, searches,
opens a title, reads every quality and its size, clicks the smallest one, waits for the browser's download to appear,
closes the extension's page, and then checks the same download from a fresh page to see the bytes moved while nothing of
the extension was open. Both scripts print one line per fact and write `proof/last-run.txt` and
`proof/last-app-run.txt`.

`.github/workflows/link-opener.yml` in the app repo runs both on a Windows runner and commits the proof back to the
branch. When this project becomes its own repo, that workflow moves to the new repo's `.github/workflows/` as is.

## Tests

`tests/` drives a real Chrome with the extension loaded against a loopback fixture host and checks the bytes on disk,
the headers on the wire, and what the tab was left showing:

    node tests/run.mjs
    node tests/panel.mjs
    node tests/site.mjs --page "<film or episode url>"   # the real site

They were written in the app repo and run there on Linux; they are copied here unchanged except one relative path
(`../../extension` → `../extension`). They are not wired into CI yet.

## Install (what `install.html` tells a person)

1. Unzip `downseed-link-opener-<version>.zip` somewhere permanent.
2. Open `chrome://extensions` (or `edge://extensions`).
3. Turn on Developer mode.
4. Load unpacked → choose the folder that holds `manifest.json`.
5. Keep the folder: moving or deleting it disables the extension.

The extension is not in a store, and the page says so. Chrome and Edge show their usual "developer mode extensions"
notice at startup; that is expected for any unpacked extension.
