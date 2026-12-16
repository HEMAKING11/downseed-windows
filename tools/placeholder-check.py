#!/usr/bin/env python3
"""Every reason code that carries a value must carry it in the app's catalogue too.

The engine builds its own sentence for each reason, with the values that sentence needs. The window asks the
catalogue for the same code, and the catalogue wins - so a catalogue entry written without the placeholders prints a
sentence with the one actionable part missing: no_space that never says how much to free, folder codes that never say
which folder, size_mismatch that drops both numbers.

This gate compares the placeholder set of every code the engine's catalogue carries against the app's entry for that
code, in both languages. It is a static check on purpose: it does not need to drive the engine, so it runs in the
gates in a second and it fails the build the moment a code is added with a value the window cannot print.
"""
import re
import sys
from pathlib import Path

ROOT = Path(__file__).resolve().parent.parent
ENGINE = ROOT / "src" / "Downseed.Engine" / "Arabic.cs"
COPY = ROOT / "src" / "Downseed.Copy" / "Text.cs"

PLACEHOLDER = re.compile(r"\{([a-zA-Z_][a-zA-Z0-9_]*)\}")


def engine_codes():
    """code -> set of placeholders, from the engine's own catalogue."""
    text = ENGINE.read_text(encoding="utf-8")
    codes = {}
    for m in re.finditer(r'\["([a-z0-9_]+)"\]\s*=\s*("(?:[^"\\]|\\.)*")', text):
        codes[m.group(1)] = set(PLACEHOLDER.findall(m.group(2)))
    return codes


def app_codes():
    """code -> {language: set of placeholders}, from the app's catalogue, both maps."""
    text = COPY.read_text(encoding="utf-8")
    found = {}
    for m in re.finditer(r'"reason\.([a-z0-9_]+)"\s*=>\s*"((?:[^"\\]|\\.)*)"', text):
        code, sentence = m.group(1), m.group(2)
        language = "ar" if text.rfind('private static string Arabic', 0, m.start()) > text.rfind('private static string English', 0, m.start()) else "en"
        found.setdefault(code, {})[language] = set(PLACEHOLDER.findall(sentence))
    return found


# A catalogue reason entry is a template: `reason.network` carries `{countdown}`. Reading one through the plain
# indexer prints the token on the screen, which is exactly what the network window did: «مفيش نت. بنحاول تاني
# لوحدنا {countdown}» over the downloads list and then over Settings. A reason is read through Text.Reason, which
# takes the values, or it is not read.
RAW_REASON = re.compile(r'_text\[\s*SiteReason\.For\(')


LITERAL_REASON = re.compile(r'_text\[\s*"reason\.([a-z0-9_]+)"\s*\]')


def raw_reason_reads(with_values):
    """Any view file that reads a reason template without its values.

    Two ways in, one rule: `_text[SiteReason.For(...)]` hands out a key whose code may carry a value, and a literal
    `_text["reason.<code>"]` is only a problem when that code actually carries one. Both print the template or the key
    itself on the screen, which is what the network window did and what «reason.not_found» under the folder line did.
    """
    problems = []
    for path in sorted((ROOT / "src").rglob("*.cs")):
        for number, line in enumerate(path.read_text(encoding="utf-8").splitlines(), 1):
            if RAW_REASON.search(line):
                problems.append(f"{path.relative_to(ROOT)}:{number}: a reason template read through the indexer")
                continue
            for m in LITERAL_REASON.finditer(line):
                if with_values.get(m.group(1)):
                    problems.append(
                        f"{path.relative_to(ROOT)}:{number}: reason.{m.group(1)} carries "
                        f"{sorted(with_values[m.group(1)])} and is read without them")
    return problems


def main():
    engine = engine_codes()
    app = app_codes()
    problems = []
    checked = 0
    for code, want in sorted(engine.items()):
        if not want:
            continue          # a code with no value cannot lose one
        checked += 1
        entry = app.get(code)
        if not entry:
            problems.append(f"{code}: the engine prints {sorted(want)} and the app has no entry for it")
            continue
        for language, have in sorted(entry.items()):
            missing = want - have
            extra = have - want
            if missing:
                problems.append(f"{code} [{language}]: missing {sorted(missing)} (the engine supplies {sorted(want)})")
            if extra:
                problems.append(f"{code} [{language}]: has {sorted(extra)}, which the engine never supplies")
    for line in raw_reason_reads(engine):
        problems.append(line)
    for line in problems:
        print("FAIL " + line)
    print(f"placeholder-check: {checked} codes carry a value, {len(problems)} problem(s)")
    return 1 if problems else 0


if __name__ == "__main__":
    sys.exit(main())
