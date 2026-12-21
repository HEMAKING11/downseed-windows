#!/usr/bin/env python3
"""A log that is uploaded must not name a host.

The wire lines print `host=` and the shot log is uploaded as a public artifact, so a host name in it tells anyone
reading where this app points. WireTrace.HostMark already prints h1/h2 instead - this is the check that keeps the next
person from undoing it, because a rule that lives only in a docstring is a rule nobody runs.

Reads every file under the directories given and fails on:
  - `host=` followed by anything that is not a mark (h1, h2, ...), "none" or empty
  - a dotted domain name
  - an http/https address with a host
A loopback address is allowed: the fixtures talk to 127.0.0.1 and that names nothing.
"""
import os
import re
import sys

HOST_FIELD = re.compile(r'host=([^\s"]*)')
# .top joined the list on 2026-12-21: the app really talks to a mirror there, and the gate passed a log that named it.
DOMAIN = re.compile(r'\b(?!127\.0\.0\.1\b)[a-z0-9][a-z0-9-]{0,62}\.(?:com|net|org|io|tv|sbs|co|me|app|dev|info|xyz|top)\b', re.I)
URL = re.compile(r'https?://([^/\s"]+)', re.I)
# A digits-only value is a layout width, not a host: the chips line prints `host=1098` for the strip's own
# width, and a network host always carries a letter. This check failed a green run on exactly that.
# A mark is h1, h2; `?` is the shell's word for an address it could not read, and `-` is an empty field. None of them
# is a name. The check failed a valid run on 715 lines of `host=?` - a gate that rejects a good file teaches everyone
# to skip the gate.
MARK = re.compile(r'^(?:h\d+|none|\?|-|""|\(none\)|\d+)?$')
LOCAL = {'127.0.0.1', 'localhost', '::1'}


def files(roots):
    for root in roots:
        if os.path.isfile(root):
            yield root
            continue
        for base, _, names in os.walk(root):
            for name in names:
                if name.endswith(('.log', '.txt', '.json', '.md')):
                    yield os.path.join(base, name)


def problems(path):
    try:
        text = open(path, encoding='utf-8', errors='replace').read()
    except OSError as e:
        return [f'{path}: could not be read ({e})']
    found = []
    for n, line in enumerate(text.splitlines(), 1):
        for m in HOST_FIELD.finditer(line):
            value = m.group(1).strip('",\'')
            if value.lower() in LOCAL:
                continue
            if not MARK.match(value):
                found.append(f'{path}:{n}: host= carries a name ({value!r})')
        for m in URL.finditer(line):
            host = m.group(1).split(':')[0].split('@')[-1]
            if host.lower() in LOCAL:
                continue
            found.append(f'{path}:{n}: an address names its host ({host!r})')
        for m in DOMAIN.finditer(line):
            found.append(f'{path}:{n}: a domain name is in the log ({m.group(0)!r})')
    return found


roots = sys.argv[1:]
if not roots:
    print('log-host: FAILED - no path was named, so nothing was read')
    sys.exit(1)

bad = []
count = 0
for path in files(roots):
    count += 1
    bad.extend(problems(path))

if not count:
    print('log-host: FAILED - nothing was read')
    sys.exit(1)
if bad:
    for line in bad[:40]:
        print(line)
    print(f'log-host: FAILED - {len(bad)} line(s) name a host in {count} file(s)')
    sys.exit(1)
print(f'log-host: clean - {count} file(s) read, no host named')
