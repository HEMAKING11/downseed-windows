# Changelog

All notable changes to Downseed for Windows. The format follows [Keep a Changelog](https://keepachangelog.com/en/1.1.0/),
and the project uses [Semantic Versioning](https://semver.org/spec/v2.0.0.html).

The version lives in `src/Downseed.App/Downseed.App.csproj`. A release is: bump it, run `sh tools/gates.sh`, dispatch the
`windows.yml` `package` job, and publish the installer with its SHA-256 from the job summary.

## [0.3.0] - unreleased

The version in the project file is 0.3.0 on this branch (bumped 2026-12-21); bumping it is the first step of every
release. The entries below were written against `47a0a13` and this branch has moved since.

### Added

- **The external press carries the extension's marker (main, 2026-12-27).** The file's own address is handed to the shell
  with one parameter appended - `__downseed`, base64url without padding of `{"v":1,"referer":…,"name":…}` in UTF-8, with
  `&` when the address already has a query and nothing else in the address touched. The Referer is the quality page's,
  exactly as the engine uses it, because the host refuses a bare navigation (measured: no Referer 403, wrong Referer 403,
  the site's own origin 200). The parameter was proven safe on a real signed address before it was written: same 200, same
  length, same first bytes. The payload's keys are the contract's one-letter `v`, `r` and `n`, and a Core test decodes what
  the app produces and asserts them - so a rename on either side fails in CI, which is where it should fail, rather than
  on the person's machine where a refused hand-over looks like the host refusing the address.

- **The servers the page names sit under the quality, and one of them is the external download (Hema, 2026-12-27).** The
  site layer has read every mirror for every quality since the port and kept them in `ScanResult.Mirrors`; nothing outside
  the site layer ever saw one, and a manual address reached a person only after a row had already failed with
  `not_a_file`. The quality now carries its own servers: the one the engine resolved, marked as the default, and the rest
  as the page named them. On the film page, under the chosen quality, the default's press hands **the file's own address**
  to the shell so a link opener reads it as a download rather than as a page, and each other server's press hands over
  that server's page, which is the manual path. The words on those presses are the catalogue's own «افتح الرابط» and the
  site's own server names - no new sentence was written for this.

### Fixed

- **The retry press is given the width its own sentence needs, and the row is given room to hold it (main, 2026-12-27,
  item 3).** The box dump of 52064470425 settled it: the press wanted 119, held a word element 118 wide with 12 of padding
  each side, so the text area was 94 and the string measures 95 - one pixel short, and a trimmer one pixel short does not
  lose a pixel, it loses the last word and draws no ellipsis where it went. The width is measured now, in the font the
  word is drawn in, with six pixels of room. The second half was the row: with a word press the row's floor is 811 inside
  the 760 the list has at the narrowest window the app ships for, so the press sat at x=-19 and the window cut what was
  left of the sentence. A failed row's numbers column takes only the width its own numbers need, because most of its
  slots are empty and the running rows' fixed 300 is there to stop their digits shimmering.

- **The icon styles no longer decide the font of a word (main, 2026-12-27).** The retry press was one instance of a
  class: `RowIconButton` and `NavButton` both set `Segoe UI Variable Text, Segoe UI`, a Latin family chosen for glyphs, and
  any Arabic string inside them inherited it. Swept: four uses of `RowIconButton`, of which one holds text (the retry
  press, fixed) and three hold a `FontIcon` only; nine text children of `NavButton` - the eight rail labels and the
  downloads count - which now name `AppText` themselves. A `NumberBox` in the settings pane keeps the Latin family
  deliberately: what it holds is a number.

- **The retry word is set in the row's font (main, 2026-12-27, item 3, second cut).** The first cut of this made the word
  one line and the still still drew two words of three, with the line reading `wordWrap=NoWrap drawn="حاول مرة أخرى"
  needW=95 drawnW=118`. The word was inheriting `RowIconButton`'s font - `Segoe UI Variable Text, Segoe UI`, a Latin family
  the icon style owns - so layout and rendering each fell back for Arabic on their own terms and disagreed by a whole word,
  while every other string in the row is Noto Sans Arabic. The word carries `AppText` now.

- **The retry press draws one line of its word (main, 2026-12-27, item 3).** Run 52035342223 read the press at 119 wide
  holding a 118-wide word element whose string measures 123 in an unconstrained TextBlock, and the still of the same run
  showed «حاول مرة» of «حاول مرة أخرى» ending cleanly with no cut glyph and no ellipsis - a string that is not being
  squeezed but one whose remainder went somewhere the frame cannot see. It did: a TextBlock's `TextWrapping` defaults to
  `Wrap`, and the row's other strings are all `NoWrap`, so the retry was the one word in a row free to lay out in lines
  the 32-tall press cannot show. It is one line now, with `CharacterEllipsis` so a press that ever is too narrow says so
  in the string rather than by dropping a word in silence. The probe also stops picking the wrong element: it used
  `Trim().Length > 0`, and the element it found held an invisible bidi mark (a control character is not whitespace), so
  the run measured that element's font instead of the word's. It now looks for a letter or a digit and prints the word's
  own wrap mode, padding, font size and line count beside what the string needs.

- **The retry press is measured against the string it is supposed to hold (main, 2026-12-27).** The still of 52030438099
  reads «حاول مرة» of «حاول مرة أخرى» with no cut glyph and no ellipsis, so the element is not being squeezed - something
  shorter is being drawn. The probe now prints what the string needs beside what the element got: `needW=` (the same
  words in a TextBlock nothing constrains), `wordDesired=`, the press's own padding and content alignment, and the drawn
  button's AutomationProperties.Name beside the drawn TextBlock's text, so the two strings can be compared in one line
  instead of argued about.

- **The folder proof watches the live row, not the snapshot `AddAsync` returned (main, 2026-12-27).** The first run of
  it read `state=Queued rowPath=''` because the object it held was the one the engine handed back, which left a reviewer
  free to say the file in the folder was a leftover from an earlier step. The probe now looks the row up in the engine on
  every poll until it is `Done` or `Failed`, reads that row's own `FinalPath`, and prints the file's write time beside the
  moment the row started, so the claim is "this row wrote this file here" and not "a file is here".

- **The headline download says how much disk it was taken on (main, 2026-12-27).** A download that fails on a full disk
  reads exactly like a download that failed because the engine is wrong, and the first question asked of a headline
  number is how much room there was. The real-download step prints free space before and after the fetch, cleans the
  job's own temp when there is not comfortably more than the 400 MB ceiling plus its curl copy, and says what it
  removed.

- **The retry word had nowhere to go, and Edge's welcome screen was covering the site (main, 2026-12-27).** Two defects
  found by the frames the instruments made possible. The retry press measures 119 wide and the state column was a fixed
  40, so the word overflowed to the left of the window: the still of 52016603146 reads «مرة أ» with the rest of «حاول مرة
  أخرى» outside the frame. The column is `Auto` with a 40 floor, so a glyph row still measures 40 and only a row whose
  press is a sentence takes the extra width, from its own name column. And the desktop frame after the site press showed
  Edge's own first-run welcome over the page, because the runner had never launched it: one `--no-first-run` launch
  before the walk means the button's own launch opens the address it was given.

- **The folder setting, proved across two processes (main, 2026-12-27).** Windows' folder dialog does not take
  synthetic keys on the runner, so the half this app owns is proved instead: `--folder-proof set <path>` writes the
  folder through the app's own saved settings and exits, and `--folder-proof check` is a fresh process that reads the
  folder back, hands it to a row the ordinary way, waits for the file, and prints the row's own folder and path beside
  the files and bytes found on the disk under it. A setting that only lived in the process that set it is the defect
  the two launches exist to catch. The ui-walk-screens job runs both and prints the lines.

- **The retry word is drawn, the glyph is gone, and the browser gets the app's own address (main, 2026-12-26).** Three
  runs of evidence. `retry press: code=space_low name="حاول مرة أخرى" drawn="" drawnVisible=Visible drawnW=16
  glyph=Collapsed pressW=119 texts="[]w16vVisible|[حاول مرة أخرى]w118vVisible"` - the press holds the word at 118px in a
  119px press and the refresh glyph is collapsed, so the word is the press. `site: browser address len=21
  sha256=421b… trimmed=1 matches the app's=yes` - the shell added one character (a trailing slash) to the app's
  20-character address and the browser was started with it, so the button passes the site constant and nothing else.
  The desktop frame still showed the runner's console in front of Edge, so the step now brings the browser window to
  the front before it photographs the desktop, and the retry row is scrolled into view before its frame - both runs
  had photographed the top of the list while the line was about a row below it.

- **The refresh glyph was still drawn on every retry press, and the picker dialog was never seen (main, 2026-12-26).**
  Two defects from run 52001903828/52001816142, both found by the instruments added an hour earlier. The glyph: the
  narrow fix bound the FontIcon to `IsPauseAction` but kept the `BoolToVisCollapsed` converter, which shows its
  element when the value is FALSE, so `retry press: code=space_low … glyph=Visible` - the glyph and the word in one
  cell again. It is now bound with `BoolToVis`. The picker: the folder dialog runs in its own host process
  (`[pid=9436 #32770 'Select Folder']` while the app was pid 8824), so counting this process's dialogs answered "no
  dialog" for a dialog on the screen and the keys were never sent. The count is now every process's and is compared
  with a baseline taken before the press, which also keeps the runner's own System Properties window out of it.

- **The retry press is read off the drawn element (main, 2026-12-26, item 3).** The still of 51994588226 showed no
  retry word on any failed row, so the frame could not say whether the word is missing, clipped to nothing inside a
  32-wide press, or simply not on the rows in view. The shots step now logs, for every failed row whose primary press
  is a retry, the word the element holds, whether it is visible, its drawn width, whether the pause glyph is drawn in
  the same press, and the press width - and takes `01c2-retry-press.png` beside it.

- **Three measurements for the three questions the reorder and the site button raised (main, 2026-12-26).** The move
  logs `asked= from= now= changed=` from the engine's own order, because run 51994069970 said `to place 0
  changed=True` and then put the row at index 3 with the queue file unchanged; `MoveAsync` clamps a move to the row's
  own group, which is the prime suspect. The site handler logs the address it passes as a host mark, a length and a
  sha256, and the workflow takes the address back off the browser's own command line and compares the two hashes, so
  the browser is proved to have been given the app's address without an address in any log. The pointer routes take
  the window's foreground before each one and say who held it, because a route that answers "no" while a browser is
  in front has measured the wrong window.

- **The queue dump is redacted, and the picker step takes the foreground (main, 2026-12-26).** Two runs failed the
  log-host gate on `shots\restart\queue-dump.txt`, which is the file naming the site: the dump now prints any domain
  as `h1`, the same mark the wire lines use. The picker step now counts only this app's own dialogs (counting every
  `#32770` counted the runner's System Properties window, so `dialogs=1` was true before anything was pressed), sends
  Escape to shut what an earlier step left open, takes the window's foreground before the keys - run 51994069970 sent
  them to the browser the site step had just opened - and scrolls the folder row into view before its frame, which
  that run had missed.

- **The pulse line reads the fill when the frame is taken, and reads the fill's own opacity (main, 2026-12-26).**
  `runningFill` was read after both frames, so a download that finished between them reported `none` for a pulse that
  worked: run 51986025563 read `runningFill=none` and `moved=209715200` 1.5 ms apart, and the run before it, on code
  differing only in the card note, read `found`. The line now carries the fill at the first frame, the fill at the
  end as `runningFillAfter`, and the fill's own `fillOpacity=a,b` with `fillMoved=yes|no` - the animation is the
  opacity, where two pixels of the row are the progress bar moving as well.

- **The site button and the folder picker, proved on the desktop (main, 2026-12-26, items 4 and 5).** The site press
  hands an address to the shell and the folder press opens Windows' own folder dialog, so neither answer lives inside
  this app's window. The screens walk now reads the desktop for both: it lists the visible windows whose process is a
  browser before and after the press (`site: browser=opened windows="[pid=… msedge …]"`), and it drives the folder
  dialog the way a person does - the address bar, a pasted path, Enter - reading the settings row back off the live
  element (`picker: altD+paste+enter landed=yes row="C:\…\DownseedPicked"`). When the dialog will not take synthetic
  keys the note says so and drives the landing through the same method the picker's own result calls, named as the
  seam it is. A new workflow step photographs the whole desktop after the walk exits, because a browser is not this
  app's window and no frame of this app can show it, then closes the browser again.

- **A still of the film page (main, 2026-12-24, the redesign round).** The shots harness photographed the downloads list,
  the home feed, a row, the search results and the chips, and the one page the round works on had no frame at all. It now
  opens the film page from a card the home feed just carried - the site's own address, no fixture - waits for the poster
  and the qualities, and writes `15-film-page.png` with a line naming the page, whether the scan arrived and the presses
  the page carries. Only the page is opened: nothing presses download, so the engine and the download path are untouched.
- **`app-build`: the compile gate that runs first (main, 2026-12-23).** The app is the one project this machine cannot
  build, and every static gate reads text instead of compiling it, so two runs were burned on a type error nothing local
  could see. A new job compiles `Downseed.App` and nothing else, on Windows, before anything else starts; every other job
  now declares `needs:` on it, so a run with code that does not compile dies in two minutes instead of twenty.
- **The empty range, shown (defect 4).** The series picker's two boxes, its press and the line that answers an empty
  range are held on the shell, so the walk can type numbers the season does not have, press, and read the sentence back:
  `series: empty range says="لا توجد حلقات في هذا المدى داخل هذا الموسم." visible=yes boxes stay="9001/9002"` with
  `sw-22-range-empty.png`. The walk then puts the season back with a range wide enough for every episode.
- **Frames and lines for defects 5 and 6 from the same walk.** The film page step now finds the star, presses it, notes
  `film: star pressed, marked … -> …` and the name it carries, takes `sw-20-film-star.png`, and puts the mark back so the
  walk never leaves something on the person's list. A new step empties the marks, opens the favourites page, notes the
  title, the body sentence and the press, takes `sw-21-favorites-empty.png`, presses it, and restores the marks.
- **The clipboard walk: a frame and a line from the same run.** `ui-walk-screens` now scrolls the settings card to the new
  switch, takes `sw-18-clipboard-setting.png`, notes the switch's state and both sentences, then puts a link on the
  clipboard itself and waits for the field to fill - `clipboard: field=filled says="…"` with
  `sw-19-clipboard-filled.png` right after it. A feature that acts on the clipboard is the one that has to be shown
  working, not argued for.
- **The Jump List on the taskbar button (feature 3, second half).** The button now carries two tasks, in the app's own
  words: «افتح مجلد التحميل» (`--open-folder`) and «إيقاف الكل» (`--stop-all`). Written once at launch through
  `ICustomDestinationList`, because the app is unpackaged and the WinRT JumpList type needs an app identity; every call
  is wrapped, and the log line says whether the shell took it - `jumplist: tasks=2` or `jumplist: failed … 0x…`, since a
  Jump List nobody can see is the one feature that fails in silence. The taskbar progress bar was already built and
  wired to the same totals the sidebar prints.
- **«نزّل بـDownseed» in the Explorer menu (feature 2).** Right-clicking a folder - or the empty space inside one -
  offers the app, and the folder that was pressed becomes the download folder for that launch and is saved, so the next
  launch from the Start Menu still remembers it. Written under HKCU, never HKLM: the person's own menu, no elevation,
  and `uninsdeletekey` on every entry. The install check now reads the label and the command after the install and
  fails if either is missing, and fails again if the uninstall leaves either key behind.
- **The clipboard watcher (feature 1).** With the window in front and the setting on (it is on by default), a link
  copied anywhere is taken only when `ClipboardWatch.Decide` accepts it - a page from the site the app reads, or a
  direct file address - and it goes into the link field, never into a download: the press stays the person's. A new
  settings row, «التقاط الروابط من الحافظة», turns it off, and `Diag` logs `clipboard: filled host=… length=…` so a run
  can show it working. The helper sentence is main's (2026-12-23); the label «التقاط الروابط من الحافظة» is still mine.
- **The loss measured in seconds, at two speeds.** Main's decision on 2026-12-23: the map is not written per chunk, because
  a flush per chunk slows a slow disk for a loss that is already small. The kill-resume step now repeats the kill against
  a local range server at 12 MB/s and at 2 MB/s and prints the loss in seconds, which is the number that has to stay
  put. Locally at 2 MB/s a kill at 8,388,608 bytes left 7,929,856 recorded - 0.23 s lost, not more.
- **The kill-resume step measures the loss the way it can be measured.** On the real site 53 MB arrive in a fraction of a
  second, so "the record held 3% of the file" says nothing about how much time a kill costs - the honest number is the
  bytes the record had not written yet. The step now prints that, compares the resumed file's sha256 with the hash of the
  plain download the same run made, and repeats the kill against a local range server paced to 12 MB/s, where the ratio
  does mean something.
- **The clipboard rule, before the watcher that uses it (feature 1, first step).** `ClipboardWatch.Decide` is the one
  place that says what the clipboard may start by itself: a page from the site the app reads, or a file address from
  anywhere, and nothing else. It refuses a paragraph, a list, a page from a site the app cannot read (the door's own
  rule), the same link twice, and a link the queue already holds. Seven tests, no window and no clipboard needed.
- **Home and browse.** The site's own rows on the home screen (hero, the editor's pick, most watched, recently added), the
  films and series listings, categories, and the three feed tabs. Cards are one component (`Look.Card`) on every screen.
- **Search.** A search screen with the four ruled states (before typing, searching, no results, failed), recent searches as
  chips, and Ctrl+K from anywhere.
- **The library.** A files page listing every finished download, open or reveal in its folder, double-click or Enter.
- **Groups in the downloads list.** A series is one group with one control; the header's numbers are painted by the same pass
  as the rows', so a header and its members cannot disagree.
- **The row, rebuilt.** Two lines: the title on its own line, the numbers under it. State glyphs, a per-row menu, the keyboard
  route, a live retry countdown, the server mark, a connections line, and a reason that carries the values it names.
- **Series.** An episode picker with seasons, a batch that queues the episodes the person ticked, and a "you have 3 of 8"
  counter that reads the engine's finished files. The picker prices its episodes one page at a time behind a bar that says
  how far it has got («3 من 12») with the press that stops it, and a row whose page came back with nothing carries its own
  retry press instead of a silent gap in the total.
- **Settings, to the spec.** Three cards (التحميل / التطبيق / متقدم), 24px page edge, a 720 cap at the leading edge, a helper
  under every row, and: notifications, speed cap, default quality, connections per file, a start/stop schedule, shutdown when
  done, the language in force named under its button, and the version as the last row of Advanced.
- **Notifications and the tray.** A toast when a download finishes while the app is not in front, with actions that open the
  file or the folder; a tray icon that states the queue; closing hides the window while there is work; a single instance.
- **The schedule and the shutdown countdown.** Two wall-clock times the queue starts and stops itself, and a sixty-second
  cancellable countdown before the machine goes down.
- **The door.** A pasted page from a site this app does not read is refused before a row exists, in place, with its own
  sentence.
- **The update, as a check and not an installer.** A row in Advanced reads the published releases on GitHub (the list,
  not `releases/latest`, so a draft or a prerelease on top does not turn a working check into a permanent failure),
  says whether one is newer than this build, carries a dot when it is, and offers the press that opens that release's
  page. Nothing is downloaded and nothing runs from inside the app: a build with no code signature has no business
  replacing itself (main, 2026-12-23). The repository has no release yet, so the honest answer today is «مفيش إصدار
  منشور على الريبو لحد دلوقتي».
- **The site, one press away.** The app card in Settings carries the site's own address behind a press that opens it in
  the person's browser, for the page the reader refused or the title the search did not find (main, 2026-12-23, item 9).
- **One download, one folder.** The row's menu carries «اختار مجلد الحفظ» for a row that has written nothing, and the
  engine proves the folder (it makes it and writes a probe) before it changes anything; a row with bytes on the disk
  keeps its folder and says why (main, 2026-12-23, item 8).
- **The installer.** `DownseedSetup-<version>.exe`, per user, no elevation, verified by installing, starting, closing and
  uninstalling it in CI. See `docs/INSTALLER.md`.
- **The harness and its servers.** Screenshot modes for every screen, and film modes that drive the app end to end (paste,
  press, watch a file land), with a local site server and a paced file server so CI has a site and bytes without the internet.
- **The gates.** `copy-check` (forbidden words and the twelve-word limit), `placeholder-check`, `resource-check`,
  `handler-check`, `control-accent-check`, `row-field-check`, `api-check` (the window's C# compiled against a stubbed XAML),
  and `tools/gates.sh`, which runs them all in CI's order.

### Changed

- **The type scale** is four sizes (24, 20, 17, 15) with a 15px Arabic floor, from a measured threshold; every size, gap,
  radius and colour in the app now comes from a token in `App.xaml`.
- **The row's column rule** is one function in Core (`RowColumns`), under test, replacing two functions in the window that
  disagreed with each other and with the template.
- **The settings column** is a cap measured from the page, not a window that has not been laid out.
- **The site layer** fetches a page in one place (`PageFetching`) with one rule: a fault is retried, an answer is not.
- **The engine** gained per-host connection policy with a ceiling and a step-down, mirror switching, a typed failure ladder,
  and an integrity gate before a file is named and moved into place.
- **The engine suite** is split into two shards that run side by side: 5m18s for the gate instead of 7m54s.
- **The copy catalogue** was rebuilt sentence by sentence: one sentence per row state, 35 reason codes that had no Arabic,
  and templates with named placeholders so a value cannot go missing.
- **The queue line** is composed of pieces, so a size keeps its unit and a number never splits across the line.
- **Contrast, focus and RTL** were measured and fixed: the focus ring is the app's own red, drawn by the app because the
  system's stayed white through two overrides; the accent halo stops at the sidebar; the checked radio is no longer blue.

### Added

- **The real kill and the resume after it (`--kill-after-bytes`).** The harness can now end its own process mid-download,
  the way Task Manager does, and the `real-download` job runs the whole thing on the real site: kill at 40 MB, open the
  same queue file in a second process, resume from the byte the killed one stopped at, and hash the finished file against
  the plain client's copy.
- **The episode list is one tab stop (a11y 3).** Thirty episodes were thirty tab stops, so a keyboard user pressed Tab
  thirty times to reach the press under the list. The list is now one stop with up, down, Home and End moving inside it
  (`ChipNav.KeyOfColumn`, tested in Core), and left and right are left alone so they carry the keyboard out.
- **The star on the film's own page (defect 5).** The mark lived on the feed's cards and on the favourites page, so the
  one page a person is on when they decide they like a film had no way to say it. The page now carries the star beside
  the film's name, filled when the film is marked, with the favourites page's own two sentences as its name; the shell
  writes the mark and logs `film: favourite=on host=… count=…`.
- **An empty favourites page says how a film gets there (defect 6).** It said «لا يوجد شيء في المفضلة بعد.» and stopped.
  Under it now: «افتح التصفح، واضغط النجمة على أي فيلم ليظهر هنا.» and a press that opens the feed.
- **A range that lands on nothing says so (defect 4).** Typing a range with no episode between its numbers unticked the
  season and said nothing at all; the line under the two boxes now reads «لا توجد حلقات في هذا المدى داخل هذا الموسم.» and the
  numbers stay in the boxes so the range can be widened instead of retyped.
- **The episode scan's race (P1).** Ticking a row while the worker was between its last empty take and its release left
  that episode in the queue with no price, no retry press and a bar that never finished. The queue and the "a worker is
  running" flag now share one lock: the worker re-checks the queue before it releases, and starting it is one decision
  (`TryStartWorker`, `KeepWorkingOrRelease`). Two tests hold it: the window itself, and 1000 episodes from two threads
  where every tick comes out exactly once.
- **The defect hunter's five that were code, not copy.** A release page from the network is only followed when it is
  http(s): `javascript:`, `file:` and `ms-settings:` in a release body are a press that runs something, and that was the
  one path where a string from outside the app became a thing the app opens. A queued row no longer carries a reason code
  with no sentence under an Arabic line. `SetFolderAsync` refuses a relative path (it was resolved against the folder the
  exe sits in), treats a trailing separator as the same folder, and answers "nothing changed" for the folder a row already
  has. And a title's adjective follows the page's kind instead of a word in the title: «فيلم الحلقة الأخيرة» is masculine
  again, and an episode written «حلقه» is feminine.
- **The accessibility critic's four on the new screens.** The film page's quality tiles weld a Latin quality, a dot and a
  size into one string and read «GB 1.2 · 1080p» in Arabic; they draw the catalogue's two pieces now and the tile's name is
  the whole line, not the quality alone. The range boxes in the episode picker were the only spinners built without a
  label, so their edit box had no name and their spin buttons spoke the machine's language; they are named through the same
  helper as every other spinner. The scan bar had no name and was read as «progress bar, 40%» with nothing saying of what.
  And the focus follows the row that moved, so the next arrow moves the row the person is looking at.
- **A move stays inside its group.** The engine's list is flat and the screen groups it, so moving a row up by one walked
  it over a group boundary: [S1E1, S1E2, S2E1, S2E2] with S2E1 moved up came back [S1E1, S2, S1E2] - two rows changed and
  the row the person pressed was not one of them. `MoveAsync` now clamps the target to the row's own group, the command is
  a no-op at the group's first and last row, and three tests pin the order on the screen and in `queue.json`.
- **A restart that picks work back up says so.** The rows start again by design; the screen said nothing. One line, in the
  same place as a notification: «رجّعت {0} تحميل من آخر مرة وبدأتهم.»
- **A row the app has not read yet is on the disk the moment it is made.** A press wrote its row on the screen and
  nowhere else until the first byte, so closing the app between the press and that byte lost the download the person had
  asked for. The engine now takes the row at the press (`AddPendingAsync`), writes it to `queue.json` there, and the read
  that lands fills the same row's link and starts it, so the person sees one row from press to download. Two engine tests
  (written before any byte; back after a restart with its title, quality and state) and a two-launch harness check
  (`downseed-engine pending --phase write|read`) that runs in the link-renewal job. A row that never started comes back
  **queued**, not paused: the person pressed it, and a restart that asked him to press it again would be the queue
  stopping his work. Paused stays for the row that was downloading when the app closed.
- **The home frame was a frame of empty picture slots.** The pictures do arrive on the runner (341 fetches, none failed,
  the first drawn at 2.4 s) - the frame was taken before them. The walk now waits for the first picture, prints
  `poster: first picture=… fill=cards=… with a picture=… still a plate=…`, one line per card with the address it asked
  for and the size it is drawn at, and then takes the frame. The other side is produced rather than waited for: one card
  is asked for an address with nothing behind it, the line says `loaded=no` and the card keeps its plate.
- **A card's title, in one form.** The site writes the episode twice and the subtitle's adjective as it pleases, so
  «مسلسل Bad Monkey الموسم الثاني الحلقة 4 الرابعة مترجمة» sat on one card and a masculine «مترجم» on the next. A
  display pass (`TitleText.Tidy`, eight tests) drops the word for the number the title already carries, writes the
  adjective once, and agrees it with what it describes: an episode is «مترجمة», a film is «مترجم». A title it does not
  recognise is left exactly as the page wrote it.
- **Item 13, the park.** The walk pressed a card, left for Settings, and came back to no row: a card only opens the film
  page, so nothing was ever started. The step now presses the page's own download press once the page has answered, leaves
  before the row resolves, and reads the row back off the list and out of `queue.json` on the way back.
- **Settings copy.** Two lines were rewritten for the same reason and the block they live in was read against the same rule:
  the notifications line said what the app was not doing instead of why («ويندوز في وضع عدم الإزعاج، فالإشعارات متوقفة
  الآن.»), and the update line named the repository, which is a developer's word and not a screen's («لا يوجد إصدار منشور
  حتى الآن.»). The helper lines around them were moved to the same register.
- A reason template read through the plain indexer printed its placeholder («{countdown}») on the screen, and in a window
  that followed the person to Settings. It is built through `Text.Reason` with its value, said in place above the list, and a
  gate now fails the build on any reason template read through the indexer.
- A refused row's sentence never reached the window; the refusal is now taken while the window is still shut and the row says
  it.
- The selection border narrowed the row by four pixels and moved its text.
- The poster never drew, because the artwork was not copied with the app.
- The countdown was said twice.
- The settings column was never sized, because every comparison with NaN is false.
- The row's rate and countdown were lost at 1024; the drop order is the standard's, and it is tested.
- The quality dialog opened on the wrong item; it now obeys the saved default, and says when the default is not offered.
- A cancelled row printed a dash where the size goes.
- **The queue order is the person's.** A row dragged up in the downloads list starts before the rows it passed: the
  list allows the drag, and where the row landed becomes its place among the rows (not among the list's items, which
  carry a header per group), which the engine writes down so a restart keeps it. The row's own menu carries the same move
  as «نقل لأعلى» and «نقل لأسفل» for anyone whose pointer is not the thing they order a queue with, and that command puts
  the rows in the engine's order as it goes: the engine moved and the list kept its old order, so the press changed the
  queue and looked like it had done nothing.
- **Automatic quality where it is chosen.** The film page carries «أعلى جودة متاحة» and «أقل جودة متاحة» beside the
  qualities: pressing one picks that one and marks it the way a tile the person pressed is marked. The saved default
  still decides what opens ticked.
- **The film page.** A card opens the film itself: its poster, its name, every quality the site offered with the size
  it printed, and one press that starts the download. It replaces the press that jumped to the downloads list and
  opened a quality picker over it. A page with episodes still opens the episode picker, by the same check the paste
  bar makes.
- Search results carry the site's own tabs (every result / films / series) and they can be pressed: the pane asks
  the same word again on the chosen tab and the screen repaints under it. They were hidden because a tab that cannot
  be pressed is worse than no tab.
- "Keep" after a lost range is the one answer that carries bytes across a broken transfer, and the file it finishes
  is now compared by SHA-256 with what the server sent. A press that survives closing the app is still a press: the
  row comes back paused and the file it finishes is compared the same way.
- The speed the row shows is now compared in its test against the same ten seconds it measures over, not against a
  shorter slice: two failures were the test describing a different span, not the row being wrong.
- A film paused and resumed could land with a wrong part in it and still read Done at the right size. The file a
  person ends up with after two pauses on four connections is now compared by SHA-256 with the body the server sent
  (`PauseContentSafetyTests`), and the class is named by the CI filter that runs it.
- A row blocked on its folder was refused; it is now moved.
- The disk-space sentence says the folder and the numbers, and is shorter.
- The empty screen's mark, its press and the caret in the search field were each wrong once, and each has a still now.

### Removed

- The hidden WebView2 challenge solver. A check that asks for a person is not answered by a browser nobody can see
  (`docs/cloudflare-session.md` records what was proven and what was not).
- The poster-cache row from Settings (the cache itself stays, at a 60 MB cap). Its four sentences are still in the
  catalogue and are listed as dead in `docs/DEAD-CODE.md`.
- Dead members, twelve doc comments that documented nothing, the package's symbols, and the store assets nothing used.
- The retired type scale, from `STYLE.md`.

### Docs

`docs/ARCHITECTURE.md`, `docs/DECISIONS.md`, `docs/DEAD-CODE.md` and this file; `docs/UX-STANDARD.md` (22 sections, the
rules every screen is measured against), `docs/UX-AUDIT-2026-12-16.md` (the scored audit), `docs/SETTINGS.md`,
`docs/search-and-settings-spec.md`, `docs/COST.md`, `docs/INSTALLER.md`, `docs/cloudflare-session.md`,
`docs/after-tonight.md`, and a README in every module.

### Known gaps

Not defects found after the fact: things that were specified and are not built, or built and not reachable, are listed with
their locations in `docs/DEAD-CODE.md`.

## [0.2.0] - 2026-12-12

The baseline this changelog counts from: the download engine and its queue, the site reader and the quality gateway chain,
the downloads screen with rows and the quality dialog, the settings page, the reason catalogue in both languages, the
accessibility pass (names on every control, a real progress bar, insets), saved settings, the English render, and the first
gates.

## Every change, by commit (from 2026-12-21)

### The queue branch, 2026-12-25 to 12-27 (queue/q9 to queue/q25)

Grouped by what changed rather than one line per commit; the shas in each line are the commits that carry the group, so
the group can still be checked against `git log`. This is the backfill main asked for on 2026-12-26, after the earlier
list was found to cover 42 of the 1452 commits and read as complete.

- **The library's size line, and every number that meets a unit inside an Arabic run** (`edeff80`, `2cc3d6e`): the value is
  its own element pinned left to right, because this renderer ignores the Unicode isolates (measured in `2d08180`), and a
  run now fails when a unit reads before its number. The reader also walks nested inlines and rich text, which is where
  the card's note lives.
- **The pulse, measured instead of photographed** (`ee8ed50`, `4302625`, `a54bb03`, `2cc3d6e`, `6df4146`, `2364865`): two
  frames 400 ms apart, motion forced for exactly those two frames with the line saying so, the running fill marked so it is
  the one and not a style instance the theme dictionary never matches, and finally the fill's own opacity read at each
  frame (`fillOpacity=1.000,0.911 fillMoved=yes`) because a two-pixel diff cannot separate the pulse from the progress bar
  moving beside it. `runningFill` is read when the frame is taken, with the end-of-step reading kept separately, after
  `runningFill=none` turned out to be a download that finished between the frames.
- **The card's note: category, one separator, genre** (`b60b179`, `f6d5df8`, `1c8c277`): drawn as pieces, a piece with no
  words takes its separator with it, and the quality moved to the badge where it belongs instead of being the note's third
  piece. The search card's position is read off the still rather than from the app's own transform, which could not see the
  mirroring, and a CI step now measures that the first result starts at the page's own edge.
- **The retry press is the word and nothing else** (`72a33db`, `2eb75f4`, `5afea69`): the refresh glyph was drawn under the
  word on every failed row; the first fix narrowed it, the second was still wrong because `BoolToVisCollapsed` shows its
  element when the value is false, and the third binds `BoolToVis` so the pause is the only press with a glyph. The line
  that settles it reads the drawn press: `glyph=Collapsed` beside `texts="[]w16vVisible|[حاول مرة أخرى]w118vVisible"`.
- **A parked row survives the app closing** (`ce2fe04`, `d044bac`, `d8ec7c9`, `e8f5a26`, `55d1513`): the park step goes
  through the field's own press, the automation dump masks the host a row legitimately draws, and a second process reads
  the queue file the first one left: `restart: rows=2 parkedRow=yes`. The dump prints any domain as `h1`, because the
  artifact is uploaded and the log-host gate refuses a host name in it.
- **The keyboard lands on the page it belongs to** (`82e8f44`, `18fdf73`, `58c7e36`, `a53c090`): an AutoSuggestBox is asked
  through its own inner text box, which is the control that takes the keyboard, and the walk's check reads that box rather
  than the field's name.
- **The site button and the folder picker are read off the desktop** (`19b328e`, `de9ccb0`, `e63ab4a`, `30efc83`, `2f107f9`):
  neither answer lives inside this app's window. The browser is proved by the address on its own command line compared as a
  hash with the address the app passed (`len=21 ... trimmed=1 matches the app's=yes` - the shell adds the trailing slash),
  and the desktop is photographed with the browser brought to the front. The folder dialog opens in its own host process, so
  the dialog count spans every process and is compared with a baseline taken before the press. The dialog does not take
  synthetic keys on this runner, so the app's half is proved across two processes instead: `--folder-proof set` writes the
  folder through the app's own settings, and a fresh process reads it back and lands a row in it.
- **The language switch and the home rebuild** (`dac427a`, `6df4146`, `578ae3f`): the switch is photographed on the queue and
  on the home, the home still goes through the nav path, and the plate leaves room for the title.
- **The debug borders** (`6df4146`): put back for the stills, because a frame without them cannot show where a row's bands
  actually are.



The rule from main: no change without a line in the same commit. The subjects below are the commits themselves, so the
list can always be checked against `git log`. This section starts on 2026-12-21; earlier work is described above.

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
- Favourites, the recently-opened store with a cap of ten, the row facts (held/held reason/bar tone/open/completion) and `QueueHeld` land in Core, with 27 parity tests (gaps agent patch, merged by hand where the catalogue moved)
- The documentation the delivery requires: ARCHITECTURE, DECISIONS, DEAD-CODE, a README per module and the root README (docs agent patch, merged with this branch's changelog)
- Every async void handler is wrapped: a press that throws is logged, the press state is put back, and the person gets one sentence instead of a closed window; the folder picker refuses a second press (crash agent P1, 2026-12-21)
- The walk presses the folder button twice and narrows the window to 900 while a transfer runs
- The site chain: the /download/ page retries 429 and 5xx instead of reading the error body as the page, and a non-200 after the retries is Refused with the number; the file_gone sentences name the removed file (site agent patch)
- 33 dead catalogue keys removed from both tables; the parity gate is what proves both
- The two summary keys DownloadCount's words come from are back in the catalogue and the method reads them, so the words live in one place; the file_gone sentences stay at the copy limit's twelve words and the site agent's longer sentence waits for main's decision
- The dead code from the review is gone: `ShowPausedBars` and `CompletedRowVm.FolderActionName` removed, the engine no longer references Copy, the challenge seam is written down as intended in D-11, and the four probe classes the crash agent added are named by a CI shard - `engine-test-list-check` caught them, which is the gate dead-code item 4 asked for (no second tool was written)
- `file_gone_all` names the case where every quality is gone, and only when there is no other quality to offer (main's decision, 2026-12-21)
- `LoopbackMany`, the loopback HTTP server, and its only caller `PerfMockAsync` compile only in the shots harness: a listener does not ship in a build a person installs (dead-code item 4)
- The wire line marks the cookie hosts instead of naming them: a run's log carried the site's own name into an uploaded artifact and the upload check failed on it (2026-12-21)
- The downloads page has the phone's two views: a queue and a finished list, each with its own count, and a finished row leaves the queue instead of sitting at the front of it (main, 2026-12-21, gap 4). The finished view says what those rows produced, and its empty state is the library's sentence rather than the first-run one
- A queued row the limit is holding says why it waits: «بيتحمّل ملفين في نفس الوقت», in the row's own sentence and in the name a screen reader reads (main, 2026-12-21, gap 6)
- The walk presses the direct file's own download press and copies the engine's readback lines into its notes: the run of 2026-12-21 called the external path failed while the app was ready for the second press, and the line that closes the readback check never left the runner
- The queue tab is called «الانتظار», main's word, the same weight as «مكتمل» beside it
- A chip that is chosen says so in the name a screen reader hears («{الشريحة}، مختارة»), main's decision 2026-12-21; the help text stays the bare label
- The walk reports the chip control it found and, when it finds none, every button the view holds; its unreachable `if (false)` copy of the chip press is gone
- The episode list takes a range: two boxes («من» / «إلى») and one press beside the season's own toggle, ticking the episodes whose numbers fall between them and nothing else (main, 2026-12-21, gap 5)
- The home carries the person's own trail: the last five titles opened, each a press that opens it again, with a clear press that asks first (main, 2026-12-21, gap 3)
- A favourite keeps the name and the poster beside its address, so the favourites page can draw cards; the file the app wrote before this (addresses only) is still read, so an upgrade does not empty a list (main, 2026-12-21, gap 2)
- A mark never loses the name a card gave it: a press that knows only the address keeps the name and poster this session already learned (main, 2026-12-21)
- The log takes every host name out at the sink: an engine or site sentence that carries a mirror name no longer reaches an uploaded artifact, and the host gate knows the .top mirror it was missing
- The scan and season lines log the length of a site sentence instead of the sentence itself: a sentence is not a field
- A finished row leaves the queue view on the tick it finishes: the list is rebuilt on that edge, because the row changed view without the collection changing (the frame of 2026-12-21 12:11 showed «الانتظار 0» over a finished row)
- The walk treats a ready download button as the scan answering, so a direct file is pressed instead of reported as failed
- The two tab counts are counted from the list the view built, not from the queue behind it, and the queue's line says «مفيش تحميلات شغالة» when the finished view holds rows: one number, one source (main, 2026-12-21)
- A card carries the person's mark: a star at the poster's top corner, filled when the title is marked, pressed to mark or unmark, keeping the name and poster the card knows (main, 2026-12-21, gap 2)
- The walk presses a direct file the fixture site actually serves, and stops asking for the filter chips main took off the screen on 2026-12-20: both were measuring something the runner could not reach
- The tab counts are the rows the views are made of, and the view that is showing is rebuilt from them on the same tick: counting only the built list made the hidden tab read zero (the frame of 2026-12-21 12:49 showed «مكتمل 0» over two finished files)
- The favourites page: a sidebar entry under the library, the marked titles drawn as the feed's own cards with their posters, a mark that takes one off, the catalogue's empty sentence, the first card focused when it opens, and Escape going back (main, 2026-12-21, gap 2)
- The walk marks a card, opens the favourites page, writes the counts it shows, and unmarks so the run leaves the store as it found it
- A card's own menu carries «أضف للمفضلة» / «شيل من المفضلة», so a keyboard can mark a title without the star becoming a tab stop, and the star and the menu item are repainted from the same store (main, 2026-12-21)
- Every film mode writes the queue it opened with as its notes' first line, so the restart step reads the line it greps for instead of the first frame's name (the run of 2026-12-21 12:02 failed on that)
- The walk presses the favourites page's own star, scoped to that page: a search over the whole window found the feed's card behind it, toggled the store and left the page unpainted
- The walk calls the scan handler directly for the external address: the automation Invoke of that button does nothing on the runner, and the log of 2026-12-21 13:28 has no scan line at all
- The walk writes down whether the home draws the person's trail (the heading and the clear press) and how many titles it holds
- The engine writes down whether a chunk's claim was seeded from the disk and from which offset, and where a claim starts when it is made on the wire: the readback of 2026-12-21 14:47 found a stable chunk on disk that disagreed with its claim, and these two lines are what tells a seeding defect from a write one
- A chunk that is not whole has its claim dropped when the row starts again: an interrupted write leaves bytes on the disk the claim never covered, and the readback of 2026-12-21 14:47 failed on exactly the chunk that was in flight when the row was paused
- A readback that disagrees once comes back by itself in a second, as its own sentence promises: the row paused at 100% on 2026-12-21 14:47 with «بنحمّله تاني» and was still paused nine minutes later
- Two engine tests hold the claim rule: an unfinished chunk loses its claim when the row starts again, a whole one keeps it
- The one-body path writes the same claim line as the range path, so a claim that begins mid-chunk is visible whichever way the bytes arrived
- The row a press makes learns the size the page announced before the picker opens, and a person who leaves the downloads screen during the scan keeps the row with its press waiting instead of getting a dialog over a screen he is not on (main, 2026-12-22)
- `ClaimAfterPauseTests` (the two claim tests) existed and no CI filter selected it, so it ran nowhere: the engine-test-list gate went red on the runner for 175e2de and is now green with the class selected in engine-tests-a (2026-12-22)
- The walk now presses a card and leaves the downloads screen at once: it writes down what the row carries when the page lands while the person is away, and frames it (`sw-16-park.png`) - the first frame for the parked press (main, 2026-12-22)
- The external step no longer calls a path failed while the app was waiting for the press: when Enter starts nothing in 15 s the button handler is called, and the note says which path started it (run 50990899740 on 175e2de)
- Motion has one table of durations in `Motion.cs` and the page reveal and the skeleton sweep read from it; `tools/motion-check.py` refuses a duration written at a call site and an animation that never asks `Motion.Enabled`, and it was seen red on both before it went green (main, 2026-12-22)
- The park step presses a card that is actually on the screen: its own point is checked against the window first, because the first attempt clicked (-31641,-31940) on a card below the fold and measured nothing (run 50995021480)
- The running row's fill pulses (0.82 to 1.0, 1600ms, the app's only loop): running rows only, stopped when the window is not focused and when Windows says no motion, and `Motion.Pulse` returns nothing in that case so a call site cannot forget the gate (docs/STYLE.md section 6)
- The park step presses the card with its own Click, not a pointer at a computed point: two runs sent clicks to (-31641,-31940) and (-31498,-31466) because a card inside the feed's horizontal repeater reports an offset, not a point on the window (run 50999198691)
- The files screen asks the disk on every refresh: a finished file deleted outside the app now says «الملف اللي نزل مش موجود على الجهاز» on its own row, with the sentence in its screen-reader name, instead of offering to open something that is not there; the walk deletes one of its own downloads and frames the marked row (main's list, item 4)
- The hero's primary press carries the one coloured glow outside the sidebar (soft red, low intensity, spreading behind it, logged as `hero glow: opacity=0.3 blur=22 offsetY=2`), and STYLE.md section 5 now writes that exception down with its reason instead of banning it (main's decision 2026-12-22, from Hema's approval of the Android hero button)
- The park step presses the first card the view built instead of waiting for a measured one: run 51003388333 found no card with a size in the first twelve and turned the step off by itself, and the pulse now says in the log which of its two reasons left it still (main, 2026-12-22)
- The library header counts what is on the disk: the frame that proved the missing-file row also showed «ملفين · 1.7 GB» over a file that is gone, so the count and the total now leave out the missing rows; the park step presses a film card and writes down what the press did before the screen changes (frame sw-17-missing, run 51007653284)
- The running row's pulse is proven by test where no frame can prove it: `Downseed.Core.MotionPlan` holds the 0.82/1.0/1600ms/auto-reverse recipe and the rule that needs motion, a transferring row and the focused window, the window asks that rule before it builds a storyboard, and three Core tests cover it (the runner reports animations off, so a breathing fill cannot be photographed there - main, 2026-12-22)
- The library line says «ملف واحد موجود · 1.5 GB» (and «ملفين موجودين», «3 ملفات موجودة») when a row in the list reports its file is gone, and keeps its old form when nothing is missing - main's wording, with the forms locked by four cases in LibraryTitleTests (2026-12-22)
- The language switch rebuilds what was built from the catalogue: the group headers take the new Text and repaint, and the home's own top (hero, its press, his panel) is rebuilt on the switch and again whenever the home is shown - a header built once outlived the words it was built from (main's list, item 5)
- The English library line says «1 file on device» / «2 files on device» when a row reports its file is gone, the same words the row itself uses, and only when something is missing (main's wording, 2026-12-22)
- The walk writes down where the keyboard is when the window opens and after every page change: item 7 asks for the focus to land on the current destination and nothing had measured it (2026-12-22)
- The language step reads the view's own words off the elements that carry them (the back press and the hero press) instead of listing every TextBlock, which is the site's Arabic titles too - run 51021788634 could not answer from its own note (2026-12-22)
- The focus change was reverted (85d72d9, dd49325): it hung the window at "window activated" and the shots job drew zero frames even with a bounded parent walk, so it goes back out until it can be done without touching the tree on the layout tick. The measurement stays (the walk still writes down where the focus is), because the defect it found is real: the focus stays in the search field on categories, the library and the settings (runs 51031810524 and 51034936407)
- A run that measures the screen and leaves no frame is now a failure, not a success: the ui-walk, ui-walk-screens and shots jobs each count their own frames and throw when the count is zero (main, 2026-12-22 - two runs stopped at "window activated" with zero frames and the job still went green)
- The focus is asked for again on the low-priority dispatcher tick, after the page's own layout pass: forcing the layout from the navigation (UpdateLayout, runs 51031810524 / 51034936407 / 51042656306) hung the window at "window activated" every time, and the frame gate built minutes earlier caught the third one as "frames: 0 note lines: 0" (2026-12-22)
- The categories page gives the keyboard to its first tile (it is the tiles, not a browse screen, and the old default branch looked for a screen that was not on show), and each navigation now writes down what the focus was when the page asked for it and again a tick later - a page that asks and loses it is a different defect from one that never got it (run 51026823364; main's list, item 7)
- The page asks for the keyboard with FocusManager.TryFocusAsync, the framework's own answer to a control that cannot take focus yet: Focus() on a page that has just become visible answered with nothing and the log of run 51053031464 shows the ask and the tick after it both still in the search field, while the two ways of forcing the layout first hung the window (2026-12-22)
- The keyboard is asked for after the page has its content: the categories page has no tile to focus until RefreshCategories has built them (run 51057952143 logged "the first category is not there"), and the library list is filled by RefreshFiles - so the ask moved below those refreshes (2026-12-22)
- The library gives the keyboard to its empty-state press when the list is collapsed: RefreshFiles hides the list on an empty library and a collapsed ListView cannot take the focus at all (run 51062765699 logged "the library list try=failed"), so the keyboard lands on the page instead of nowhere (main's list, item 7)
- The walk reads the keyboard before it touches anything: closing the search field's suggestion list put the focus back in that field, so a note taken after it measured the walk's own press instead of the app (run 51062765699)
- The library gives the keyboard to its first row's press: the list itself refuses it even when it is showing and holds two rows (run 51067766573: "the library list try=failed" with library=2), and the row's press is what a person can reach anyway (main's list, item 7)
- The page still is taken before the step touches the search field, so the focus ring in the frame is the app's answer and not the walk's own press; a second note reads the focus after the step's presses so the two are told apart (run 51072992453)
- The app writes down where the keyboard is two seconds after each navigation as well as at the ask: the log of run 51078192976 answers "ok" for the library and the settings while the walk reads the search field a moment later, so the question is whether something takes the keyboard back, and the app has to answer it (2026-12-22)
- The library asks for the keyboard again when its first rows arrive: the first visit answered "now=البحث" on a page with no rows and the second answered "now=افتح الملف" (run 51083517229), and the ask happens only on the empty-to-full edge so a download finishing cannot pull the keyboard from under the person (2026-12-22)
- The library asks for the keyboard again when a repaint has moved it out of the page: the list repaints on every finished download, and the row the keyboard was on no longer exists afterwards, so the keyboard fell back to the rail (run 51088876294 has the settings answered and a "two seconds later" naming the search field); the walk up to the page is bounded at 64 steps (2026-12-22)
- The engine-tests-b filter had its closing bracket outside the quoted string since 946ea2d, so PowerShell refused the whole step and the shard never ran a test: the filter reads `...ZZProbeUiMath.)"` again (run 51100101209, which is also the first run that showed ClaimAfterPauseTests passing on the runner)
- FirstBytesTests carries the numbers it saw into its failure: run 51100101209 failed it at 150000 bytes in 693 ms with a verdict and nothing else, and a failure that carries only its verdict cannot be diagnosed from a log (2026-12-22)
