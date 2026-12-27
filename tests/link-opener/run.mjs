// Drives a real Chrome with the extension loaded, against the fixture host, and checks what actually happened:
// the bytes on disk, the headers on the wire, and what the tab was left showing.
//
//   node run.mjs [--keep]
//
// Every check writes a line; the screenshots land in the report folder. No network, no site: the fixture host is the
// only server, so a passing run says nothing about the site - the live run is a separate script.

import { spawn } from "node:child_process";
import fs from "node:fs";
import path from "node:path";
import crypto from "node:crypto";
import http from "node:http";

const HERE = path.dirname(new URL(import.meta.url).pathname);
const EXT = path.resolve(HERE, "../../extension");
const OUT = process.env.OUT || "/tmp/link-opener-proof";
const PORT = 8777;
const CHROME = process.env.CHROME || "google-chrome";
const SITE = `http://127.0.0.1:${PORT}/site/`;

fs.mkdirSync(OUT, { recursive: true });
const HOME = path.join(OUT, "home");
fs.mkdirSync(path.join(HOME, "Downloads"), { recursive: true });

const results = [];
function check(name, ok, detail) {
  results.push({ name, ok, detail });
  console.log((ok ? "PASS " : "FAIL ") + name + (detail ? "  - " + detail : ""));
}

const sleep = (ms) => new Promise((r) => setTimeout(r, ms));

// ---------------------------------------------------------------------------------------------------------------
// A tiny CDP client over the browser's own WebSocket.

class CDP {
  constructor(ws) {
    this.ws = ws;
    this.id = 0;
    this.pending = new Map();
    this.sessions = new Map();
    ws.addEventListener("message", (ev) => {
      const msg = JSON.parse(ev.data);
      if (msg.id && this.pending.has(msg.id)) {
        const { resolve, reject } = this.pending.get(msg.id);
        this.pending.delete(msg.id);
        msg.error ? reject(new Error(JSON.stringify(msg.error))) : resolve(msg.result);
      } else if (msg.method === "Target.receivedMessageFromTarget") {
        // not used
      }
    });
  }
  send(method, params = {}, sessionId) {
    const id = ++this.id;
    const payload = { id, method, params };
    if (sessionId) payload.sessionId = sessionId;
    return new Promise((resolve, reject) => {
      this.pending.set(id, { resolve, reject });
      this.ws.send(JSON.stringify(payload));
      setTimeout(() => {
        if (this.pending.has(id)) {
          this.pending.delete(id);
          reject(new Error("timeout: " + method));
        }
      }, 30000);
    });
  }
  async attach(targetId) {
    const { sessionId } = await this.send("Target.attachToTarget", { targetId, flatten: true });
    return sessionId;
  }
  async evaluate(sessionId, expression, awaitPromise = true) {
    const r = await this.send(
      "Runtime.evaluate",
      { expression, awaitPromise, returnByValue: true, userGesture: true },
      sessionId
    );
    if (r.exceptionDetails) throw new Error(JSON.stringify(r.exceptionDetails).slice(0, 400));
    return r.result ? r.result.value : undefined;
  }
}

async function browserWs() {
  for (let i = 0; i < 100; i++) {
    try {
      const v = await new Promise((resolve, reject) => {
        http
          .get({ host: "127.0.0.1", port: 9222, path: "/json/version" }, (res) => {
            let b = "";
            res.on("data", (d) => (b += d));
            res.on("end", () => resolve(JSON.parse(b)));
          })
          .on("error", reject);
      });
      return v.webSocketDebuggerUrl;
    } catch {
      await sleep(200);
    }
  }
  throw new Error("chrome never opened the debugging port");
}

function connect(url) {
  return new Promise((resolve, reject) => {
    const ws = new WebSocket(url);
    ws.addEventListener("open", () => resolve(new CDP(ws)));
    ws.addEventListener("error", reject);
  });
}

// ---------------------------------------------------------------------------------------------------------------
// The app's link format, built the way the app will build it.

