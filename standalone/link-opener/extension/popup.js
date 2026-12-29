document.getElementById("version").textContent = chrome.runtime.getManifest().version;

// The card lives on the site's own pages, so the popup has nothing to open: it says where the card is and shows the
// last thing that went wrong, if anything did.
chrome.storage.local.get("lastProblem").then((v) => {
  const p = v && v.lastProblem;
  if (!p) return;
  const el = document.getElementById("lastProblem");
  el.hidden = false;
  el.textContent = "آخر مشكلة: " + p.message;
});

document.getElementById("help").addEventListener("click", () => {
  chrome.tabs.create({ url: chrome.runtime.getURL("help.html") });
});
