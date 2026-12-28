// A stand-in for the file host, for testing the extension without the real site.
//
// It behaves like the real host in the one way that matters: without the site's referer it answers with a small
// "official site" page (HTTP 200, so the status says nothing), and with the referer it answers with the file.
//
//   node server.mjs --port 8777 --log /tmp/fixture.log
//
// Routes:
//   /site/                      the "site" the referer must name
//   /media/<name>               the file; needs Referer: http://127.0.0.1:<port>/site/
//   /page/<name>.mkv            always an HTML page, even with the right referer (the view-page case)
//   /forbidden/<name>           always 403
//   /signed/<name>?token=..&exp=..   the file, and the token/exp must be exactly as issued: a host that signs its
//                               query string, to prove an added parameter never reaches it

import http from "node:http";
import fs from "node:fs";
import crypto from "node:crypto";

const args = process.argv.slice(2);
const arg = (name, fallback) => {
  const i = args.indexOf("--" + name);
  return i >= 0 && args[i + 1] ? args[i + 1] : fallback;
};

const port = Number(arg("port", "8777"));
const logPath = arg("log", "/tmp/fixture.log");
const size = Number(arg("size", String(3 * 1024 * 1024)));
const SITE = `http://127.0.0.1:${port}/site/`;

const log = fs.createWriteStream(logPath, { flags: "w" });

function record(entry) {
  log.write(JSON.stringify(entry) + "\n");
}

function patternBytes() {
  const buf = Buffer.allocUnsafe(size);
  for (let i = 0; i < size; i++) buf[i] = i % 251;
  return buf;
}
const BODY = patternBytes();
const HASH = crypto.createHash("sha256").update(BODY).digest("hex");

const PLACEHOLDER = `<!DOCTYPE html><html><head><title>Official Site</title></head><body>
<a href="/"><img src="/logo.png"></a><p>Official site</p></body></html>`;

function sendFile(req, res, name) {
  const base = { method: req.method, path: req.url, referer: req.headers.referer || "", range: req.headers.range || "" };
  const range = req.headers.range || "";
  const m = /bytes=(\d+)-(\d*)/.exec(range);
  const headers = {
    "Content-Type": "video/x-matroska",
    "Content-Disposition": `attachment; filename="${name}"`,
    "Accept-Ranges": "bytes",
  };
  if (m) {
    const start = Number(m[1]);
    const end = m[2] ? Number(m[2]) : Math.min(start + 1024 * 1024 - 1, size - 1);
    if (start >= size) {
      res.writeHead(416, { "Content-Range": `bytes */${size}` });
      res.end();
      record({ at: Date.now(), ...base, status: 416, sent: 0 });
      return;
    }
    const slice = BODY.subarray(start, end + 1);
    res.writeHead(206, { ...headers, "Content-Range": `bytes ${start}-${end}/${size}`, "Content-Length": slice.length });
    res.end(slice);
    record({ at: Date.now(), ...base, status: 206, sent: slice.length });
    return;
  }
  res.writeHead(200, { ...headers, "Content-Length": size });
  res.end(BODY);
  record({ at: Date.now(), ...base, status: 200, sent: size });
}

