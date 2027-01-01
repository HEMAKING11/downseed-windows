// Downseed Link Opener - the browser half of the app's «تحميل خارجي» path.
//
// The app resolves a file's own address on the site's server and hands it to the browser. That server refuses the
// address without the site's referer, which the internal engine sends and a browser cannot. So the app hands the
// address with one extra query parameter (`__downseed=<payload>`) carrying the referer for that link. This worker
// takes the navigation over, strips the parameter, asks the host for the first kilobyte with the referer attached,
// and only then lets the browser download it - and only if the answer is a file.
//
// Two guards, and they are separate on purpose:
//   1. rules.json blocks every main-frame navigation that carries `__downseed=`, in the browser's network stack,
//      before a service worker is even awake. So the file host is never asked for the address by the tab itself -
//      which is what used to save an HTML page under the film's name.
//   2. Nothing is handed to the download manager until the probe's own answer says it is a file: an HTML or text
//      answer is refused, never saved, and the page says why.

const MARK = "__downseed";

// Media and archive types this tool is for. The address is only taken when its path ends in one of these, or when
// the app named a file that does - the same shape test the app's own site layer uses.
const FILE_EXT = /\.(mp4|mkv|avi|webm|mov|m4v|ts|zip|rar|7z|mp3|m4a|flac|wav)(?:$|[?#])/i;


// ---------------------------------------------------------------------------------------------------------------
// State, one entry per handoff, so the page can render what the worker is doing and survive the page being closed.

// A handoff id is never reused either, and for the same reason as a rule id: `handoffs` is keyed by it and the entry
// is mirrored to session storage under "handoff:<id>". A restarted worker began counting at 1 again, so a handoff from
// one worker life and a handoff from the next shared one entry - and the older download settling under the newer
// entry settled the newer handoff's referer rule, which is a 403 on a download that was set up correctly.
const nextId = (() => {
  let seq = 0;
  return () => 1000000 + (Date.now() % 100000000) * 10 + (seq++ % 10);
})();
// A rule id is never reused, not even after the worker is torn down and started again. The counter it used to keep
// began at the same number in every new worker, so a drop aimed at one handoff's rule could land on a later handoff's
// rule and take the referer off a download the browser had not started yet. The clock is the one counter that
// survives a restart, so the id comes from it, and anything a previous worker left behind is cleared on startup.
const nextRuleId = (() => {
  let seq = 0;
  return () => 1000000 + (Date.now() % 100000000) * 10 + (seq++ % 10);
})();
chrome.declarativeNetRequest.getSessionRules()
  .then((rules) => {
    const ids = rules.map((r) => r.id);
    if (ids.length) return chrome.declarativeNetRequest.updateSessionRules({ removeRuleIds: ids });
    return null;
  })
  .catch(() => { /* nothing left to clean */ });
const handoffs = new Map(); // id -> state
const byDownload = new Map(); // downloadId -> state
const pendingByUrl = new Map(); // address -> handoff, for the download the tab is about to start
// A press in the panel is answered only once the browser's own download list has the file: an answer before that
// would be a card claiming a delivery that may still turn out to be a page. One entry per handoff, resolved by
// chrome.downloads.onCreated.
const verdicts = new Map();

// The browser tears this worker down when it decides it has been idle, and everything in this map goes with it -
// which is the normal case for a download that outlives half a minute, not an edge one. Every change is mirrored into
// session storage so the card can still be answered after a restart. The mirror is batched: progress arrives many
// times a second, and one storage write per byte count would cost more than it is worth.
const dirty = new Set();
let mirrorTimer = null;
function mirror() {
  if (mirrorTimer) return;
  mirrorTimer = setTimeout(async () => {
    mirrorTimer = null;
    const patch = {};
    for (const id of dirty) {
      const st = handoffs.get(id);
      if (!st) continue;
      const copy = { ...st };
      delete copy.watch;
      patch["handoff:" + id] = copy;
    }
    dirty.clear();
    if (Object.keys(patch).length) { try { await chrome.storage.session.set(patch); } catch { /* memory still holds it */ } }
  }, 1000);
}

function state(id, fields) {
  const current = handoffs.get(id) || {};
  const next = { ...current, ...fields, id };
  handoffs.set(id, next);
  dirty.add(id);
  mirror();
  return next;
}

// ---------------------------------------------------------------------------------------------------------------
// The app's link format.

function decodePayload(raw) {
  let s = raw.replace(/-/g, "+").replace(/_/g, "/");
  while (s.length % 4) s += "=";
  const bin = atob(s);
  const bytes = Uint8Array.from(bin, (c) => c.charCodeAt(0));
  return JSON.parse(new TextDecoder().decode(bytes));
}

/// Remove our parameter by cutting exactly its characters out of the address. Re-serialising through URLSearchParams
/// would re-encode the whole query string, and a signed address stops matching the moment one byte of it changes.
function stripMark(rawUrl) {
  const hashAt = rawUrl.indexOf("#");
  const head = hashAt >= 0 ? rawUrl.slice(0, hashAt) : rawUrl;
  const tail = hashAt >= 0 ? rawUrl.slice(hashAt) : "";

  const first = head.indexOf("?" + MARK + "=");
  const later = head.indexOf("&" + MARK + "=");
  let clean = head;
  if (first >= 0) {
    const amp = head.indexOf("&", first + 1);
    clean = amp >= 0 ? head.slice(0, first + 1) + head.slice(amp + 1) : head.slice(0, first);
  } else if (later >= 0) {
    const amp = head.indexOf("&", later + 1);
    clean = amp >= 0 ? head.slice(0, later) + head.slice(amp) : head.slice(0, later);
  }
  // The fragment form is the fallback shape: the payload rides after the `#`, where no server ever sees it.
  const fragTail = tail.startsWith("#" + MARK + "=") ? "" : tail;
  return clean + fragTail;
}

function isFileAddress(url) {
  let u;
  try { u = new URL(url); } catch { return false; }
  if (u.protocol !== "http:" && u.protocol !== "https:") return false;
  if (!FILE_EXT.test(u.pathname)) return false;
  // A file host's view page ends in the file's own name (/view/ABC123/Name.mkv); it is a page about the file.
  for (const segment of u.pathname.split("/")) {
    const s = segment.toLowerCase();
    if (s === "view" || s === "file") return false;
  }
  return true;
}

function parseHandoff(rawUrl) {
  let u;
  try { u = new URL(rawUrl); } catch { return null; }
  if (u.protocol !== "http:" && u.protocol !== "https:") return null;

  let raw = u.searchParams.get(MARK);
  if (!raw && u.hash.startsWith("#" + MARK + "=")) raw = u.hash.slice(MARK.length + 2);
  if (!raw) return null;

  let payload;
  try { payload = decodePayload(raw); } catch { return null; }
  if (!payload || payload.v !== 1) return null;

  const clean = stripMark(rawUrl);
  let cu;
  try { cu = new URL(clean); } catch { return null; }
  if (cu.protocol !== "http:" && cu.protocol !== "https:") return null;

  // A key name is not a place to be strict: a payload that says `referer` or `name` means the same thing, and a
  // refused handoff that looks like the host rejecting the address is a bad trade for spelling.
  const referer = typeof payload.r === "string" ? payload.r
    : typeof payload.referer === "string" ? payload.referer : "";
  const name = typeof payload.n === "string" ? payload.n
    : typeof payload.name === "string" ? payload.name : "";

  let ru = null;
  try { ru = new URL(referer); } catch { ru = null; }
  if (!ru || (ru.protocol !== "http:" && ru.protocol !== "https:")) {
    return { problem: "no-referer", url: stripMark(rawUrl), referer: "", name };
  }
  if (!isFileAddress(clean) && !(name && FILE_EXT.test(name))) return null;

  return { url: clean, referer, name };
}

// ---------------------------------------------------------------------------------------------------------------
// Taking the navigation over.

const waiting = new Map(); // tab -> the handoff page it should be showing

function restore(tabId, url) {
  const page = waiting.get(tabId);
  if (!page) return;
  // One restore per handoff: the entry is taken before navigating, so a second event cannot start a loop.
  waiting.delete(tabId);
  if ((url || "").startsWith(page.split("#")[0])) return;
  if ((url || "").startsWith("chrome-error://")) {
    chrome.tabs.update(tabId, { url: page }).catch(() => {});
    return;
  }
  chrome.tabs.update(tabId, { url: page }).catch(() => {});
}

chrome.webNavigation.onCommitted.addListener((details) => {
  if (details.frameId !== 0) return;
  restore(details.tabId, details.url);
});

chrome.webNavigation.onErrorOccurred.addListener((details) => {
  if (details.frameId !== 0) return;
  restore(details.tabId, "");
});

chrome.webNavigation.onBeforeNavigate.addListener((details) => {
  if (details.frameId !== 0) return;
  const parsed = parseHandoff(details.url);
  if (!parsed) return;
  const id = nextId();
  if (parsed.problem) {
    state(id, { ...parsed, phase: "refused", reason: parsed.problem, tabId: details.tabId, at: Date.now(),
      message: "اللينك وصل من غير علامة صفحة الموقع" });
  } else {
    state(id, { ...parsed, phase: "starting", tabId: details.tabId, at: Date.now() });
  }
  // The tab is put on the extension's own page at once: the file address must never become the tab's document. The
  // blocked navigation can still land its error page over ours, so the tab is checked once more just after.
  const page = chrome.runtime.getURL("handoff.html#" + id);
  chrome.tabs.update(details.tabId, { url: page }).catch(() => {});
  // The blocked navigation can still land its error page over ours after a timer has already looked. So the tab is
  // watched instead of polled: the moment it commits anything that is not our page, it is put back.
  waiting.set(details.tabId, page);
  if (parsed.problem) return;
  run(id).catch((err) => finish(id, "failed", "unexpected: " + (err && err.message ? err.message : String(err))));
});

// ---------------------------------------------------------------------------------------------------------------
// The pipeline.

async function setRefererRule(ruleId, url, referer) {
  await chrome.declarativeNetRequest.updateSessionRules({
    removeRuleIds: [ruleId],
    addRules: [
      {
        id: ruleId,
        priority: 1,
        action: {
          type: "modifyHeaders",
          requestHeaders: [{ header: "referer", operation: "set", value: referer }],
        },
        condition: {
          urlFilter: "|" + url + "|",
          resourceTypes: ["main_frame", "sub_frame", "xmlhttprequest", "other", "media"],
        },
      },
    ],
  });
}

async function dropRule(ruleId) {
  try { await chrome.declarativeNetRequest.updateSessionRules({ removeRuleIds: [ruleId] }); } catch { /* gone already */ }
}

// A rule lives exactly as long as the download it was set for. The timer is a net for a download that never settles,
// not the rule's owner: a timer that outlives its rule is what took the referer off a download the browser had not
// started yet, and the file host answered 403 to it.
const ruleTimers = new Map();
function armRule(ruleId) {
  const t = setTimeout(() => { ruleTimers.delete(ruleId); dropRule(ruleId); }, 600000);
  ruleTimers.set(ruleId, t);
}
function settleRule(ruleId) {
  const t = ruleTimers.get(ruleId);
  if (t) { clearTimeout(t); ruleTimers.delete(ruleId); }
  return dropRule(ruleId);
}

async function run(id) {
  const st = handoffs.get(id);
  if (!st) return;
  const ruleId = nextRuleId();
  state(id, { ruleId, phase: "checking" });

  // One rule carries the referer for both halves: the probe, and the download the tab starts afterwards. It is
  // scoped to the one address the app handed over, and to nothing else in the browser.
  try {
    await setRefererRule(ruleId, st.url, st.referer);
  } catch (err) {
    finish(id, "failed", "could not attach the referer: " + (err && err.message ? err.message : String(err)), "rule");
    return { ok: false, why: "rule" };
  }

  // The probe: ask for the first kilobyte and stop at the headers. The body is never read - a host that ignores the
  // range would otherwise put the whole film through the extension's memory.
  const ctrl = new AbortController();
  let res;
  let head;
  try {
    res = await fetch(st.url, {
      method: "GET",
      headers: { Range: "bytes=0-1023" },
      credentials: "omit",
      cache: "no-store",
      redirect: "follow",
      signal: ctrl.signal,
    });
    head = {
      status: res.status,
      type: (res.headers.get("content-type") || "").toLowerCase(),
      disposition: res.headers.get("content-disposition") || "",
      length: Number(res.headers.get("content-length") || 0) || 0,
      url: res.url || st.url,
      range: res.headers.get("content-range") || "",
    };
  } catch (err) {
    // The request itself failed. That is not a verdict about the file, and it is not a reason to refuse him: the
    // browser can still try the address the way it tries any other download, which is the ordinary route.
    const said = "السيرفر مردش رد واضح، فاللينك راح للمتصفح كتحميل عادي.";
    const handed = await handOverByNavigation(id, st.url, said);
    if (handed && handed.ok) return handed;
    finish(id, "failed", "السيرفر مردش رد واضح، واللينك مش راضي يتحمل في المتصفح.", "no-answer", 0, "fetch: " + (err && err.message ? err.message : String(err)));
    return { ok: false, why: "no-answer" };
  } finally {
    try { ctrl.abort(); } catch { /* already done */ }
  }

  // One rule, the same one the download guard uses: only a successful answer can be judged a page. 200 and 206 are the
  // file, 416 says the range was refused but the file is there and states its size. Everything else - a thrown
  // request, an aborted connection, a refusal status, an answer with no type at all - is unclear, and unclear never
  // refuses. It goes to the ordinary route with the card saying it could not get a clear answer.
  const ok200 = head.status === 200 || head.status === 206 || (head.status === 416 && head.range !== "");
  const pageType =
    head.type.includes("html") ||
    head.type.includes("xml") ||
    head.type.startsWith("text/");

  if (ok200 && pageType) {
    // The exact old defect, refused here and nowhere near the download manager: an answer that is a page is never
    // saved, whatever it is called and whatever the address ends in.
    finish(id, "refused", "السيرفر رد بصفحة مش ملف، فمفيش حاجة اتحفظت", "page", head.status);
    return { ok: false, why: "page", status: head.status };
  }

  // No clear answer: no successful status, or a successful one that told us nothing about what it is. Not a page, not
  // a file - a question the probe could not answer, so the browser is asked instead of the file being refused.
  if (!ok200 && head.status !== 0) {
    // A status the server named is evidence, not the absence of it. The probe ran with the referer rule, so a 403 here
    // means the rule did not reach our own request - and it will not reach the browser's either. Refusing with the
    // status names the problem; handing over would buy him a tab and a sentence that says nothing.
    const why = "السيرفر رد بـ " + head.status + (head.status === 403 ? " - مش قابل إن الطلب جاي من صفحة الموقع" : "") + "، فمفيش حاجة اتحفظت";
    finish(id, "refused", why, "status", head.status);
    return { ok: false, why: "status", status: head.status };
  }

  // What is left is genuinely unclear: a request that threw before we got here, a connection that died, or a
  // successful answer that says nothing about what it is. None of those is a verdict, so the browser is asked.
  if (!ok200 || (!head.type && !head.disposition)) {
    return await handOverByNavigation(id, head.url, "السيرفر مردش رد واضح، فاللينك راح للمتصفح كتحميل عادي.");
  }

  // A redirect that landed elsewhere needs its own rule: the referer is attached per address.
  if (head.url !== st.url) {
    try { await setRefererRule(ruleId, head.url, st.referer); } catch { /* the download will say so */ }
  }

  const name = pickName(st.name, head.disposition, head.url);
  // What the host said the file weighs, kept so the download can be held against it: a page served as a download is
  // a few hundred bytes where the file is hundreds of megabytes, whatever type the server claims for it.
  state(id, { phase: "downloading", name, bytes: head.length, expect: head.length, headStatus: head.status });
  // The tab is about to become the download; it must not be pulled back to the status page by the restore watch.
  if (st.tabId) waiting.delete(st.tabId);
  pendingByUrl.set(st.url, id);
  pendingByUrl.set(head.url, id);

  // A press in the panel hands the address to the browser's own downloader. That is the browser downloading - his
  // folder, his name for the file, his download manager - with nothing of the extension in the middle and no tab in
  // his strip. The referer the file host demands rides on the same one-address rule the probe just used; the rule is
  // dropped once the download exists.
  if (st.ephemeral) {
    try {
      // The verdict is decided by the download the browser actually created, not by the call that asked for it.
      const verdict = new Promise((resolve) => verdicts.set(id, resolve));
      // The rule is put back on the exact address a moment before the browser is asked for it, so nothing that ran
      // between the probe and the press can have left this request without its referer.
      await setRefererRule(ruleId, head.url, st.referer).catch(() => {});
      armRule(ruleId);
      // What the extension itself knew at the instant it asked the browser for the file. Kept in session storage
      // because the worker that writes it can be gone before anyone reads it, and printed by the harness beside the
      // download it belongs to: a 403 with the rule present and a 403 with the rule gone are two different bugs.
      chrome.declarativeNetRequest.getSessionRules()
        .then((rs) => chrome.storage.session.set({
          ["diag:" + id]: {
            at: Date.now(), id, ruleId, url: head.url, referer: st.referer,
            rules: rs.map((r) => ({ id: r.id, filter: r.condition.urlFilter, types: r.condition.resourceTypes })),
          },
        }))
        .catch(() => {});
      // One route. Every press arms the rule and hands the address to a background tab: the tab closes the moment a
      // download appears, and it closes with a page refusal if the tab commits a document. That is the route that
      // downloaded a real file on his machine, and the only one a row has ever seen deliver from an address that
      // wants a referer.
      // The API route below stays, behind this flag, for a host we know serves without one. On this host it is never
      // chosen: the check that used to choose it answered "safe" for an address that then came back as a page, and a
      // route decision that can be wrong in that direction is worse than no decision at all.
      const NAVIGATE_EVERY_DOWNLOAD = true;
      await setRefererRule(ruleId, head.url, st.referer).catch(() => {});
      armRule(ruleId);
      if (NAVIGATE_EVERY_DOWNLOAD) return await handOverByNavigation(id, head.url);
      let bareIsFile = false;
      try {
        await dropRule(ruleId);
        const bare = await fetch(head.url, {
          method: "GET",
          headers: { Range: "bytes=0-1023" },
          credentials: "omit",
          cache: "no-store",
          signal: AbortSignal.timeout(8000),
        });
        const bareType = (bare.headers.get("content-type") || "").toLowerCase();
        bareIsFile = (bare.status === 200 || bare.status === 206) && !bareType.includes("html") && !bareType.startsWith("text/");
        try { if (bare.body) bare.body.cancel(); } catch { /* nothing to release */ }
      } catch { bareIsFile = false; }
      await setRefererRule(ruleId, head.url, st.referer).catch(() => {});
      armRule(ruleId);
      if (!bareIsFile) return await handOverByNavigation(id, head.url);
      const dlId = await chrome.downloads.download({ url: head.url, conflictAction: "uniquify" });
      state(id, { downloadId: dlId, phase: "downloading" });
      const decided = await Promise.race([
        verdict,
        new Promise((resolve) => setTimeout(() => resolve({ late: true }), 12000)),
      ]);
      if (decided && decided.late) {
        // The clock is not a verdict, and it used to be one: at twelve seconds this answered «delivered» whatever the
        // browser actually had, which is how a page with zero bytes got a receipt. What the browser has is the
        // verdict, so the browser is asked instead, and nothing is claimed that it cannot show.
        let seen = null;
        try { const got = await chrome.downloads.search({ id: dlId }); seen = got && got[0]; } catch { seen = null; }
        const lateName = (seen && seen.filename) || "";
        const lateBytes = Number((seen && seen.bytesReceived) || 0);
        if (/\.html?$/i.test(lateName)) {
          chrome.downloads.cancel(dlId).catch(() => {});
          chrome.downloads.erase({ id: dlId }).catch(() => {});
          finish(id, "refused", "السيرفر رد بصفحة مش ملف، فمفيش حاجة اتحفظت", "page", 0, "late saved-name=" + lateName);
          return { ok: false, why: "page" };
        }
        if (!lateName || lateBytes <= 0) {
          finish(id, "failed", "التحميل مبدأش خالص. جرّب تاني.", "download", 0, "late name=" + (lateName || "none") + " bytes=" + lateBytes);
          return { ok: false, why: "download" };
        }
        return { ok: true, id: dlId };
      }
      return decided;
    } catch (err) {
      finish(id, "failed", "مش عارفين نبدأ التحميل في المتصفح", "download", 0, "downloads.download: " + (err && err.message ? err.message : String(err)));
    }
    return { ok: false, why: "download" };
  }

  // The app's own hand-off arrives on a tab the person already navigated, so that tab carries the address itself.
  // The download is the tab's own request, not chrome.downloads.download: a download started by the API cannot carry
  // a Referer (the header is refused as unsafe, and a header rule does not reach it), while a navigation does carry
  // one. So the tab is pointed at the clean address with the referer attached, the browser's download manager takes
  // it from there, and the tab stays on this page because a navigation that becomes a download commits nothing.
  try {
    await chrome.tabs.update(st.tabId, { url: head.url });
  } catch (err) {
    finish(id, "failed", "could not hand the address to the browser: " + (err && err.message ? err.message : String(err)), "download");
    return { ok: false, why: "download" };
  }

  // If the browser commits a page instead, no download exists to watch: the address answered with a page after all.
  // Otherwise the wait is a budget, not a verdict. A fixed twenty seconds used to decide, and on a slow answer or a
  // busy machine the download can still be in flight when the clock runs out - telling a person «التحميل ما حصلش»
  // about a download that starts a moment later is worse than waiting. When the budget is spent the message carries
  // what the browser itself knew, so a failure is attributable instead of a mystery.
  const startedAt = Date.now();
  const budget = 120000;
  const watch = setInterval(async () => {
    const cur = handoffs.get(id);
    if (!cur || cur.downloadId) { clearInterval(watch); return; }
    let committed = "";
    try { const tab = await chrome.tabs.get(cur.tabId); committed = tab.url || ""; } catch { committed = ""; }
    if (committed && committed !== "about:blank" && !committed.startsWith("chrome-extension://")) {
      clearInterval(watch);
      finish(id, "refused", "السيرفر رد بصفحة مش ملف، فمفيش حاجة اتحفظت", "page", 200);
      chrome.tabs.update(cur.tabId, { url: chrome.runtime.getURL("handoff.html#" + id) }).catch(() => {});
      return;
    }
    if (Date.now() - startedAt < budget) return;
    clearInterval(watch);
    let seen = "none";
    try {
      const items = await chrome.downloads.search({ url: cur.url });
      seen = items.length ? items.map((d) => d.state + "/" + d.bytesReceived + "b").join(",") : "none";
    } catch { seen = "unreadable"; }
    finish(id, "failed", "the download never started", "download", 0,
      "tab=" + (committed || "?") + " waited=" + Math.round((Date.now() - startedAt) / 1000) + "s browser-downloads=" + seen);
  }, 3000);
  handoffs.get(id).watch = watch;
}

// A file the edge does not hold, from a host that refuses anything without the site's referer. The download route
// cannot carry that header, so the address is opened the way a person opens it: a tab nobody sees, a normal browser
// request, the rule setting the referer on that one address. The tab is closed the moment the browser reports a
// download, or the moment it commits a page instead. What the download manager does with it after that is not
// something this extension can see, so the card says that instead of printing a state it cannot observe.
const HANDED_MESSAGE = "اللينك راح للمتصفح كتحميل عادي. لو عندك برنامج بيستلم التحميلات، هو اللي هياخده. إحنا مش شايفين اللي بيحصل بعد كده.";
function handOverByNavigation(id, url, note) {
  return (async () => {
    let tab = null;
    try { tab = await chrome.tabs.create({ url: url, active: false }); } catch { tab = null; }
    if (!tab || !tab.id) {
      finish(id, "failed", "المتصفح رفض يفتح اللينك كتحميل.", "tab", 0);
      return { ok: false, why: "tab" };
    }
    state(id, { tabId: tab.id, phase: "downloading", handed: true, message: note || HANDED_MESSAGE });
    const started = Date.now();
    let committedAt = 0;
    // A tab that commits a document at the file's own address is a tab showing a page: the browser renders what the
    // server answered, and a 403 renders at the very address that was asked for, so the tab's address cannot tell a
    // page from a file. The commit can.
    const onCommit = (d) => { if (d.tabId === tab.id && d.frameId === 0) committedAt = Date.now(); };
    try { chrome.webNavigation.onCommitted.addListener(onCommit); } catch { /* the rest still runs */ }
    const watch = setInterval(async () => {
      const cur = handoffs.get(id);
      if (!cur) { stop(); return; }
      let seen = null;
      try { const items = await chrome.downloads.search({ url: url }); seen = items && items.length ? items[0] : null; } catch { seen = null; }
      if (seen) {
        // The browser took it. The tab has done its job, and the tab is all this watch is for: what was saved is
        // decided by the download itself, which is read for its type before anything is called delivered. Declaring
        // it here is what told a person his episode was on its way while a refusal page was being written to disk.
        // It is also registered against this hand-off here, because until now nothing was: the watch looked for the
        // download only to stop watching, so a download that started and then died at zero bytes raised an event
        // nobody was listening for, and the card stayed on «بندوّر على اللينك…» forever. That is the state he hits.
        try { byDownload.set(seen.id, id); } catch { /* nothing to register */ }
        state(id, { downloadId: seen.id });
        // Closing the tab is what ends a download that never got going, so the tab stays until the browser has actually
        // taken bytes for it. Until then the watch keeps running: a download that exists with zero bytes is not yet a
        // download, and the tab that carries it is the thing keeping it alive.
        if (Number(seen.bytesReceived || 0) > 0 || seen.state === "complete") {
          state(id, { tabId: 0 });
          stop();
          try { await chrome.tabs.remove(tab.id); } catch { /* already gone */ }
        }
        return;
      }
      if (committedAt && Date.now() - committedAt > 4000) {
        // Four seconds after the document landed and still no download: what he is looking at is a page, so the tab
        // is closed and the card says the server answered with a page. Nothing was saved.
        stop();
        finish(id, "refused", "السيرفر رد بصفحة مش ملف، فمفيش حاجة اتحفظت", "page", 200);
        return;
      }
      let at = "";
      try { const t = await chrome.tabs.get(tab.id); at = t.url || ""; } catch { at = "gone"; }
      if (at === "gone") { stop(); return; }
      if (at && at !== "about:blank" && !at.startsWith("chrome-extension://") && !at.startsWith(url)) {
        stop();
        finish(id, "refused", "السيرفر رد بصفحة مش ملف، فمفيش حاجة اتحفظت", "page", 200);
        return;
      }
      if (Date.now() - started > 180000) {
        // No download the browser will admit to and no page. That is not a delivery, and the clock is not a witness:
        // the card says what was actually seen. The tab is left open on purpose - it is the only place the server's
        // own answer can be read - so tabId is cleared first and finish() does not close it.
        stop();
        state(id, { tabId: 0 });
        finish(id, "failed", "اللينك راح للمتصفح كتحميل عادي، ومشفناش أي تحميل بيبدأ. التاب سايبه مفتوح عشان تشوف السيرفر رد بإيه.", "handed-nostart", 0, "no download and no page 25s after hand-over; tab left open at " + url);
      }
    }, 400);
    function stop() {
      try { chrome.webNavigation.onCommitted.removeListener(onCommit); } catch { /* never added */ }
      clearInterval(watch);
    }
    return { ok: true, message: HANDED_MESSAGE };
  })();
}

function pickName(fromApp, disposition, url) {
  let name = fromApp || "";
  if (!name) {
    const star = /filename\*\s*=\s*UTF-8''([^;]+)/i.exec(disposition);
    const plain = /filename\s*=\s*"?([^";]+)"?/i.exec(disposition);
    if (star) { try { name = decodeURIComponent(star[1].trim()); } catch { name = star[1].trim(); } }
    else if (plain) name = plain[1].trim();
  }
  if (!name) {
    try {
      const last = new URL(url).pathname.split("/").filter(Boolean).pop() || "";
      name = decodeURIComponent(last);
    } catch { name = ""; }
  }
  return sanitise(name || "downseed-download.bin");
}

