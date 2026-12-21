# Changelog

One line per change, written in the commit that makes it. The rule is main's (2026-12-21): no change without a line.
The subjects below are the commits themselves, so the list can always be checked against `git log`.

## 2026-12-21

- `4ecb476` readback: the passing check is written down with the chunks and bytes it covered - a thing is closed by evidence, not by the absence of a complaint (main, 2026-12-21)
- `08341c7` walk: the two paths the sweep only looked at - «المزيد» at the foot of a row, and a category pressed inside الأقسام
- `5dc69d3` walk: a seeded still of the failed row's bar, and the field's suggestion list closed on every sweep frame
- `03abc18` walk: the external link is pressed the way a person presses it (Enter in the field), and both attempts are written down - the button's automation Invoke did nothing in screens37
- `0aad353` the queue line on its own row under the title, the folder line naming the folder, and a failed row keeping its bar at the position it stopped (main, 2026-12-21)
- `6651a3e` version 0.3.0: the build that carries the press path, the film and episode pickers, and pause/resume
- `f0c8b24` series: one episode pressed by its own card opens the film's quality picker, saved default ticked, and the press budget stands down while it is up (main, 2026-12-21)
- `ec9e6b6` walk: the field's suggestion list is closed before a frame, and a press that already made a moving row does not wait for a picker (screens35: 150 s spent on a picker an episode card never opens)
- `3873e74` queue line: a row's state change repaints it at once, not on the one-second space paint (a frame at the pause read '1 شغال' over a paused row); walk: two frames a second apart at the pause and at the resume
- `a86f05e` walk: an episode beside the film, and the pointer parked off the list before its frames (the field's tooltip covered the row's title in screens33/34)
- `f082a58` walk: pause and resume on the film's own row, from the row's button, before the file is waited for (the engine under them changed since the run that proved them)
- `f8aa1fd` walk: the waiting row is not the picker's answer - wait for the picker itself (screens32: dialog was up at 22.4 s while the walk left at 20.2 s)
- `20560a4` picker: the second timer really stops now (the guard kept it alive and the dialog never finished its show)
- `77ae679` picker: logs at every step of the restored picker (no behaviour change) - the press stops in there and nothing says where
- `d17be00` press: the line's ticker stops with the wait, before the picker opens
- `79bfb17` press: the twenty-five second budget is the network's, not the drawing's
- `ed8a6d6` picker: back to the code that was proven with a frame
- `ac0fdd1` picker: say whether another dialog is holding the screen when the quality list is asked for
- `abc2e62` picker: the dialog says when it shows and when it fails
- `95bab85` picker: the dialog is the path again; the panel waits behind a switch that names its evidence
- `e96f318` picker: three probes before the panel's first control (the runner stops there with COMException and the reason is not visible from outside)
- `9c2102e` picker: the panel reads its brushes with the indexer (TryGetValue on the themed ResourceDictionary threw COMException on the UI thread)
- `9a54668` picker: the panel is built on the window's dispatcher, and the thread it came from is in the log
- `1f7e7ee` picker: step logs inside the panel build (the runner threw COMException 'No installed components were detected' somewhere between the radios and the panel being added)
- `10eb3d2` picker: if the panel cannot be built, say why in the log and let the dialog answer
- `1c8eaf6` picker: the panel's brushes are keys App.xaml actually defines, and a missing one names itself
- `58217c4` picker: the panel is the last child of the grid (WinUI 3 has no Panel.SetZIndex; the runner caught what api-check's stubs let through)
- `62bc83b` picker: a panel in the page, not a modal that waits on the window
- `7a33fcf` picker: time every step of building it (the runner spends twenty to twenty-five seconds between the page answering and the picker appearing, with nothing in the log)
- `9824a29` readback: flush the writer before the gate reads, and name the chunk when it disagrees
- `5c275c0` walk: the finished-row check needs the engine's DownloadState in scope (the runner's shots build caught what api-check's best-effort pass let through)
- `6673f6d` scan line: a sentence that cannot be wrong, and a walk that goes to the end
- `5de9bbf` press: the second is counted by the mechanism that is proven to fire
- `8b47200` press: its own clock, and no picker on a press that is over
- `fb0d254` press: the line keeps counting, the budget starts at the download press, a dead press opens nothing
- `30518b5` budget: one clock from the press to the first byte
- `54a3a77` press: one budget for the whole press, a line that moves, and the numbers in the log
- `8452328` walk: one step at a time, and never press the field while it is scanning
- `e29c6ab` walk: the episode's answer is its own row, not the film's
- `bc23d1f` style: the retry word's padding is one of the sizes the gate allows (12, not 10)
- `66479e6` site: the wrapper hop sends the page it was read from as its referer
- `5070695` walk: press the dialog's button, not the one behind it
- `docs` a changelog exists, seeded from the commits of 2026-12-21, and every change from here on gets its line in the same commit
- Esc now goes back from the downloads and search pages too, and never while a dialog is up (a11y pass, 2026-12-21)
- Deleting a row puts the keyboard on the row that took its place, or on the list (a11y pass, 2026-12-21)
- Eight alignments pinned to the physical left in an RTL page are now on the reading start (a11y pass, 2026-12-21)
- The walk covers what the film never did: seven sidebar items, a section inside الأقسام, a row's «المزيد», the way back from a film and a series page, three malformed searches, and three pasted links (walk agent patch, applied with main's decision on the timeouts)
- The walk gets 300 s instead of 180, and a second launch reads the queue the first one left behind at 120 s
- The external-link step presses Enter for the staged row too: the button's automation Invoke does nothing on the runner, and the app itself staged the file correctly (screens38)
