// Phase two: the mark and the panel, on the site's own pages.
//
// Nothing here knows a domain. The page is recognised by the shape the site gives its own download block
// (`[data-quality]` tabs and panels, and a `/download/` link on a film page), so a mirror with a different address
// works the same, and every other site on the web gets nothing at all.
//
// The panel lists the qualities with the sizes the page itself states. A press resolves the file's address from the
// page (same-origin, so the site's own cookies ride along) and hands it to the opener's pipeline in the background
// worker - the same probe, the same referer, the same download the «تحميل خارجي» path already uses.

(() => {
  if (window.__downseedPanel) return;
  window.__downseedPanel = true;

  const MEDIA = /\.(mp4|mkv|avi|webm|mov|m4v)(?:$|[?#])/i;

  const onDownloadPage = () => document.querySelectorAll("div.tab__inner[data-quality], div.download__box[data-quality]").length > 0;

  // The page's own way to the qualities. Defined here, once, above every use: it was called from five places and
  // defined in none after a patch moved this block, and the content script died on the first call - which is why the
  // mark stopped appearing on every page and four builds shipped with it. The build now refuses a file that calls a
  // name it never defines.
  function downloadHref() {
    for (const a of document.querySelectorAll("a[href]")) {
      const href = a.getAttribute("href") || "";
      if (/\/download\/?$/.test(href) || /\/download\//.test(href)) return a.href;
    }
    return "";
  }

  // The site's own chain, which is the chain a download manager watching the browser actually sees:
  //   film page -> a document navigation to /<film>/download/ -> a click on that quality's /l/<base64> server link
  //   -> a 302 to the file host's page -> the file is asked for from that page.
  // The extension used to skip all of it: it resolved the address in the worker and handed it over, so every request it
  // made was a fetch from an extension and none of them was a document navigation. That is the difference that made a
  // download manager ignore our press while it took the site's. So the panel now does what the button next to it does.
  const PENDING = "downseed:pending";
  const HOP = "downseed:hop";
  const readMark = (k) => { try { return JSON.parse(sessionStorage.getItem(k) || "null"); } catch { return null; } };
  const writeMark = (k, v) => { try { sessionStorage.setItem(k, JSON.stringify(v)); } catch { } };
  // The hop marker has to survive a move to another origin - the file host is not the site - and sessionStorage belongs
  // to the page that wrote it. The extension's own store does not have that limit, so it carries this one.
  const writeHop = (v) => {
    try {
      if (typeof chrome !== "undefined" && chrome.storage && chrome.storage.local) { chrome.storage.local.set({ "downseed:hop": v }); return; }
    } catch { }
    writeMark(HOP, v);
  };
  const dropMark = (k) => { try { sessionStorage.removeItem(k); } catch { } };
  // The gate is a different tab: a quality's /l/ link is target=_blank, so sessionStorage cannot carry the fact that the
  // person started this chain from our panel. The extension's own store can, and it is what tells the gate page it may
  // be walked. Nothing about the gate is guessed: the token in its own #btn href is never rebuilt.
  const GATE = "downseed:gate";
  const writeGate = (v) => {
    try { if (typeof chrome !== "undefined" && chrome.storage && chrome.storage.local) { chrome.storage.local.set({ "downseed:gate": v }); } } catch { }
  };
  const fresh = (m, ms) => !!m && Date.now() - Number(m.at || 0) < ms;
  const norm = (s) => String(s || "").replace(/\s+/g, " ").trim().toLowerCase();

  // The quality's own box on the download page, and inside it the server the site marks as its direct one.
  // The quality the person pressed, found by the name he saw. Both sides are normalised the same way, with the
  // "تحميل " the site puts in front of every one of them removed from both, and then compared whole: nothing here is
  // matched by containment, because «تحميل» contains no quality and «1080p» is not «720p». A press that lands on a
  // quality he did not choose spends a one-use link and a 600 MB download on his line, so no match means no press.
  function qualityBox(label) {
    const name = (s) => norm(s).replace(/^تحميل\s+/, "");
    const want = name(label);
    if (!want) return null;
    for (const b of document.querySelectorAll("[data-quality]")) {
      const head = b.querySelector(".as-download-quality-head h3");
      const attr = name(b.getAttribute("data-quality") || "");
      const shown = name(head ? head.textContent : "");
      if (attr === want || shown === want) return b;
    }
    return null;
  }

  // The chosen quality's own server link, and only that quality's. The old version of this fell back to the first
  // link whose surrounding text contained the name, which for a short name is the first link on the page - the wrong
  // quality, pressed without the person asking for it. No box for that name means no link, and the card says so.
  function serverLinkFor(label) {
    return serverLink(qualityBox(label));
  }

  function serverLink(box) {
    if (!box) return null;
    const links = [...box.querySelectorAll('a[href*="/l/"]')];
    if (!links.length) return null;
    // The site marks its own direct server. The other links in the box go to frdl, usersdrive and nitroflare - other
    // hosts, with their own pages and their own rules - and pressing one of those is not this product's business. No
    // direct server in the box means no press, and the card says so.
    return links.find((a) => /المباشر/.test(a.textContent || "")) || null;
  }

  // A small line of our own on a page that has no panel, so a step that ends without a file still says what happened.
  function note(text, url) {
    try {
      let el = document.getElementById("downseed-note");
      if (!el) {
        el = document.createElement("div");
        el.id = "downseed-note";
        el.dir = "rtl";
        el.style.cssText = "position:fixed;z-index:2147483647;bottom:16px;left:16px;max-width:420px;background:#14161a;color:#f2f4f8;border:1px solid #2b2f36;border-radius:12px;padding:12px 14px;font:14px/1.5 system-ui,Segoe UI,Arial;box-shadow:0 8px 24px rgba(0,0,0,.35)";
        document.body.appendChild(el);
      }
      el.textContent = text + (url ? " · " + url : "");
    } catch { }
  }

  // The press that brought this page up is said on the row it continued, not only in a floating note: the row is what
  // the person is looking at, and a row left blank under a press that did happen reads as nothing having happened. The
  // text lives here because the rows can be drawn after followPending() has already run.
  let followed = { q: "", text: "" };
  function showFollowed() {
    if (!followed.q) return;
    for (const row of document.querySelectorAll(".ds-row")) {
      const q = row.querySelector(".ds-q b");
      if (!q || norm(q.textContent) !== norm(followed.q)) continue;
      const st = row.querySelector(".ds-state");
      if (st && !st.textContent) st.textContent = followed.text;
    }
  }

  // On the download page, follow the press that brought us here: press the quality's own direct server link, once.
  function followPending() {
    // What this script decided on this page, on the document itself, so a proof can read it instead of guessing from
    // the address the tab ended on. No behaviour depends on it.
    const said = (v) => { try { document.documentElement.dataset.downseed = v; } catch { } };
    const p = readMark(PENDING);
    if (!p) {
      // A silent return here made two different things read the same in a row: the marker never arriving, and this
      // script never running. What the page's storage actually holds is said instead, so a marker under another name
      // and a site that cleared the storage can each be told apart from a write that never happened.
      let keys = "unreadable";
      try { keys = Object.keys(sessionStorage).join(",") || "empty"; } catch { }
      said("no-pending keys=" + keys);
      return false;
    }
    if (!fresh(p, 180000)) { said("pending-stale"); dropMark(PENDING); return false; }
    if (!onDownloadPage()) { said("not-a-download-page"); return false; }
    dropMark(PENDING);
    const box = qualityBox(p.q);
    const link = serverLink(box);
    // Which branch this page took, in the trail the proof already reads: a panel left blank after a press and a press
    // that never reached this page are two different faults, and this is the line that tells them apart.
    gateSay("follow " + (link ? "pressed:" : "no-link-for:") + String(p.q || "") + " rows=" + document.querySelectorAll(".ds-row").length);
    if (!link) {
      said("no-link-for:" + String(p.q || ""));
      followed = { q: String(p.q || ""), text: "الجودة اللي اخترتها مش على صفحة التحميل. مفيش حاجة اتعملت." };
      showFollowed();
      note("الجودة اللي اخترتها مش على صفحة التحميل. مفيش حاجة اتعملت.", location.href);
      return true;
    }
    said("pressed:" + String(p.q || ""));
    followed = { q: String(p.q || ""), text: "رايحين سيرفر الموقع…" };
    showFollowed();
    writeHop({ at: Date.now(), q: p.q, from: location.href });
    note("رايحين سيرفر الموقع…", link.href);
    link.click();
    return true;
  }

  // The file host's page is the site's own step and we do not touch it. A marker cannot cross to another origin -
  // sessionStorage belongs to the page that wrote it - and pressing an unknown page's buttons blindly is the one thing
  // worse than stopping here: a one-use link pressed twice is how an extension gets itself treated as a bot. So the
  // chain we take is the site's own, up to and including the document navigation to that page.

  function readQualities(root) {
    const panels = [...root.querySelectorAll("div.tab__inner[data-quality]")];
    return panels
      .map((panel) => {
        const quality = (panel.getAttribute("data-quality") || "").trim();
        const head = panel.querySelector(".as-download-quality-head");
        const title = (head && head.querySelector("h3") ? head.querySelector("h3").textContent : "").trim() || quality;
        const meta = head ? [...head.querySelectorAll(".as-download-quality-meta span")].map((s) => s.textContent.trim()) : [];
        const size = meta.find((t) => /[0-9]\s*(MB|GB|KB|ميجا|جيجا)/i.test(t)) || meta[0] || "";
        const servers = [...panel.querySelectorAll("a.download__item")].map((a) => ({
          href: a.href,
          name: (a.querySelector("h4") ? a.querySelector("h4").textContent : "").trim(),
          recommended: a.classList.contains("as-recommended-server"),
        }));
        const count = meta.find((t) => /سيرفر|server/i.test(t)) || "";
        return { quality, title, size, count, servers };
      })
      .filter((q) => q.servers.length > 0);
  }

  // An episode page is one of a numbered run: its path carries a number that its siblings carry in the same place.
  // The site writes them as slugs like /مسلسل-...-s1-eps12/, so the number is not a segment of its own - what makes a
  // run is the path with its last number masked being the same for several pages. Three things were measured on the
  // live site to get here: masking every digit run made a film page claim 85 episodes, reading the raw pathname made
  // the same page match again (an Arabic title is percent-encoded and the encoding's hex digits end in "85"), and a
  // bare-number-segment rule missed the site's actual episode slugs entirely.
  function episodeLinks() {
    const decode = (p) => { try { return decodeURIComponent(p); } catch { return p; } };
    const lastNumber = (p) => p.match(/(\d+)(?=[^\d]*\/?$)/);
    const masked = (p, m) => p.slice(0, m.index) + "#" + p.slice(m.index + m[0].length);
    const here = decode(location.pathname);
    const own = lastNumber(here);
    if (!own) return [];
    const key = masked(here, own);
    const found = new Map();
    const add = (href, path, n) => { if (!found.has(path)) found.set(path, { href, n }); };
    add(location.href, here, Number(own[1]));
    for (const a of document.querySelectorAll("a[href]")) {
      let u;
      try { u = new URL(a.href); } catch { continue; }
      if (u.host !== location.host) continue;
      const p = decode(u.pathname);
      const m = lastNumber(p);
      if (!m) continue;
      if (masked(p, m) !== key) continue;
      add(u.href, p, Number(m[1]));
    }
    // One page is not a run: the list exists only when another episode of the same run is linked from this page.
    if (found.size < 2) return [];
    return [...found.values()].sort((a, b) => a.n - b.n);
  }

  async function qualitiesFor(pageHref) {
    const res = await fetch(pageHref, { credentials: "same-origin", redirect: "follow" });
    if (!res.ok) return [];
    const doc = new DOMParser().parseFromString(await res.text(), "text/html");
    const dl = [...doc.querySelectorAll("a[href]")].map((a) => a.href).find((h) => /\/download\/?$/.test(h));
    if (!dl) return [];
    const page = await fetch(dl, { credentials: "same-origin", redirect: "follow" });
    if (!page.ok) return [];
    return readQualities(new DOMParser().parseFromString(await page.text(), "text/html"));
  }

  // The qualities on a film page live on its download page, and that page is read as a page: one same-origin GET for
  // its HTML, parsed and thrown away. No request for a file is made here and no server address is resolved - the press
  // still walks the site's own chain, and the quality he chose travels to the download page as a name.
  async function loadQualities() {
    if (onDownloadPage()) return readQualities(document);
    const href = downloadHref();
    if (!href) return [];
    const res = await fetch(href, { credentials: "same-origin", redirect: "follow" });
    if (!res.ok) return [];
    const doc = new DOMParser().parseFromString(await res.text(), "text/html");
    return readQualities(doc);
  }

  // The wrapper the site puts in front of a server: /l/<base64url of the server's own address>. Decoding it here means
  // the first request already goes to the address that answers, instead of a redirect the page cannot follow.
  function decodeWrapper(href) {
    try {
      const u = new URL(href);
      const m = /^\/l\/(.+)$/.exec(u.pathname);
      if (!m) return href;
      let s = m[1].replace(/-/g, "+").replace(/_/g, "/");
      while (s.length % 4) s += "=";
      const bin = atob(s);
      return new TextDecoder("utf-8").decode(Uint8Array.from(bin, (c) => c.charCodeAt(0)));
    } catch {
      return href;
    }
  }

  function hostOf(url) {
    try { return new URL(url).host.toLowerCase(); } catch { return ""; }
  }

  // Nothing here may wait forever. A worker fetch to a server that never answers used to leave the row saying
  // «بندوّر على اللينك…» with the button dead, which is the worst kind of failure: no result and no reason.
  function withTimeout(promise, ms, what) {
    return new Promise((resolve, reject) => {
      const timer = setTimeout(() => reject(new Error("timeout:" + what)), ms);
      Promise.resolve(promise).then(
        (value) => { clearTimeout(timer); resolve(value); },
        (err) => { clearTimeout(timer); reject(err); },
      );
    });
  }

  // A slow answer or a dropped connection is not a verdict: bounded retries with a wait between them are the
  // difference between one bad second and a download that never happens.
  async function fetchStep(url, opts, tries) {
    let last = null;
    for (let i = 0; i < (tries || 1); i++) {
      try {
        return await workerFetch(url, opts);
      } catch (err) {
        last = err;
        const why = String((err && err.message) || err);
        if (!/timeout|Failed to fetch|NetworkError|no-reply|Network connection|network error/i.test(why)) throw err;
        await new Promise((r) => setTimeout(r, 1200 * (i + 1)));
      }
    }
    throw last;
  }

  // A fetch the page cannot make: the walk leaves the site's origin, and the worker is not bound by the page's CORS.
  async function workerFetch(url, opts) {
    if (typeof chrome === "undefined" || !chrome.runtime || !chrome.runtime.id) throw new Error("no-extension-context");
    const reply = await withTimeout(chrome.runtime.sendMessage(Object.assign({
      type: "downseed-fetch",
      url,
      referer: location.origin + "/",
    }, opts || {})), 25000, "fetch");
    if (!reply) throw new Error("no-reply");
    if (reply.error) throw new Error(reply.error);
    return reply;
  }

  function fileIn(doc, base) {
    for (const a of doc.querySelectorAll("a[href]")) {
      let u;
      try { u = new URL(a.getAttribute("href"), base); } catch { continue; }
      if (u.protocol !== "http:" && u.protocol !== "https:") continue;
      if (MEDIA.test(u.pathname) && !/\/(view|file)\//i.test(u.pathname)) return u.href;
    }
    return "";
  }

  // A walk can end on an address that is a page wearing a file's name: the site answers a quality it will not serve
  // with an HTML page, and the file host hands that page over as an attachment called `...1080p.htm`. Saving it is
  // worse than refusing it - the person gets a file that looks downloaded and plays nothing. So the address is asked
  // for its first kilobyte first, and an HTML answer, by type or by its own opening bytes, is not a file.
  async function probeFile(url) {
    let res;
    try { res = await fetchStep(url, { range: "bytes=0-1023", limit: 4096 }, 2); } catch (err) {
      return { file: false, why: String((err && err.message) || err) };
    }
    if (!res) return { file: false, why: "no-answer" };
    if (res.status >= 400) return { file: false, why: "status:" + res.status };
    const type = String(res.type || "").toLowerCase();
    const opening = String(res.text || "").replace(/^\s+/, "").slice(0, 300).toLowerCase();
    // The server's own name for the answer counts too: the file host marks a quality it will not serve as an
    // attachment called `...1080p.htm`, with a video's address and a video's content type. That name is the only
    // place the page admits what it is before it is saved under a film's name.
    const named = String(res.disposition || "");
    const looksPage = /text\/html|application\/(json|xml)|text\/plain/.test(type) ||
      opening.startsWith("<") || opening.includes("<!doctype html") || opening.includes("<html") ||
      /\.html?"/i.test(named) || /\.html?\s*$/i.test(named);
    if (looksPage) return { file: false, why: "page" };
    // The evidence travels with the verdict: the primed press is only allowed to take the page he is reading when the
    // address answered as a file and said so with a status that only a file gets.
    const size = Math.max(Number(res.total) || 0, Number(res.length) || 0);
    return { file: true, status: Number(res.status) || 0, type: type, size: size };
  }

  // A server's link to the file's own address: the server's page, then whatever form it puts up, until a page names
  // the file. The file host refuses the address without the site's referer, which the worker sets for the one address
  // being walked. Bounded, and every stop is a reason the panel can say out loud.
  // The site's own gate, or a bot check in front of it. Named so the card can say what it is instead of "not found".
  const CHALLENGE = /just a moment|checking your browser|attention required|cf-browser-verification|cf_chl|verify you are (a )?human|ddos protection|access denied/i;

  function pageText(doc) {
    const title = doc && doc.title ? doc.title : "";
    const body = doc && doc.body ? doc.body.textContent || "" : "";
    return (title + " " + body.slice(0, 3000)).toLowerCase();
  }

  async function resolveFile(serverHref) {
    const target = decodeWrapper(serverHref);
    const host = hostOf(target);
    if (!host) throw new Error("bad-link");
    // A server that is not the site's own has its own gates, and this walk posts forms: it must never post them to a
    // stranger's host. The pick above prefers the site's own server, so this only fires when there is none.
    if (!/(^|\.)arabseed\./i.test(host)) throw new Error("other-host");

    let page = await fetchStep(target, null, 3);
    let doc = new DOMParser().parseFromString(page.text || "", "text/html");
    for (let step = 0; step < 5; step++) {
      const file = fileIn(doc, page.url || target);
      if (file) return file;
      if (CHALLENGE.test(pageText(doc))) throw new Error("challenge");
      const form = doc.querySelector("form");
      if (!form) throw new Error("no-form:step" + step);
      const body = new URLSearchParams();
      form.querySelectorAll("input[name]").forEach((i) => body.append(i.name, i.value));
      let action = page.url || target;
      try { action = new URL(form.getAttribute("action") || "", action).href; } catch { /* the page itself */ }
      page = await fetchStep(action, { method: "POST", body: body.toString() }, 3);
      doc = new DOMParser().parseFromString(page.text || "", "text/html");
    }
    throw new Error("too-many-steps");
  }

  function nameOf(url) {
    try {
      const last = new URL(url).pathname.split("/").filter(Boolean).pop() || "";
      return decodeURIComponent(last);
    } catch { return ""; }
  }

  // --- The mark ---------------------------------------------------------------------------------------------

  const mark = document.createElement("button");
  mark.type = "button";
  mark.className = "ds-mark";
  mark.title = "Downseed - الجودات والتحميل المباشر";
  mark.innerHTML = `<img src="${chrome.runtime.getURL("icons/icon32.png")}" alt="">`;

  const panel = document.createElement("div");
  panel.className = "ds-panel";
  panel.dir = "rtl";
  panel.hidden = true;
  panel.innerHTML = `
    <header class="ds-head">
      <button type="button" class="ds-back" aria-label="رجوع" hidden>
        <svg viewBox="0 0 12 12" aria-hidden="true"><path d="M7.4 2 3.6 6l3.8 4" fill="none" stroke="currentColor" stroke-width="1.6" stroke-linecap="round" stroke-linejoin="round"/></svg>
      </button>
      <img class="ds-logo" src="${chrome.runtime.getURL("icons/icon32.png")}" alt="">
      <div class="ds-titles"><b class="ds-film"></b><small class="ds-where">التحميل المباشر · Downseed</small></div>
      <button type="button" class="ds-help-btn" aria-label="مساعدة">؟</button>
      <button type="button" class="ds-x" aria-label="إغلاق">×</button>
    </header>
    <div class="ds-body"><p class="ds-note">بنجيب الجودات من الصفحة…</p></div>`;

  function place() {
    // Anchored to the page's own download block when it has one; a fixed pill otherwise, so a layout change costs
    // the anchor and not the feature.
    // The page's own download link is the anchor now: the site took the quality block off the film page, and the link is
    // the one thing on it that leads to the qualities. The old block stays as the second choice, for the day it returns.
    const anchor = document.querySelector('a[href*="/download/"]') ||
      document.querySelector(".as-download-quality-head") ||
      document.querySelector("div.download__box[data-quality]") ||
      document.querySelector("div.tab__inner[data-quality]");
    if (anchor && anchor.parentElement) {
      mark.classList.add("ds-anchored");
      anchor.parentElement.insertBefore(mark, anchor);
    } else if (!mark.isConnected) {
      mark.classList.add("ds-fixed");
      document.body.appendChild(mark);
    }
  }

  function placePanel() {
    if (panel.hidden) return;
    const r = mark.getBoundingClientRect();
    const width = panel.offsetWidth || 380;
    const height = panel.offsetHeight || 320;
    let left = r.left;
    if (document.dir === "rtl") left = Math.min(r.left, window.innerWidth - width - 14);
    left = Math.max(14, Math.min(left, window.innerWidth - width - 14));
    let top = r.bottom + 12;
    const above = top + height > window.innerHeight - 14;
    if (above) top = Math.max(14, r.top - height - 12);
    panel.classList.toggle("ds-above", above);
    panel.style.left = left + "px";
    panel.style.top = top + "px";
    panel.style.bottom = "auto";
    // The arrow points at the mark, wherever the panel had to land.
    const centre = r.left + r.width / 2 - left;
    panel.style.setProperty("--ds-arrow-x", Math.max(12, Math.min(centre - 4, width - 28)) + "px");
  }

  function show(open) {
    panel.hidden = !open;
    mark.classList.toggle("ds-open", open);
    if (open) placePanel();
  }

  mark.addEventListener("click", async (e) => {
    e.preventDefault();
    e.stopPropagation();
    show(panel.hidden);
    if (!panel.hidden) render();
  });
  panel.querySelector(".ds-x").addEventListener("click", () => show(false));
  panel.querySelector(".ds-back").addEventListener("click", () => renderEpisodes());
  panel.querySelector(".ds-help-btn").addEventListener("click", () => {
    // Help lives inside the panel: a person who wonders what this is should not be sent to another tab.
    const body = panel.querySelector(".ds-body");
    panel.querySelector(".ds-back").hidden = true;
    panel.querySelector(".ds-where").textContent = "إزاي بتشتغل";
    body.innerHTML = `
      <div class="ds-help">
        <p><b>الجودات والأحجام</b> بنقراها من صفحة التحميل بتاعة الموقع نفسها، مش من التخمين.</p>
        <p><b>التحميل</b> بيبدأ في المتصفح وهو بيقول للسيرفر إنه جاي من صفحة الموقع، وبيتحفظ في مكان التنزيلات اللي إنت ظابطه في المتصفح، زي أي تحميل تاني.</p>
        <p><b>مش محتاجة التطبيق</b> - الإضافة شغالة لوحدها على صفحات الموقع. التطبيق بيفتح نفس الإضافة لما تضغط «تحميل خارجي».</p>
        <p><b>لو الإضافة اختفت</b> من المتصفح، رجّعها من <span dir="ltr">chrome://extensions</span> ← وضع المطوّر ← تحميل غير مضغوط ← الفولدر اللي فككت الضغط فيه.</p>
        <p class="ds-help-foot">مفيش حاجة بتتحفظ قبل ما نتأكد إن الرد ملف، ومفيش تاب بيتفتح على اللينك.</p>
      </div>`;
    placePanel();
  });

  function filmName() {
    const h1 = document.querySelector("h1");
    const og = document.querySelector('meta[property="og:title"]');
    const t = (og && og.getAttribute("content")) || (h1 && h1.textContent) || document.title || "";
    return t.replace(/\s+/g, " ").trim().slice(0, 90);
  }

  let episodes = [];
  let level = "qualities"; // "episodes" | "qualities"
  let current = "";        // the episode whose qualities are shown, "" for the page itself

  function episodeOf(href) {
    const p = new URL(href).pathname;
    return episodes.find((e) => new URL(e.href).pathname === p) || null;
  }

  async function renderEpisodes() {
    level = "episodes";
    panel.querySelector(".ds-back").hidden = true;
    panel.querySelector(".ds-where").textContent = "الحلقات · " + episodes.length + " حلقة";
    const body = panel.querySelector(".ds-body");
    body.innerHTML = "";
    placePanel();

    // A series can have a hundred episodes: say how many, and let a person get to a later one without scrolling.
    const jump = document.createElement("div");
    jump.className = "ds-jump";
    jump.innerHTML = `<span>روح للحلقة</span><input type="number" min="1" max="${episodes.length}" inputmode="numeric"><button type="button">اذهب</button>`;
    const go = () => {
      const n = Number(jump.querySelector("input").value);
      const ep = episodes.find((e) => e.n === n);
      if (ep) renderQualities(ep.href);
    };
    jump.querySelector("button").addEventListener("click", go);
    jump.querySelector("input").addEventListener("keydown", (e) => { if (e.key === "Enter") go(); });
    body.appendChild(jump);

    for (const ep of episodes) {
      const row = document.createElement("div");
      row.className = "ds-row ds-ep-row";
      row.innerHTML = `<div class="ds-q"><b>الحلقة ${ep.n}</b></div><button type="button" class="ds-go">افتح<svg viewBox="0 0 12 12" aria-hidden="true"><path d="M7.4 2 3.6 6l3.8 4" fill="none" stroke="currentColor" stroke-width="1.6" stroke-linecap="round" stroke-linejoin="round"/></svg></button>`;
      row.querySelector(".ds-go").addEventListener("click", () => renderQualities(ep.href));
      body.appendChild(row);
    }
    placePanel();
  }

  // The fallback panel, used only when the download page could not be read: one button, one destination - the same
  // place the site's own download button goes. A single honest step beats a panel that says it found nothing.
  function oneButton(dl) {
    const body = panel.querySelector(".ds-body");
    body.innerHTML = `<p class="ds-note">الجودات على صفحة التحميل.</p>`;
    const row = document.createElement("div");
    row.className = "ds-row";
    row.innerHTML = `
      <div class="ds-q"><b>التحميل</b><span>صفحة التحميل</span></div>
      <button type="button" class="ds-go ds-primary">افتح</button>
      <div class="ds-bar"><i></i></div>
      <p class="ds-state"></p>`;
    const goBtn = row.querySelector(".ds-go");
    const goState = row.querySelector(".ds-state");
    goBtn.addEventListener("click", () => {
      goState.textContent = "رايحين صفحة التحميل…";
      location.href = dl;
    });
    body.appendChild(row);
    placePanel();
  }

  async function renderQualities(episodeHref) {
    level = "qualities";
    current = episodeHref || "";
    const ep = episodeHref ? episodeOf(episodeHref) : episodeOf(location.href);
    panel.querySelector(".ds-back").hidden = !(episodes.length > 1);
    // The number is the episode's own, not its place in the list: a run the page only half links (the site lists 10
    // of 12 episodes on an episode page) would otherwise read «الحلقة 12 من 10».
    panel.querySelector(".ds-where").textContent = ep
      ? "الحلقة " + ep.n + " · التحميل المباشر"
      : "التحميل المباشر · Downseed";
    const body = panel.querySelector(".ds-body");
    body.innerHTML = `<p class="ds-note">بنجيب الجودات من الصفحة…</p>`;
    placePanel();
    let qualities = [];
    try { qualities = episodeHref ? await qualitiesFor(episodeHref) : await loadQualities(); } catch { qualities = []; }
    if (qualities.length === 0) {
      // A page in a run that carries no download of its own is a way in, not a dead end: show its episodes.
      if (episodes.length > 1) return renderEpisodes();
      const dl = onDownloadPage() ? "" : downloadHref();
      if (dl) { oneButton(dl); return; }
      body.innerHTML = `<p class="ds-note">مش لاقيين جودات على الصفحة دي.</p>`;
      placePanel();
      return;
    }
    body.innerHTML = "";
  // Resolving a quality's address, in one place: the press uses it, and so does the priming that runs before the press.
  // Priming exists for one reason: the referer rule has to be in place before the click, and the click has to navigate
  // the page it was made on, synchronously, so the browser sends it as a gesture of his rather than as an extension's.
  async function resolveForQuality(q, button, state, quiet) {
    // The site marks its own server on the page, so that marking decides first. The old rule matched the host
    // against "arabseed." and nothing else, which is a domain pinned into a product that must not know one: the
    // day the files move to another host the card would have pressed a stranger's server instead.
    const site = q.servers.find((s) => s.recommended) ||
      q.servers.find((s) => /(^|\.)arabseed\./i.test(hostOf(decodeWrapper(s.href))));
    if (!site) {
      // Priming runs on a hover and must leave the card exactly as it found it: the button becomes «افتح» on a press,
      // never under a moving mouse.
      if (quiet) return;
      button.dataset.open = decodeWrapper(q.servers[0].href);
      button.innerHTML = "افتح";
      button.disabled = false;
      setState(state, "مفيش سيرفر مباشر للجودة دي. الزرار بيفتح السيرفر اللي شايلها.");
      return;
    }
    // A quality can be carried by more than one of the site's own servers, and one of them can answer with a
    // page instead of the file. The press tries them in turn - the site's marked one first - and only an
    // address that answers as a file is handed to the browser.
    const own = (s) => /(^|\.)arabseed\./i.test(hostOf(decodeWrapper(s.href)));
    const ranked = [site, ...q.servers.filter((s) => s !== site && own(s))];
    let file = "";
    let fileStatus = 0;
    let fileType = "";
    let fileSize = 0;
    let lastWhy = "";
    for (const cand of ranked) {
      try {
        const addr = await resolveFile(cand.href);
        // The walk ended on a page address: the site's own "this quality is not served here" answer.
        if (/\.(html?|php)(?:$|\?)/i.test(addr)) { lastWhy = "page"; continue; }
        const probe = await probeFile(addr);
        if (!probe.file) { lastWhy = probe.why || "not-a-file"; continue; }
        file = addr;
        fileStatus = probe.status || 0;
        fileType = String(probe.type || "");
        fileSize = Number(probe.size) || 0;
        break;
      } catch (err) {
        lastWhy = String((err && err.message) || err);
      }
    }
    if (!file) throw new Error(lastWhy || "not-a-file");
    return { addr: file, status: fileStatus, type: fileType, size: fileSize };
  }

    for (const q of qualities) {
      const first = body.children.length === 0;
      const row = document.createElement("div");
      row.className = "ds-row";
      row.innerHTML = `
        <div class="ds-q"><b>${q.title}</b><span>${q.size || "الحجم مش مكتوب"}${q.count ? " · " + q.count : ""}</span></div>
        <button type="button" class="ds-go${first ? " ds-primary" : ""}">نزّل<svg viewBox="0 0 12 12" aria-hidden="true"><path d="M6 2v7M2.6 5.6 6 9l3.4-3.4" fill="none" stroke="currentColor" stroke-width="1.6" stroke-linecap="round" stroke-linejoin="round"/></svg></button>
        <div class="ds-bar"><i></i></div>
        <p class="ds-state"></p>`;
      const button = row.querySelector(".ds-go");
      const state = row.querySelector(".ds-state");
      // Priming. It runs while he is still moving the mouse, so the click that follows has everything it needs and can
      // navigate synchronously. Nothing is shown, nothing is downloaded, and a failure here is silent: the press falls
      // back to the route it has always used.
      let priming = false;
      const prime = async () => {
        // Nothing to prime on the site's own chain: the press navigates to the download page, and no request of ours is
        // made for a rule to help. Priming would arm a referer rule that the new chain must not carry.
        if (downloadHref() || onDownloadPage()) return;
        if (priming || button.dataset.primed || button.dataset.open || button.disabled) return;
        if (typeof chrome === "undefined" || !chrome.runtime || !chrome.runtime.id) return;
        priming = true;
        try {
          const r = await resolveForQuality(q, button, state, true);
          if (!r || !r.addr) return;
          // Not optional: the page he is reading is only given up for a file that proved it is one. A page, an unclear
          // answer, or anything that is not 200/206 leaves the button unprimed, and the press falls back to the route it
          // has always used - a background tab - where a wrong answer costs nothing of his.
          // 206 means the server honoured the range we asked for, which only a file does. 200 means it ignored it and
          // sent everything: then the size it admits to has to be much larger than the kilobyte we asked for, or we
          // cannot tell a film from a small page wearing a film's content type. No size, no trust - and the press goes
          // back to the route that costs him nothing.
          const trusted = r.status === 206 ||
            (r.status === 200 && Number(r.size) > 65536);
          if (!trusted || /^text\/html/i.test(r.type)) {
            button.dataset.probe = r.status + ":" + (r.type || "?") + ":" + (Number(r.size) || 0) + ":no";
            return;
          }
          // What the gate saw, on the button, so a row can print the evidence instead of the verdict.
          button.dataset.probe = r.status + ":" + (r.type || "?") + ":" + (Number(r.size) || 0) + ":ok";
          button.dataset.primed = r.addr;
          button.dataset.primeAt = String(Date.now());
          chrome.runtime.sendMessage({ type: "downseed-prime", url: r.addr, referer: location.href, name: q.title || "" }).catch(() => {});
        } catch { /* the press will try again and say what went wrong */ }
        finally { priming = false; }
      };
      button.addEventListener("pointerdown", prime);
      button.addEventListener("pointerenter", prime);
      button.addEventListener("click", async () => {
        // The site's own chain first: go to the download page, and press the quality's server link from there. This is
        // the path a download manager sees, so it is the path we take.
        // The site's own download page is recognised by its server links, not by the shape of its blocks: the blocks
        // have been rearranged before. On that page the press only ever clicks a link - it never resolves, never hands
        // over, never opens a tab of its own. Anything else there is the old route sneaking back in.
        // Only the site's own redirector marks its chain page. A page with quality blocks but no /l/ links is somebody
        // else's - the fixture that proves the foreign path, a mirror - and it must keep the route it always had.
        const onSiteChainPage = !!document.querySelector('a[href*="/l/"]');
        if (onSiteChainPage) {
          const box = qualityBox(q.title);
          const link = serverLink(box);
          if (link) {
            button.disabled = true;
            setState(state, "رايحين سيرفر الموقع…");
            writeHop({ at: Date.now(), q: q.title, from: location.href });
            // The link opens the site's gate in a new tab, and the gate is walked there. This marker is what tells that
            // tab the chain was started on purpose, and how many of the gate's own steps have already been taken.
            // A new press starts a new chain: the marker and the trail are both reset here, so nothing from an earlier
            // press - in this tab, in another, or in an earlier run on the same profile - can be read as this one.
            writeGate({ at: Date.now(), href: link.href, q: q.title, step: 0, last: "", nonce: String(Date.now()) + "-" + Math.random().toString(36).slice(2, 8) });
            try { if (typeof chrome !== "undefined" && chrome.storage && chrome.storage.local) { chrome.storage.local.remove("downseed:gatetrail"); } } catch { }
            link.click();
            return;
          }
          // On the site's download page with nothing pressable for that quality: say so and stop. Falling through to
          // the old route here is what put a POST from the worker back into a chain that must be the site's.
          setState(state, box ? "الجودة دي مالهاش سيرفر مباشر. مفيش حاجة اتعملت." : "الجودة دي مش على صفحة التحميل. مفيش حاجة اتعملت.");
          return;

        }
        const dl = downloadHref();
        if (dl) {
          button.disabled = true;
          setState(state, "رايحين صفحة التحميل…");
          // The order of these two lines is the whole mechanism: the marker is written first, in this same tick, with
          // no await between the write and the navigation. A write placed after location.href never runs at all, and a
          // write behind an await runs after the new page has already loaded and read for the marker.
          writeMark(PENDING, { at: Date.now(), q: q.title });
          location.href = dl;
          return;
        }
        // A quality whose servers are all somebody else's has nothing to resolve: the same press opens that server in
        // a tab, and the card says so before it happens.
        if (button.dataset.open) {
          if (typeof chrome !== "undefined" && chrome.runtime && chrome.runtime.id) {
            chrome.runtime.sendMessage({ type: "downseed-open", url: button.dataset.open }).catch(() => {});
          }
          return;
        }
        // Primed: the address is already resolved and the referer rule is already armed, so this click can do what the
        // site's own button does - navigate the page it was made on, inside the gesture, with no await in between. That
        // is the only way the request carries Sec-Fetch-User and looks like a download he started himself.
        const primedAt = Number(button.dataset.primeAt || 0);
        if (button.dataset.primed && Date.now() - primedAt < 120000) {
          const primed = button.dataset.primed;
          // The referer is the page's own address, exactly as the site's own press sends it - not the origin with a
          // slash. A server that looks at the referer sees the same string from us as from the button next to it.
          button.disabled = true;
          setState(state, "بنحمّل الملف…");
          try {
            chrome.runtime.sendMessage({ type: "downseed-primed", url: primed, referer: location.href, name: q.title || "" }).catch(() => {});
          } catch { /* the worker will see the download anyway */ }
          location.href = primed;
          return;
        }
        button.disabled = true;
        setState(state, "بندوّر على اللينك…");
        // A press must never end in silence. The resolve can take minutes on a slow day, the worker can be asleep, and
        // a reply can fail to arrive at all; if nothing has replaced this sentence by now, the card says it does not
        // know instead of searching forever with the button dead.
        const watchdog = setTimeout(() => {
          if (state.textContent === "بندوّر على اللينك…") {
            setState(state, "مش عارفين إيه اللي حصل في التحميل. جرّب تاني، أو افتح صفحة التحميل وجرّب من هناك.");
            button.disabled = false;
          }
        }, 45000);
        try {
          if (typeof chrome === "undefined" || !chrome.runtime || !chrome.runtime.id) throw new Error("no-extension-context");
          // This function answers with an address and the evidence for it - or with nothing at all, when the quality
          // has no server of the site's own: that branch has already turned the button into «افتح» and finished the
          // press. Reading .addr off that nothing is what turned a foreign page's one-quality card into «مش عارفين».
          const resolved = await resolveForQuality(q, button, state);
          if (!resolved) return;
          const file = resolved.addr;
          // One check that the address answers with a file and not a page, and then the tab is pointed at it: the
          // download is the browser's from that moment - its folder, its name, its own download manager. Nothing here
          // watches it, renames it, moves it or keeps a second progress bar for it.
          // The address is handed to the opener's own path in the background worker: it opens a tab that is never
          // brought to the front, adds the referer the file server demands for that one address, lets the browser
          // download the file, and closes the tab again. His page is never navigated - measured the hard way: pointing
          // his page at the address lost him the episode page once in ten runs, when the answer came back without the
          // attachment header.
          // A press must never hang: if the worker does not answer, the card says so instead of leaving the button
          // disabled forever with «بندوّر على اللينك…» on it.
          const reply = await withTimeout(chrome.runtime.sendMessage({
            type: "downseed-handoff",
            url: file,
            referer: location.href,
          }), 30000, "handoff");
          clearTimeout(watchdog);
          // The card is remembered against this hand-off before anything else, so the outcome can still reach it
          // after the press has returned.
          if (reply && reply.id) { cardForHandoff.set(String(reply.id), state); state.dataset.handoffId = String(reply.id); }
          // The worker answers with what actually happened: a refusal is a refusal, not a delivered link.
          if (!reply || !reply.ok) {
            const why = String((reply && reply.why) || "handoff");
            throw new Error(why === "status" ? "status:" + ((reply && reply.status) || "") : why);
          }
          // The worker's own words when it handed the address over by navigation: that card must not claim a
          // delivery the extension cannot see, so the message travels with the reply instead of being invented here.
          setState(state, (reply && reply.message) || "اللينك اتسلم للمتصفح. التحميل في مدير التنزيلات.");
          button.textContent = "تم";
          button.disabled = true;
          return;
        } catch (err) {
          clearTimeout(watchdog);
          const code = String((err && err.message) || err);
          if (/no-extension-context|Extension context/.test(code)) {
            setState(state, "الصفحة دي اتفتحت قبل ما الإضافة تتركب. اعمل ريفريش وجرّب تاني.");
          } else if (code === "other-host") {
            setState(state, "السيرفر ده مش بتاع الموقع، فمش بنقدر نجيب منه لينك مباشر.");
          } else if (/^challenge/.test(code)) {
            setState(state, "الموقع بيطلب تأكيد إنك مش بوت. افتح الصفحة في تاب، خلّي التأكيد يخلص، وجرّب تاني.");
          } else if (/^timeout/.test(code)) {
            setState(state, "السيرفر مش بيرد. جرّب تاني بعد شوية.");
          } else if (/^no-form/.test(code)) {
            setState(state, "صفحة السيرفر مش زي ما توقعنا - مفيش فورم نكمل بيه.");
          } else if (/^page$|^not-a-file$/.test(code)) {
            setState(state, "السيرفر رد بصفحة مش ملف، فمفيش حاجة اتحفظت. جرّب جودة تانية.");
          } else if (/^status:/.test(code)) {
            setState(state, "السيرفر رفض الطلب. جرّب تاني بعد شوية.");
          } else if (/^download$|^handoff$/.test(code)) {
            setState(state, "التحميل مبدأش خالص. جرّب تاني.");
          } else {
            setState(state, "مش عارفين نجيب اللينك من الصفحة. افتح صفحة التحميل وجرّب من هناك.");
          }
          // The step that failed, in one line he can read back to us. Arabic says what happened; this says where.
          showProblem(row, code);
          button.disabled = false;
        }
      });
      body.appendChild(row);
    }
    placePanel();
    showFollowed();
  }

  async function render() {
    panel.querySelector(".ds-film").textContent = filmName();
    if (episodes.length === 0) episodes = episodeLinks();
    const here = episodeOf(location.href);
    // The page the person is on comes first, always: an episode page shows that episode's qualities, and the run it
    // belongs to stays one press away behind the back arrow. A page with nothing to download falls back to the run.
    return renderQualities(here ? here.href : "");
  }

  // One line, in the language the card is written in. It used to carry an English translation under every
  // message, which left a Latin sentence sitting in the middle of an Arabic card.
  function setState(el, ar) {
    el.textContent = ar;
    placePanel();
  }

  // A press gets its answer at the moment the address is handed over, which is not the end of the story: the browser
  // may refuse it, or never start a download at all. The worker pushes the last words here, keyed by the hand-off it
  // answered with, so the card ends up saying what actually happened instead of what it hoped at the start.
  const cardForHandoff = new Map();
  if (typeof chrome !== "undefined" && chrome.runtime && chrome.runtime.onMessage) {
    chrome.runtime.onMessage.addListener((m) => {
      if (!m || m.type !== "downseed-state" || !m.message) return;
      const el = cardForHandoff.get(String(m.id));
      if (el) setState(el, m.message);
    });
  }

  // One line, behind a press, naming the step that failed. He reads Arabic; this is the part he can send back to us
  // verbatim instead of «مش بتنجح كل مرة».
  function showProblem(row, code) {
    let more = row.querySelector(".ds-more");
    if (!more) {
      more = document.createElement("button");
      more.type = "button";
      more.className = "ds-more";
      more.textContent = "إيه اللي حصل؟";
      const tech = document.createElement("small");
      tech.className = "ds-tech";
      tech.dir = "ltr";
      tech.hidden = true;
      more.addEventListener("click", () => { tech.hidden = !tech.hidden; placePanel(); });
      row.appendChild(more);
      row.appendChild(tech);
      more.dsTech = tech;
    }
    more.hidden = false;
    more.dsTech.textContent = String(code || "");
  }

  function mount() {
    if (mark.isConnected) return;
    place();
    if (!mark.isConnected) return;
    document.body.appendChild(panel);
    new MutationObserver(() => {
      if (!mark.isConnected) place();
    }).observe(document.body, { childList: true, subtree: true });
  }

  // --- The site's own gate ----------------------------------------------------------------------------------------
  // A quality's /l/ link lands on the site's download gate: two pages, each with its own «اضغط للتحميل» button, a
  // ten-second countdown, and then the page's own final link. The file only exists at the end of that, so the chain is
  // walked here with the page's own buttons and nothing else - no request is made, and the token in the final href is
  // never rebuilt. Two steps is the whole gate: a third page is not pressed, and the same final link is never pressed
  // twice, because the page it belongs to is the same page.

  function waitForFinal(ms) {
    return new Promise((resolve) => {
      const started = Date.now();
      const tick = () => {
        const b = document.querySelector("#btn");
        if (b) {
          const st = getComputedStyle(b);
          if (st.display !== "none" && st.visibility !== "hidden" && b.offsetParent !== null) { resolve(b); return; }
        }
        if (Date.now() - started > ms) { resolve(null); return; }
        setTimeout(tick, 250);
      };
      tick();
    });
  }

  // What is on the screen when the countdown did not produce a link. A row that says "timeout" and nothing else cannot
  // be acted on; this says which part of the page was where.
  function gateShape() {
    const out = [];
    const n = document.querySelector("#asCountdownNumber");
    out.push("count=" + (n ? String(n.textContent || "").trim() || "empty" : "none"));
    const s = document.querySelector("#start");
    out.push("start=" + (s ? (s.disabled ? "disabled" : "enabled") : "none"));
    const b = document.querySelector("#btn");
    out.push("btn=" + (b ? "present" : "none"));
    const t = (document.body ? document.body.innerText : "").replace(/\s+/g, " ").trim();
    out.push("text=" + t.slice(0, 140));
    return out.join(" ");
  }

  // The gate's own link is a file when its address names one. A step's link is the site's own page and is pressed; the
  // file's link is handed over instead, because a press on it is a navigation to the film, not a download of it.
  function fileAddress(href) {
    let u = null;
    try { u = new URL(href); } catch { return false; }
    return MEDIA.test(u.pathname);
  }

  async function runGate() {
    if (!/\/category\/dl\//.test(location.pathname)) return false;
    if (!(typeof chrome !== "undefined" && chrome.storage && chrome.storage.local)) return false;
    let m = null;
    try { const got = await chrome.storage.local.get(GATE); m = got && got[GATE]; } catch { return false; }
    if (!m) return false;
    if (!fresh(m, 300000)) { try { chrome.storage.local.remove(GATE); } catch { } return false; }
    const step = (Number(m.step) || 0) + 1;
    if (step > 2) { gateSay("gate=done steps=" + (Number(m.step) || 0)); return true; }
    // The gate draws its own button after the page settles, so it is waited for the same way the final link is - and
    // "not there yet" is only said after that wait, with the page described.
    let start = document.querySelector("#start");
    for (let i = 0; i < 40 && !start; i++) {
      await new Promise((r) => setTimeout(r, 250));
      start = document.querySelector("#start");
    }
    if (!start) { gateSay("gate step=" + step + " no-start " + gateShape()); return true; }
    gateSay("gate step=" + step + " start=pressed count=" + gateCount());
    start.click();
    const btn = await waitForFinal(25000);
    if (!btn) { gateSay("gate step=" + step + " btn=timeout " + gateShape()); return true; }
    const href = btn.href || "";
    if (href && href === String(m.last || "")) { gateSay("gate step=" + step + " btn=already-pressed href=" + href.slice(0, 160)); return true; }
    // The link the page itself offers, written down before it is pressed: what it points at is the site's answer, and it
    // is the thing a person could not see without waiting out the countdown.
    gateSay("gate step=" + step + " btn=ready href=" + href.slice(0, 160) + " count=" + gateCount());
    try { await chrome.storage.local.set({ "downseed:gate": { at: Date.now(), href: m.href || "", q: m.q || "", step: step, last: href, nonce: m.nonce || "" } }); } catch { }
    // The last link in the gate is the file itself, and pressing it is what plays the film in this tab instead of
    // saving it. So it is not pressed: the address the page gave is handed to the path that already saves files - the
    // same hand-off a press in the panel uses, which puts the referer on that one address and lets the browser's own
    // downloader take it. The address is the page's own, character for character; nothing here rebuilds or edits it.
    if (fileAddress(href)) {
      let reply = null;
      try {
        reply = await chrome.runtime.sendMessage({ type: "downseed-handoff", url: href, referer: location.href, name: m.q || "" });
      } catch (err) { reply = { ok: false, why: String((err && err.message) || err) }; }
      // What the hand-off answered is the trail's last line: a refusal is a refusal with its reason, not a retry and
      // not a silent press of the link it refused.
      gateSay("gate step=" + step + " btn=handoff href=" + href.slice(0, 160) + " reply=" + (reply && reply.ok ? "ok" : "no:" + String((reply && reply.why) || "no-reply")));
      return true;
    }
    gateSay("gate step=" + step + " btn=pressed href=" + href.slice(0, 160));
    btn.click();
    return true;
  }

  // What the gate did is written on the page and kept in the extension's own store. The page line is what a person
  // watching would see; the store is the trail, because two steps take twenty seconds and a harness that starts reading
  // late would otherwise see only the last one - which is exactly how a row showed "step=2" and nothing before it.
  function gateSay(v) {
    try { document.documentElement.dataset.downseed = v; } catch { }
    try {
      if (typeof chrome !== "undefined" && chrome.storage && chrome.storage.local) {
        chrome.storage.local.get("downseed:gatetrail").then((got) => {
          const t = (got && got["downseed:gatetrail"]) || [];
          t.push({ at: Date.now(), page: String(location.href).slice(0, 140), v: v });
          while (t.length > 24) { t.shift(); }
          chrome.storage.local.set({ "downseed:gatetrail": t });
        }).catch(() => { });
      }
    } catch { }
  }

  // The number the page is counting down, or none. Read at the moment of a press so the row says what the page showed
  // then, not what it showed a second later.
  function gateCount() {
    const n = document.querySelector("#asCountdownNumber");
    if (!n) return "none";
    const t = String(n.textContent || "").trim();
    return t || "empty";
  }

  function boot() {
    // A press that took us to the download page, or to a file host's page, is continued here - before anything of the
    // panel is drawn, because on those pages the panel is not the point.
    // Nothing at all on a page that is not the site's: the mark appears only where the page carries the site's own
    // download block or a download page behind it. Every other site on the web gets an untouched document.
    //
    // The block is not always there at the moment this runs - the site fills some of its sections in late, and a slow
    // machine makes that window longer - so the page is looked at again for as long as a person would wait, instead of
    // once at load and never again. That is the difference between a card that is sometimes missing and one that is not.
    // The site's gate is a step in the chain, not a page to decorate: it is walked before the panel, because the panel
    // has nothing to add there and the file does not exist until the gate is done.
    if (/\/category\/dl\//.test(location.pathname)) { try { runGate(); } catch { } return; }
    const ready = () => onDownloadPage() || downloadHref();
    // The mark comes first and always, exactly as before: a press that continues a chain is a second job, and it runs
    // only after the panel is up. Nothing about the chain may decide whether the mark appears.
    const after = () => {
      try { if (followPending()) return; } catch { }
      try {
        if (typeof chrome !== "undefined" && chrome.storage && chrome.storage.local) {
          chrome.storage.local.get("downseed:hop").then((got) => {
            const h = got && got["downseed:hop"];
            if (!fresh(h, 180000)) { if (h) chrome.storage.local.remove("downseed:hop"); return; }
            chrome.storage.local.remove("downseed:hop");
            if (!onDownloadPage()) note("وصلنا لصفحة سيرفر الملف. الضغطة عليها ليك - إحنا مش بنضغط في صفحة مش بتاعتنا.", location.href);
          }).catch(() => { });
        }
      } catch { }
    };
    if (ready()) { mount(); after(); return; }
    let tries = 0;
    const timer = setInterval(() => {
      tries += 1;
      if (ready()) { clearInterval(timer); mount(); after(); }
      else if (tries > 90) clearInterval(timer);
    }, 500);
  }

  if (document.readyState === "loading") document.addEventListener("DOMContentLoaded", boot);
  else boot();
})();
