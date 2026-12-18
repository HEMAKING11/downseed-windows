#!/usr/bin/env python3
"""One investigation, run on the runner, because the site refuses the office network with a 403.

The chain says the app reaches the wrapper the site puts on its download page and the
wrapper answers HTTP 200 with one byte and no redirect, so no gateway is ever reached.
This asks the same question several ways, one thing at a time, and prints only shapes:
status, byte count, whether a Location came back, how many Set-Cookie headers came back,
the content type, and - when the body is one byte - that byte in hex.

It never prints an address, a token, a cookie value or a body. The wrapper link is
found on a page the site serves and is used once per variation.
"""
import gzip
import http.client
import re
import ssl
import sys
import urllib.parse

UA_APP = ("Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 "
          "(KHTML, like Gecko) Downseed/1.0")
UA_BROWSER = ("Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 "
              "(KHTML, like Gecko) Chrome/131.0.0.0 Safari/537.36")
ARABIC = "ar,en;q=0.8"
CTX = ssl.create_default_context()


def ask(url, headers, method="GET", body=None, label="", follow=0):
    """One request, reported by shape only. follow>0 walks that many redirects, printing each hop's status and host -
    the front page answers 301 and the first version of this probe read the 301 body as the page."""
    for hop in range(follow + 1):
        resp, data, next_url = _once(url, headers, method, body, label if hop == 0 else f"   hop {hop}", hop_has_host=hop > 0)
        if next_url is None or hop == follow:
            # The address it actually read, not the one it asked for: a probe that reports a page by the name of a page
            # it did not fetch is how "the download page's own shape changed" got said about a film page.
            return resp, data, url
        url = next_url


_MARKS = {}


def _mark(host):
    """A host goes in as its mark (h1, h2), never as its name: this prints into a public workflow log.

    It printed the name until 2026-12-18, which is the same leak the app had - a diagnostic line that names a place
    where the log is public output. The mark keeps two lines about the same host comparable inside one run.
    """
    if not host:
        return "?"
    if host not in _MARKS:
        _MARKS[host] = "h" + str(len(_MARKS) + 1)
    return _MARKS[host]


def _once(url, headers, method="GET", body=None, label="", hop_has_host=False):
    parts = urllib.parse.urlsplit(url)
    conn = http.client.HTTPSConnection(parts.hostname, 443, timeout=30, context=CTX)
    path = parts.path or "/"
    if parts.query:
        path += "?" + parts.query
    try:
        conn.request(method, path, body=body, headers=headers)
        resp = conn.getresponse()
        data = resp.read()
        if (resp.getheader("Content-Encoding") or "").lower() == "gzip" and data:
            try:
                data = gzip.decompress(data)
            except Exception:
                pass
        location = "yes" if resp.getheader("Location") else "no"
        cookies = len(resp.headers.get_all("Set-Cookie") or [])
        ctype = (resp.getheader("Content-Type") or "-")[:30]
        one = ""
        if len(data) == 1:
            one = " byte=0x%02x" % data[0]
        print(f"{label:<44} status={resp.status} bytes={len(data)}{one} "
              f"location={location} setcookie={cookies} ctype={ctype}"
              f"{' host=' + _mark(parts.hostname or '') if hop_has_host else ''}", flush=True)
        target = resp.getheader("Location")
        nxt = None
        if target:
            nxt = urllib.parse.urljoin(url, target)
        return resp, data, nxt
    finally:
        conn.close()


def cookies_of(resp, jar):
    for raw in resp.headers.get_all("Set-Cookie") or []:
        name, _, rest = raw.partition("=")
        jar[name.strip()] = rest.split(";")[0]


def byte_report(data, label):
    """The one byte, three ways. A one-byte 200 is almost never a document, and which byte it is decides whether this is
    a refusal flag or a fragment of something."""
    if len(data) != 1:
        return
    b = data[0]
    ch = chr(b) if 32 <= b < 127 else "."
    print(f"   the byte: hex=0x{b:02x} char={ch!r} decimal={b}", flush=True)


