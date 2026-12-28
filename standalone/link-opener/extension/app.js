// The app page: search the site, browse it, open a title, pick a quality, and let the browser do the downloading.

const view = document.getElementById("view");
const statusEl = document.getElementById("status");
const domainEl = document.getElementById("domain");
const tray = document.getElementById("tray");
const downloadsEl = document.getElementById("downloads");
const findForm = document.getElementById("find");
const qInput = document.getElementById("q");
const typesEl = document.getElementById("types");

let searchType = "";
let watching = false;

function say(message, bad) {
  if (!message) {
    statusEl.hidden = true;
    statusEl.textContent = "";
    return;
  }
  statusEl.hidden = false;
  statusEl.classList.toggle("bad", !!bad);
  statusEl.textContent = message;
}

function node(tag, cls, text) {
  const n = document.createElement(tag);
  if (cls) n.className = cls;
  if (text !== undefined && text !== null) n.textContent = text;
  return n;
}

// ---------------------------------------------------------------------------------------------------------------
// Cards.

function cardView(hit) {
  const card = node("div", "card");
  card.tabIndex = 0;
  const poster = node("div", "poster");
  if (hit.poster) {
    const img = document.createElement("img");
    img.src = hit.poster;
    img.alt = "";
    img.loading = "lazy";
    img.referrerPolicy = "no-referrer";
    poster.appendChild(img);
  }
  if (hit.kind === "episode" && hit.number) poster.appendChild(node("span", "badge", "حلقة " + hit.number));
  const h = node("h3", "", hit.title || "بدون اسم");
  const meta = node("p", "meta", [hit.category, hit.quality].filter(Boolean).join(" · "));
  card.append(poster, h, meta);
  const open = () => openTitle(hit);
  card.addEventListener("click", open);
  card.addEventListener("keydown", (e) => { if (e.key === "Enter") open(); });
  return card;
}

function gridOf(hits) {
  const grid = node("div", "grid");
  hits.forEach((hit) => grid.appendChild(cardView(hit)));
  return grid;
}

function section(title, hits, note) {
  const wrap = document.createDocumentFragment();
  const head = node("div", "row-head");
  head.appendChild(node("h2", "", title));
  head.appendChild(node("span", "count", note || (hits.length + " نتيجة")));
  wrap.append(head);
  if (!hits.length) wrap.appendChild(node("p", "empty", "مفيش حاجة هنا."));
  else wrap.appendChild(gridOf(hits));
  return wrap;
}

// ---------------------------------------------------------------------------------------------------------------
// Views.

// The rows are the site's own sections, read from the paths its front page links to. One row that fails is skipped
// and said out loud; it never takes the page down with it.
const HOME_ROWS = [
  ["أضيف حديثًا", "/recently/"],
  ["الأفلام", "/movies/"],
  ["مسلسلات", "/category/arabic-series/"],
];

async function showHome() {
  view.textContent = "";
  view.appendChild(node("p", "empty", "بنجيب أحدث اللي على الموقع…"));
  let shown = 0;
  for (const [label, path] of HOME_ROWS) {
    try {
      const row = await Site.listing(path);
      if (shown === 0) view.textContent = "";
      view.appendChild(section(label, row.hits.slice(0, 24)));
      shown += 1;
    } catch (err) {
      if (shown === 0) view.textContent = "";
      say(label + ": " + (err.message || "مش راد"), true);
    }
  }
  if (!shown) view.appendChild(node("p", "empty", "الموقع مش راد دلوقتي."));
}

async function doSearch(word) {
  const w = String(word || "").trim();
  if (!w) return showHome();
  view.textContent = "";
  view.appendChild(node("p", "empty", "بندوّر على «" + w + "»…"));
  try {
    const r = await Site.search(w, searchType);
    view.textContent = "";
    view.appendChild(section("نتايج «" + w + "»", r.hits, r.hits.length + " نتيجة"));
    if (!r.hits.length) say("الموقع رد ومفيش نتايج مطابقة.");
  } catch (err) {
    view.textContent = "";
    view.appendChild(node("p", "empty", err.message || "البحث مش راد"));
    say(err.message, true);
  }
}

function serverRow(quality, server, referer) {
  const row = node("div", "server");
  row.appendChild(node("span", "name", server.label));
  if (server.direct) row.appendChild(node("span", "tag direct", "مباشر"));

  const button = node("button", "", server.direct ? "نزّل" : "افتحه");
  button.addEventListener("click", async () => {
    if (!server.direct) {
      await chrome.tabs.create({ url: server.wrapper, active: true });
      say("السيرفر ده مش بتاع الموقع، فتحناه في تاب عشان تكمّل بنفسك.");
      return;
    }
    button.disabled = true;
    const original = button.textContent;
    button.textContent = "بنجهّز…";
    say("بنجيب لينك " + (quality.label || quality.quality) + " من " + server.label + "…");
    try {
      const got = await Site.resolve(server.wrapper, referer);
      const name = decodeURIComponent((new URL(got.url).pathname.split("/").pop() || "").replace(/\+/g, " "));
      await chrome.tabs.create({ url: Site.handoffUrl(got.url, got.referer, name), active: false });
      say("المتصفح بدأ تحميل " + name + " (" + (quality.size || "الحجم مش معروف") + "). التحميل بيكمل لو قفلت الصفحة دي.");
      setTimeout(refreshDownloads, 1200);
    } catch (err) {
      say(err.message || "مش عارف أوصل للينك", true);
    } finally {
      button.disabled = false;
      button.textContent = original;
    }
  });
  row.appendChild(button);
  return row;
}

