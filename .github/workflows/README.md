# Workflows

Four files, split by what they need and what they cost.

| File | Trigger | What it proves | Cost |
|---|---|---|---|
| `linux.yml` | push to `main`, manual | the gates, `api-check`, the Core and Site tests | 4 to 6 billed minutes |
| `compile.yml` | push to `lane/windows`, manual | the app's C# compiles, and `api-check` | a few minutes |
| `windows.yml` | manual only | 23 jobs: the gates, the app build, the XAML compile, the two engine shards, timing, soak, the challenge probe, the probes, the stills, the package, the announce probe, retry-tone, perf, the chain, the pages, the wrapper, the build, repeat, report, live-engine, speed, mem | about 25 billed minutes |
| `watch.yml` | every 30 minutes | one link, one attempt: whether the site has started answering the wrapper at all. A red run here is the site answering, not a broken build. | a few minutes |

Why Windows is manual: it bills at twice the minutes and a month once went in a day. `docs/COST.md` has the arithmetic and
the rule that follows.

## The jobs in `windows.yml`

`gates` and `dotnet-gates` run first on Linux and everything else needs them. `dotnet-gates` also fails a test **project**
that no job runs, and a text element bound to a raw exception message.

The engine suite is two shards, `engine-tests-a` and `engine-tests-b`, selected by a **closed list of class names** inside
`--filter`. A new test class belongs to a shard by its name and never by chance; it also does not run until someone adds it
to one of the two lists, and nothing checks that (`docs/DEAD-CODE.md` section 4).

`engine-timing` and `soak-tests` are `continue-on-error` and opt-in: they are measurements, not gates.

The rest are proofs that need a window or a real download: `xaml` (the XAML compiler), `build` (publish, install, start,
close, uninstall), `package` (the installer a person is handed), `chain`, `pages`, `wrapper`, `live-engine`, `speed`, `mem`,
`perf`, `shots`, `announce`, `retry-tone`, `challenge`, `probes`, `repeat`, `report`.

## Changing a workflow

A gate that lives in a mode nobody dispatches is the same as no gate. If a check matters, it goes in `gates` or
`dotnet-gates`, which run on every dispatch; if it needs a window, it goes in the job that already publishes the app.
