#!/usr/bin/env python3
"""A local stand-in for a site's access check, so the hand-off can be proved without touching the site.

The site's own check cannot be raised from a runner: main stopped all probing of it, and a check that a runner earns is
a check answered by a machine. This fixture serves the same *shape* of answer - a 403 whose body carries the marker the
app recognises - and then, once a clearance cookie exists, the page the app wanted. Nothing here talks to the network.

What it can prove: the row's own state and sentence, the press, the visible window opening on the page, the one read of
the cookie store when the person says they are done, and the retry going through with what was read.
What it cannot prove: that the real site's challenge looks like this marker, or that a real clearance is accepted.
"""
import http.server
import socketserver
import sys

# The marker the app recognises, plus a refresh that stands in for the person: no person is at the keyboard on a runner,
# so the fixture's own page clears itself. A real site's page waits for a click, which is the whole point of the hand-off.
MARKER = ("<html><head><title>Just a moment...</title>"
          "<meta http-equiv='refresh' content='1;url=/verify'></head>"
          "<body><p>checking</p><script>window._cf_chl_opt={}</script></body></html>")
# The fixture's page clears itself, because no person is at the keyboard on a runner. A real page waits for a person.
VERIFY = "<html><body><p>clearing</p><meta http-equiv='refresh' content='0;url=/verify'></body></html>"
CLEARED = "<html><body><p>cleared</p></body></html>"
PAGE = "<html><body><a href='/file.bin'>file</a></body></html>"
BYTES = b"x" * (2 * 1024 * 1024)


class Handler(http.server.BaseHTTPRequestHandler):
    def do_GET(self):
        has = "cf_clearance=" in (self.headers.get("Cookie") or "")
        if self.path == "/verify":
            self.send_response(200)
            self.send_header("Set-Cookie", "cf_clearance=fixture-clearance-value; Path=/; Max-Age=600")
            self.send_header("Content-Type", "text/html; charset=utf-8")
            self.send_header("Content-Length", str(len(CLEARED)))
            self.end_headers()
            self.wfile.write(CLEARED.encode())
            return
        if not has:
            body = MARKER.encode()
            self.send_response(403)
            # The header the engine's own check reads (RangeClient.IsChallenge), plus the body marker the page path reads.
            # Both, because a real check answers with both and a fixture that only carried one would prove half a path.
            self.send_header("cf-mitigated", "challenge")
            self.send_header("Content-Type", "text/html; charset=utf-8")
            self.send_header("Content-Length", str(len(body)))
            self.end_headers()
            self.wfile.write(body)
            return
        if self.path == "/file.bin":
            # The file is only served once the clearance exists - which is the whole point of the check.
            self.send_response(200)
            self.send_header("Content-Type", "application/octet-stream")
            self.send_header("Content-Length", str(len(BYTES)))
            self.end_headers()
            self.wfile.write(BYTES)
            return
        body = (VERIFY if self.path == "/verify-me" else PAGE).encode()
        self.send_response(200)
        self.send_header("Content-Type", "text/html; charset=utf-8")
        self.send_header("Content-Length", str(len(body)))
        self.end_headers()
        self.wfile.write(body)

    def log_message(self, fmt, *args):
        # Counts only: no paths, no headers, no bodies.
        sys.stderr.write("fixture: request\n")


if __name__ == "__main__":
    port = int(sys.argv[1]) if len(sys.argv) > 1 else 8130
    socketserver.TCPServer.allow_reuse_address = True
    with socketserver.TCPServer(("127.0.0.1", port), Handler) as srv:
        print(f"fixture on 127.0.0.1:{port}", flush=True)
        srv.serve_forever()