function sanitise(name) {
  let n = name.replace(/[<>:"/\\|?*\u0000-\u001f]/g, "_").replace(/\s+/g, " ").trim();
  n = n.replace(/^\.+/, "").replace(/[. ]+$/, "");
  if (n.length === 0) n = "downseed-download.bin";
  if (n.length > 180) {
    const dot = n.lastIndexOf(".");
    const ext = dot > 0 ? n.slice(dot) : "";
    n = n.slice(0, 180 - ext.length) + ext;
  }
  return n;
}

function finish(id, phase, message, reason, status, detail) {
  const st = handoffs.get(id);
  if (!st) return;
  state(id, { phase, message, reason: reason || "", status: status || 0 });
  // The page has no way to know what happened after the press: the reply it got was the hand-over, not the outcome.
  // The last words are pushed back to the tab that pressed, so a card that said «راح للمتصفح» a moment ago ends up
  // saying it was refused, or that no download was ever seen, instead of keeping the sentence it hoped with.
  if (st.panelTabId) {
    try { chrome.tabs.sendMessage(st.panelTabId, { type: "downseed-state", id, phase, message }).catch(() => {}); } catch { /* the tab is gone */ }
  }
  // A handoff that ends without a download must stop owning its address, or a later ordinary download of the same
  // address would be renamed into the app's folder by a handoff that never happened.
  if (!st.downloadId) {
    pendingByUrl.delete(st.url);
    if (st.finalUrl) pendingByUrl.delete(st.finalUrl);
  }
  if (st.ruleId) settleRule(st.ruleId);
  // A tab opened only to carry the address is closed whatever the outcome - EXCEPT when it is carrying a download the
  // browser still has in progress. Closing that tab is the classic way to end up with a cancelled download at zero
  // bytes, so the tab stays for as long as Chrome says the download is alive; the page-refusal path is the one
  // exception, because there the download is being cancelled and deleted on purpose.
  const carryingLiveDownload = !!st.downloadId && st.downloadState === "in_progress" && phase !== "refused";
  if (st.ephemeral && st.tabId && !carryingLiveDownload) { chrome.tabs.remove(st.tabId).catch(() => {}); }
  if (phase === "refused" || phase === "failed") {
    chrome.action.setBadgeText({ text: "!" }).catch(() => {});
    chrome.action.setBadgeBackgroundColor({ color: "#C62828" }).catch(() => {});
    chrome.action.setTitle({ title: "Downseed Link Opener - " + message }).catch(() => {});
    // message is what a person reads, in Arabic; detail is the diagnostic the proof prints and the popup never shows.
    chrome.storage.local.set({ lastProblem: { message, detail: detail || "", at: Date.now(), url: st.url } }).catch(() => {});
    setTimeout(() => { chrome.action.setBadgeText({ text: "" }).catch(() => {}); }, 30000);
  }
}

// Is this download a page rather than the file it is named after? Four facts and nothing else, so the decision can be
// tested on its own: the name the browser gave it, the type the browser reported, the size the browser has for it, and
// the size the probe measured for the file. A refusal page arrives under the file's own name and can even arrive typed
// as a binary, so the size is the check that cannot be talked around: a file host that told us 715 MB and then handed
// the browser 564 bytes handed it a page. Returns which check fired, or "" when the download looks like a file.
function looksLikePageDownload(name, mime, totalBytes, expectedBytes, status) {
  // A page verdict needs evidence, and the evidence is a successful answer: 200 or 206. A request that was aborted, a
  // connection that died, a refusal status, an empty body - none of those is a page, they are answers we could not
  // read. Judging them a page is how a real 1 MB video was deleted once for no reason the person could see, so an
  // unclear answer never deletes anything: it goes to the ordinary route instead.
  const s = Number(status);
  if (Number.isFinite(s) && s !== 0 && s !== 200 && s !== 206) return "";
  const n = String(name || "").toLowerCase();
  const m = String(mime || "").toLowerCase();
  const total = Number(totalBytes);
  const expect = Number(expectedBytes || 0);
  if (/\.html?$/.test(n)) return "name";
  if (/^text\/html/.test(m) || /xhtml/.test(m)) return "type";
  // Size is judged only when the browser actually knows it. At creation the total is unknown, reported as 0 or -1, and
  // a test that reads that as "tiny" cancels a real download the moment it starts - which is a person watching his
  // internet usage rise and then stop. An unknown total is never a verdict.
  if (expect > 1048576 && Number.isFinite(total) && total > 0 && total < 65536) return "size";
  return "";
}

// What the card says when this guard stops a download: the facts it judged on, in his words, so the reason reaches him
// instead of staying in a diagnostic he never sees. A refusal he cannot read is the same as no message at all.
function pageFactsLine(name, mime, totalBytes, expectedBytes) {
  const total = Number(totalBytes);
  const expect = Number(expectedBytes);
  const size = (n) => n >= 1048576 ? Math.round(n / 1048576) + " م.ب" : Math.round(n / 1024) + " ك.ب";
  const got = Number.isFinite(total) && total > 0 ? size(total) : "مش معروف";
  const want = Number.isFinite(expect) && expect > 0 ? size(expect) : "مش معروف";
  return " (الاسم: " + (name || "من غير اسم") + "، النوع: " + (mime || "مش معروف") + "، الحجم: " + got + "، والمتوقع: " + want + ")";
}

chrome.downloads.onCreated.addListener(async (item) => {
  const id = pendingByUrl.get(item.url) || pendingByUrl.get(item.finalUrl || "");
  if (!id) return;
  const st = handoffs.get(id);
  if (!st) return;
  if (st.watch) { clearInterval(st.watch); clearTimeout(st.watch); delete st.watch; }
  // A download exists before it has a name or a byte. The name is what says a page was handed over as a file, and the
  // bytes are what say the server is actually sending one. Claiming «delivered» on the bare existence of a download
  // claimed it about a page with nothing in it - the person was told the browser had his file when the browser had
  // nothing, which is the one answer that costs him trust in the button. So both are waited for, for as long as a
  // person would wait, and what cannot be proved is not claimed.
  let itemName = item.filename || "";
  let itemBytes = Number(item.bytesReceived || 0);
  let itemMime = (item.mime || "").toLowerCase();
  const deadline = Date.now() + 12000;
  while ((!itemName || itemBytes <= 0) && Date.now() < deadline) {
    await new Promise((r) => setTimeout(r, 400));
    try {
      const got = await chrome.downloads.search({ id: item.id });
      const d = got && got[0];
      if (d) { itemName = d.filename || itemName; itemBytes = Number(d.bytesReceived || 0); itemMime = (d.mime || itemMime).toLowerCase(); }
    } catch { break; }
  }
  // A page saved under a film's name is worse than no download: it looks done and plays nothing. The file host
  // names such an answer `.htm`, so a download carrying that name is stopped and removed before he ever opens it, and
  // the card says what happened. Nothing else about a download is ever touched.
  // The name is not the only thing that says what came back. A refusal page served under the file's own name - which
  // is what a file host does when it answers a download with its 403 page - carries an .mp4 name and a text/html
  // type, so the name check walked straight past it and the person got a page called like his episode. The type the
  // browser was given is checked first now, and the bytes of a page are deleted rather than left on disk.
  const itemTotal = Number(item.totalBytes || 0);
  const pageReason = looksLikePageDownload(itemName, itemMime, itemTotal, st.expect, st.headStatus);
  if (pageReason) {
    // In order, and awaited: a file can only be removed once the download has stopped, and erasing the entry first
    // would leave the page on his disk with nothing in the browser to point at it.
    (async () => {
      try { await chrome.downloads.cancel(item.id); } catch { /* already stopped */ }
      try { await chrome.downloads.removeFile(item.id); } catch { /* nothing written yet */ }
      try { await chrome.downloads.erase({ id: item.id }); } catch { /* already gone */ }
    })();
    finish(id, "refused", "السيرفر رد بصفحة مش ملف، فمفيش حاجة اتحفظت" + pageFactsLine(itemName, itemMime, itemTotal, st.expect), "page", 0,
      "why=" + pageReason + " saved-name=" + itemName + " type=" + (itemMime || "none") + " total=" + itemTotal + " expected=" + (st.expect || 0));
    const said = verdicts.get(id);
    verdicts.delete(id);
    if (said) said({ ok: false, why: "page" });
    return;
  }
  // Zero bytes is not a failure. A slow server simply has not sent one yet, and the browser is still asking. The
  // decision belongs to Chrome's own state, not to a clock: while it says in_progress the download is alive, the tab
  // that carries it stays open, and nothing is cancelled or called failed. A twelve-second timer used to end this,
  // which closed the tab and cancelled a download that was only slow - the same symptom as a dead server.
  if (!itemName || itemBytes <= 0) {
    let live = null;
    try { const got = await chrome.downloads.search({ id: item.id }); live = got && got[0]; } catch { live = null; }
    if (live && live.state === "in_progress") {
      state(id, { downloadId: item.id, phase: "downloading", downloadState: "in_progress" });
      const keep = verdicts.get(id);
      verdicts.delete(id);
      if (keep) keep({ ok: true, id: item.id });
      return;
    }
    // Not in progress any more and still nothing arrived: the browser itself ended it, so the card says so.
    finish(id, "failed", "التحميل مبدأش خالص. جرّب تاني.", "download", 0,
      "name=" + (itemName || "none") + " bytes=" + itemBytes + " state=" + ((live && live.state) || "unknown"));
    const said = verdicts.get(id);
    verdicts.delete(id);
    if (said) said({ ok: false, why: "download" });
    return;
  }
  state(id, { downloadId: item.id, bytes: item.totalBytes || st.bytes, phase: "downloading" });
  const told = verdicts.get(id);
  verdicts.delete(id);
  if (told) told({ ok: true, id: item.id });
  byDownload.set(item.id, id);
  // The tab is deliberately NOT closed here any more. Closing the tab that started a navigation-download is the most
  // common way to end up with a cancelled download at zero bytes in Chrome, and this ran within milliseconds of the
  // item appearing - before a single byte had arrived. The watcher closes it once the download has taken bytes.
});

// Nothing here names a download or moves it: it lands where the browser puts downloads, under the name the server
// gives it, exactly like any other download from any other site.

chrome.downloads.onChanged.addListener(async (delta) => {
  const id = byDownload.get(delta.id);
  if (!id) return;
  const st = handoffs.get(id);
  if (!st) return;
  if (delta.state) {
    state(id, { downloadState: delta.state.current });
    if (delta.state.current === "complete") {
      // The bytes are in: judge again, on what was actually written rather than on what the headers promised.
      let done = null;
      try { const got = await chrome.downloads.search({ id: delta.id }); done = got && got[0]; } catch { done = null; }
      // A completed download answered successfully by definition, so the completion re-check judges on 200.
      const lateWhy = done ? looksLikePageDownload(done.filename, done.mime, done.totalBytes, st.expect, 200) : "";
      if (lateWhy) {
        (async () => {
          try { await chrome.downloads.removeFile(delta.id); } catch { /* nothing written */ }
          try { await chrome.downloads.erase({ id: delta.id }); } catch { /* already gone */ }
        })();
        finish(id, "refused", "السيرفر رد بصفحة مش ملف، فمفيش حاجة اتحفظت" + pageFactsLine(done.filename, done.mime, done.totalBytes, st.expect), "page", 0,
          "at-complete why=" + lateWhy + " name=" + ((done && done.filename) || "none") + " type=" + ((done && done.mime) || "none") + " total=" + ((done && done.totalBytes) || 0) + " expected=" + (st.expect || 0));
        return;
      }
      // A hand-over the card already described in its own words keeps them; only the API route, whose card says the
      // link was delivered, is corrected to "saved" when the browser finishes.
      state(id, st.handed ? { phase: "saved" } : { phase: "saved", message: "saved" });
      if (st.ruleId) settleRule(st.ruleId);
      pendingByUrl.delete(st.url);
    } else if (delta.state.current === "interrupted") {
      const reason = delta.error ? delta.error.current : "interrupted";
      chrome.declarativeNetRequest.getSessionRules()
        .then((rs) => chrome.storage.session.set({
          ["diagfail:" + id]: { at: Date.now(), id, ruleId: st.ruleId, reason, rules: rs.map((r) => ({ id: r.id, filter: r.condition.urlFilter })) },
        }))
        .catch(() => {});
      // A server that refuses a request that should have carried the referer gets one more try with the rule put back
      // on the address it refused. One retry, the same address, nothing invented: if it refuses twice, the card says so.
      if (/SERVER_FORBIDDEN|SERVER_UNAUTHORIZED/i.test(reason) && !st.retriedReferer) {
        const again = st.finalUrl || st.url;
        state(id, { retriedReferer: true, downloadId: null });
        setRefererRule(st.ruleId, again, st.referer)
          .then(() => { armRule(st.ruleId); return chrome.downloads.download({ url: again, conflictAction: "uniquify" }); })
          .then((dl2) => { byDownload.set(dl2, id); state(id, { downloadId: dl2, phase: "downloading" }); })
          .catch((err) => finish(id, "failed", "التحميل وقف قبل ما يخلص", "interrupted", 0, "retry: " + (err && err.message ? err.message : String(err))));
        return;
      }
      // The browser's own reason, in his words. A download that dies at zero bytes is the state he actually hits, and
      // a card that says nothing at all is worse than one that says it does not know.
      const got = Number(st.received || 0);
      const whyAr = /USER_CANCELED/i.test(reason) ? "التحميل اتلغى"
        : /SERVER_FORBIDDEN|SERVER_UNAUTHORIZED/i.test(reason) ? "السيرفر رفض الطلب"
        : /NETWORK_/i.test(reason) ? "الشبكة قطعت"
        : /FILE_/i.test(reason) ? "مش قادر يكتب الملف على الجهاز"
        : /CRASH/i.test(reason) ? "المتصفح وقع أثناء التحميل"
        : "التحميل وقف";
      const howMuch = got > 0 ? " بعد ما نزل " + Math.round(got / 1024) + " ك.ب" : " من غير ما ينزل أي بايت";
      finish(id, "failed", whyAr + howMuch + ". جرّب تاني.", "interrupted", 0, "download " + reason + " bytes=" + got);
    }
  }
  if (delta.bytesReceived && delta.bytesReceived.current) {
    state(id, { received: delta.bytesReceived.current });
  }
});

// A handoff from the site's own page (phase two): the file address was resolved in the page, and the download still
// needs a navigation to carry the referer - so it gets a tab of its own that nobody sees, closed the moment the
// download exists.
// A primed press: the page has already resolved the address and is about to navigate itself to it, so the worker must
// not open anything. It arms the referer rule for that one address and registers the hand-off so the download the
// browser is about to start is recognised as ours - the guard, the card and the completion re-check all hang off that.
chrome.runtime.onMessage.addListener((msg, _sender, reply) => {
  if (!msg || msg.type !== "downseed-prime") return false;
  let url;
  try { url = new URL(msg.url); } catch { reply({ ok: false, why: "bad-url" }); return false; }
  if (url.protocol !== "http:" && url.protocol !== "https:") { reply({ ok: false, why: "bad-url" }); return false; }
  (async () => {
    const id = nextId();
    const ruleId = 900000 + (id % 90000);
    state(id, { url: msg.url, referer: msg.referer, name: typeof msg.name === "string" ? msg.name : "", phase: "starting", ephemeral: false, at: Date.now(), ruleId, primed: true });
    try { await setRefererRule(ruleId, msg.url, msg.referer); armRule(ruleId); } catch { /* the download will say so */ }
    pendingByUrl.set(msg.url, id);
    reply({ ok: true, id, ruleId });
  })().catch(() => reply({ ok: false, why: "prime" }));
  return true;
});

chrome.runtime.onMessage.addListener((msg, _sender, reply) => {
  if (!msg || msg.type !== "downseed-primed") return false;
  reply({ ok: true });
  return false;
});

chrome.runtime.onMessage.addListener((msg, _sender, reply) => {
  if (!msg || msg.type !== "downseed-handoff") return false;
  let url;
  try { url = new URL(msg.url); } catch { reply({ ok: false, why: "bad-url" }); return false; }
  if (url.protocol !== "http:" && url.protocol !== "https:") { reply({ ok: false, why: "bad-url" }); return false; }
  let ref;
  try { ref = new URL(msg.referer); } catch { reply({ ok: false, why: "bad-referer" }); return false; }
  if (ref.protocol !== "http:" && ref.protocol !== "https:") { reply({ ok: false, why: "bad-referer" }); return false; }

  const id = nextId();
  state(id, { url: msg.url, referer: msg.referer, name: typeof msg.name === "string" ? msg.name : "", phase: "starting", ephemeral: true, at: Date.now(), panelTabId: (_sender && _sender.tab && _sender.tab.id) || 0 });
  // The card must not say the link was delivered before the browser has it. The reply carries the outcome of the
  // probe and of the download itself, so a refusal reaches the card as a refusal.
  run(id).then((r) => reply({ ...(r || { ok: true }), id })).catch((err) => reply({ ok: false, why: "unexpected", id, detail: String((err && err.message) || err) }));
  return true;
});

// ---------------------------------------------------------------------------------------------------------------
// A fetch the page cannot make itself.
//
// The walk from a server's link to the file's own address leaves the site's origin (the wrapper hands off to the file
// host's own page), and a content script's fetch is bound by that page's CORS rules. The worker is not: with the
// extension's host permissions it reads the host's answer, and the referer the host demands is set for exactly the
// address being walked and dropped the moment the step is done.

// A quality with no server of the site's own has no direct address to resolve: the card asks for the server itself
// to be opened, and only http(s) is ever opened.
chrome.runtime.onMessage.addListener((msg, _sender, reply) => {
  if (!msg || msg.type !== "downseed-open") return false;
  let url;
  try { url = new URL(msg.url); } catch { reply({ error: "bad-url" }); return false; }
  if (url.protocol !== "http:" && url.protocol !== "https:") { reply({ error: "bad-url" }); return false; }
  chrome.tabs.create({ url: url.href }).catch(() => {});
  reply({ opened: true });
  return false;
});

// The most this worker will ever read from one answer. A page it has to walk is tens of kilobytes; a file it only
// has to sniff is asked for a kilobyte. Anything past the cap is dropped with the connection rather than buffered,
// so a host that ignores Range costs one chunk instead of the whole film.
const READ_LIMIT = 262144;

async function readAtMost(res, limit) {
  const cap = Math.max(1024, Math.min(Number(limit) || READ_LIMIT, 1048576));
  if (!res.body || typeof res.body.getReader !== "function") {
    const text = await res.text();
    return text.slice(0, cap);
  }
  const reader = res.body.getReader();
  const decoder = new TextDecoder();
  let out = "";
  try {
    while (out.length < cap) {
      const step = await reader.read();
      if (step.done) break;
      out += decoder.decode(step.value, { stream: true });
    }
    out += decoder.decode();
  } finally {
    try { await reader.cancel(); } catch { /* the body is gone either way */ }
  }
  return out.slice(0, cap);
}

chrome.runtime.onMessage.addListener((msg, _sender, reply) => {
  if (!msg || msg.type !== "downseed-fetch") return false;
  (async () => {
    const ruleId = nextRuleId();
    try {
      if (msg.referer) await setRefererRule(ruleId, msg.url, msg.referer);
      const init = { credentials: "include", redirect: "follow", cache: "no-store" };
      if (msg.range) init.headers = { Range: String(msg.range) };
      if (msg.method === "POST") {
        init.method = "POST";
        init.body = msg.body || "";
        init.headers = { ...(init.headers || {}), "Content-Type": "application/x-www-form-urlencoded" };
      }
      const res = await fetch(msg.url, init);
      // A file server is free to ignore Range and answer with the whole file. This call is asked a question about
      // the first kilobyte - is this a file or a page - so it reads the first kilobyte and drops the connection.
      // Reading to the end is how a press on a good address turned into fifty seconds of «بندوّر على اللينك…»
      // and then «السيرفر مش بيرد»: 753 MB read to look at its opening bytes, twice, past the caller's deadline.
      const body = await readAtMost(res, Number(msg.limit) > 0 ? Number(msg.limit) : READ_LIMIT);
      reply({
        ok: res.ok,
        status: res.status,
        url: res.url || msg.url,
        type: (res.headers.get("content-type") || "").toLowerCase(),
        disposition: (res.headers.get("content-disposition") || "").toLowerCase(),
        // How big it says it is. A server that ignores Range answers 200 with the whole file, and the only honest way to
        // tell a film from a 500-byte page wearing a film's type is the size it admits to. Content-Range carries the
        // total when the range was honoured; Content-Length carries it when it was not.
        length: Number(res.headers.get("content-length") || 0),
        total: (() => {
          const cr = res.headers.get("content-range") || "";
          const m = /\/\s*(\d+)\s*$/.exec(cr);
          return m ? Number(m[1]) : 0;
        })(),
        text: body,
      });
    } catch (err) {
      reply({ error: String((err && err.message) || err) });
    } finally {
      await dropRule(ruleId);
    }
  })();
  return true;
});

// ---------------------------------------------------------------------------------------------------------------
// The page asks for the state of its handoff.

function snapshot(st) {
  return {
    id: st.id,
    phase: st.phase,
    message: st.message || "",
    reason: st.reason || "",
    status: st.status || 0,
    name: st.name || "",
    bytes: st.bytes || 0,
    received: st.received || 0,
    url: st.url,
    referer: st.referer,
    downloadId: st.downloadId || 0,
    detail: st.detail || "",
  };
}

chrome.runtime.onMessage.addListener((msg, _sender, reply) => {
  if (!msg || msg.type !== "downseed-state") return false;
  const want = Number(msg.id);
  (async () => {
    let st = handoffs.get(want);
    if (!st) {
      // A restarted worker knows nothing; the entry it wrote before it went away is still in session storage.
      const key = "handoff:" + want;
      const got = await chrome.storage.session.get(key).catch(() => null);
      st = got && got[key];
      if (st) handoffs.set(want, st);
    }
    if (!st) { reply({ missing: true }); return; }
    // The download manager is the truth about a download, not this worker's memory: after a restart the entry is only
    // the last thing we knew, so ask the browser and correct it - including a download that stopped without us
    // hearing the event.
    if (st.downloadId) {
      try {
        const items = await chrome.downloads.search({ id: st.downloadId });
        const d = items && items[0];
        if (d) {
          const phase = d.state === "complete" ? "saved" : d.state === "interrupted" ? "failed" : "downloading";
          st = state(want, {
            phase,
            received: d.bytesReceived || 0,
            bytes: d.totalBytes || st.bytes,
            reason: d.state === "interrupted" ? "interrupted" : st.reason,
            detail: d.state === "interrupted" ? ("download " + (d.error || "interrupted")) : st.detail,
          });
        }
      } catch { /* the answer is still the last thing we knew */ }
    }
    reply(snapshot(st));
  })();
  return true;
});

chrome.runtime.onMessage.addListener((msg, _sender, reply) => {
  if (!msg || msg.type !== "downseed-retry") return false;
  const st = handoffs.get(Number(msg.id));
  if (!st) { reply({ ok: false }); return false; }
  state(st.id, { phase: "starting", message: "" });
  run(st.id).catch((err) => finish(st.id, "failed", String(err)));
  reply({ ok: true });
  return false;
});
