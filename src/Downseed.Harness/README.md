# Downseed.Harness (`downseed-engine`)

The engine without a window: add a download from a command line, watch it, print one line per row, exit with a code.

## Why it exists

CI has to prove that a real download works, resumes after a kill, and finishes with a verified file, without a desktop. The
harness is that proof, and the `chain`, `pages`, `live-engine`, `speed` and `mem` jobs all drive it.

## Inputs and outputs

- In: a URL (a page or a direct file), a quality, a destination folder, a timeout, and flags for what to print.
- Out: stdout lines (`[id] STATE statusKey 42% 1.2 GB ...` and an `EXIT <state> <statusKey> <reasonCode> <path>` line) and
  an exit code a job can check. `ServeCommand.cs` can also serve a file, so a job has bytes without the internet.

## Changing it safely

It references `Downseed.Engine` and `Downseed.Site` and nothing else. A new mode is a new flag and one method; keep the
output one line per row, because the jobs parse it.

## Trap

The harness is an app the tests also use: `tests/Downseed.Engine.Tests` references it. A breaking change here breaks the
engine suite.
