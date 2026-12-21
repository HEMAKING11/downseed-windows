# Tests

Three xunit projects, all runnable on Linux, plus the fake servers they use.

| Project | Tests | What it covers |
|---|---|---|
| `Downseed.Core.Tests` | ~300 | The row and its rules: `RowVmTests` (863 lines), `RowColumns`, `QueueMath`, `QueueGrouping`, `PressDecision`, `Door`, `LinkShape`, `Resolving`, the copy rules, `Schedule`, `ShutdownWatch`, `DoneBurst`. |
| `Downseed.Site.Tests` | ~300 | Every page reader over saved pages in `Fixtures/`, the fetch and retry rules, the gateway chain, the challenge session, the manual gate. No network. |
| `Downseed.Engine.Tests` | ~330 | The engine against a local fake server: resume after a kill, disk full, a mid-file 404, refused ranges, host ceilings, mirrors, the integrity gate, the queue file, diagnostics. |

## Running them

```
dotnet test tests/Downseed.Core.Tests
dotnet test tests/Downseed.Site.Tests
dotnet test tests/Downseed.Engine.Tests            # about 8 minutes on a laptop
dotnet test tests/Downseed.Engine.Tests --filter "Category!=Soak&Category!=Timing"   # what CI runs
```

The engine suite is split into two shards in `windows.yml`, by a closed list of class names. **A new test class has to be
added to one of the two lists by hand, and nothing checks that it was** (`docs/DEAD-CODE.md` section 4).

## Changing them safely

- A test that needs a window cannot run here. That is the reason a rule worth testing belongs in Core, not in the window.
- Fixtures are the site's own saved pages. Do not hand-edit one to make a test pass: re-save it from the site and record
  the date in the test.
- `Category=Soak` and `Category=Timing` are opt-in; they are the only tests that do not run on every push.
