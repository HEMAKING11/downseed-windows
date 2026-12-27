document.getElementById("version").textContent = chrome.runtime.getManifest().version;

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
