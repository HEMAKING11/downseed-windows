#!/usr/bin/env python3
"""The site's own saved answers, served over HTTPS at the site's own host names, for a shot run only.

The browse and home screens cannot be photographed without a site, and a Windows runner does not get one:
the same wrapper answers a Linux runner with bytes and a Windows runner with nothing, which is the site's
problem and not the app's. So the harness redirects the host names at the network layer - a hosts entry and
this server - and the app makes exactly the request it makes in production, to the same address, over the
same TLS. No line of production code knows this exists, which is the only way the still proves anything
about the path.

  site-server.py --port 443 --fixtures tests/Downseed.Site.Tests/Fixtures --cert cert.pem --key key.pem

Every address it has no answer for is a 404, so a page the app asks for and this does not carry shows up as
a missing page rather than as a page that looks right. The answers are the site's own, saved on 2026-12-14;
nothing here is invented and nothing here is on the internet.
"""

import argparse
import os
import ssl
import time
import sys
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer
from urllib.parse import unquote

# The site's own address -> the file its answer was saved in. The AJAX endpoints keep the site's names,
# misspelling included: «episoeds__slider» is what the site calls it.
PAGES = {
    "/main/": "feed-main-2026-12-14.html",
    "/main": "feed-main-2026-12-14.html",
    "/trend/": "feed-trend-2026-12-14.html",
    "/trend": "feed-trend-2026-12-14.html",
    "/recently/": "feed-recently-2026-12-14.html",
    "/recently": "feed-recently-2026-12-14.html",
    "/movies/": "movies-2026-12-14.html",
    "/movies": "movies-2026-12-14.html",
    "/series/": "series-2026-12-14.html",
    "/series": "series-2026-12-14.html",
    # The site's search page, captured 2026-12-30 for the word «مسلسل»: the harness had no saved answer for /find/, so
    # every search a shot run made was answered 404 and the frame said «هذه الصفحة غير موجودة على الموقع» over a search
    # box that had worked. The word and the date are here because a search page is a snapshot of a site that changes.
    # The page's grid is filled through the row endpoints, which this server already answers with the saved ajax files.
    "/find/": "find-2026-12-30.html",
    "/find": "find-2026-12-30.html",
    "/category/foreign-movies/": "category-foreign-movies-2026-12-14.html",
    "/category/foreign-movies/page/2/": "category-foreign-movies-page2-2026-12-14.html",
    "/find/": "search-movies-2026-12-12.html",
    # One saved film page, so a shot of the film page is a film page and not a card's address the harness has no
    # answer for. The address is the one the saved page's own canonical names, so the frame is the page at the address
    # the site published. Both spellings, because a request may arrive encoded or not.
    # A film page and the download page it links to, both the site's own saved markup: a film's page is two pages, and
    # serving only the second one at the first one's address is what made a still of the film page read "the page
    # changed and could not be read" - the walk looks for the download page's link and there was none on the page it got.
    "/%d9%81%d9%8a%d9%84%d9%85-spider-man-brand-new-day-2026-%d9%85%d8%aa%d8%b1%d8%ac%d9%85/": "real/film-page-2026-12-18.html",
    "/فيلم-spider-man-brand-new-day-2026-مترجم/": "real/film-page-2026-12-18.html",
    "/%d9%81%d9%8a%d9%84%d9%85-spider-man-brand-new-day-2026-%d9%85%d8%aa%d8%b1%d8%ac%d9%85/download/": "real/film-download-page-2026-12-18.html",
    "/فيلم-spider-man-brand-new-day-2026-مترجم/download/": "real/film-download-page-2026-12-18.html",
}

# The search page's tabs, by the type each one asks for. The site answers each tab with a page that marks that tab
# active, so a saved page per type is what lets a walk show the press changed the tab and the cards under it.
SEARCH_BY_TYPE = {
    "": "search-all-episodes-2026-12-12.html",
    "movies": "search-movies-2026-12-12.html",
}

POSTS = {
    "/filter__posts/": "ajax-movies-2026-12-14.json",
    "/episoeds__slider/": "ajax-episodes-2026-12-14.json",
    "/series__filter/": "ajax-series-2026-12-14.json",
}

# A row's answer depends on which choice was pressed, so the films endpoint has one saved answer per choice. Keyed by
# the choice's own data-key, which is what the site's script sends in the form: pressing «الاعلي تقييما IMDb» and
# pressing the default must not draw the same films, or the frame cannot show that a press did anything.
POSTS_BY_KEY = {
    ("/filter__posts/", "rating__imdb"): "filter__posts-films-rating__imdb-2026-12-14.json",
}

