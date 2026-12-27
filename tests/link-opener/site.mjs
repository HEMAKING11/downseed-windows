// Phase two on the real site: the mark on a real film page, the panel with the page's own qualities and sizes, and a
// press that resolves the file's address from the page and hands it to the opener's pipeline.
//
//   node site.mjs --page "<film page url>" [--quality 1080]

import { spawn } from "node:child_process";
import fs from "node:fs";
import path from "node:path";
import http from "node:http";

const HERE = path.dirname(new URL(import.meta.url).pathname);
const EXT = path.resolve(HERE, "../../extension");
const OUT = process.env.OUT || "/tmp/link-opener-site";
const args = process.argv.slice(2);
const arg = (n, d) => { const i = args.indexOf("--" + n); return i >= 0 && args[i + 1] ? args[i + 1] : d; };
const PAGE = arg("page");
const QUALITY = arg("quality", "1080");
if (!PAGE) { console.error("need --page"); process.exit(64); }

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

async function main() {
  const chrome = spawn("google-chrome", ["--user-data-dir=" + path.join(OUT, "profile"),
    "--enable-unsafe-extension-debugging", "--remote-debugging-port=9344", "--remote-allow-origins=*",
    "--no-first-run", "--no-default-browser-check", "--no-sandbox", "--window-size=1400,1000", "about:blank"],
    { stdio: ["ignore", "pipe", "pipe"], env: { ...process.env, HOME } });

  let v = null;
  for (let i = 0; i < 100 && !v; i++) {
    try { v = await new Promise((res, rej) => { http.get({ host: "127.0.0.1", port: 9344, path: "/json/version" }, (r) => { let b = ""; r.on("data", (c) => (b += c)); r.on("end", () => res(JSON.parse(b))); }).on("error", rej); }); }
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

  const { targetId } = await cdp.send("Target.createTarget", { url: PAGE });
  const page = await cdp.attach(targetId);
  await cdp.send("Page.enable", {}, page).catch(() => {});
  const shot = async (name) => {
    const { data } = await cdp.send("Page.captureScreenshot", { format: "png" }, page);
    fs.writeFileSync(path.join(OUT, name), Buffer.from(data, "base64"));
  };

  // The page's own network is slow enough to matter; wait for the download block itself.
  let ready = false;
  for (let i = 0; i < 60 && !ready; i++) {
    await sleep(500);
    ready = await cdp.ev(page, "!!document.querySelector('a[href$=\"/download\"], a[href$=\"/download/\"], .tab__inner[data-quality]')").catch(() => false);
  }
  check("the film page is loaded", ready, PAGE);

  let mark = "";
  for (let i = 0; i < 20 && !mark; i++) {
    await sleep(400);
    mark = await cdp.ev(page, "(() => { const m = document.querySelector('.ds-mark'); return m ? (m.className + ' | ' + m.textContent.trim()) : ''; })()").catch(() => "");
  }
  check("the mark is on the page", !!mark, mark);
  await shot("01-mark-at-rest.png");

  await cdp.ev(page, "document.querySelector('.ds-mark').click(); 'ok'");
  await sleep(400);
  await shot("02-panel-loading.png");

  let rows = 0;
  for (let i = 0; i < 40 && rows === 0; i++) {
    await sleep(500);
    rows = await cdp.ev(page, "document.querySelectorAll('.ds-row').length").catch(() => 0);
  }
  const listed = await cdp.ev(page, "[...document.querySelectorAll('.ds-row')].map(r => r.querySelector('.ds-q').innerText.replace(/\\n/g, ' / '))").catch(() => []);
  check("the panel lists the page's qualities with their sizes", rows > 0, JSON.stringify(listed));
  await shot("03-panel-open.png");

  // Press the quality asked for.
  const pressed = await cdp.ev(page, `(() => {
    const rows = [...document.querySelectorAll('.ds-row')];
    const row = rows.find(r => r.querySelector('.ds-q b').textContent.includes(${JSON.stringify(QUALITY)})) || rows[0];
    if (!row) return '';
    row.querySelector('.ds-go').click();
    return row.querySelector('.ds-q b').textContent;
  })()`).catch((e) => "err " + e.message);
  check("a quality can be pressed", !!pressed && !pressed.startsWith("err"), pressed);
  await sleep(1200);
  await shot("04-resolving.png");

  let dl = null;
  for (let i = 0; i < 120; i++) {
    await sleep(500);
    const list = await cdp.ev(sw, "chrome.downloads.search({}).then(l => l.map(d => ({state:d.state,bytes:d.bytesReceived,total:d.totalBytes,url:d.url,file:d.filename,mime:d.mime})))");
    dl = (list || [])[0];
    if (dl && (dl.state !== "in_progress" || dl.bytes > 8 * 1024 * 1024)) break;
  }
  check("the press produced a real download", !!dl, dl ? dl.state + " " + dl.bytes + "/" + dl.total + " " + dl.mime : "none");
  if (dl) {
    check("it is the file, not a page", !/html|text\//.test(dl.mime || ""), dl.mime);
    check("the marker never reached the host", !dl.url.includes("__downseed"), dl.url.slice(0, 100));
    check("it is in the Downseed folder", dl.file.includes("/Downloads/Downseed/"), path.basename(dl.file));
  }
  const stateLine = await cdp.ev(page, "[...document.querySelectorAll('.ds-row')].map(r => (r.querySelector('.ds-state').textContent||'').trim()).filter(Boolean).join(' | ')").catch(() => "");
  check("the panel says what is happening", /بيتحمّل|اتحفظ/.test(stateLine), stateLine);
  await shot("05-downloading.png");

  const { targetInfos } = await cdp.send("Target.getTargets");
  const tabs = targetInfos.filter((t) => t.type === "page" && t.url !== "about:blank").map((t) => t.url);
  check("no stray tab was left behind", tabs.length === 1 && tabs[0] === PAGE, tabs.join(" | "));

  await cdp.ev(sw, "chrome.downloads.search({}).then(l => Promise.all(l.map(d => chrome.downloads.cancel(d.id))))").catch(() => {});
  fs.writeFileSync(path.join(OUT, "results.json"), JSON.stringify({ page: PAGE, results }, null, 2));
  console.log("\n" + (results.every((r) => r.ok) ? "ALL PASS" : "FAILURES") + "  (" + OUT + ")");
  chrome.kill("SIGTERM");
  process.exit(results.every((r) => r.ok) ? 0 : 1);
}

main().catch((e) => { console.error(e); process.exit(2); });
