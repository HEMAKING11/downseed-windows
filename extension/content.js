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

  async function loadQualities() {
    if (onDownloadPage()) return readQualities(document);
    const href = downloadHref();
    if (!href) return [];
    const res = await fetch(href, { credentials: "same-origin", redirect: "follow" });
    if (!res.ok) return [];
    const doc = new DOMParser().parseFromString(await res.text(), "text/html");
    return readQualities(doc);
  }

  // The walk from a server's link to the file's own address, all of it on the site's own origin: the wrapper
  // redirects to an intermediate page, that page's own «تحميل» link is the second hop, and the third hop names the
  // file on the file host. Same-origin throughout, so the cookies the site set are already there.
  async function resolveFile(serverHref) {
    let res = await fetch(serverHref, { credentials: "same-origin", redirect: "follow" });
    let doc = new DOMParser().parseFromString(await res.text(), "text/html");

    const second = [...doc.querySelectorAll("a[href]")].map((a) => a.href).find((h) => h.includes("/category/dl/"));
    if (!second) throw new Error("no-second-hop");
    res = await fetch(second, { credentials: "same-origin", redirect: "follow" });
    doc = new DOMParser().parseFromString(await res.text(), "text/html");

    const file = [...doc.querySelectorAll("a[href]")].map((a) => a.href).find((h) => {
      try {
        const u = new URL(h);
        return u.host !== location.host && MEDIA.test(u.pathname);
      } catch { return false; }
    });
    if (!file) throw new Error("no-file-link");
    return file;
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
      <img src="${chrome.runtime.getURL("icons/icon32.png")}" alt="">
      <div class="ds-titles"><b class="ds-film"></b><small>التحميل المباشر · Downseed</small></div>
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

  function filmName() {
    const h1 = document.querySelector("h1");
    const og = document.querySelector('meta[property="og:title"]');
    const t = (og && og.getAttribute("content")) || (h1 && h1.textContent) || document.title || "";
    return t.replace(/\s+/g, " ").trim().slice(0, 90);
  }

  async function render() {
    const body = panel.querySelector(".ds-body");
    const film = panel.querySelector(".ds-film");
    film.textContent = filmName();
    body.innerHTML = `<p class="ds-note">بنجيب الجودات من الصفحة…</p>`;
    let qualities = [];
    try { qualities = await loadQualities(); } catch { qualities = []; }
    if (qualities.length === 0) {
      body.innerHTML = `<p class="ds-note">مش لاقيين جودات على الصفحة دي.<small>No qualities found on this page.</small></p>`;
      return;
    }
    body.innerHTML = "";
    for (const q of qualities) {
      const row = document.createElement("div");
      row.className = "ds-row";
      const first = body.children.length === 0;
      row.innerHTML = `
        <div class="ds-q"><b>${q.title}</b><span>${q.size || "الحجم مش مكتوب"}${q.count ? " · " + q.count : ""}</span></div>
        <button type="button" class="ds-go${first ? " ds-primary" : ""}">نزّل<svg viewBox="0 0 12 12" aria-hidden="true"><path d="M6 2v7M2.6 5.6 6 9l3.4-3.4" fill="none" stroke="currentColor" stroke-width="1.6" stroke-linecap="round" stroke-linejoin="round"/></svg></button>
        <div class="ds-bar"><i></i></div>
        <p class="ds-state"></p>`;
      const button = row.querySelector(".ds-go");
      const state = row.querySelector(".ds-state");
      button.addEventListener("click", async () => {
        button.disabled = true;
        setState(state, "بندوّر على اللينك…", "Resolving the link…");
        try {
          const server = q.servers.find((s) => s.recommended) || q.servers[0];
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
          if (err && err.message === "no-file-link") {
            setState(state, "اللينك ده مش بيوصّل لملف - جرّب سيرفر تاني من صفحة التحميل.", "That server did not lead to a file.");
          } else {
            setState(state, "مش عارفين نجيب اللينك من الصفحة. افتح صفحة التحميل وجرّب من هناك.", "Could not resolve the link from this page.");
          }
          button.disabled = false;
        }
      });
      body.appendChild(row);
    }
    placePanel();
  }

  function setState(el, ar, en) {
    el.innerHTML = `${ar}<small>${en}</small>`;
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
        setState(state, "بيتحمّل… " + got + (total ? " من " + total : "") + " ميجا", "Downloading in the browser.");
        if (st.bytes && st.received) {
          const pct = Math.min(100, (st.received / st.bytes) * 100);
          row.querySelector(".ds-bar").style.display = "block";
          row.querySelector(".ds-bar i").style.width = pct.toFixed(1) + "%";
          const meta = row.querySelector(".ds-q span");
          if (meta) meta.dataset.base = meta.dataset.base || meta.textContent;
          if (meta) meta.textContent = meta.dataset.base + " · " + pct.toFixed(0) + "٪";
        }
      } else if (st.phase === "saved") {
        setState(state, "اتحفظ في Downloads/Downseed", "Saved to Downloads/Downseed.");
        state.classList.add("ds-ok");
        row.classList.add("ds-done");
        const bar = row.querySelector(".ds-bar");
        if (bar) { bar.style.display = "block"; bar.querySelector("i").style.width = "100%"; }
        return;
      } else if (st.phase === "refused" || st.phase === "failed") {
        if (st.reason === "page") setState(state, "السيرفر رد بصفحة مش ملف، فمفيش حاجة اتحفظت.", "The host answered with a page, so nothing was saved.");
        else if (st.reason === "status") setState(state, "السيرفر رفض اللينك (" + st.status + ").", "The host refused the link.");
        else setState(state, "التحميل ما حصلش.", "The download did not start.");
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