# The site's art. The saved pages name their posters at the site's own addresses, and a runner cannot fetch them
# (403 to this machine and to the runner, measured 2026-12-15), so a card in a frame would draw an empty plate - and a
# plate with nothing in it cannot answer what a card frame is taken for: whether a title band survives over a busy
# picture. Every /wp-content/ address is answered from `media/` when that file was saved, and otherwise with one of the
# stand-ins in `posters/`, chosen by the address so a card keeps the same picture between frames. The stand-ins are
# generated, they are not the site's art, and `posters/README.md` says so; the frame carries the line as well.
MEDIA_PREFIX = "/wp-content/"
STANDINS = []

FIXTURES = ""


def read(name):
    path = os.path.join(FIXTURES, name)
    try:
        with open(path, "rb") as handle:
            return handle.read()
    except OSError:
        return None


class Handler(BaseHTTPRequestHandler):
    protocol_version = "HTTP/1.1"
    server_version = "downseed-shot-site"

    def log_message(self, fmt, *args):
        # One line per request, safe fields only: method, path, status, bytes. No query string, no body.
        pass

    def _send(self, status, body, ctype):
        self.send_response(status)
        self.send_header("Content-Type", ctype)
        self.send_header("Content-Length", str(len(body)))
        self.send_header("Connection", "close")
        self.end_headers()
        if self.command != "HEAD":
            self.wfile.write(body)
        sys.stdout.write("%s %s -> %d (%d bytes)\n" % (self.command, self.path.split("?")[0], status, len(body)))
        sys.stdout.flush()

    def _answer(self, table, ctype):
        path = self.path.split("?")[0]
        if not path.endswith("/") and (path + "/") in table:
            path += "/"
        name = table.get(path)
        if name is None:
            # A request may arrive with its escapes in either case - .NET's Uri canonicalises them to upper case, the
            # saved page's own canonical writes them in lower - and the saved answers are keyed by what the page said.
            # Comparing the decoded path is what makes one saved answer answer both, instead of a 404 that reads as the
            # site not having the page. Measured on the stills run of 7396803: the film page was answered 404 and the
            # frame said «هذه الصفحة غير موجودة على الموقع» over a page the harness had on disk all along.
            name = table.get(unquote(path))
        if name is None:
            self._send(404, b"not in the saved answers", "text/plain; charset=utf-8")
            return
        body = read(name)
        if body is None:
            self._send(404, b"saved answer missing on disk", "text/plain; charset=utf-8")
            return
        self._send(200, body, ctype)

    def _media(self, path):
        saved = os.path.join(FIXTURES, "media", path[len(MEDIA_PREFIX):])
        if os.path.isfile(saved):
            with open(saved, "rb") as handle:
                self._send(200, handle.read(), "image/jpeg")
            return
        if not STANDINS:
            self._send(404, b"no art for this address", "text/plain; charset=utf-8")
            return
        digest = 0
        for ch in path:
            digest = (digest * 31 + ord(ch)) & 0x7FFFFFFF
        with open(STANDINS[digest % len(STANDINS)], "rb") as handle:
            self._send(200, handle.read(), "image/jpeg")

    def _slow_file(self, size=12 * 1024 * 1024, chunk=64 * 1024, pause=0.02):
        """One file, sent in chunks with a pause between them, so a row stays running long enough to be read twice."""
        self.send_response(200)
        self.send_header("Content-Type", "video/mp4")
        self.send_header("Content-Length", str(size))
        self.send_header("Accept-Ranges", "none")
        self.end_headers()
        if self.command == "HEAD":
            return
        try:
            block = b"\x00" * chunk
            sent = 0
            while sent < size:
                take = min(chunk, size - sent)
                self.wfile.write(block[:take])
                self.wfile.flush()
                sent += take
                time.sleep(pause)
        except (BrokenPipeError, ConnectionResetError):
            pass

    def do_GET(self):
        bare = self.path.split("?")[0]
        # A page that takes its time, for the one thing a still cannot prove on a fast local server: that the scan line
        # counts while a scan is running. Without it a scan finishes inside the first second and the counter is never
        # on the screen long enough to photograph, which is a measurement that cannot come out true.
        if bare.startswith("/slow/"):
            time.sleep(4)
            self._answer({"/": "feed-main-2026-12-14.html"}, "text/html; charset=utf-8")
            return
        # A file that arrives slowly, for the one thing a still cannot prove about the row's accessible name: the name
        # has to follow the row through queued, running and done, and a file that lands in half a second leaves no
        # moment in between to read. 12 MB at about 3 MB/s is four seconds of a running row.
        if bare == "/slowfile.mp4":
            self._slow_file()
            return
        if bare.startswith(MEDIA_PREFIX):
            self._media(bare)
            return
        if bare in ("/", ""):
            self._answer({"/": "feed-main-2026-12-14.html"}, "text/html; charset=utf-8")
            return
        # The search page's own tabs: each tab is a request with a different `type`, and the saved page says which tab
        # it belongs to. Serving one saved page for every tab made a press look like it did nothing - the page came
        # back with the same tab marked active - so the walk could not show that the search screen's tabs work at all.
        # An unknown type falls through to the films page, which is the answer this server gave for every search until
        # 22 Dec 2026.
        if bare.rstrip("/") == "/find":
            query = self.path.split("?", 1)[1] if "?" in self.path else ""
            kind = ""
            for pair in query.split("&"):
                if pair.startswith("type="):
                    kind = unquote(pair[5:])
            self._answer({"/": SEARCH_BY_TYPE.get(kind, "search-movies-2026-12-12.html")},
                         "text/html; charset=utf-8")
            return
        self._answer(PAGES, "text/html; charset=utf-8")

    def do_HEAD(self):
        self.do_GET()

    def do_POST(self):
        length = int(self.headers.get("Content-Length") or 0)
        body = self.rfile.read(length).decode("utf-8", "replace") if length else ""
        path = self.path.split("?")[0]
        if not path.endswith("/") and (path + "/") in POSTS:
            path += "/"
        # The form's own key decides which saved answer this is, when this endpoint has more than one.
        fields = {}
        for pair in body.split("&"):
            if "=" in pair:
                name, value = pair.split("=", 1)
                fields[unquote(name)] = unquote(value)
        for (endpoint, key), name in POSTS_BY_KEY.items():
            if endpoint == path and fields.get("key") == key:
                payload = read(name)
                if payload is None:
                    self._send(404, b"saved answer missing on disk", "text/plain; charset=utf-8")
                    return
                self._send(200, payload, "application/json; charset=utf-8")
                return
        self._answer(POSTS, "application/json; charset=utf-8")


