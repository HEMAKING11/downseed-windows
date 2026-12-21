# Tools

The gates, the two local servers the harness uses, and the pre-push hook. Nothing here ships.

## The gates

Run them all with `sh tools/gates.sh`, which is the order CI uses.

| Gate | What it proves |
|---|---|
| `style-check.py` | The ten mechanical style checks: sizes, spacing, radii, colour literals, accent count, icons. Reads XAML and, for radii, C# constants. |
| `a11y-check.py` | Names on every interactive control, the row's own name, keyboard routes, RTL, contrast, live regions, the copy rules (no Arabic in C#, Arabic/English parity, a reason through the catalogue). **Pinned by `a11y-check.sha256` in `linux.yml`.** |
| `copy-check.py` | The row sentences: forbidden words, units, glued text, the twelve-word limit. A baseline file that only shrinks. |
| `placeholder-check.py` | A reason code's values reach the catalogue in both languages. |
| `bind-check.py` | Every `{x:Bind}` name exists as a public property. |
| `resource-check.py` | Every `StaticResource` key exists. |
| `handler-check.py` | Every XAML event handler has a method with that signature. |
| `control-accent-check.py` | A framework control names its own template brushes, and no switch carries the framework's words. |
| `row-field-check.py` | The row's fields are the ones the template draws. |
| `api-check.sh` | The window's C# compiles against a stubbed XAML (the Linux half of a Windows build). |
| `gate_paths.py` | Not a gate: the one place the gates read the catalogue's path from. |

## The servers and the probes

| File | What it is |
|---|---|
| `site-server.py` | The site's saved answers over HTTPS at the site's own host names, for a stills run only. |
| `film-server.py` | A local server that serves pages, or one paced file, so a film run has bytes to download. |
| `wrapper-probe.py` | Asks the real site what a download page's wrapper anchors look like. |
| `verify-retry.py` | Measures a row action glyph's legibility in a still. |
| `hooks/pre-push` | Optional guard: refuses a push to `main` from another branch, with uncommitted changes, or when the remote moved. |

## Changing a gate

A gate that fails on the fix it asked for is worse than no gate. When a gate and the code disagree, decide which is wrong
and change that one, in the same commit. `a11y-check.py` is pinned by hash because it is the a11y team's checker: if you
change it, update `a11y-check.sha256` in the same commit or `linux.yml` fails.
