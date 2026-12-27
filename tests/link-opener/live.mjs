// The live run: the same extension, the same handoff format, against a real file address from the real site.
//
//   node live.mjs --url "<file url>" --referer "<site origin>" [--name "<file name>"] [--stop-after-mb 25]
//
// It does not judge whether the download is fast; it judges whether the host took our referer, whether the marker
// ever reached it, whether what is being saved is a file, and what the tab was left showing.

import { spawn } from "node:child_process";
import fs from "node:fs";
import path from "node:path";
import http from "node:http";

const HERE = path.dirname(new URL(import.meta.url).pathname);
const EXT = path.resolve(HERE, "../../extension");
const OUT = process.env.OUT || "/tmp/link-opener-live";
const args = process.argv.slice(2);
const arg = (n, d) => { const i = args.indexOf("--" + n); return i >= 0 && args[i + 1] ? args[i + 1] : d; };
const URL_ = arg("url");
const REFERER = arg("referer");
const NAME = arg("name", "");
const STOP_MB = Number(arg("stop-after-mb", "25"));

if (!URL_ || !REFERER) { console.error("need --url and --referer"); process.exit(64); }

fs.rmSync(OUT, { recursive: true, force: true });
const HOME = path.join(OUT, "home");
fs.mkdirSync(path.join(HOME, "Downloads"), { recursive: true });

const sleep = (ms) => new Promise((r) => setTimeout(r, ms));
const results = [];
const check = (name, ok, detail) => { results.push({ name, ok, detail }); console.log((ok ? "PASS " : "FAIL ") + name + (detail ? "  - " + detail : "")); };

class CDP {
  constructor(ws) { this.ws = ws; this.id = 0; this.pending = new Map();
    ws.addEventListener("message", (ev) => { const m = JSON.parse(ev.data);
      if (m.id && this.pending.has(m.id)) { const p = this.pending.get(m.id); this.pending.delete(m.id);
        m.error ? p.reject(new Error(JSON.stringify(m.error))) : p.resolve(m.result); } }); }
  send(method, params = {}, sessionId) { const id = ++this.id;
    return new Promise((resolve, reject) => { this.pending.set(id, { resolve, reject });
      this.ws.send(JSON.stringify({ id, method, params, ...(sessionId ? { sessionId } : {}) }));
      setTimeout(() => { if (this.pending.has(id)) { this.pending.delete(id); reject(new Error("timeout " + method)); } }, 30000); }); }
  async attach(t) { const { sessionId } = await this.send("Target.attachToTarget", { targetId: t, flatten: true }); return sessionId; }
  async evaluate(s, expr) { const r = await this.send("Runtime.evaluate", { expression: expr, awaitPromise: true, returnByValue: true, userGesture: true }, s);
    if (r.exceptionDetails) throw new Error(JSON.stringify(r.exceptionDetails).slice(0, 300)); return r.result && r.result.value; }
}

