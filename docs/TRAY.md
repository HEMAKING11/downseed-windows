# The tray, and the panel beside it

Downseed keeps downloading with its window closed, so it has to be somewhere while the window is away. That place is
the notification area: one icon, a menu, and a small panel that answers "how is it going" without bringing the whole
window back.

## What a person gets

- **Closing the window is not quitting.** The window goes to the tray, whether or not anything is in the queue, and
  the app keeps running. The only thing that ends the process is the tray menu's quit command, and it says so
  («اقفل داونسيد (هيوقف التحميل)») while a transfer is running.
- **A left click on the icon** raises the window when it is on screen, and opens the panel when it is in the tray.
  **A double click** brings the window up and puts the panel away.
- **The menu** carries the queue in one disabled line, then open, pause all, resume all and quit. During a shutdown
  countdown its first line is the press that stops the countdown, because a cancel that cannot be reached is not a
  cancel. Every word is the catalogue's, not a new string: `tray.open`, `tray.exit`, `bulk.pauseAll`,
  `bulk.resumeAll`, `shutdown.stay`, `tray.state.idle`.
- **The panel** is 360x140: the progress bar at 6px, the percent, the rate, the time left, one press that is pause or
  resume depending on what the queue can do, and one press that opens the window. A click anywhere else puts it away,
  and so does Escape.
- **A second launch** does not start a second app. It asks the copy that is running to come to the front, out of the
  tray if that is where it is, and then exits.

## The rules it is built on

1. **One queue, no copies.** The panel stores no state. Every paint is a `MiniSummary` (`src/Downseed.Core`) the shell
   built from the same `QueueTotals` it hands the sidebar, the taskbar button and the tray menu, on the same tick.
   `ShellView.Mini` computes it from the rows on demand; there is nothing to fall out of step.
2. **One progress surface at a time.** While the window is on screen the taskbar button carries the bar. Hiding the
   window clears that bar (`TaskbarProgress.Clear`) and the panel is the surface; showing the window repaints the
   button from the queue as it is now. Two bars over one queue is two readings that can disagree, and the person
   watching is the one who notices.
3. **A bar exists only where a length exists.** A queue whose sizes are unknown slides the indeterminate bar the rows
   use and says no percent, rather than a 0% that reads as nothing having happened.
4. **The panel cannot be a second place to press.** Its pause is the same `PauseAllAsync` the command row calls, and
   its open is the same raise the tray menu performs.

## Proving it on a runner

- `--tray-probe` adds the icon, says whether the shell accepted it, and exits.
- `--mini-probe <dir>` builds the panel, paints it with a fixture (a running queue, 42%, 12.0 MB/s, 2:05 left) and
  then with an empty queue, writes `mini-running.png` and `mini-idle.png`, and exits. The numbers are a fixture, not a
  real download: the frame proves what the panel draws, not what a queue was doing.

## What is not proven here

The WinUI C# compiles against the WinUI surface on Linux (`tools/api-check.sh`), and the summary underneath the panel
is pinned by `tests/Downseed.Core.Tests/MiniSummaryTests.cs`. What only a Windows run can settle: that the shell
accepts the second window's borderless presenter, that the panel lands above the taskbar on a real display, and that
the icon's click and double click behave as described. The lane's build and the `--mini-probe` stills are the first
things to look at.
