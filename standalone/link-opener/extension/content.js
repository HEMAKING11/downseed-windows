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

  function downloadHref() {
    for (const a of document.querySelectorAll("a[href]")) {
      const href = a.getAttribute("href") || "";
      if (/\/download\/?$/.test(href)) return a.href;
    }
    return "";
  }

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

  // A fetch the page cannot make: the walk leaves the site's origin, and the worker is not bound by the page's CORS.
  async function workerFetch(url, opts) {
    if (typeof chrome === "undefined" || !chrome.runtime || !chrome.runtime.id) throw new Error("no-extension-context");
    const reply = await chrome.runtime.sendMessage(Object.assign({
      type: "downseed-fetch",
      url,
      referer: location.origin + "/",
    }, opts || {}));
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

  // A server's link to the file's own address: the server's page, then whatever form it puts up, until a page names
  // the file. The file host refuses the address without the site's referer, which the worker sets for the one address
  // being walked. Bounded, and every stop is a reason the panel can say out loud.
  async function resolveFile(serverHref) {
    const target = decodeWrapper(serverHref);
    const host = hostOf(target);
    if (!host) throw new Error("bad-link");
    if (!/(^|\.)arabseed\./i.test(host)) throw new Error("other-host");

    let page = await workerFetch(target);
    let doc = new DOMParser().parseFromString(page.text || "", "text/html");
    for (let step = 0; step < 5; step++) {
      const file = fileIn(doc, page.url || target);
      if (file) return file;
      const form = doc.querySelector("form");
      if (!form) throw new Error("no-form");
      const body = new URLSearchParams();
      form.querySelectorAll("input[name]").forEach((i) => body.append(i.name, i.value));
      let action = page.url || target;
      try { action = new URL(form.getAttribute("action") || "", action).href; } catch { /* the page itself */ }
      page = await workerFetch(action, { method: "POST", body: body.toString() });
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
    const anchor = document.querySelector(".as-download-quality-head") ||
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
        <p><b>التحميل</b> بيبدأ في المتصفح وهو بيقول للسيرفر إنه جاي من صفحة الموقع، وبيتحفظ في فولدر <b>Downseed</b> جوه التنزيلات.</p>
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
      body.innerHTML = `<p class="ds-note">مش لاقيين جودات على الصفحة دي.</p>`;
      placePanel();
      return;
    }
    body.innerHTML = "";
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
      button.addEventListener("click", async () => {
        // A quality whose servers are all somebody else's has nothing to resolve: the same press opens that server in
        // a tab, and the card says so before it happens.
        if (button.dataset.open) {
          if (typeof chrome !== "undefined" && chrome.runtime && chrome.runtime.id) {
            chrome.runtime.sendMessage({ type: "downseed-open", url: button.dataset.open }).catch(() => {});
          }
          return;
        }
        button.disabled = true;
        setState(state, "بندوّر على اللينك…");
        try {
          if (typeof chrome === "undefined" || !chrome.runtime || !chrome.runtime.id) throw new Error("no-extension-context");
          // The site marks its own server on the page, so that marking decides first. The old rule matched the host
          // against "arabseed." and nothing else, which is a domain pinned into a product that must not know one: the
          // day the files move to another host the card would have pressed a stranger's server instead.
          const site = q.servers.find((s) => s.recommended) ||
            q.servers.find((s) => /(^|\.)arabseed\./i.test(hostOf(decodeWrapper(s.href))));
          if (!site) {
            button.dataset.open = decodeWrapper(q.servers[0].href);
            button.innerHTML = "افتح";
            button.disabled = false;
            setState(state, "مفيش سيرفر مباشر للجودة دي. الزرار بيفتح السيرفر اللي شايلها.");
            return;
          }
          const server = site;
          const file = await resolveFile(server.href);
          const reply = await chrome.runtime.sendMessage({
            type: "downseed-handoff",
            url: file,
            referer: location.origin + "/",
            name: nameOf(file),
          });
          if (!reply || !reply.ok) throw new Error("handoff");
          watch(reply.id, row, state, button);
        } catch (err) {
          if (err && /no-extension-context|Extension context/.test(err.message || "")) {
            setState(state, "الصفحة دي اتفتحت قبل ما الإضافة تتركب. اعمل ريفريش وجرّب تاني.");
          } else if (err && err.message === "other-host") {
            setState(state, "السيرفر ده مش بتاع الموقع، فمش بنقدر نجيب منه لينك مباشر. جرّب «سيرفر ماي سيد المباشر».");
          } else if (err && err.message === "no-form") {
            setState(state, "صفحة السيرفر مش زي ما توقعنا - مفيش فورم نكمل بيه.");
          } else {
            setState(state, "مش عارفين نجيب اللينك من الصفحة. افتح صفحة التحميل وجرّب من هناك.");
          }
          button.disabled = false;
        }
      });
      body.appendChild(row);
    }
    placePanel();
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

  async function watch(id, row, state, button) {
    for (let i = 0; i < 240; i++) {
      await new Promise((r) => setTimeout(r, 400));
      const st = await chrome.runtime.sendMessage({ type: "downseed-state", id }).catch(() => null);
      if (!st || st.missing) return;
      if (st.phase === "downloading") {
        const got = st.received ? (st.received / (1024 * 1024)).toFixed(1) : "0";
        const total = st.bytes ? (st.bytes / (1024 * 1024)).toFixed(0) : "";
        // The percentage belongs in the progress line, never in the quality line: the quality line says what the
        // file is and how big it is, and appending progress to it turned "337.27 MB · 4 سيرفرات" into "4 · 2 ٪".
        const pct = st.bytes && st.received ? Math.min(100, (st.received / st.bytes) * 100) : 0;
        setState(state, "بيتحمّل… " + got + (total ? " من " + total : "") + " ميجا" + (pct ? " · " + pct.toFixed(0) + "٪" : ""));
        if (pct) {
          row.querySelector(".ds-bar").style.display = "block";
          row.querySelector(".ds-bar i").style.width = pct.toFixed(1) + "%";
        }
      } else if (st.phase === "saved") {
        setState(state, "اتحفظ في فولدر Downseed جوه التنزيلات.");
        state.classList.add("ds-ok");
        row.classList.add("ds-done");
        const bar = row.querySelector(".ds-bar");
        if (bar) { bar.style.display = "block"; bar.querySelector("i").style.width = "100%"; }
        return;
      } else if (st.phase === "refused" || st.phase === "failed") {
        if (st.reason === "page") setState(state, "السيرفر رد بصفحة مش ملف، فمفيش حاجة اتحفظت.");
        else if (st.reason === "status") setState(state, "السيرفر رفض اللينك (" + st.status + ").");
        else setState(state, "التحميل ما حصلش.");
        state.classList.add("ds-bad");
        button.disabled = false;
        return;
      }
    }
  }

  function boot() {
    // Nothing at all on a page that is not the site's: the mark appears only where the page carries the site's own
    // download block or a download page behind it. Every other site on the web gets an untouched document.
    if (!onDownloadPage() && !downloadHref()) return;
    place();
    if (!mark.isConnected) return;
    document.body.appendChild(panel);
    new MutationObserver(() => {
      if (!mark.isConnected) place();
    }).observe(document.body, { childList: true, subtree: true });
  }

  if (document.readyState === "loading") document.addEventListener("DOMContentLoaded", boot);
  else boot();
})();