async function main() {
  const chrome = spawn("google-chrome", ["--user-data-dir=" + path.join(OUT, "profile"),
    "--enable-unsafe-extension-debugging", "--remote-debugging-port=9333", "--remote-allow-origins=*",
    "--no-first-run", "--no-default-browser-check", "--no-sandbox", "--window-size=1200,900", "about:blank"],
    { stdio: ["ignore", "pipe", "pipe"], env: { ...process.env, HOME } });

  let v = null;
  for (let i = 0; i < 100 && !v; i++) {
    try { v = await new Promise((res, rej) => { http.get({ host: "127.0.0.1", port: 9333, path: "/json/version" }, (r) => { let b = ""; r.on("data", (c) => (b += c)); r.on("end", () => res(JSON.parse(b))); }).on("error", rej); }); }
    catch { await sleep(200); }
  }
  const ws = new WebSocket(v.webSocketDebuggerUrl);
  await new Promise((r) => ws.addEventListener("open", r));
  const cdp = new CDP(ws);

  const { id: extId } = await cdp.send("Extensions.loadUnpacked", { path: EXT });
  let swt = null;
  for (let i = 0; i < 60 && !swt; i++) {
    const { targetInfos } = await cdp.send("Target.getTargets");
    swt = targetInfos.find((t) => t.type === "service_worker" && t.url.startsWith("chrome-extension://" + extId + "/"));
    if (!swt) await sleep(250);
  }
  if (!swt) { check("the extension loads", false, "no worker"); process.exit(1); }
  check("the extension loads", true, extId);
  const sw = await cdp.attach(swt.targetId);

  const payload = Buffer.from(JSON.stringify({ v: 1, r: REFERER, n: NAME }), "utf8").toString("base64")
    .replace(/=+$/, "").replace(/\+/g, "-").replace(/\//g, "_");
  const marked = URL_ + (URL_.includes("?") ? "&" : "?") + "__downseed=" + payload;

  const { targetId } = await cdp.send("Target.createTarget", { url: marked });

  let dl = null;
  const stopAt = STOP_MB * 1024 * 1024;
  for (let i = 0; i < 200; i++) {
    await sleep(500);
    const list = await cdp.evaluate(sw, "chrome.downloads.search({}).then(l => l.map(d => ({id:d.id,state:d.state,bytes:d.bytesReceived,total:d.totalBytes,url:d.url,file:d.filename,mime:d.mime})))");
    dl = (list || [])[0];
    if (dl && (dl.state !== "in_progress" || dl.bytes >= stopAt)) break;
  }

  check("a real address produces a download", !!dl, dl ? dl.state + " " + dl.bytes + "/" + dl.total : "none");
  if (dl) {
    check("the marker never reached the host", !dl.url.includes("__downseed"), dl.url.slice(0, 120));
    check("the host answered with a file, not a page", !/html|text\//.test(dl.mime || ""), dl.mime);
    // While it is running the bytes are in Chrome's own part file; the point is what those bytes are.
    const part = biggest(HOME);
    check("what is on disk starts as a real video file", (() => {
      try { const b = fs.readFileSync(part).subarray(0, 12); return b.subarray(4, 8).toString() === "ftyp"; } catch { return false; }
    })(), part + " (" + (part && fs.statSync(part).size) + " bytes)");
    check("it is in the Downseed folder", dl.file.includes("/Downloads/Downseed/"), path.basename(dl.file));
  }

  const { targetInfos } = await cdp.send("Target.getTargets");
  const page = targetInfos.find((t) => t.type === "page" && t.url.startsWith("chrome-extension://" + extId + "/handoff.html"));
  const openTabs = targetInfos.filter((t) => t.type === "page").map((t) => t.url).join(", ");
  check("the tab is on the extension's page", !!page, page ? page.url : openTabs);

  if (page) {
    const s = await cdp.attach(page.targetId);
    const { data } = await cdp.send("Page.captureScreenshot", { format: "png" }, s).catch(() => ({}));
    if (data) fs.writeFileSync(path.join(OUT, "live-handoff.png"), Buffer.from(data, "base64"));
  }

  // Stop the transfer: the point was the handoff, not the whole film.
  await cdp.evaluate(sw, "chrome.downloads.search({}).then(l => Promise.all(l.map(d => chrome.downloads.cancel(d.id))))").catch(() => {});
  fs.writeFileSync(path.join(OUT, "results.json"), JSON.stringify({ url: URL_, referer: REFERER, results }, null, 2));
  console.log("\n" + (results.every((r) => r.ok) ? "ALL PASS" : "FAILURES") + "  (" + OUT + ")");
  chrome.kill("SIGTERM");
  process.exit(results.every((r) => r.ok) ? 0 : 1);
}

// Chrome names its part file itself; the largest file under the profile's home is it while a transfer runs.
function biggest(dir) {
  let best = "", size = 0;
  for (const entry of fs.readdirSync(dir, { withFileTypes: true })) {
    const p = path.join(dir, entry.name);
    try {
      if (entry.isDirectory()) { const inner = biggest(p); if (inner) { const s = fs.statSync(inner).size; if (s > size) { size = s; best = inner; } } }
      else { const s = fs.statSync(p).size; if (s > size && s > 1024 * 1024) { size = s; best = p; } }
    } catch { /* raced with the browser */ }
  }
  return best;
}

main().catch((e) => { console.error(e); process.exit(2); });
