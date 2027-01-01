// A file that calls a name it never defines dies on the first call, in the browser, on the user's machine - and the
// only symptom is that the extension's mark never appears. That happened once: a patch moved a block and took
// downloadHref() with it, five call sites stayed, and four builds shipped broken. This runs before the zip is built and
// fails the build instead, naming the symbol and the line.
//
// Deliberately small: a call is `name(` that is not preceded by a dot and is not a keyword. A name is defined if it is
// declared in the file, or if it is a known global (the browser, the extension APIs, the language). No parser, no
// dependencies, no cleverness.

import { readFileSync } from "node:fs";

const GLOBALS = new Set([
  // language
  "Array", "Object", "JSON", "Promise", "String", "Number", "Boolean", "Math", "Date", "RegExp", "Error", "TypeError",
  "Map", "Set", "WeakMap", "WeakSet", "Symbol", "BigInt", "Proxy", "Reflect", "Intl", "Infinity", "NaN", "parseInt",
  "parseFloat", "isNaN", "isFinite", "encodeURIComponent", "decodeURIComponent", "encodeURI", "decodeURI",
  "structuredClone", "queueMicrotask", "atob", "btoa", "eval",
  // browser
  "setTimeout", "clearTimeout", "setInterval", "clearInterval", "requestAnimationFrame", "cancelAnimationFrame",
  "fetch", "URL", "URLSearchParams", "Blob", "File", "FileReader", "FormData", "Headers", "Request", "Response",
  "DOMParser", "XMLSerializer", "MutationObserver", "IntersectionObserver", "ResizeObserver", "Event", "CustomEvent",
  "KeyboardEvent", "MouseEvent", "PointerEvent", "getComputedStyle", "matchMedia", "scrollTo", "scrollBy", "alert",
  "confirm", "prompt", "open", "close", "print", "postMessage", "addEventListener", "removeEventListener",
  "dispatchEvent", "requestIdleCallback", "createImageBitmap", "Image", "Audio", "TextEncoder", "TextDecoder",
  "AbortController", "crypto", "performance", "console", "localStorage", "sessionStorage", "indexedDB", "navigator",
  "location", "history", "document", "window", "self", "globalThis", "top", "parent", "frames",
  // extension
  "chrome", "browser",
  // language statements that look like calls
  "if", "for", "while", "switch", "catch", "function", "return", "typeof", "new", "delete", "void", "in", "of",
  "do", "else", "try", "finally", "throw", "case", "with", "yield", "await", "super", "import", "export",
]);

// Method-ish names that are called bare inside our own objects, and keywords used as functions.
const IGNORE = new Set(["constructor", "then", "catch", "finally", "async", "function", "await"]);

function stripStringsAndComments(src) {
  let out = "";
  let i = 0;
  while (i < src.length) {
    const c = src[i];
    const n = src[i + 1];
    // A slash is a regex when what comes before it cannot end an expression. Getting this wrong is worse than not
    // having the check: a regex read as a comment swallows the rest of the line, and the names on it look undefined.
    if (c === "/" && n !== "/" && n !== "*") {
      const before = out.replace(/\s+$/, "").slice(-1);
      const startsRegex = before === "" || "([{=,:;!&|?+-*%~^<>".includes(before) || /\breturn$/.test(out.replace(/\s+$/, ""));
      if (startsRegex) {
        i++;
        while (i < src.length) {
          if (src[i] === "\\") { i += 2; continue; }
          if (src[i] === "/") { i++; break; }
          if (src[i] === "\n") { break; }
          i++;
        }
        while (i < src.length && /[a-z]/i.test(src[i])) i++;
        out += " ";
        continue;
      }
    }
    if (c === "/" && n === "/") { while (i < src.length && src[i] !== "\n") i++; continue; }
    if (c === "/" && n === "*") { i += 2; while (i < src.length && !(src[i] === "*" && src[i + 1] === "/")) i++; i += 2; continue; }
    if (c === '"' || c === "'" || c === "`") {
      const q = c;
      i++;
      while (i < src.length) {
        if (src[i] === "\\") { i += 2; continue; }
        if (src[i] === q) { i++; break; }
        i++;
      }
      out += " ";
      continue;
    }
    out += c;
    i++;
  }
  return out;
}

function check(file) {
  const raw = readFileSync(file, "utf8");
  const src = stripStringsAndComments(raw);
  const lines = src.split("\n");
  const defined = new Set();
  const decl = /\b(?:function\s+([A-Za-z_$][\w$]*)|(?:const|let|var)\s+([A-Za-z_$][\w$]*)\s*=?\s*(?:function\b|\()?)/g;
  const simple = /\b(?:function\s+([A-Za-z_$][\w$]*)|(?:const|let|var)\s+([A-Za-z_$][\w$]*))/g;
  let m;
  while ((m = simple.exec(src))) { defined.add(m[1] || m[2]); }
  // function parameters and destructured names are definitions too
  const params = /\(([^()]*)\)\s*(?:=>|\{)/g;
  while ((m = params.exec(src))) {
    for (const part of m[1].split(",")) {
      const name = part.trim().replace(/=.*$/, "").replace(/^\.\.\./, "").trim();
      if (/^[A-Za-z_$][\w$]*$/.test(name)) defined.add(name);
    }
  }

  const missing = [];
  const call = /(^|[^.\w$])([A-Za-z_$][\w$]*)\s*\(/g;
  while ((m = call.exec(src))) {
    const name = m[2];
    if (!name || GLOBALS.has(name) || IGNORE.has(name) || defined.has(name)) continue;
    const at = src.slice(0, m.index + m[1].length).split("\n").length;
    if (!missing.some((x) => x.name === name)) missing.push({ name, line: at });
  }
  return missing;
}

let bad = 0;
for (const file of process.argv.slice(2)) {
  const missing = check(file);
  for (const m of missing) {
    console.error(`${file}:${m.line}: '${m.name}' is called but never defined in this file, and it is not a known global`);
    bad++;
  }
}
if (bad) {
  console.error(`symbol check failed: ${bad} undefined name(s). The zip is not built.`);
  process.exit(1);
}
console.log("symbol check: every called name is defined or a known global");
