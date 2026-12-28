// The page the tab lands on. The worker does the work; this only shows where it got to, so closing the tab never
// cancels anything the browser is already doing.

const id = Number((location.hash || "#").slice(1)) || 0;

const el = {
  state: document.getElementById("state"),
  line: document.getElementById("line"),
  detail: document.getElementById("detail"),
  name: document.getElementById("name"),
  size: document.getElementById("size"),
  referer: document.getElementById("referer"),
  fill: document.getElementById("fill"),
  folder: document.getElementById("folder"),
  retry: document.getElementById("retry"),
  close: document.getElementById("close"),
  note: document.getElementById("note"),
  meta: document.getElementById("meta"),
};

const headlines = {
  starting: "بنجهّز اللينك…",
  checking: "بنتأكد من اللينك قبل ما ننزّل أي حاجة…",
  downloading: "بيتحمّل…",
  saved: "اتحفظ",
  refused: "مفيش حاجة اتحفظت",
  failed: "التحميل ما حصلش",
};

const reasons = {
  page: "السيرفر رد بصفحة مش ملف، فرفضنا ننزّلها. اللينك ده غالبًا محتاج تفتحه من الموقع نفسه.",
  status: (s) => (s === 403
    ? "السيرفر رفض اللينك (403) - الـ referer اللي اتبعت مش مقبول. جرّب تحمّل من التطبيق نفسه."
    : "السيرفر رد بكود " + s + "، فمفيش حاجة اتحفظت."),
  "no-answer": "السيرفر مردش على اللينك. يمكن اللينك انتهت صلاحيته - جرّب من التطبيق تاني.",
  "no-referer": "اللينك وصل من غير الـ referer، فمفيش حاجة اتحفظت. جرّب من التطبيق تاني - يمكن نسخة قديمة.",
  download: "المتصفح رفض يبدأ التحميل.",
  interrupted: "التحميل وقف قبل ما يخلص.",
  rule: "مش عارفين نضيف الـ referer للطلب.",
  unexpected: "حصل خطأ مش متوقع.",
};

function human(bytes) {
  if (!bytes || bytes <= 0) return "—";
  const units = ["B", "KB", "MB", "GB"];
  let n = bytes, i = 0;
  while (n >= 1024 && i < units.length - 1) { n /= 1024; i++; }
  return n.toFixed(n >= 100 || i === 0 ? 0 : 1) + " " + units[i];
}

let closedAfter = 0;
let timer = null;

function render(st) {
  if (!st || st.missing) {
    el.state.dataset.phase = "failed";
    el.line.textContent = "الصفحة دي محتاجة تتفتح من التطبيق.";
    el.detail.textContent = "افتح «تحميل خارجي» من Downseed تاني.";
    el.meta.hidden = true;
    return;
  }

  el.state.dataset.phase = st.phase;
  el.line.textContent = headlines[st.phase] || st.phase;

  if (st.phase === "refused" || st.phase === "failed") {
    const r = reasons[st.reason];
    el.detail.textContent = typeof r === "function" ? r(st.status) : (r || st.message || "");
    el.retry.hidden = false;
  } else {
    el.detail.textContent = st.phase === "downloading" && st.received
      ? human(st.received) + " من " + human(st.bytes)
      : "";
  }

  el.name.textContent = st.name || "—";
  el.size.textContent = st.bytes ? human(st.bytes) : "—";
  el.referer.textContent = st.referer || "—";

  if (st.phase === "downloading" && st.bytes > 0 && st.received > 0) {
    el.fill.style.width = Math.min(100, (st.received / st.bytes) * 100).toFixed(1) + "%";
  } else if (st.phase === "saved") {
    el.fill.style.width = "100%";
  }

  if (st.phase === "saved") {
    el.folder.hidden = false;
    el.note.textContent = "التحميل بيكمّل في المتصفح حتى لو قفلت التاب.";
    if (!closedAfter) {
      closedAfter = 6;
      tick();
    }
  } else {
    el.note.textContent = st.phase === "checking" || st.phase === "starting"
      ? "مفيش أي حاجة بتتحفظ قبل ما نتأكد إن الرد ملف."
      : "";
  }
}

function tick() {
  if (closedAfter <= 0) return;
  el.note.textContent = "التاب هيتقفل لوحده بعد " + closedAfter + " ثانية. التحميل بيكمّل عادي.";
  closedAfter--;
  timer = setTimeout(tick, 1000);
  if (closedAfter === 0) closeTab();
}

async function closeTab() {
  if (timer) clearTimeout(timer);
  const me = await chrome.tabs.getCurrent();
  if (me && me.id) chrome.tabs.remove(me.id);
  else window.close();
}

async function poll() {
  let st = null;
  try {
    st = await chrome.runtime.sendMessage({ type: "downseed-state", id });
  } catch {
    st = null;
  }
  render(st);
  const done = st && (st.phase === "saved" || st.phase === "refused" || st.phase === "failed" || st.missing);
  if (!done) setTimeout(poll, 350);
}

el.close.addEventListener("click", closeTab);

el.folder.addEventListener("click", async () => {
  const st = await chrome.runtime.sendMessage({ type: "downseed-state", id }).catch(() => null);
  if (st && st.downloadId) chrome.downloads.show(st.downloadId);
});

el.retry.addEventListener("click", async () => {
  el.retry.hidden = true;
  el.detail.textContent = "";
  closedAfter = 0;
  await chrome.runtime.sendMessage({ type: "downseed-retry", id }).catch(() => {});
  poll();
});

poll();
