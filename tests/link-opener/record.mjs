// One continuous recording of the real flow on the real site: a film, the mark, the panel, a press; then a series,
// the episode list, an episode's qualities, a press, the file landing; then the help.
//
//   xvfb-run -s "-screen 0 1400x900x24" node record.mjs
//
// The screen is recorded from X while the driver drives Chrome, so what is in the video is what was on the display -
// no frames stitched together, no mock.

import { spawn } from "node:child_process";
import fs from "node:fs";
import path from "node:path";
import http from "node:http";

const HERE = path.dirname(new URL(import.meta.url).pathname);
const EXT = path.resolve(HERE, "../../extension");
const OUT = process.env.OUT || "/downloads/phase2";
const HOME = "/tmp/link-opener-video-home";
const FILM = process.env.FILM || "https://myseed.sbs/%d9%81%d9%8a%d9%84%d9%85-%d8%a3%d8%ad%d8%a8%d9%83-%d9%85%d9%86-%d8%b2%d9%85%d8%a7%d9%86-2026/";
const EPISODE = process.env.EPISODE || "https://myseed.sbs/%d9%85%d8%b3%d9%84%d8%b3%d9%84-sunshine-girls-s1-eps2/";

fs.rmSync(HOME, { recursive: true, force: true });
fs.mkdirSync(path.join(HOME, "Downloads"), { recursive: true });
fs.mkdirSync(OUT, { recursive: true });

const sleep = (ms) => new Promise((r) => setTimeout(r, ms));

class CDP {
  constructor(ws) { this.ws = ws; this.id = 0; this.pending = new Map(); this.on = {};
    ws.addEventListener("message", (e) => { const m = JSON.parse(e.data);
      if (m.id && this.pending.has(m.id)) { const p = this.pending.get(m.id); this.pending.delete(m.id);
        m.error ? p.reject(new Error(JSON.stringify(m.error))) : p.resolve(m.result); return; }
      const h = m.method && this.on[m.method];
      if (h) h(m.params); }); }
  send(method, params = {}, sessionId) { const id = ++this.id;
    return new Promise((res, rej) => { this.pending.set(id, { resolve: res, reject: rej });
      this.ws.send(JSON.stringify({ id, method, params, ...(sessionId ? { sessionId } : {}) }));
      setTimeout(() => { if (this.pending.has(id)) { this.pending.delete(id); rej(new Error("timeout " + method)); } }, 30000); }); }
  async attach(t) { const { sessionId } = await this.send("Target.attachToTarget", { targetId: t, flatten: true }); return sessionId; }
  async ev(s, expr) { const r = await this.send("Runtime.evaluate", { expression: expr, awaitPromise: true, returnByValue: true, userGesture: true }, s);
    if (r.exceptionDetails) throw new Error(JSON.stringify(r.exceptionDetails).slice(0, 200)); return r.result && r.result.value; }
}

const chrome = spawn("google-chrome", ["--user-data-dir=/tmp/link-opener-video-profile",
  "--enable-unsafe-extension-debugging", "--remote-debugging-port=9366", "--remote-allow-origins=*",
  "--no-first-run", "--no-default-browser-check", "--no-sandbox", "--window-size=1400,900", "--window-position=0,0",
  "--disable-infobars", "about:blank"],
  { stdio: ["ignore", "pipe", "pipe"], env: { ...process.env, HOME } });