function payload(referer, name) {
  const json = JSON.stringify({ v: 1, r: referer, n: name });
  return Buffer.from(json, "utf8").toString("base64").replace(/=+$/, "").replace(/\+/g, "-").replace(/\//g, "_");
}

function mark(url, referer, name) {
  const sep = url.includes("?") ? "&" : "?";
  return url + sep + "__downseed=" + payload(referer, name);
}

// ---------------------------------------------------------------------------------------------------------------

async function main() {
  const server = spawn(process.execPath, [path.join(HERE, "server.mjs"), "--port", String(PORT), "--log", path.join(OUT, "wire.log")], {
    stdio: ["ignore", "pipe", "inherit"],
  });
  const ready = await new Promise((resolve) => {
    server.stdout.once("data", (d) => resolve(JSON.parse(d.toString())));
  });
  const EXPECTED_HASH = ready.hash;
  const SIZE = ready.size;

  const chrome = spawn(
    CHROME,
    [
      "--user-data-dir=" + path.join(OUT, "profile"),
      // Chrome 137+ ignores --load-extension; the browser's own extensions API installs the same unpacked folder
      // when this switch is on. The install a person does from chrome://extensions is the same unpacked load.
      "--enable-unsafe-extension-debugging",
      "--remote-debugging-port=9222",
      "--remote-allow-origins=*",
      "--no-first-run",
      "--no-default-browser-check",
      "--disable-features=Translate,MediaRouter",
      "--window-size=1200,900",
      "--no-sandbox",
      "about:blank",
    ],
    { stdio: ["ignore", "pipe", "pipe"], env: { ...process.env, HOME, DISPLAY: process.env.DISPLAY || ":99" } }
  );
  chrome.stderr.on("data", (d) => {
    const s = d.toString();
    if (/ERROR|FATAL/.test(s) && !/dbus|Fontconfig|gpu|GLES|Vulkan/i.test(s)) fs.appendFileSync(path.join(OUT, "chrome.err"), s);
  });

  const cdp = await connect(await browserWs());

  // --- Screenshots ---------------------------------------------------------------------------------------
  const shot = async (targetId, name) => {
    await cdp.send("Target.activateTarget", { targetId }).catch(() => {});
    const s = await cdp.attach(targetId);
    await cdp.send("Page.enable", {}, s).catch(() => {});
    await sleep(500);
    const { data } = await cdp.send("Page.captureScreenshot", { format: "png" }, s);
    fs.writeFileSync(path.join(OUT, name), Buffer.from(data, "base64"));
  };


  // The extension's own service worker is the proof it loaded; its id is also the address of its pages.
  let loaded;
  try {
    loaded = await cdp.send("Extensions.loadUnpacked", { path: EXT });
  } catch (e) {
    check("the extension loads in Chrome", false, "loadUnpacked failed: " + e.message);
    console.log(JSON.stringify({ results }, null, 2));
    process.exit(1);
  }
  const extId = loaded.id;
  let swTarget = null;
  let sw = "";
  for (let i = 0; i < 60 && !swTarget; i++) {
    const { targetInfos } = await cdp.send("Target.getTargets");
    swTarget = targetInfos.find((t) => t.type === "service_worker" && t.url.startsWith("chrome-extension://" + extId + "/"));
    if (!swTarget) await sleep(250);
  }
  if (!swTarget) {
    check("the extension loads in Chrome", false, "installed as " + extId + " but no service worker appeared");
    console.log(JSON.stringify({ results }, null, 2));
    process.exit(1);
  }
  sw = await cdp.attach(swTarget.targetId);
  check("the extension loads in Chrome", true, "chrome-extension://" + extId + "/background.js is running");

  // --- The good path: a real file behind a referer check ------------------------------------------------
  const mediaUrl = `http://127.0.0.1:${PORT}/media/Movie.2026.1080p.mkv`;
  const marked = mark(mediaUrl, SITE, "Movie.2026.1080p.mkv");
  const { targetId: t1 } = await cdp.send("Target.createTarget", { url: marked });

  let download = null;
  for (let i = 0; i < 120; i++) {
    await sleep(250);
    const list = await cdp.evaluate(sw, "chrome.downloads.search({}).then(l => l.map(d => ({id:d.id,state:d.state,bytes:d.bytesReceived,total:d.totalBytes,url:d.url,file:d.filename,mime:d.mime,referrer:d.referrer})))");
    download = (list || []).find((d) => d.url && d.url.includes("/media/"));
    if (download && (download.state === "complete" || download.state === "interrupted")) break;
  }
  check("a marked address produces a download", !!download, download ? download.state : "no download was created");
  if (download) {
    const file = download.file;
    const bytes = fs.existsSync(file) ? fs.readFileSync(file) : null;
    const hash = bytes ? crypto.createHash("sha256").update(bytes).digest("hex") : "";
    check("the file on disk is the file the host served", hash === EXPECTED_HASH, bytes ? bytes.length + " bytes, sha256 " + hash.slice(0, 16) + "…" : "no file at " + file);
    check("it is saved under the app's name", path.basename(file) === "Movie.2026.1080p.mkv", path.basename(file));
    check("it is saved in the Downseed folder", file.includes("/Downloads/Downseed/"), file);
    check("the download address carries no marker", !download.url.includes("__downseed"), download.url);
  }

  // What the tab was left showing, and what the wire saw.
  const { targetInfos: afterA } = await cdp.send("Target.getTargets");
  const handoffTab = afterA.find((t) => t.type === "page" && t.url.startsWith("chrome-extension://" + extId + "/handoff.html"));
  check("the tab lands on the extension's own page", !!handoffTab, handoffTab ? handoffTab.url : "tab is at " + (afterA.find((t) => t.type === "page") || {}).url);

  const wire = fs.readFileSync(path.join(OUT, "wire.log"), "utf8").trim().split("\n").map((l) => JSON.parse(l));
  const markedHits = wire.filter((w) => w.path.includes("__downseed"));
  check("the marked address never reaches the host", markedHits.length === 0, markedHits.length + " request(s) carried the marker");
  const withReferer = wire.filter((w) => w.path.includes("/media/") && w.referer === SITE);
  check("the host was asked with the site's referer", withReferer.length > 0, withReferer.map((w) => w.range || "no range").join(" | "));
  const withoutReferer = wire.filter((w) => w.path.includes("/media/") && w.referer !== SITE);
  check("the host was never asked without it", withoutReferer.length === 0, withoutReferer.length + " request(s) had no referer");

  await shot(t1, "01-handoff-saved.png").catch((e) => console.log("shot failed", e.message));

  // --- The old defect: an address that answers with a page ----------------------------------------------
  const pageUrl = `http://127.0.0.1:${PORT}/page/Episode.03.1080p.mkv`;
  const pageMarked = mark(pageUrl, SITE, "Episode.03.1080p.mkv");
  const { targetId: t2 } = await cdp.send("Target.createTarget", { url: pageMarked });
  await sleep(4000);
  const list2 = await cdp.evaluate(sw, "chrome.downloads.search({}).then(l => l.map(d => ({url:d.url,state:d.state,file:d.filename})))");
  const pageDownload = (list2 || []).find((d) => d.url && d.url.includes("/page/"));
  check("an address that answers with a page creates no download", !pageDownload, pageDownload ? "download created: " + JSON.stringify(pageDownload) : "none created");
  const htmlSaved = walk(path.join(HOME, "Downloads")).filter((f) => /Episode\.03/i.test(f));
  check("nothing was saved under the film's name", htmlSaved.length === 0, htmlSaved.join(", ") || "nothing");

  // --- A host that refuses ------------------------------------------------------------------------------
  const forbiddenUrl = `http://127.0.0.1:${PORT}/forbidden/Movie.2026.720p.mkv`;
  const { targetId: t3 } = await cdp.send("Target.createTarget", { url: mark(forbiddenUrl, SITE, "Movie.2026.720p.mkv") });
  await sleep(3500);
  const list3 = await cdp.evaluate(sw, "chrome.downloads.search({}).then(l => l.map(d => ({url:d.url,state:d.state})))");
  check("a refusal from the host creates no download", !(list3 || []).some((d) => d.url && d.url.includes("/forbidden/")), "none created");

  // --- A signed address: the marker must never reach the host --------------------------------------------
  const signedUrl = `http://127.0.0.1:${PORT}/signed/Signed.2026.1080p.mkv?token=abc123&exp=9999999999`;
  const { targetId: t4 } = await cdp.send("Target.createTarget", { url: mark(signedUrl, SITE, "Signed.2026.1080p.mkv") });
  let signed = null;
  for (let i = 0; i < 60; i++) {
    await sleep(250);
    const l = await cdp.evaluate(sw, "chrome.downloads.search({}).then(l => l.map(d => ({url:d.url,state:d.state,file:d.filename})))");
    signed = (l || []).find((d) => d.url && d.url.includes("/signed/"));
    if (signed && (signed.state === "complete" || signed.state === "interrupted")) break;
  }
  check("a signed address still verifies", signed && signed.state === "complete", signed ? signed.state + " " + signed.url : "no download");
  if (signed) {
    check("the signed query string is untouched", signed.url === signedUrl, signed.url);
  }

  await shot(t2, "02-handoff-refused-page.png").catch((e) => console.log("shot failed", e.message));
  await shot(t3, "03-handoff-refused-403.png").catch((e) => console.log("shot failed", e.message));

  const { targetId: extPage } = await cdp.send("Target.createTarget", { url: "chrome://extensions/" });
  await sleep(1500);
  await shot(extPage, "04-chrome-extensions.png").catch((e) => console.log("shot failed", e.message));
  const { targetId: helpPage } = await cdp.send("Target.createTarget", { url: "chrome-extension://" + extId + "/help.html" });
  await sleep(800);
  await shot(helpPage, "05-help.png").catch((e) => console.log("shot failed", e.message));

  fs.writeFileSync(path.join(OUT, "results.json"), JSON.stringify({ extId, results }, null, 2));
  const failed = results.filter((r) => !r.ok);
  console.log("\n" + (failed.length === 0 ? "ALL PASS" : failed.length + " FAILED") + "  (proof in " + OUT + ")");

  if (!process.env.KEEP) {
    chrome.kill("SIGTERM");
    server.kill("SIGTERM");
  }
  process.exit(failed.length === 0 ? 0 : 1);
}

function walk(dir) {
  if (!fs.existsSync(dir)) return [];
  return fs.readdirSync(dir, { withFileTypes: true }).flatMap((e) =>
    e.isDirectory() ? walk(path.join(dir, e.name)) : [path.join(dir, e.name)]
  );
}

main().catch((err) => {
  console.error("driver failed:", err);
  process.exit(2);
});
