#!/usr/bin/env python3
"""A local server for the films: pages the reader can walk, or one direct file, served concurrently.

The first version of this was a single-threaded PowerShell listener. It served one connection at a time, and the
engine opens several range connections at once, so the ranges queued behind each other: on the runner the row sat
at 65,536 bytes for a minute and then took the other eight megabytes in one burst, and the film showed a stalled
download that was this server's fault, not the app's. This one is threaded, so every range is served as it arrives,
and the bytes are still paced so a film has something to watch.

  film-server.py --port 8099 --mode pages   # a page, a quality page with two qualities, and the files behind them
  film-server.py --port 8098 --mode file --name external-check.mp4 --size-mb 8

Nothing here is on the internet: it binds loopback only and answers 404 to every address it was not asked for.
"""

import argparse
import re
import threading
import time
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer

PAGE_ONE = (
    '<html><body><div class="entry">'
    '<a class="download" href="/download/film/">تحميل</a>'
    '</div></body></html>'
)

PAGE_TWO = (
    '<html><body>'
    '<div data-quality="1080p"><h4>1080p — 6 MB</h4><a class="downloadbtn" href="/files/film-1080.mp4">سيرفر ١</a></div>'
    '<div data-quality="720p"><h4>720p — 6 MB</h4><a class="downloadbtn" href="/files/film-720.mp4">سيرفر ١</a></div>'
    '<p>صفحة تجريبية لفيلم محلي، الجودات فوق والملف على نفس السيرفر.</p>'
    '</body></html>'
)


def body_for(size_mb, seed):
    """A body with a different first byte per seed, so two files are not the same file."""
    size = size_mb * 1024 * 1024
    block = bytes((i * 7 + seed) & 0xFF for i in range(65536))
    return (block * (size // len(block) + 1))[:size]


class Handler(BaseHTTPRequestHandler):
    protocol_version = "HTTP/1.1"

    def log_message(self, fmt, *args):  # the film's log is the app's, not this server's noise
        pass

    def do_GET(self):
        path = self.path.split("?")[0]
        conf = self.server.conf
        if conf["mode"] == "pages":
            if path in ("/", "/index.html"):
                return self.send_html(PAGE_ONE)
            if path.startswith("/download/film"):
                return self.send_html(PAGE_TWO)
            if path.startswith("/files/"):
                return self.send_file(conf["files"]["/files/film-1080.mp4"] if path.endswith("1080.mp4")
                                      else conf["files"]["/files/film-720.mp4"])
            return self.send_not_found()
        # mode file: the one address is the file, and every other address is a 404, so nothing here can be read as a page
        if path == conf["file_path"]:
            return self.send_file(conf["file_body"])
        return self.send_not_found()

    def send_html(self, html):
        body = html.encode("utf-8")
        self.send_response(200)
        self.send_header("Content-Type", "text/html; charset=utf-8")
        self.send_header("Content-Length", str(len(body)))
        self.send_header("Connection", "close")
        self.end_headers()
        self.wfile.write(body)

    def send_not_found(self):
        body = b"no"
        self.send_response(404)
        self.send_header("Content-Type", "text/plain")
        self.send_header("Content-Length", str(len(body)))
        self.send_header("Connection", "close")
        self.end_headers()
        self.wfile.write(body)

    def send_file(self, body):
        conf = self.server.conf
        # Each connection gets a different speed. The engine counts a chunk when it finishes, and its smallest chunk
        # is 4 MB, so an 8 MB file with four connections is two chunks that finish together: the row reads 0% and
        # then 100% and there is no progress to film. A real CDN does not hand out equal speeds either. The mix is
        # fixed and printed, so the film is a server with a slow connection in it, not a faked progress bar.
        with conf["lock"]:
            index = conf["served"]
            conf["served"] += 1
        multiplier = conf["multipliers"][index % len(conf["multipliers"])]
        start, end = 0, len(body) - 1
        status = 200
        asked = self.headers.get("Range")
        if asked:
            m = re.match(r"bytes=(\d+)-(\d*)", asked)
            if m:
                start = int(m.group(1))
                end = int(m.group(2)) if m.group(2) else len(body) - 1
                end = min(end, len(body) - 1)
                status = 206
        part = body[start:end + 1]
        self.send_response(status)
        self.send_header("Content-Type", "video/mp4")
        self.send_header("Content-Length", str(len(part)))
        self.send_header("Accept-Ranges", "bytes")
        self.send_header("ETag", '"film-server-1"')
        self.send_header("Connection", "close")
        if status == 206:
            self.send_header("Content-Range", "bytes %d-%d/%d" % (start, end, len(body)))
        self.end_headers()
        # Paced, and paced per connection: a film needs the download to take long enough to watch, and a threaded
        # server keeps that pace on every range at once instead of one after another.
        chunk = 65536
        per_chunk = chunk / float(conf["rate_kb"] * 1024 * multiplier)
        sent = 0
        try:
            while sent < len(part):
                self.wfile.write(part[sent:sent + chunk])
                self.wfile.flush()
                sent += chunk
                time.sleep(per_chunk)
        except (BrokenPipeError, ConnectionResetError):
            pass  # the app let go of a connection: that is the pause, and it is not an error here


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument("--port", type=int, required=True)
    ap.add_argument("--mode", choices=["pages", "file"], required=True)
    ap.add_argument("--name", default="external-check.mp4")
    ap.add_argument("--size-mb", type=int, default=8)
    ap.add_argument("--rate-kb", type=int, default=500, help="the fastest connection, kilobytes per second")
    ap.add_argument("--seconds", type=int, default=600)
    args = ap.parse_args()

    conf = {"mode": args.mode, "rate_kb": args.rate_kb, "files": {}, "served": 0,
            "lock": threading.Lock(), "multipliers": [1.0, 0.25, 0.6, 0.35]}
    if args.mode == "file":
        conf["file_path"] = "/files/" + args.name
        conf["file_body"] = body_for(args.size_mb, 11)
    else:
        conf["files"]["/files/film-1080.mp4"] = body_for(6, 7)
        conf["files"]["/files/film-720.mp4"] = body_for(6, 13)

    server = ThreadingHTTPServer(("127.0.0.1", args.port), Handler)
    server.daemon_threads = True
    server.conf = conf
    threading.Thread(target=server.serve_forever, daemon=True).start()
    print("film-server: mode=%s port=%d rate=%d KB/s" % (args.mode, args.port, args.rate_kb), flush=True)
    time.sleep(args.seconds)
    server.shutdown()


if __name__ == "__main__":
    main()
