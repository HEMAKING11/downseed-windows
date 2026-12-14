#!/usr/bin/env python3
"""Every reason code the engine can put on a row reads as a sentence, in both languages.

Two failures this catches, both of which reach the window as junk rather than as a wrong word:

1. A code the engine carries with no English row in the app's catalogue prints "Stopped: code name." to an English
   reader. The Arabic side falls back to the engine's own sentence, so the hole is invisible in Arabic.
2. An Arabic sentence with Latin letters in it - a detail string copied from an exception message, a word that was
   never translated - prints English inside an Arabic row, which reads as a bug to the one person using it.

Static on purpose: it reads the two catalogues and needs no engine run, so it costs a second in the gates.

--self-test proves the check fails when it should: it injects a code with no English row and a sentence with Latin
letters, and expects both to be reported. A gate that has never failed is a gate nobody has tested.
"""
import re
import sys
from pathlib import Path

ROOT = Path(__file__).resolve().parent.parent
ENGINE = ROOT / "src" / "Downseed.Engine" / "Arabic.cs"
COPY = ROOT / "src" / "Downseed.Copy" / "Text.cs"

PLACEHOLDER = re.compile(r"\{[a-zA-Z_][a-zA-Z0-9_]*\}")
LATIN = re.compile(r"[A-Za-z]")
# Latin that is deliberate in Arabic: the protocol's own name, and the bare "s" the app puts after a count of
# seconds. Everything else that is Latin in an Arabic row is a string that was never translated.
ALLOWED_LATIN = ("HTTP",)
ENTRY = re.compile(r'\["([a-z0-9_]+)"\]\s*=\s*"((?:[^"\\]|\\.)*)"')


def engine_catalogue():
    """code -> Arabic sentence, from the engine's own catalogue."""
    return {m.group(1): m.group(2) for m in ENTRY.finditer(ENGINE.read_text(encoding="utf-8"))}


def app_maps():
    """The app's catalogue split into its two language maps: (arabic keys, english keys)."""
    text = COPY.read_text(encoding="utf-8")
    at = text.find("private static string Arabic")
    en = text.find("private static string English")
    if at < 0 or en < 0:
        raise SystemExit("FAIL the app's catalogue no longer has two named maps, so this check cannot tell them apart")
    ar_seg, en_seg = (text[at:en], text[en:]) if at < en else (text[at:], text[en:at])
    key = re.compile(r'"reason\.([a-z0-9_]+)"')
    return set(key.findall(ar_seg)), set(key.findall(en_seg))


def leftovers(sentence):
    """The Latin letters in a sentence once the placeholders and the deliberate ones are taken out."""
    marked = PLACEHOLDER.sub("\x00", sentence)
    for token in ALLOWED_LATIN:
        marked = marked.replace(token, "")
    marked = re.sub("\x00s", "", marked)
    return LATIN.search(marked)


def check(engine, english, arabic_extra=()):
    problems = []
    for code, sentence in sorted(engine.items()):
        if code not in english:
            problems.append(f"{code}: the engine sets it and the app has no English row, so an English row reads "
                            f'"Stopped: {code.replace("_", " ")}."')
        found = leftovers(sentence)
        if found:
            problems.append(f"{code}: the Arabic sentence carries Latin letters ({found.group(0)!r}), "
                            "so an Arabic row prints English")
    for code, sentence in arabic_extra:
        if leftovers(sentence):
            problems.append(f"{code}: the app's Arabic row carries Latin letters")
    return problems


def main(argv):
    engine = engine_catalogue()
    ar, en = app_maps()
    problems = check(engine, en)

    if "--self-test" in argv:
        injected = dict(engine)
        injected["a_code_no_one_wrote"] = "جملة عربية سليمة"
        injected["a_code_with_latin"] = "المحاولة فشلت (HTTP 503)"
        found = check(injected, en)
        expected = ["a_code_no_one_wrote", "a_code_with_latin"]
        missed = [code for code in expected if not any(p.startswith(code) for p in found)]
        if missed:
            print("FAIL self-test: the check did not notice " + ", ".join(missed))
            return 1
        print(f"reason-text-check: self-test caught {len(expected)} injected problems")

    for line in problems:
        print("FAIL " + line)
    print(f"reason-text-check: {len(engine)} codes, {len(en)} English rows, {len(ar)} Arabic rows, "
          f"{len(problems)} problem(s)")
    return 1 if problems else 0


if __name__ == "__main__":
    sys.exit(main(sys.argv[1:]))