class TlsServer(ThreadingHTTPServer):
    """Accepts each connection and does the handshake itself, so one bad handshake is a line in the log and not a
    dead server. The first version wrapped the listening socket, which put the handshake in accept() - a client
    that refused the certificate stopped the server, and its reason died in an unflushed stderr buffer."""

    context = None

    def get_request(self):
        sock, addr = self.socket.accept()
        try:
            wrapped = self.context.wrap_socket(sock, server_side=True)
            sys.stdout.write("TLS ok from %s: %s %s\n" % (addr[0], wrapped.version(), wrapped.cipher()[0]))
            sys.stdout.flush()
            return wrapped, addr
        except Exception as exc:
            sys.stdout.write("TLS handshake failed from %s: %s %s\n" % (addr[0], type(exc).__name__, exc))
            sys.stdout.flush()
            try:
                sock.close()
            except OSError:
                pass
            raise OSError("handshake refused")


def main():
    global FIXTURES
    parser = argparse.ArgumentParser()
    parser.add_argument("--port", type=int, default=443)
    parser.add_argument("--fixtures", required=True)
    parser.add_argument("--cert", required=True)
    parser.add_argument("--key", required=True)
    args = parser.parse_args()
    FIXTURES = args.fixtures
    posters = os.path.join(FIXTURES, "posters")
    if os.path.isdir(posters):
        STANDINS.extend(sorted(os.path.join(posters, n) for n in os.listdir(posters) if n.endswith(".jpg")))

    context = ssl.SSLContext(ssl.PROTOCOL_TLS_SERVER)
    context.load_cert_chain(args.cert, args.key)
    server = TlsServer(("0.0.0.0", args.port), Handler)
    server.context = context
    print("serving the site's saved answers on port %d from %s" % (args.port, args.fixtures), flush=True)
    try:
        server.serve_forever()
    except Exception as exc:
        sys.stdout.write("server stopped: %s %s\n" % (type(exc).__name__, exc))
        sys.stdout.flush()


if __name__ == "__main__":
    main()
