// The site, read from the site itself.
//
// One fixed entry point (arabseed.com); everything else - the domain the site is on today, its search, its pages, its
// quality blocks, the file behind a quality - is discovered from what the site answers. Nothing here is pinned to a
// domain or to a path that a redesign could move.
//
// Nothing in this file downloads anything: resolve() stops at the address of the file. Handing that address to the
// browser's own downloader is the worker's job (background.js), and that is what keeps a download alive when this
// page is closed.

const SiteEntry = "https://arabseed.com/";
const SiteMedia = /\.(mp4|mkv|avi|webm|mov|m4v|ts|zip|rar|7z|mp3|m4a|flac|wav)(?:$|[?#])/i;

let siteBase = "";
let siteBaseAt = 0;

class SiteError extends Error {
  constructor(message, kind) {
    super(message);
    this.kind = kind || "site";
  }
}

// ---------------------------------------------------------------------------------------------------------------
// Small helpers.

function doc(html) { return new DOMParser().parseFromString(html, "text/html"); }
function abs(href, base) { try { return new URL(href, base).href; } catch { return ""; } }
function txt(el) { return el && el.textContent ? el.textContent.replace(/\s+/g, " ").trim() : ""; }
function hostOf(url) { try { return new URL(url).host.toLowerCase(); } catch { return ""; } }

// Arabic diacritics and tatweel break the site's own match ("الهَيْبَة" answers nothing where "الهيبة" answers a
// page), so a query is cleaned before it is sent.
function cleanQuery(q) {
  return String(q || "").replace(/[\u064B-\u0652\u0670\u06D6-\u06ED\u0640]/g, "").replace(/\s+/g, " ").trim();
}

function sizeOf(text) {
  const m = /([\d.,]+)\s*(TB|GB|MB|KB)/i.exec(text || "");
  return m ? (m[1] + " " + m[2].toUpperCase()) : "";
}

async function request(url, opts) {
  const o = Object.assign({ credentials: "include", redirect: "follow", cache: "no-store" }, opts || {});
  try {
    return await fetch(url, o);
  } catch (err) {
    throw new SiteError("الموقع مش راد (" + (err && err.message ? err.message : err) + ")", "network");
  }
}

async function page(url, opts) {
  const res = await request(url, opts);
  const body = await res.text();
  if (!res.ok) throw new SiteError("الموقع رد " + res.status, "status");
  return { url: res.url || url, html: body, doc: doc(body) };
}

// ---------------------------------------------------------------------------------------------------------------
// Where the site lives today. The entry point redirects to whatever domain it is on now; the redirect's own address
// is the answer, and it is checked to be the site before anything is built on it.

async function base(force) {
  if (siteBase && !force) return siteBase;
  let last = null;
  // Two tries with a clock: the entry point redirects through whatever the site answers today, and a slow first
  // answer must not leave the app saying "looking" forever.
  for (let attempt = 0; attempt < 2; attempt++) {
    try {
      const res = await request(SiteEntry, { signal: AbortSignal.timeout(25000) });
      const html = await res.text();
      const landed = res.url || SiteEntry;
      const looks = /myseed|arabseed|ماي سيد|عرب سيد/i.test(html.slice(0, 6000))
        || /item__contents|movie__block|downloads__links__list/i.test(html);
      if (!looks) throw new SiteError("الرد من " + landed + " مش صفحة الموقع", "shape");
      siteBase = new URL(landed).origin;
      siteBaseAt = Date.now();
      return siteBase;
    } catch (err) {
      last = err;
    }
  }
  throw last || new SiteError("الموقع مش راد", "network");
}

function knownBase() { return siteBase; }

// ---------------------------------------------------------------------------------------------------------------
// Cards: one component, used by search, by the listings and by the site's own feeds.

// A card's own label row («القسم», «الجودة») as the card prints it.
function labelValue(item, label) {
  for (const li of item.querySelectorAll(".mobile__info li")) {
    if (txt(li).startsWith(label)) return txt(li.querySelector("span"));
  }
  return "";
}

function cardsFrom(root, baseUrl) {
  const out = [];
  for (const item of root.querySelectorAll("div.item__contents")) {
    const a = item.querySelector("a.movie__block[href]");
    if (!a) continue;
    const href = abs(a.getAttribute("href"), baseUrl);
    if (!href) continue;
    const posterEl = item.querySelector(".post__image img");
    const episode = item.classList.contains("is__episode");
    const number = txt(item.querySelector(".__number span"));
    out.push({
      url: href,
      title: (a.getAttribute("title") || txt(item.querySelector("h3")) || "").trim(),
      poster: posterEl ? abs(posterEl.getAttribute("src") || posterEl.getAttribute("data-src") || "", baseUrl) : "",
      category: txt(item.querySelector(".post__category")) || labelValue(item, "القسم"),
      genre: txt(item.querySelector(".__genre")),
      quality: labelValue(item, "الجودة"),
      kind: episode ? "episode" : "movie",
      number,
    });
  }
  return out;
}

async function listing(path) {
  const b = await base();
  const p = await page(new URL(path, b).href);
  return { url: p.url, hits: cardsFrom(p.doc, p.url), heading: txt(p.doc.querySelector("h1")) };
}

async function search(word, type) {
  const b = await base();
  const url = new URL("/find/", b);
  url.searchParams.set("word", cleanQuery(word));
  if (type) url.searchParams.set("type", type);
  const p = await page(url.href);
  return { url: p.url, hits: cardsFrom(p.doc, p.url), heading: txt(p.doc.querySelector("h1")) };
}

// ---------------------------------------------------------------------------------------------------------------
// A title: its own page, then the download page the title page links to.

function downloadHref(root, baseUrl) {
  const direct = root.querySelector('a.download__btn[href], a.btton.download__btn[href]');
  if (direct) return abs(direct.getAttribute("href"), baseUrl);
  for (const a of root.querySelectorAll("a[href]")) {
    const href = abs(a.getAttribute("href"), baseUrl);
    if (href && /\/download\/?$/i.test(new URL(href).pathname)) return href;
  }
  return "";
}

// One quality block on the download page: its heading, the size the page states for it, and every server it offers.
// The size is the page's own words, so a quality list can be shown without resolving a single link.
function qualitiesFrom(root, baseUrl) {
  const out = [];
  for (const tab of root.querySelectorAll("div.tab__inner[data-quality]")) {
    const quality = (tab.getAttribute("data-quality") || "").trim();
    const meta = tab.querySelector(".as-download-quality-meta");
    const stated = meta ? sizeOf(txt(meta.querySelector("span"))) : "";
    const servers = [];
    for (const a of tab.querySelectorAll("ul.downloads__links__list a.download__item[href]")) {
      const wrapper = abs(a.getAttribute("href"), baseUrl);
      const target = decodeWrapper(wrapper);
      const host = hostOf(target);
      servers.push({
        label: txt(a.querySelector("h4")) || host || "سيرفر",
        wrapper,
        target,
        host,
        direct: /(^|\.)arabseed\./i.test(host),
        recommended: a.classList.contains("as-recommended-server"),
      });
    }
    if (quality || servers.length) {
      out.push({ quality, label: txt(tab.querySelector("h3")) || quality, size: stated, servers });
    }
  }
  return out;
}

async function title(url) {
  const p = await page(url);
  const name = txt(p.doc.querySelector("h1")) || txt(p.doc.querySelector("title")).split("|")[0].trim();
  const og = p.doc.querySelector('meta[property="og:image"]');
  const poster = og ? abs(og.getAttribute("content") || "", p.url) : "";
  const dl = downloadHref(p.doc, p.url);
  if (!dl) throw new SiteError("الصفحة دي مفيهاش زرار تحميل", "shape");
  const q = await page(dl);
  return { url: p.url, name, poster, downloadPage: q.url, qualities: qualitiesFrom(q.doc, q.url) };
}

// ---------------------------------------------------------------------------------------------------------------
// The wrapper the site puts in front of a server: /l/<base64url of the server's own address>.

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

function fileLink(root, baseUrl) {
  for (const a of root.querySelectorAll("a[href]")) {
    const href = abs(a.getAttribute("href"), baseUrl);
    if (!href) continue;
    let path = "";
    try { path = new URL(href).pathname; } catch { continue; }
    if (SiteMedia.test(path) && !/\/(view|file)\//i.test(path)) return href;
  }
  return "";
}

// ---------------------------------------------------------------------------------------------------------------
// The referer the file host demands, set for the one address being walked and for nothing else.

let ruleSeq = 7100;

async function refererRule(url, referer) {
  const id = ruleSeq++;
  await chrome.declarativeNetRequest.updateSessionRules({
    removeRuleIds: [id],
    addRules: [{
      id,
      priority: 1,
      action: { type: "modifyHeaders", requestHeaders: [{ header: "referer", operation: "set", value: referer }] },
      condition: { urlFilter: "|" + url + "|", resourceTypes: ["xmlhttprequest", "other", "main_frame", "sub_frame"] },
    }],
  });
  return id;
}

async function dropRule(id) {
  try { await chrome.declarativeNetRequest.updateSessionRules({ removeRuleIds: [id] }); } catch { /* gone already */ }
}

// One server's address to the file: the server's page, then whatever form it puts up, until a page hands over a file
// address. Bounded, and it says which step it stopped on rather than guessing.
async function resolve(wrapperHref, referer) {
  const target = decodeWrapper(wrapperHref);
  const host = hostOf(target);
  if (!host) throw new SiteError("لينك السيرفر مش مفهوم", "shape");
  if (!/(^|\.)arabseed\./i.test(host)) {
    throw new SiteError("السيرفر ده مش بتاع الموقع (" + host + ")، بيحتاج تفتحه بنفسك", "manual");
  }

  const rule = await refererRule(target, referer);
  try {
    let url = target;
    let root = null;
    for (let step = 0; step < 5; step++) {
      if (!root) {
        const p = await page(url);
        url = p.url;
        root = p.doc;
      }
      const file = fileLink(root, url);
      if (file) return { url: file, referer, steps: step + 1, via: url };

      const form = root.querySelector("form");
      if (!form) throw new SiteError("الصفحة اللي بعد السيرفر مفيهاش فورم", "shape");
      const body = new URLSearchParams();
      form.querySelectorAll("input[name]").forEach((input) => body.append(input.name, input.value));
      const action = abs(form.getAttribute("action") || "", url) || url;
      const res = await request(action, {
        method: "POST",
        body,
        headers: { "Content-Type": "application/x-www-form-urlencoded" },
      });
      const html = await res.text();
      if (!res.ok) throw new SiteError("السيرفر رد " + res.status, "status");
      url = res.url || action;
      root = doc(html);
    }
    throw new SiteError("السيرفر مش وصل للفايل في 5 خطوات", "shape");
  } finally {
    await dropRule(rule);
  }
}

// ---------------------------------------------------------------------------------------------------------------
// The handoff: the file's address with the referer the host wants, in the shape the worker reads.

function b64url(text) {
  const bytes = new TextEncoder().encode(text);
  let bin = "";
  bytes.forEach((b) => { bin += String.fromCharCode(b); });
  return btoa(bin).replace(/\+/g, "-").replace(/\//g, "_").replace(/=+$/, "");
}

function handoffUrl(fileUrl, referer, name) {
  const payload = b64url(JSON.stringify({ v: 1, r: referer, n: name || "" }));
  const u = new URL(fileUrl);
  u.searchParams.set("__downseed", payload);
  return u.href;
}

const Site = {
  base, knownBase, listing, search, title, resolve, handoffUrl, decodeWrapper, cleanQuery, SiteError,
};
