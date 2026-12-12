# What a run costs

GitHub Actions bills a Windows runner at **2x** the minutes it runs, and Linux at 1x. Every number here is
billed minutes, not wall time.

## Measured today (2026-12-12)

- A full Windows verification run — app build, two publishes, screens, the chain, three films, archive proof,
  three artifact uploads — took **10 to 13 minutes wall**, so **20 to 26 billed minutes**. Call it **25**.
- 171 runs in the day came to about **1,838 billed minutes** against a 2,000 monthly allowance. Most of those
  runs were triggered by a push and most of them ran the library tests, the gates and the compile check on a
  Windows runner, which is work Linux does at half the price.

## What changed

- `linux.yml` (push, cancel-in-progress): api-check, site tests, shell tests, bind-check, the a11y gate and the
  style gate. This is the run every push buys, at 1x, and it is roughly **4 to 6 billed minutes**.
- `windows.yml` (dispatch only, cancel-in-progress): only what needs a window — the app build, the publishes,
  the screens, the films, the archive proof and the artifacts. **25 billed minutes** when asked for.
- NuGet is cached on both, so restore stops being a per-run cost after the first.

## The rule that follows

Push freely: a push costs 4 to 6 Linux minutes. Ask for a Windows run when there is something to verify, and
ask once for a batch of commits rather than once per commit. One dispatch of the full Windows job is about
1.25% of a month's allowance; ten of them is 12.5%.
