# preflight-keep-going: how to read the artifact

This case is S4 from the recovery a11y doc. It builds one row and presses it twice, and the two presses are
judged separately. The row's own button is never pressed: that runs resume or retry and never enters the
recovery path.

## The row it builds

Episode 7 at 480p, whose body lands its bytes and then drops the connection. The row therefore stops with a
part file still in its own folder - the doc's "let the transfer fail after bytes land". The setting is then
moved to a second good folder, so the row holds bytes in a folder that is no longer the setting.

Before either press, the case refuses to go on unless the row really stopped and the part file is really
there. That is what `rowStoppedByDroppedBody`, `partFileInFirstFolder` and `rowStoppedWithBytes` are for.
The part is preallocated by the engine, so its length is not the downloaded byte count; only its presence
matters.

## The two branches

- **Branch A** - the row is in the list, so the same episode queued again has to take the preflight branch.
- **Branch B** - the queue file is removed and the part files stay, so the same press has to go through
  AddAsync.

## What each branch records

| metric | meaning |
| --- | --- |
| `branchASaid`, `branchBSaid` | the press sentence, as a label: continues in the folder it started in, a folder that cannot be used, the raw catalogue key painted instead of a sentence, or no sentence at all |
| `branchAPress`, `branchBPress` | `press-outcome.json`, allow-listed: route, state, code, folder and persisted as labels, afterState, afterBytes |
| `branchARoute`, `branchBRoute` | which route the press took, or `engine-path` |
| `branchABytes`, `branchBBytes` | bytes in each folder before and after the press |
| `branchAKeptGoing`, `branchBKeptGoing` | `yes:` the bytes moved in the folder the sentence named; `no:` they did not; absent: not measured |
| `branchARows` | the queue rows, or that the queue file carried none |
| `preflight-branch-a.png`, `preflight-branch-b.png` | the window after each press |

## Telling unmeasured from failed

- **`Status: blocked`** means the case could not build the row or reach a branch. The `Detail` sentence names
  the fixture step that stopped it, and no branch verdict exists. Nothing in a blocked run is evidence about
  the press path.
- **A missing `branchAKeptGoing` or `branchBKeptGoing`** means that branch never ran. It is unmeasured, not a
  pass and not a failure. The final sentence says `unmeasured` for it.
- **`no: ...`** in either metric is a measured negative: the branch ran and the bytes did not move where the
  sentence said they would. That is a finding, and the `Detail` carries both branches side by side.
- **`yes: ...`** is a measured pass for that branch only. The case only returns `pass` when both branches
  pass.

## Fixture faults already paid for

Each of these produced a blocked run and none of them was a product finding, so they are worth recognising:

1. A body short enough that the transfer finished before the row could be stopped.
2. A pause pressed before any byte existed, which leaves no part file.
3. The row's pause control does not answer to the catalogue's pause wording, so pressing it by name failed.
4. A wait shorter than the engine's retry ladder, so a row still retrying was read as never stopping.
