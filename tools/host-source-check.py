#!/usr/bin/env python3
"""Refuses a print that can carry a host name, before it is ever printed.

The artifact gate (log-host-check.py) reads what a run produced, so it can only refuse a leak after the app has
printed one - and on 2026-12-18 it refused a leak that was already public. This reads the source instead: in every
call that writes to the log, the argument is stripped of its literals and whatever is left is checked for a value
that can name a place - a url, a page url, an endpoint, a host, a link. A value that goes through
WireTrace.HostMark passes; a length or a count of one is not a value.

Two shapes are why this exists, both from the run of 2026-12-18: a full url printed with its path
("poster: frame=missing url=https://...") and a host folded into a sentence the engine composed
("starting on myseed.tv"), where the field that was redacted ("host=") never reached the text.
"""
import re
import sys
from pathlib import Path

ROOT = Path(__file__).resolve().parent.parent / "src"
PRINT = re.compile(r"Diag\.Log\(|\bDiag\(|Console\.Write|Console\.Error|Trace\.Write|Debug\.Write")
# A value that can name a place: an identifier that carries the word, or a member of one that does -
# `season.Url`, `link.DirectUrl`, `episodeUrl`. A member named Quality or State on a link is not an address.
WORD = r"(?:[Uu]rl|[Uu]RL|[Ee]ndpoint|[Hh]ost|[Aa]ddress|[Ss]erver)"
VALUE = re.compile(r"(?:(?<![\w.])(\w*" + WORD + r"\w*)|(?<=\.)(\w*" + WORD + r"\w*))\b")
# The window is the application's own host, not a site.
SAFE_NAME = {"Host", "HostOf", "HostMark", "HostFamily", "AddressBar", "_hosts", "BytesFromServer"}
# A call that turns an address into something that cannot be one: PageTag hashes a page url to eight hex digits.
# PageTag hashes an address to eight hex digits; Cap counts host slots; SafeHost is the shell's one mark.
# PathShape turns an address into a word about its shape (film-page, download-page), which is what the harness prints
# instead of a path; PageTag hashes one to eight hex digits; Cap counts host slots; SafeHost is the shell's one mark.
SAFE_CALL = {"PageTag", "Cap", "HostMark", "SafeHost", "PathShape"}
# Of those, the ones that must themselves end at WireTrace.HostMark or the allowance is a hole.
MUST_MARK = {"SafeHost"}
SAFE_TAIL = re.compile(r"^\s*\.\s*(Length|Count)\b")
# `server.Port` is a number about the server, not the server's name.
MEMBER = re.compile(r"^\s*\??\.\s*([A-Za-z_]\w*)")
MARK = "HostMark"

def strip_literals(text):
    """The argument with every string literal replaced by a space, and interpolations kept."""
    out, i, n = [], 0, len(text)
    while i < n:
        c = text[i]
        if c == '"':
            i += 1
            while i < n:
                if text[i] == "\\":
                    i += 2
                    continue
                if text[i] == '"':
                    i += 1
                    break
                if text[i] == "{" and i + 1 < n and text[i + 1] == "{":
                    i += 2
                    continue
                if text[i] == "{":
                    depth, j = 1, i + 1
                    while j < n and depth:
                        if text[j] == "{":
                            depth += 1
                        elif text[j] == "}":
                            depth -= 1
                        j += 1
                    out.append(" " + text[i + 1:j - 1] + " ")
                    i = j
                    continue
                i += 1
            out.append(" ")
            continue
        if c == "'":
            i += 1
            while i < n:
                if text[i] == "\\":
                    i += 2
                    continue
                if text[i] == "'":
                    i += 1
                    break
                i += 1
            out.append(" ")
            continue
        out.append(c)
        i += 1
    return "".join(out)

def inside_call(text, pos, names):
    """True when `pos` sits inside an argument list of one of `names`."""
    for name in names:
        start = text.rfind(name + "(", 0, pos)
        if start < 0:
            continue
        depth, i, closed_at = 0, start + len(name), None
        while i < len(text):
            if text[i] == "(":
                depth += 1
            elif text[i] == ")":
                depth -= 1
                if depth == 0:
                    closed_at = i
                    break
            i += 1
        # The call closes after the value, so the value is one of its arguments.
        if closed_at is None or closed_at > pos:
            return True
    return False

def strip_comments(text):
    out, i, n = [], 0, len(text)
    while i < n:
        if text.startswith("//", i):
            while i < n and text[i] != "\n":
                i += 1
            continue
        out.append(text[i])
        i += 1
    return "".join(out)

def statement_at(lines, n):
    """The whole statement a print starts on, so a value on the next line is judged with it."""
    text, depth, i = "", 0, n - 1
    while i < len(lines):
        line = lines[i]
        text += line + " "
        depth += line.count("(") - line.count(")")
        i += 1
        if depth <= 0 or i >= n + 6:
            break
    return text

def helper_is_marked(roots):
    """A safe call that is a local helper must itself end at WireTrace.HostMark, or the allowance is a hole."""
    problems = []
    for root in roots:
        files = [root] if root.is_file() else sorted(root.rglob("*.cs"))
        for f in files:
            if "/obj/" in str(f) or "/bin/" in str(f):
                continue
            try:
                text = f.read_text(encoding="utf-8")
            except UnicodeDecodeError:
                continue
            for name in MUST_MARK:
                at = text.find("string " + name + "(")
                if at < 0:
                    continue
                body = text[at:at + 600]
                if MARK not in body:
                    problems.append(f"{f}: `{name}` is treated as a mark but does not call WireTrace.HostMark")
    return problems

def main(argv):
    roots = [Path(a) for a in argv[1:]] or [ROOT]
    bad = []
    for root in roots:
        files = [root] if root.is_file() else sorted(root.rglob("*.cs"))
        for f in files:
            if "/obj/" in str(f) or "/bin/" in str(f):
                continue
            try:
                lines = f.read_text(encoding="utf-8").splitlines()
            except UnicodeDecodeError:
                continue
            for n, line in enumerate(lines, 1):
                s = line.strip()
                if s.startswith("//") or s.startswith("///"):
                    continue
                if not PRINT.search(line):
                    continue
                whole = statement_at(lines, n)
                # Judge the print call, not the line it sits on: a `try { await LinksOf(next.Url); } catch ... Diag.Log(...)`
                # hands the method an address and prints only the exception's type.
                m = PRINT.search(whole)
                if m:
                    whole = whole[m.start():]
                if MARK in whole:
                    continue
                whole = strip_comments(whole)
                bare = strip_literals(whole)
                for m in VALUE.finditer(bare):
                    name = m.group(1) or m.group(2) or ""
                    if name in SAFE_NAME:
                        continue
                    # The identifier is the safe call itself: `SafeHost(url)` is the mark, not the value.
                    if name in SAFE_CALL and bare[m.end():].lstrip().startswith("("):
                        continue
                    if inside_call(bare, m.start(), SAFE_CALL):
                        continue
                    member = MEMBER.match(bare[m.end():])
                    if member and not re.search(WORD, member.group(1)):
                        continue
                    # A length or a count of an address is not the address.
                    if SAFE_TAIL.match(bare[m.end():]):
                        continue
                    bad.append(f"{f}:{n}: {name}  <- {s[:120]}")
                    break
    bad = helper_is_marked(roots) + bad
    if bad:
        print(f"host-source: {len(bad)} print(s) can carry an address:")
        for b in bad:
            print("  " + b)
        return 1
    print("host-source: no print can carry an address without WireTrace.HostMark")
    return 0

if __name__ == "__main__":
    sys.exit(main(sys.argv))