let v = null;
for (let i = 0; i < 100 && !v; i++) {
  try { v = await new Promise((res, rej) => { http.get({ host: "127.0.0.1", port: 9366, path: "/json/version" }, (r) => { let b = ""; r.on("data", (c) => (b += c)); r.on("end", () => res(JSON.parse(b))); }).on("error", rej); }); }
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

const { targetId } = await cdp.send("Target.createTarget", { url: "about:blank" });
const page = await cdp.attach(targetId);
await cdp.send("Page.enable", {}, page).catch(() => {});
const nav = async (url) => { await cdp.send("Page.navigate", { url }, page); };
const ev = (expr) => cdp.ev(page, expr);
const waitFor = async (expr, ms = 20000) => {
  const until = Date.now() + ms;
  while (Date.now() < until) { if (await ev(expr).catch(() => false)) return true; await sleep(300); }
  return false;
};

// Recording: the browser's own compositor hands out the frames (this machine's ffmpeg has no x11grab), captured in a
// loop while the flow runs, then encoded at the rate they were actually taken. What is in the video is what the page
// painted, frame for frame, with no stitching of stills after the fact.
await nav("https://example.com/");
await sleep(1200);
const FRAMES = "/tmp/flow-frames";
fs.rmSync(FRAMES, { recursive: true, force: true });
fs.mkdirSync(FRAMES, { recursive: true });
const frames = [];
const started = Date.now();
// The browser's own compositor hands out frames as the page paints, so the video keeps the flow's real timing.
cdp.on["Page.screencastFrame"] = ({ data, sessionId }) => {
  const n = frames.length + 1;
  const file = String(n).padStart(5, "0") + ".jpg";
  fs.writeFileSync(path.join(FRAMES, file), Buffer.from(data, "base64"));
  frames.push({ file, t: Date.now() });
  cdp.send("Page.screencastFrameAck", { sessionId }, page).catch(() => {});
};
await cdp.send("Page.startScreencast", { format: "jpeg", quality: 80, maxWidth: 1400, maxHeight: 900, everyNthFrame: 1 }, page);
await sleep(600);

try {
  // --- a film -------------------------------------------------------------------------------------------
  await nav(FILM);
  await waitFor("!!document.querySelector('.ds-mark')", 25000);
  await sleep(2200);
  await ev("window.scrollTo({top: 260, behavior:'smooth'}); 'ok'");
  await sleep(1400);
  await ev("document.querySelector('.ds-mark').click(); 'ok'");
  await sleep(2600);
  // press the smallest quality so the download has a chance of finishing on camera
  await ev(`(() => { const rows=[...document.querySelectorAll('.ds-row')];
    const row = rows[rows.length-1]; row.querySelector('.ds-go').click(); return row.querySelector('.ds-q b').textContent; })()`);
  await sleep(9000);
  // let it run a few seconds on camera, then stop it: the point here is the handoff, not 454 MB
  await cdp.ev(sw, "chrome.downloads.search({}).then(l => Promise.all(l.filter(d=>d.state==='in_progress').map(d => chrome.downloads.cancel(d.id))))").catch(() => {});
  await sleep(1200);

  // --- a series ------------------------------------------------------------------------------------------
  await nav(EPISODE);
  await waitFor("!!document.querySelector('.ds-mark')", 25000);
  await sleep(1600);
  await ev("window.scrollTo({top: 300, behavior:'smooth'}); 'ok'");
  await sleep(1000);
  await ev("document.querySelector('.ds-mark').click(); 'ok'");
  await sleep(2200);
  // one step back to the episode list
  await ev("(() => { const b=document.querySelector('.ds-back'); if (b && !b.hidden) b.click(); return 'ok'; })()");
  await sleep(2000);
  // open the third episode
  await ev(`(() => { const rows=[...document.querySelectorAll('.ds-ep-row')];
    const row = rows.find(r => r.querySelector('.ds-q b').textContent.includes('3')) || rows[0];
    row.querySelector('.ds-go').click(); return 'ok'; })()`);
  await sleep(3000);
  // press its smallest quality and let the file land on camera
  await ev(`(() => { const rows=[...document.querySelectorAll('.ds-row')];
    const row = rows[rows.length-1]; row.querySelector('.ds-go').click(); return row.querySelector('.ds-q b').textContent; })()`);
  let landed = false;
  for (let i = 0; i < 90; i++) {
    await sleep(1000);
    // Only a download started after this recording began counts: the profile keeps the history of earlier runs.
    const done = await cdp.ev(sw, `chrome.downloads.search({}).then(l => l.some(d => d.state === 'complete' && d.startTime >= ${JSON.stringify(new Date(started).toISOString())}))`).catch(() => false);
    if (done) { landed = true; break; }
  }
  await sleep(4500);
  if (landed) {
    // Show where it went: the browser's own downloads page, with the file complete.
    const { targetId: dlPage } = await cdp.send("Target.createTarget", { url: "chrome://downloads/" });
    const dlSession = await cdp.attach(dlPage);
    await cdp.send("Page.enable", {}, dlSession).catch(() => {});
    await sleep(3000);
    await cdp.send("Target.closeTarget", { targetId: dlPage }).catch(() => {});
    await cdp.send("Target.activateTarget", { targetId }).catch(() => {});
    await sleep(800);
  }
  if (!landed) {
    // The transfer is slower than the recording window; the panel still says what it is doing, which is honest.
    await ev("document.querySelector('.ds-mark').click(); 'ok'");
    await sleep(1200);
  }
  // --- the help ------------------------------------------------------------------------------------------
  await ev("(() => { const h=document.querySelector('.ds-help-btn'); if (h) h.click(); return 'ok'; })()");
  await sleep(3500);
} finally {
  await sleep(600);
  const seconds = (Date.now() - started) / 1000;
  // Frame timing is kept from the capture itself: a still page sends no frames, and a fixed rate would run the
  // quiet parts fast and the busy parts slow.
  const list = [];
  for (let i = 0; i < frames.length; i++) {
    const next = i + 1 < frames.length ? frames[i + 1].t : frames[i].t + 500;
    const dur = Math.max(0.04, (next - frames[i].t) / 1000);
    list.push(`file '${path.join(FRAMES, frames[i].file)}'`, `duration ${dur.toFixed(3)}`);
  }
  list.push(`file '${path.join(FRAMES, frames[frames.length - 1].file)}'`);
  const concat = path.join(FRAMES, "list.txt");
  fs.writeFileSync(concat, list.join("\n") + "\n");
  const out = path.join(OUT, "flow.mp4");
  await new Promise((resolve) => {
    const enc = spawn("ffmpeg", ["-y", "-f", "concat", "-safe", "0", "-i", concat,
      "-vf", "scale=trunc(iw/2)*2:trunc(ih/2)*2", "-r", "25",
      "-c:v", "libx264", "-preset", "medium", "-crf", "23", "-pix_fmt", "yuv420p", "-movflags", "+faststart", out],
      { stdio: ["ignore", "ignore", "pipe"] });
    enc.stderr.on("data", () => {});
    enc.on("exit", resolve);
  });
  chrome.kill("SIGTERM");
  const size = fs.existsSync(out) ? fs.statSync(out).size : 0;
  console.log(JSON.stringify({ video: out, bytes: size, frames: frames.length, seconds: Math.round(seconds) }));
  process.exit(0);
}
