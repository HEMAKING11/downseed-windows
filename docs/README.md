# The documents

Written for two readers: a person who has to change something, and an assistant that has to continue the work without being
told the history twice.

| File | Read it when |
|---|---|
| `ARCHITECTURE.md` | Before anything structural: the layers, the dependency direction, who owns state, the flows, the extension points, the invariants. |
| `DECISIONS.md` | Before arguing with a shape. Each entry has the rejected alternative and what would reopen it. |
| `CHANGELOG.md` | Before a release, or to find out what changed between two builds. |
| `DEAD-CODE.md` | Before trusting a path, a copy key or a test class: what is dead, prepared and unreachable, or written twice. |
| `UX-STANDARD.md` | Before designing or judging a screen. 22 sections of numbered rules. |
| `UX-AUDIT-2026-12-16.md` | To see how each screen scored against that standard, and what was found. |
| `STYLE.md` | For the visual system: type, spacing, elevation, radii, colour, motion, icons, density. |
| `SETTINGS.md` | The settings screen spec, in Arabic. The screen is measured against it. |
| `search-and-settings-spec.md` | Search's four states and the settings rows, as ruled on 15 Dec. |
| `INSTALLER.md` | For packaging, the install layout, and the SmartScreen warning a first-time user meets. |
| `COST.md` | Before dispatching a Windows run. |
| `cloudflare-session.md` | For the site's access check: what was proven, what was not, and what was built instead. |
| `after-tonight.md` | Where the grouped list stopped on 15 Dec, and what is left. |

Each module also has a `README.md`: `src/*/README.md`, `tests/README.md`, `tools/README.md`, `installer/README.md`,
`.github/workflows/README.md`.

A document that disagrees with the code is a defect. Fix it in the same commit that makes it wrong.
