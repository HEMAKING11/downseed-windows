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
import sys
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer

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
    "/category/foreign-movies/": "category-foreign-movies-2026-12-14.html",
    "/category/foreign-movies/page/2/": "category-foreign-movies-page2-2026-12-14.html",
    "/find/": "search-movies-2026-12-12.html",
}

POSTS = {
    "/filter__posts/": "ajax-movies-2026-12-14.json",
    "/episoeds__slider/": "ajax-episodes-2026-12-14.json",
    "/series__filter/": "ajax-series-2026-12-14.json",
}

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
            self._send(404, b"not in the saved answers", "text/plain; charset=utf-8")
            return
        body = read(name)
        if body is None:
            self._send(404, b"saved answer missing on disk", "text/plain; charset=utf-8")
            return
        self._send(200, body, ctype)

    def do_GET(self):
        if self.path.split("?")[0] in ("/", ""):
            self._answer({"/": "feed-main-2026-12-14.html"}, "text/html; charset=utf-8")
            return
        self._answer(PAGES, "text/html; charset=utf-8")

    def do_HEAD(self):
        self.do_GET()

    def do_POST(self):
        length = int(self.headers.get("Content-Length") or 0)
        if length:
            self.rfile.read(length)
        self._answer(POSTS, "application/json; charset=utf-8")


def main():
    global FIXTURES
    parser = argparse.ArgumentParser()
    parser.add_argument("--port", type=int, default=443)
    parser.add_argument("--fixtures", required=True)
    parser.add_argument("--cert", required=True)
    parser.add_argument("--key", required=True)
    args = parser.parse_args()
    FIXTURES = args.fixtures

    server = ThreadingHTTPServer(("0.0.0.0", args.port), Handler)
    context = ssl.SSLContext(ssl.PROTOCOL_TLS_SERVER)
    context.load_cert_chain(args.cert, args.key)
    server.socket = context.wrap_socket(server.socket, server_side=True)
    print("serving the site's saved answers on port %d from %s" % (args.port, args.fixtures), flush=True)
    server.serve_forever()


if __name__ == "__main__":
    main()
