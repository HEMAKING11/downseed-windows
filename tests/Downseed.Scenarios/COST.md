# What one verification run costs

Measured, not guessed. The numbers come from the GitHub API for run 48972989037, the last full pass before the
account ran out of minutes: one Windows job, every step timed.

| step | minutes |
| --- | --- |
| set up, checkout, setup-dotnet | 0.2 |
| the whole suite (both test projects) | 1.3 |
| build the scenario runner | 0.1 |
| small volume for the full-disk scenario | 0.1 |
| engine matrix (13 scenarios) | 2.7 |
| publish the app | 1.3 |
| window scenarios | 2.4 |
| live site (film, old link, dead page, episode) | 4.5 |
| flow scenarios | 6.8 |
| batch rules | 2.5 |
| screen reader | 0.2 |
| summary and artifact | 0.2 |
| **job wall clock** | **22.3** |

Windows runners bill at twice the wall clock, so that run cost **about 45 billed minutes**.

## What the same run costs now

- The suite and the compile check move to ubuntu at 1x: about 2 minutes, billed 2.
- The Windows job keeps the engine matrix, the publish, and everything that needs a window. The suite no longer
  runs there, the app is restored once instead of twice, and the flow scenarios no longer sit out a
  fifteen-minute bound when one button name is wrong. That lands near **19 minutes of Windows time**.
- 19 minutes at 2x is **38 billed minutes**, plus 2 on ubuntu: **about 40 billed minutes for one full
  verification run**.

## The bigger lever was never the shape of the job

Today the repository executed 171 runs for 919 minutes of runner wall clock, which is about **1,838 billed
minutes** at the Windows multiplier - almost a whole Free month's 2,000 in one day. Almost all of that was the
number of runs, not the length of any one: every push started one, and several dispatches ran beside each other.

So the two changes that matter most are not in the table:

- **No push trigger.** This workflow is dispatched when there is something worth verifying.
- **A concurrency group that cancels a superseded run**, so two pushes in a minute cannot both bill.

## If the account is metered tightly

The order to cut in, cheapest saving first:

1. `flow scenarios` is the most expensive script per unit of information. It is 4-7 minutes for five flows;
   two of them (fast-flow-on, fast-flow-off) press the same film twice.
2. `live site` downloads a 514 MB film twice - once as `live-film` and once as `moved-old-link`, which is the
   same URL. Dropping `live-film` saves about a minute and a half of Windows time.
3. The engine matrix could run on ubuntu at 1x like the suite, except `disk-full`, which needs the small
   volume. That is worth about 5 billed minutes and has not been proven on Linux yet, so it is not done.