async function openTitle(hit) {
  view.textContent = "";
  view.appendChild(node("p", "empty", "بنفتح " + (hit.title || "الصفحة") + "…"));
  try {
    const t = await Site.title(hit.url);
    const referer = Site.knownBase() + "/";
    view.textContent = "";

    const back = node("button", "back", "→ رجوع");
    back.addEventListener("click", () => (qInput.value.trim() ? doSearch(qInput.value) : showHome()));
    view.appendChild(back);

    const wrap = node("div", "title-view");
    const poster = node("div", "poster");
    if (t.poster) {
      const img = document.createElement("img");
      img.src = t.poster;
      img.alt = "";
      img.referrerPolicy = "no-referrer";
      poster.appendChild(img);
    }
    const info = node("div", "info");
    info.appendChild(node("h2", "", t.name || hit.title));
    info.appendChild(node("p", "path", "صفحة التحميل: " + t.downloadPage));

    if (!t.qualities.length) {
      info.appendChild(node("p", "empty", "الصفحة مفيهاش جودات ظاهرة."));
    }
    t.qualities.forEach((q) => {
      const box = node("div", "q");
      const head = node("div", "qhead");
      head.appendChild(node("span", "qname", q.label || q.quality));
      head.appendChild(node("span", "qsize", q.size || "الحجم مش مذكور"));
      box.appendChild(head);
      const servers = node("div", "servers");
      if (!q.servers.length) servers.appendChild(node("p", "empty", "مفيش سيرفرات في الجودة دي."));
      q.servers.forEach((s) => servers.appendChild(serverRow(q, s, referer)));
      box.appendChild(servers);
      info.appendChild(box);
    });

    wrap.append(poster, info);
    view.appendChild(wrap);
    say("");
  } catch (err) {
    view.textContent = "";
    const back = node("button", "back", "→ رجوع");
    back.addEventListener("click", showHome);
    view.append(back, node("p", "empty", err.message || "مش عارف أفتح الصفحة"));
    say(err.message, true);
  }
}

// ---------------------------------------------------------------------------------------------------------------
// The browser's own downloads. The file is the browser's; this list only reads it.

function fmtBytes(n) {
  if (!n) return "0 MB";
  const mb = n / (1024 * 1024);
  return mb >= 1024 ? (mb / 1024).toFixed(2) + " GB" : mb.toFixed(1) + " MB";
}

async function refreshDownloads() {
  let items = [];
  try {
    items = await chrome.downloads.search({ limit: 40, orderBy: ["-startTime"] });
  } catch { return; }
  const ours = items.filter((d) => /(^|[\\/])Downseed[\\/]/i.test(d.filename || "") || /__downseed|myseed|arabseed/i.test(d.url || ""));
  if (!ours.length) { tray.hidden = true; return; }
  tray.hidden = false;
  downloadsEl.textContent = "";
  ours.slice(0, 6).forEach((d) => {
    const row = node("div", "dl");
    const name = (d.filename || "").split(/[\\/]/).pop() || d.url;
    row.appendChild(node("span", "name", name));
    const pct = d.totalBytes ? Math.min(100, Math.round((d.bytesReceived / d.totalBytes) * 100)) : 0;
    const label = d.state === "complete" ? "خلص" : d.state === "interrupted" ? "اتوقف" : pct + "% من " + fmtBytes(d.totalBytes);
    row.appendChild(node("span", "num", label));
    const bar = node("div", "bar2");
    const fill = document.createElement("i");
    fill.style.width = (d.state === "complete" ? 100 : pct) + "%";
    bar.appendChild(fill);
    row.appendChild(bar);
    downloadsEl.appendChild(row);
  });
}

function watchDownloads() {
  if (watching) return;
  watching = true;
  refreshDownloads();
  try {
    chrome.downloads.onCreated.addListener(() => refreshDownloads());
    chrome.downloads.onChanged.addListener(() => refreshDownloads());
  } catch { /* no downloads permission: the tray simply stays empty */ }
  setInterval(refreshDownloads, 4000);
}

// ---------------------------------------------------------------------------------------------------------------
// Wiring.

findForm.addEventListener("submit", (e) => {
  e.preventDefault();
  doSearch(qInput.value);
});

typesEl.addEventListener("click", (e) => {
  const b = e.target.closest("button[data-type]");
  if (!b) return;
  typesEl.querySelectorAll("button").forEach((x) => x.classList.toggle("on", x === b));
  searchType = b.getAttribute("data-type") || "";
  if (qInput.value.trim()) doSearch(qInput.value);
});

(async function boot() {
  try {
    const b = await Site.base();
    domainEl.textContent = new URL(b).host;
  } catch (err) {
    domainEl.textContent = "الموقع مش راد";
    say(err.message || "الموقع مش راد", true);
  }
  const q = new URLSearchParams(location.search).get("q");
  if (q) {
    qInput.value = q;
    doSearch(q);
  } else {
    showHome();
  }
  watchDownloads();
})();