def main():
    # The page is read with a browser's own headers, the way the pages job reads it; the wrapper is then asked with the
    # app's, because the app's request is the one under investigation. The first two lines say which UA the front page
    # accepts, so a 403 here is never mistaken for the wrapper's answer.
    page_headers = {"User-Agent": UA_BROWSER, "Accept-Language": ARABIC,
                    "Accept": "text/html,application/xhtml+xml,application/xml;q=0.9,*/*;q=0.8"}
    jar = {}

    app_pages = []
    app_wrappers = []
    if len(sys.argv) > 2 and sys.argv[1] == "--mirrors":
        for line in open(sys.argv[2], encoding="utf-8"):
            parts = line.rstrip("\n").split("\t")
            if len(parts) >= 5 and parts[4]:
                if parts[1] == "anchor":
                    app_wrappers.append(parts[4])
                else:
                    app_pages.append(parts[4])
        app_pages = list(dict.fromkeys(app_pages))
        app_wrappers = list(dict.fromkeys(app_wrappers))
        print(f"== the app's own page: {'found' if app_pages else 'none'}, "
              f"its own wrapper anchors: {len(app_wrappers)}", flush=True)
        if app_wrappers:
            # The app found these itself, so the matrix asks the exact address the app asks. Nothing here prints it.
            wrapper = app_wrappers[0]
            film = app_pages[0] if app_pages else ""
            base = {"User-Agent": UA_APP, "Accept-Language": ARABIC, "Accept": "*/*"}
            print("== the wrapper, one thing at a time", flush=True)
            variants = [
                ("A as the app sends it today", dict(base)),
                ("B + referer of the page it came from", dict(base, Referer=film)),
                ("C + that referer + a browser UA", dict(base, Referer=film, **{
                    "User-Agent": UA_BROWSER,
                    "Accept": "text/html,application/xhtml+xml,application/xml;q=0.9,*/*;q=0.8",
                    "Upgrade-Insecure-Requests": "1"})),
                ("D + referer + Accept-Language of a browser", dict(base, Referer=film, **{
                    "User-Agent": UA_BROWSER, "Accept-Language": "ar-EG,ar;q=0.9,en-US;q=0.8,en;q=0.7"})),
                ("E + referer + XHR header", dict(base, Referer=film, **{
                    "User-Agent": UA_BROWSER, "X-Requested-With": "XMLHttpRequest"})),
            ]
            for label, headers in variants:
                resp, data = ask(wrapper, headers, label=label)
                byte_report(data, label)
            resp, data = ask(wrapper, dict(base, Referer=film, **{"User-Agent": UA_BROWSER}),
                             method="POST", body=b"", label="F as POST")
            byte_report(data, "F")
            return 0

    print("== which user agent the front page accepts")
    ask("https://m.myseed.tv/main/", {"User-Agent": UA_APP, "Accept-Language": ARABIC,
                                     "Accept": "text/html,application/xhtml+xml"},
        label="front page, the app's UA")
    ask("https://m.myseed.tv/main/", dict(page_headers), label="front page, a browser UA")

    print("== the site's own pages")
    resp, body, _read = ask("https://m.myseed.tv/main/", page_headers, label="front page", follow=3)
    cookies_of(resp, jar)
    print(f"   cookies the site set: {len(jar)}", flush=True)

    # Both hosts: the front page answers 301 and lands on the other one, so a link pattern that names only the first
    # host finds nothing on the page that actually came back. That is what the first version of this did.
    links = re.findall(r'href="(https://[a-z.]*myseed\.(?:tv|sbs)/[^"]*)"', body.decode("utf-8", "replace"))
    films = [l for l in links if "/category/" not in l and l.rstrip("/").count("/") >= 3
             and not l.rstrip("/").endswith(("/main", "/movies", "/series", "/trend", "/recently"))]
    print(f"   film-shaped links on it: {len(films)}", flush=True)
    if not films:
        print("   the page did not come back as a page; stopping before the wrapper", flush=True)
        return 0

    # The first link that looks like a film is not always a page: one of them answered application/octet-stream with
    # 16640 bytes, which is a file and not a film. So the first few candidates are tried and the first page that carries
    # wrapper links is the one used, which is the same "positive evidence only" rule the app itself follows.
    wrappers = []
    film = ""
    mismatches = 0
    candidates = app_pages + films
    for index, candidate in enumerate(candidates[:8]):
        resp, body, _read = ask(candidate, page_headers, label=f"film candidate {index + 1}", follow=3)
        text = body.decode("utf-8", "replace")
        if "text/html" not in (resp.getheader("Content-Type") or ""):
            continue
        # The servers sit on the download page, not on the film page: the film page carries the way there. The app
        # walks the same two steps, so this does too rather than reading a page it knows has no wrapper on it.
        wrappers = re.findall(r'href="([^"]*?/l/[A-Za-z0-9_\-%]+)"', text)
        if wrappers:
            film = candidate
            print(f"   wrapper links on the app's own page: {len(wrappers)}", flush=True)
            break
        here = re.findall(r'href="([^"]*(?:\?|&)download[^"]*)"', text) + \
               re.findall(r'href="([^"]*/download/[^"]*)"', text)
        if not here:
            print("   no way to its download page on it", flush=True)
            continue
        target = urllib.parse.urljoin(candidate, here[0])
        resp, body, _read = ask(target, page_headers, label="   its download page", follow=3)
        text = body.decode("utf-8", "replace")
        wrappers = re.findall(r'href="([^"]*?/l/[A-Za-z0-9_\-%]+)"', text)
        # Which page it actually read, by shape: a path carrying /download/ is the download page, anything else is not.
        # Printing the path itself is not allowed - it can carry a slug that names the thing - so the answer is a word.
        read_is_download = "/download/" in (urllib.parse.urlsplit(_read).path or "")
        print(f"   the page it actually read: download-page={'yes' if read_is_download else 'no'} "
              f"status={resp.status} bytes={len(body)}", flush=True)
        if not read_is_download:
            print("   MISMATCH: the probe asked for a download page and read a different page - "
                  "what it says about this page's shape is about the page it read, not the one it meant", flush=True)
            mismatches += 1
        print(f"   wrapper links on the download page: {len(wrappers)}", flush=True)
        if not wrappers:
            # The page is here and the wrapper is not: so say what the page's own server tiles look like now, by shape
            # only. Path prefixes with counts, whether the list class is still there, and whether the address is handed
            # to a script instead of an anchor. No href, no token and no address is printed.
            prefixes = {}
            for href in re.findall(r'href="([^"]{0,200})"', text):
                path = urllib.parse.urlsplit(href).path or "/"
                key = "/".join(path.strip("/").split("/")[:2]) or "/"
                prefixes[key] = prefixes.get(key, 0) + 1
            top = sorted(prefixes.items(), key=lambda kv: -kv[1])[:6]
            print("   href path prefixes: " + ", ".join(f"{k}={v}" for k, v in top), flush=True)
            print("   downloads list class present: " + ("yes" if "downloads__links" in text else "no"), flush=True)
            print("   the page mentions /l/ at all: " + str(text.count("/l/")), flush=True)
            print("   anchors carrying a data- attribute: " + str(len(re.findall(r'<a[^>]*data-[a-z-]+=', text))), flush=True)
        if wrappers:
            film = target
            break
    if mismatches:
        # The probe's conclusion is only about pages it actually read. A fetch called by the name of a page it did not
        # fetch is the same defect as a token nobody defined: a name not checked against what it points at.
        print(f"   the probe read a different page than it asked for on {mismatches} of them: "
              "its conclusion about the page's shape is not evidence", flush=True)
        return 1
    if not wrappers:
        print("   no wrapper on any of the first six films: the download page's own shape changed", flush=True)
        return 0

    wrapper = wrappers[0]
    if wrapper.startswith("/"):
        wrapper = "https://m.myseed.tv" + wrapper
    base = {"User-Agent": UA_APP, "Accept-Language": ARABIC, "Accept": "*/*"}
    cookie_header = "; ".join(f"{k}={v}" for k, v in jar.items())

    print("== the wrapper, one thing at a time")
    variants = [
        ("A as the app sends it today", dict(base)),
        ("B + referer of the page it came from", dict(base, Referer=film)),
        ("C + that referer + the site's cookies", dict(base, Referer=film, Cookie=cookie_header)),
        ("D + referer + a browser UA", dict(base, Referer=film, **{
            "User-Agent": UA_BROWSER,
            "Accept": "text/html,application/xhtml+xml,application/xml;q=0.9,*/*;q=0.8",
            "Upgrade-Insecure-Requests": "1"})),
        ("E + referer + Accept-Language of a browser", dict(base, Referer=film, **{
            "User-Agent": UA_BROWSER, "Accept-Language": "ar-EG,ar;q=0.9,en-US;q=0.8,en;q=0.7"})),
        ("F + referer + XHR header", dict(base, Referer=film, **{
            "User-Agent": UA_BROWSER, "X-Requested-With": "XMLHttpRequest"})),
    ]
    for label, headers in variants:
        resp, data = ask(wrapper, headers, label=label)
        byte_report(data, label)
    resp, data = ask(wrapper, dict(base, Referer=film, **{"User-Agent": UA_BROWSER}),
                     method="POST", body=b"", label="G as POST")
    byte_report(data, "G")

    print("== and whether the page's own script builds that address", flush=True)
    near = re.findall(r".{120}/l/", text)
    print(f"   places where /l/ sits in markup or script: {len(near)}", flush=True)
    scripted = [n for n in near if "<a " not in n]
    print(f"   of those, not inside an anchor tag: {len(scripted)}", flush=True)
    return 0


if __name__ == "__main__":
    sys.exit(main())
