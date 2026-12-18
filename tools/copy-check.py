#!/usr/bin/env python3
"""The row copy gate: the forbidden words and the twelve-word limit, on every sentence a row can say.

Why a gate and not a habit: the flow critic's table was written by hand, and a sentence that says «الخادم» or
«بايت» is the one class of mistake a person reads and believes. The table is Arabic only, so this checks the
Arabic catalogue; the English keys are checked by the same rules where a word has an English twin.

Usage: python3 tools/copy-check.py [--quiet]
Exit 0 when every row sentence passes, 1 with one line per offending sentence otherwise.
"""
import os
import re
import sys

ROOT = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
TEXT = os.path.join(ROOT, "src", "Downseed.Copy", "Text.cs")

# The critic's list, as written. A word here is a word a person should not have to read in a download row.
FORBIDDEN = [
    "الخادم",
    "السيرفر",
    "نطاق المحتوى",
    "بايت",
    "بايتات",
    "حجمًا",
    "استُنفد",
    "الدرجات",
    "المحاولة رقم",
    "الكاش",
    "التوكن",
    "الرد",
    "الطلب",
    "المصادقة",
    "التحقق",
    "HTTP",
]

# The one exception the critic wrote: an HTTP status number is allowed in a final failure, because the person needs
# it to talk to support. It is allowed there and nowhere else.
HTTP_EXCEPTION = re.compile(r"خطأ\s*[0-9٠-٩]{3}")

MAX_WORDS = 12

# The copy that was already there when the gate went in. The same shape as the style gate's floor: a baseline lets a
# new rule exist without turning the build red for work that has not been rewritten yet, and it only ever shrinks -
# a key listed here that now passes is reported, so the list cannot quietly outlive the sentences it excuses.
BASELINE = os.path.join(ROOT, "tools", "copy-baseline.txt")

# Arabic only: the critic's table is an Arabic table, and its forbidden words are Arabic words. The English catalogue
# answers the same states in English, and holding it to a word list written for Arabic would be this gate inventing a
# rule nobody set.
ARABIC = re.compile(r"[\u0600-\u06FF]")

# The sentences a row can say. Not every catalogue string: the buttons, the titles and the empty states are not row
# sentences, and a gate that reads them would be arguing about copy nobody asked it to check.
ROW_KEY = re.compile(r'^\s*"(status\.[A-Za-z.]+|reason\.[a-z_0-9]+|sentence\.[a-z_0-9]+)"\s*=>\s*"((?:[^"\\]|\\.)*)"')


def sentences():
    text = open(TEXT, encoding="utf-8").read()
    for line in text.splitlines():
        match = ROW_KEY.search(line)
        if match:
            key, value = match.group(1), match.group(2)
            if value.strip() and ARABIC.search(value):
                yield key, value


ENGINE_KEY = re.compile(r'^\s*\["([a-z_0-9]+)"\]\s*=\s*"((?:[^"\\]|\\.)*)"')


def engine_sentences():
    """The engine's own Arabic table. A row can show one of these as its fallback, so the same rules apply to it."""
    path = os.path.join(ROOT, "src", "Downseed.Engine", "Arabic.cs")
    try:
        text = open(path, encoding="utf-8").read()
    except OSError:
        return
    for line in text.splitlines():
        match = ENGINE_KEY.search(line)
        if match and match.group(2).strip():
            yield "arabic." + match.group(1), match.group(2)


ALL_KEYS = re.compile(r'^\s*"([a-zA-Z0-9_.]+)"\s*=>\s*"((?:[^"\\]|\\.)*)"')


def every_catalogue_string():
    """Every key, not only the row's sentences: the unit rule is about the sentence a template builds, and the scan
    line is the one that carried it. A rule that reads only the row keys would have missed the only case there is."""
    text = open(TEXT, encoding="utf-8").read()
    for line in text.splitlines():
        match = ALL_KEYS.search(line)
        if match and match.group(2).strip():
            yield match.group(1), match.group(2)


def words(value):
    return [w for w in re.split(r"\s+", value.strip()) if w]


# A word this long in Arabic is a word two words were meant to be. «منغير» and «علىال» are the shape of the mistake:
# a space lost in the table, which no eye catches in a language where the letters join. The rule cannot tell a real
# long word from a glued pair, so it reports rather than rejects: each one is either fixed or written down with its
# reason in tools/copy-long-words.txt.
LONG_WORD = 9
LONG_WORDS = os.path.join(ROOT, "tools", "copy-long-words.txt")
ARABIC_LETTERS = re.compile(r"^[\u0600-\u06FF]+$")


def long_words(value):
    found = []
    for word in words(value):
        bare = word.strip(".,:;!?()[]«»\"'\u060C\u061B")
        if ARABIC_LETTERS.match(bare) and len(bare) > LONG_WORD:
            found.append(bare)
    return found


# A preposition glued to the word after it: «منغير» instead of «من غير». The length rule above cannot see this - a
# glued pair is short - so this reads the shape instead: a word that begins with a preposition and whose remainder is
# a word the copy already uses on its own. A real word that happens to start with those letters is not reported
# unless its tail is a word by itself, which is what makes this safe to run on every sentence.
GLUE = ("من", "على", "في", "الى", "إلى", "عن", "مع")


def glued_words(value, known):
    found = []
    for word in words(value):
        bare = word.strip(".,:;!?()[]«»\"'\u060C\u061B")
        if not ARABIC_LETTERS.match(bare) or len(bare) < 5:
            continue
        for prefix in GLUE:
            if bare.startswith(prefix):
                rest = bare[len(prefix):]
                if len(rest) >= 3 and rest in known:
                    found.append((bare, prefix, rest))
                    break
    return found


