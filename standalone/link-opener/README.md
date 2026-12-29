# Downseed Link Opener

The browser half of Downseed's «تحميل خارجي» path, as its own project: a Manifest V3 extension for Chrome and Edge,
built and shipped on its own version, with no dependency on the app's build.

It came out of the app's repo (`extension/` on branch `backend/manual-servers`, commit `289921a`). The app still
ships its own copy; this project is the standalone one and the app's folder is cut over to it only after a build from
here is proven to load and run on its own.

## What it does

On the site's own pages. Open a film or an episode and the extension puts a card beside the page. The card lists every
quality the page offers, with its size and how many servers carry it. One press on «نزّل» resolves that quality to the
file's own address on the site's download server and hands it to the browser; from that moment it is the browser's
download, in the folder that person has set, under the name the server gives it. The extension keeps no progress line,
no folder and no download of its own.

The page stays where it is, and no tab is opened. The address is checked first with a ranged read, and only a real
file answer goes on: the browser's own downloader is then handed the address and starts it, with the referer the file
host demands attached by a one-address rule that is dropped as soon as the download exists. Nothing of the extension
stays in the middle of it, and nothing appears in the tab strip.

Nothing here may end in silence. Every give-up in the card has a sentence in Arabic saying which step failed, and a
line behind «إيه اللي حصل؟» naming it (a timeout, a status, a challenge page) so a report of "it does not work" can be
turned into a step. The worker's own state is written where it survives the browser tearing the worker down, and the
download manager is asked for the truth rather than trusted from memory.

The walk runs in the extension's service worker, not in the page. It starts at the server's own page, posts the form
twice the way the site's buttons do, and reads the finished address out of the answer. A content script's own `fetch`
would be bound by CORS as soon as the walk leaves the site's origin; the worker has the host permissions, so it
follows the chain and hands the address back.

Only the site's own server is automated. frdl.io, usersdrive and nitroflare are other hosts with their own gates; the
card names them and leaves them to the person rather than pretending to resolve them.

From the app's links. The app's own «تحميل خارجي» links still work, for the case where the app is the one that has the
file's address. The site's file server refuses a direct link unless the site's referer comes with it. A browser cannot
send one; the app can. So the app opens the file's own address with one extra query parameter:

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
   lands where the browser puts downloads, under the name the server gives it - the extension names nothing and
   moves nothing.

Nothing is tied to a domain: the address and the referer both come out of the app's own link format, and the site's
card is only injected where the site's own markup says so.

## What it refuses to do

- Save an answer that is a page, whatever it is called and whatever the address ends in.
- Touch a navigation that has no `__downseed=` mark, or one whose payload is not `v:1`.
- Act on a link that is not one of our file shapes (media and archive extensions only).
- Work on a page that is not the site's: the panel is only injected where the site's own markup says so.

## Layout

    extension/      the loadable folder - the only thing that goes into the zip, byte for byte what a browser loads
    build.ps1       builds dist/downseed-link-opener-<version>.zip from extension/
    verify-load.ps1 loads that zip in a real browser and proves the worker runs and a handoff saves
    install.html    the Arabic install page handed out with the zip
    tests/          the browser-driven tests inherited from the app repo
    dist/           build output (not committed)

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

Needs Windows with Edge. It checks that no Downseed app is installed on the machine, extracts the zip to a temp folder,
loads that folder unpacked in Edge on a fresh profile, and prints one line per fact: the service worker's target and
state, what the worker answers when asked (its own manifest version), a screenshot of the extension's own popup page,
a loopback handoff that has to be saved, and an HTML answer that has to save nothing. The lines and the frames land in
`proof/`.

    pwsh -File verify-repeat.ps1 -Zip dist/downseed-link-opener-2.1.0.zip -Repeat 10

One green run is not evidence. `verify-repeat.ps1` runs the whole site proof again and again - varying a press straight
after the card appears and after a wait, one download and two at once, a cold browser profile and a warm one - and
fails if any single run fails. The number that matters is how many of the ten passed.

`.github/workflows/link-opener.yml` in the app repo runs exactly this on a Windows runner and commits the proof back to
the branch. When this project becomes its own repo, that workflow moves to the new repo's `.github/workflows/` as is.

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

## The proof files say which run wrote them

`proof/repeat.txt` starts with `run-id=<GitHub run id>` and a random nonce. The workflow keeps `proof/*.txt` in the
branch, so a campaign that dies before it writes anything would otherwise leave the previous run's table looking like
this run's result. The stamp makes a leftover table visible as one: a table without the run id of the run being read is
not evidence about that run.

## The campaign says where it stopped

The site step writes `proof/repeat-start.txt` before the ten-run campaign and `proof/repeat-exit.txt` after it. A
campaign that dies between those two files died inside the proof, and one that dies before both never started - which
is the difference between a product failure and a harness one, and the reason both files exist.
