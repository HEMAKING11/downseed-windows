// The panel's whole lifecycle on the site's own page shape: mark, panel, press, download, saved - in seconds, because
// the fixture host serves a 3 MB file instead of a 1.7 GB film.
//
//   node panel.mjs

import { spawn } from "node:child_process";
import fs from "node:fs";
import path from "node:path";
import http from "node:http";
import crypto from "node:crypto";

const HERE = path.dirname(new URL(import.meta.url).pathname);
const EXT = path.resolve(HERE, "../../extension");
const OUT = process.env.OUT || "/tmp/link-opener-panel";
const PORT = 8779;
const SITE = `http://127.0.0.1:${PORT}/site/`;

fs.rmSync(OUT, { recursive: true, force: true });
const HOME = path.join(OUT, "home");
fs.mkdirSync(path.join(HOME, "Downloads"), { recursive: true });
const sleep = (ms) => new Promise((r) => setTimeout(r, ms));
const results = [];
const check = (n, ok, d) => { results.push({ name: n, ok, detail: d }); console.log((ok ? "PASS " : "FAIL ") + n + (d ? "  - " + d : "")); };

class CDP {
  constructor(ws) { this.ws = ws; this.id = 0; this.pending = new Map();
    ws.addEventListener("message", (e) => { const m = JSON.parse(e.data);
      if (m.id && this.pending.has(m.id)) { const p = this.pending.get(m.id); this.pending.delete(m.id);
        m.error ? p.reject(new Error(JSON.stringify(m.error))) : p.resolve(m.result); } }); }
  send(method, params = {}, sessionId) { const id = ++this.id;
    return new Promise((res, rej) => { this.pending.set(id, { resolve: res, reject: rej });
      this.ws.send(JSON.stringify({ id, method, params, ...(sessionId ? { sessionId } : {}) }));
      setTimeout(() => { if (this.pending.has(id)) { this.pending.delete(id); rej(new Error("timeout " + method)); } }, 30000); }); }
  async attach(t) { const { sessionId } = await this.send("Target.attachToTarget", { targetId: t, flatten: true }); return sessionId; }
  async ev(s, expr) { const r = await this.send("Runtime.evaluate", { expression: expr, awaitPromise: true, returnByValue: true, userGesture: true }, s);
    if (r.exceptionDetails) throw new Error(JSON.stringify(r.exceptionDetails).slice(0, 300)); return r.result && r.result.value; }
}

const server = spawn(process.execPath, [path.join(HERE, "server.mjs"), "--port", String(PORT), "--log", path.join(OUT, "wire.log")], { stdio: ["ignore", "pipe", "inherit"] });
const ready = await new Promise((r) => server.stdout.once("data", (d) => r(JSON.parse(d.toString()))));

const chrome = spawn("google-chrome", ["--user-data-dir=" + path.join(OUT, "profile"), "--enable-unsafe-extension-debugging",
  "--remote-debugging-port=9355", "--remote-allow-origins=*", "--no-first-run", "--no-default-browser-check", "--no-sandbox",
  "--window-size=1400,1000", "about:blank"], { stdio: ["ignore", "pipe", "pipe"], env: { ...process.env, HOME } });