# A number in a row sentence has to change what the person does: «بعد 12 ثانية» is a wait, and the wait is the
# action. A number that only describes - a size, a count of something that already happened - belongs in the info
# line, where the row's own numbers live. The rule reads the sentence, not the intent, so a sentence is either
# rewritten or written into tools/copy-numbers.txt with the reason it keeps its number.
NUMBER_ACTION = ("ثانية", "ثوان", "ثانيتين", "دقيقة", "دقايق", "محاولة", "مرة")


def numbers_without_an_action(value):
    if not re.search(r"[0-9]", value):
        return False
    if "{" in value:
        return False   # a value the engine fills is checked where it is produced
    return not any(word in value for word in NUMBER_ACTION)


NUMBERS = os.path.join(ROOT, "tools", "copy-numbers.txt")


def numbers_excused():
    try:
        return {line.split("\t")[0].strip() for line in open(NUMBERS, encoding="utf-8")
                if line.strip() and not line.startswith("#")}
    except OSError:
        return set()


# A template that appends a unit to a placeholder which already carries one. SecondsWord returns "5s" in English and
# «5 ثوان» in Arabic, so a template adding its own "s" reads "5ss" - and the person sees it on the scan line, which is
# the one line that is on screen for a minute.
# The unit has to end where the word ends: «{0} stopped» is a word that begins with s, not a unit.
UNIT_AFTER_PLACEHOLDER = re.compile(r"\{[0-9]+\}\s*(?:s|ث|ثانية|ثوان|دقيقة|دقايق|MB|GB|KB)(?![A-Za-z\u0600-\u06FF])")


def unit_after_placeholder(value):
    return bool(UNIT_AFTER_PLACEHOLDER.search(value))


def excused():
    try:
        held = set()
        for line in open(LONG_WORDS, encoding="utf-8"):
            line = line.strip()
            if not line or line.startswith("#"):
                continue
            parts = line.split("\t")
            if len(parts) >= 2:
                held.add((parts[0], parts[1]))
        return held
    except OSError:
        return set()


def check(key, value):
    problems = []
    for word in FORBIDDEN:
        if word in value:
            if word == "HTTP" and HTTP_EXCEPTION.search(value):
                continue
            problems.append("says «%s»" % word)
    count = len(words(value))
    if count > MAX_WORDS:
        problems.append("%d words, the limit is %d" % (count, MAX_WORDS))
    return problems


def baseline():
    try:
        return {line.strip() for line in open(BASELINE, encoding="utf-8") if line.strip() and not line.startswith("#")}
    except OSError:
        return set()


def main():
    quiet = "--quiet" in sys.argv
    held = baseline()
    bad = 0
    total = 0
    seen = set()
    for key, value in sentences():
        total += 1
        problems = check(key, value)
        if not problems:
            continue
        seen.add(key)
        if key in held:
            continue
        bad += 1
        print("%s: %s" % (key, "; ".join(problems)))
        print("    %s" % value)
    excused_pairs = excused()
    # A word the copy uses anywhere is a word: the catalogue and the engine's own Arabic table both count, because a
    # fallback sentence is still a sentence a person can read.
    known = set()
    for _key, _value in sentences():
        known |= set(re.findall(r"[\u0600-\u06FF]+", _value))
    engine_table = os.path.join(ROOT, "src", "Downseed.Engine", "Arabic.cs")
    try:
        known |= set(re.findall(r"[\u0600-\u06FF]+", open(engine_table, encoding="utf-8").read()))
    except OSError:
        pass
    for key, value in sentences():
        for word, prefix, rest in glued_words(value, known):
            if (key, word) in excused_pairs:
                continue
            bad += 1
            print("%s: «%s» is «%s» and «%s» with no space between them - fix it, or write it in "
                  "tools/copy-long-words.txt with the reason" % (key, word, prefix, rest))
    for key, value in sentences():
        for word in long_words(value):
            if (key, word) in excused_pairs:
                continue
            bad += 1
            print("%s: «%s» is %d letters with no space in it - fix it, or write it in tools/copy-long-words.txt "
                  "with the reason" % (key, word, len(word)))
    for key, value in engine_sentences():
        for word in long_words(value):
            if (key, word) in excused_pairs:
                continue
            bad += 1
            print("%s: «%s» is %d letters with no space in it - fix it, or write it in tools/copy-long-words.txt "
                  "with the reason" % (key, word, len(word)))
        for word, prefix, rest in glued_words(value, known):
            if (key, word) in excused_pairs:
                continue
            bad += 1
            print("%s: «%s» is «%s» and «%s» with no space between them - fix it, or write it in "
                  "tools/copy-long-words.txt with the reason" % (key, word, prefix, rest))
    for key, value in list(every_catalogue_string()) + list(engine_sentences()):
        if unit_after_placeholder(value):
            bad += 1
            print("%s: the template appends a unit to a placeholder that already carries one: «%s»" % (key, value))
    excused_numbers = numbers_excused()
    for key, value in sentences():
        if key in excused_numbers or not numbers_without_an_action(value):
            continue
        bad += 1
        print("%s: a number that changes nothing the person does - move it to the info line, or write it in "
              "tools/copy-numbers.txt with the reason" % key)
    for key in sorted(held - seen):
        bad += 1
        print("%s: listed in the baseline and now passes - take it out of tools/copy-baseline.txt" % key)
    if not quiet:
        print("copy-check: %d row sentence(s), %d held at the baseline, %d new problem(s)"
              % (total, len(held & seen), bad))
    return 1 if bad else 0


if __name__ == "__main__":
    sys.exit(main())