const server = http.createServer((req, res) => {
  const referer = req.headers.referer || "";
  const url = new URL(req.url, `http://127.0.0.1:${port}`);
  const path = url.pathname;
  const entry = {
    at: Date.now(),
    method: req.method,
    path: path + (url.search || ""),
    query: url.search || "",
    referer,
    range: req.headers.range || "",
    origin: req.headers.origin || "",
  };

  if (path === "/log") {
    res.writeHead(200, { "Content-Type": "application/json" });
    res.end(JSON.stringify({ hash: HASH, size, site: SITE }));
    return;
  }

  const name = decodeURIComponent(path.split("/").pop() || "file.bin");


  // --- The site's own shape, for the panel's lifecycle: a download page, the wrapper, the intermediate page, the file.
  if (path === "/site/download-one/" || path === "/site/download-broken/") {
    const file = path.includes("one") ? "./fixture-one.html" : "./fixture-broken.html";
    const html = fs.readFileSync(new URL(file, import.meta.url), "utf8")
      .replaceAll("SERVER_BASE", `http://127.0.0.1:${port}/site`);
    res.writeHead(200, { "Content-Type": "text/html; charset=utf-8" });
    res.end(html);
    record({ ...entry, status: 200 });
    return;
  }

  if (path === "/site/download/") {
    const html = fs.readFileSync(new URL("./fixture-page.html", import.meta.url), "utf8")
      .replaceAll("SERVER_BASE", `http://127.0.0.1:${port}/site`);
    res.writeHead(200, { "Content-Type": "text/html; charset=utf-8" });
    res.end(html);
    record({ ...entry, status: 200 });
    return;
  }

  if (path.startsWith("/site/l/")) {
    res.writeHead(302, { Location: `/site/category/dl/?r=1` });
    res.end();
    record({ ...entry, status: 302 });
    return;
  }

  if (path === "/site/category/dl/") {
    if (!url.searchParams.get("as")) {
      res.writeHead(200, { "Content-Type": "text/html; charset=utf-8" });
      res.end(`<!DOCTYPE html><html dir="rtl"><body><a href="/site/category/dl/?r=1&as=1">تحميل</a></body></html>`);
      record({ ...entry, status: 200 });
      return;
    }
    res.writeHead(200, { "Content-Type": "text/html; charset=utf-8" });
    // The file host is a different host on purpose: the panel only accepts a file address that is not the site's own.
    res.end(`<!DOCTYPE html><html dir="rtl"><body><a href="http://localhost:${port}/media/Fixture.Film.2026.1080p.mkv">تحميل</a></body></html>`);
    record({ ...entry, status: 200 });
    return;
  }

  if (path.startsWith("/site/")) {
    res.writeHead(200, { "Content-Type": "text/html; charset=utf-8" });
    res.end(`<!DOCTYPE html><html><head><title>Site</title></head><body><h1>${name}</h1></body></html>`);
    record({ ...entry, status: 200 });
    return;
  }

  if (path.startsWith("/forbidden/")) {
    res.writeHead(403, { "Content-Type": "text/html; charset=utf-8" });
    res.end("<html><body>403</body></html>");
    record({ ...entry, status: 403 });
    return;
  }

  if (path.startsWith("/page/")) {
    // The view page: an address that ends in the file's name and answers with a page, exactly the shape that used
    // to be saved as the film.
    res.writeHead(200, { "Content-Type": "text/html; charset=utf-8" });
    res.end(`<!DOCTYPE html><html><head><title>${name}</title></head><body><h1>${name}</h1><p>Watch page</p></body></html>`);
    record({ ...entry, status: 200 });
    return;
  }

  if (path.startsWith("/signed/")) {
    // A signed address: the token is the hash of exactly these two parameters, in this order.
    const token = url.searchParams.get("token") || "";
    const exp = url.searchParams.get("exp") || "";
    const want = crypto.createHash("sha1").update(`token=${token}&exp=${exp}`).digest("hex").slice(0, 16);
    if (referer !== SITE || token !== "abc123" || exp !== "9999999999" || url.search !== `?token=${token}&exp=${exp}`) {
      res.writeHead(403, { "Content-Type": "text/html; charset=utf-8" });
      res.end("<html><body>bad signature</body></html>");
      record({ ...entry, status: 403, why: "signature" });
      return;
    }
    sendFile(req, res, name);
    return;
  }

  if (path.startsWith("/media/")) {
    // The panel hands the site's own origin as the referer; the phase-one tests hand the site path. Both are the
    // site; an empty or foreign referer is still refused.
    if (referer !== SITE && referer !== `http://127.0.0.1:${port}/`) {
      // The refusal that made the old build save an HTML page: 200, and a page.
      res.writeHead(200, { "Content-Type": "text/html; charset=utf-8" });
      res.end(PLACEHOLDER);
      record({ ...entry, status: 200, why: "placeholder" });
      return;
    }
    sendFile(req, res, name);
    return;
  }

  res.writeHead(404, { "Content-Type": "text/plain" });
  res.end("no");
  record({ ...entry, status: 404 });
});

server.listen(port, "127.0.0.1", () => {
  console.log(JSON.stringify({ ready: true, port, size, hash: HASH, site: SITE }));
});