let v = null;
for (let i = 0; i < 100 && !v; i++) {
  try { v = await new Promise((res, rej) => { http.get({ host: "127.0.0.1", port: 9355, path: "/json/version" }, (r) => { let b = ""; r.on("data", (c) => (b += c)); r.on("end", () => res(JSON.parse(b))); }).on("error", rej); }); }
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
const sw = await cdp.attach(swt.targetId);

const { targetId } = await cdp.send("Target.createTarget", { url: `http://127.0.0.1:${PORT}/site/download/` });
const page = await cdp.attach(targetId);
await cdp.send("Page.enable", {}, page).catch(() => {});
const shot = async (name) => { const { data } = await cdp.send("Page.captureScreenshot", { format: "png" }, page); fs.writeFileSync(path.join(OUT, name), Buffer.from(data, "base64")); };
await sleep(1500);

check("the mark is on the page", await cdp.ev(page, "!!document.querySelector('.ds-mark')"), await cdp.ev(page, "document.querySelector('.ds-mark').className"));
await shot("01-mark.png");
await cdp.ev(page, "document.querySelector('.ds-mark').click(); 'ok'");
await sleep(1200);
const rows = await cdp.ev(page, "[...document.querySelectorAll('.ds-row')].map(r => r.querySelector('.ds-q').innerText.replace(/\\n/g,' / '))");
check("the panel lists the page's qualities", rows.length > 0, JSON.stringify(rows));
await shot("02-panel.png");

await cdp.ev(page, "document.querySelector('.ds-row .ds-go').click(); 'ok'");
let dl = null;
for (let i = 0; i < 80; i++) {
  await sleep(250);
  const list = await cdp.ev(sw, "chrome.downloads.search({}).then(l => l.map(d => ({state:d.state,bytes:d.bytesReceived,total:d.totalBytes,url:d.url,finalUrl:d.finalUrl,file:d.filename,mime:d.mime,byExtensionId:d.byExtensionId||'',byExtensionName:d.byExtensionName||''})))");
  dl = (list || [])[0];
  if (dl && (dl.state === "complete" || dl.state === "interrupted")) break;
}
check("the press downloads the file", dl && dl.state === "complete", dl ? dl.state + " " + dl.bytes : "none");
if (dl) {
  const bytes = fs.existsSync(dl.file) ? fs.readFileSync(dl.file) : null;
  const hash = bytes ? crypto.createHash("sha256").update(bytes).digest("hex") : "";
  check("the file on disk is what the host served", hash === ready.hash, bytes ? bytes.length + " bytes" : "missing");
  // The property IDM depends on: the browser owns this download. It is not an API download made by the extension,
  // and the bytes are not a blob the extension produced.
  check("the browser's own download manager owns it", !dl.byExtensionId && !dl.byExtensionName, dl.byExtensionId ? "byExtensionId=" + dl.byExtensionId : "no extension on the download item");
  check("it is a plain http download, not a blob or a data url", /^https?:/i.test(dl.url), dl.url.slice(0, 60));
  check("the browser's request carried the referer (the host answered with the file)", /video\//.test(dl.mime || ""), dl.mime);
}
// The panel polls the worker every 400 ms; wait for it to say so rather than reading once.
let stateText = "";
for (let i = 0; i < 20; i++) {
  stateText = await cdp.ev(page, "(document.querySelector('.ds-state')||{}).innerText || ''");
  if (/اتحفظ/.test(stateText)) break;
  await sleep(300);
}
check("the panel says it is saved", /اتحفظ/.test(stateText), stateText.replace(/\n/g, " | "));
await shot("03-saved.png");

const wire = fs.readFileSync(path.join(OUT, "wire.log"), "utf8").trim().split("\n").map((l) => JSON.parse(l));
check("the host was asked with the site's referer", wire.some((w) => w.path.includes("/media/") && w.referer === `http://127.0.0.1:${PORT}/`), wire.filter((w) => w.path.includes("/media/")).map((w) => w.referer).join(" | "));
check("the marker never reached the host", !wire.some((w) => (w.path || "").includes("__downseed")), "clean");

// --- a film with one quality, and a page whose markup changed ------------------------------------------
const oneTab = await cdp.send("Target.createTarget", { url: `http://127.0.0.1:${PORT}/site/download-one/` });
const oneSession = await cdp.attach(oneTab.targetId);
await cdp.send("Page.enable", {}, oneSession).catch(() => {});
await sleep(1500);
const oneEv = (expr) => cdp.ev(oneSession, expr);
await oneEv("document.querySelector('.ds-mark').click(); 'ok'");
await sleep(1500);
const oneRows = await oneEv("document.querySelectorAll('.ds-row').length");
const oneText = await oneEv("[...document.querySelectorAll('.ds-q')].map(e => e.innerText.replace(/\\n/g,' / '))");
check("a film with one quality shows exactly one row", oneRows === 1, JSON.stringify(oneText));
const oneShot = await cdp.send("Page.captureScreenshot", { format: "png" }, oneSession).catch(() => ({}));
if (oneShot.data) fs.writeFileSync(path.join(OUT, "04-one-quality.png"), Buffer.from(oneShot.data, "base64"));

const brokenTab = await cdp.send("Target.createTarget", { url: `http://127.0.0.1:${PORT}/site/download-broken/` });
const brokenSession = await cdp.attach(brokenTab.targetId);
await cdp.send("Page.enable", {}, brokenSession).catch(() => {});
await sleep(1500);
const brokenEv = (expr) => cdp.ev(brokenSession, expr);
await brokenEv("document.querySelector('.ds-mark').click(); 'ok'");
await sleep(1800);
const brokenRows = await brokenEv("document.querySelectorAll('.ds-row').length");
const brokenNote = await brokenEv("(document.querySelector('.ds-note')||{}).innerText || ''");
check("a page whose markup changed says so instead of showing an empty list", brokenRows === 0 && /مش لاقيين/.test(brokenNote), brokenNote.replace(/\n/g, " | "));
const brokenShot = await cdp.send("Page.captureScreenshot", { format: "png" }, brokenSession).catch(() => ({}));
if (brokenShot.data) fs.writeFileSync(path.join(OUT, "05-markup-changed.png"), Buffer.from(brokenShot.data, "base64"));

fs.writeFileSync(path.join(OUT, "results.json"), JSON.stringify(results, null, 2));
console.log("\n" + (results.every((r) => r.ok) ? "ALL PASS" : "FAILURES") + "  (" + OUT + ")");
chrome.kill("SIGTERM"); server.kill("SIGTERM");
process.exit(results.every((r) => r.ok) ? 0 : 1);
