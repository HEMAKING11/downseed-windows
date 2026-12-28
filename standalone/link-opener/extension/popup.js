document.getElementById("version").textContent = chrome.runtime.getManifest().version;

const APP = chrome.runtime.getURL("app.html");

chrome.storage.local.get("lastProblem").then((v) => {
  const p = v && v.lastProblem;
  if (!p) return;
  const el = document.getElementById("lastProblem");
  el.hidden = false;
  el.textContent = "آخر مشكلة: " + p.message;
});

document.getElementById("open").addEventListener("click", () => {
  chrome.tabs.create({ url: APP });
  window.close();
});

document.getElementById("quick").addEventListener("submit", (e) => {
  e.preventDefault();
  const q = document.getElementById("q").value.trim();
  chrome.tabs.create({ url: q ? APP + "?q=" + encodeURIComponent(q) : APP });
  window.close();
});

document.getElementById("help").addEventListener("click", () => {
  chrome.tabs.create({ url: chrome.runtime.getURL("help.html") });
});
