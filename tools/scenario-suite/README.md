# Downseed end-to-end scenario suite

Written against **main at 47a0a13** ("the refusal still compiles: a local renamed, and CS0136 named in the local gate").
Every proof line below was read from that tree, not remembered: `src/Downseed.Harness/Program.cs`,
`src/Downseed.Harness/ServeCommand.cs`, `src/Downseed.App/ShellView.xaml.cs`, `src/Downseed.Engine/DownloadManager.cs`,
`src/Downseed.Engine/Arabic.cs`, `src/Downseed.Copy/Text.cs`.

Three files:

- `suite.py` - the runner. Drives `downseed-engine` (the console harness over the engine), owns its own local servers,
  and writes `scenario-out/suite-results.json` plus one line per scenario.
- `harness-pause-cancel.patch` - everything the suite needs from the harness, against 47a0a13: the `pause` and
  `cancel` verbs, `--pause-after-bytes`/`--cancel-after-bytes` on `run`, `--json` on `resume`, the three serve
  switches, and the row's own answer about which press it offers.
- this file - what each scenario means, and the exact line that proves it passed.

**Measured, not just written.** The engine and the harness are plain `net8.0`, so both build and run on Linux. The
runner has been executed against the real engine at 47a0a13 with this patch applied: S1, S2, S3, S4, S5, S7, S8 and
S11 all passed, with the numbers quoted in each scenario below. What is still unmeasured: S6's `no_space` path (no
small volume here), and the two manual scenarios. The Windows runner is still the first place the suite meets Windows
file paths, the VHD and the window.

## The output vocabulary the proofs are built from

Everything the suite asserts is one of these lines. They come from `Program.cs` (`Print`, `RunAsync`, `ResumeAsync`)
and `ServeCommand.cs`.

A row, once per change, on stdout with `--json`:

```json
{"id":"...","state":"running","statusKey":"...","statusLine":"...","title":"...","quality":"...",
 "bytes":1048576,"bytesFromServer":1048576,"total":8388608,"sizeKnown":true,"speed":...,"eta":...,
 "progress":0.125,"reasonCode":"","reasonArabic":"","integrity":"...","stalled":false,
 "waitingOnClock":false,"attempt":0,"maxAttempts":3,"finalPath":"...","folder":"..."}
```

- `state` is one of `queued`, `running`, `paused`, `done`, `failed`, `canceled`.
- `bytes` is what the row holds on disk; `bytesFromServer` is what **this session** took from the server. They are
  different numbers on purpose: a resume that quietly started over shows the same file and a server count as large as
  the whole download. Every resume assertion below uses `bytesFromServer`, never `bytes`.
- `reasonCode` is the engine's note code (`user_pause`, `interrupted`, `dropped`, `busy`, `no_file`,
  `file_gone_404`, `no_space`, `access_challenge`, ...), the same keys `Arabic.cs` turns into sentences.

Two more lines:

```
resume-from <bytes>
EXIT <state> <statusKey> <reasonCode> <finalPath>
```

Exit codes: `0` done, `2` paused or failed, `3` canceled, `4` timed out, `64` usage, `66` no such row.

The local server (`serve`):

```
serve: http://127.0.0.1:8099/file.bin, 8388608 bytes at 8388608 bytes/s per connection, pattern byte i = i % 251
serve: ready
```

Its body is the pattern `byte i = (byte)(i % 251)`, so a file can be checked by hash without holding a second copy.
`--rate-total` caps the whole server (what a step needs when the transfer must last a known time), `--cut-after N`
drops one connection after N bytes have left the server.

The app's own diagnostic lines (only when `DOWNSEED_DIAG` names a folder, and only the shell writes them):

```
net: changed online=True at=15:42:07.311
net: wake rows=1
engine: <event> attempt=<n> host=<host> id=<id> detail=<detail>
row=<id> state=<statusKey> pct=<n> bytes=<n> fromServerThisRun=<n> name="<the row's accessible name>"
```

## What runs automatically, what needs a person

| # | Scenario | Status | Measured |
|---|----------|--------|----------|
| S1 | Start a download | auto | pass, 8 MB, hash matches |
| S2 | Pause, on a server that can continue and on one that cannot | auto | pass, both halves |
| S3 | Resume continues from the same byte | auto | pass, resume-from 2490368 of 8388608 |
| S4 | The connection drops mid-transfer and comes back | auto (engine) / manual (UI) | pass |
| S5 | Cancel | auto | pass, canceled at 1048576 bytes |
| S6 | Disk full | auto, needs a small volume (script below) | not measured here |
| S7 | Huge file | auto | pass, 200 MB, held 0.9 MiB |
| S8 | Bad link | auto | pass, dropped + no_file, nothing written |
| S9 | Challenge window | manual - needs the real site | manual |
| S10 | Close mid-download | manual - needs the window | manual |
| S11 | Restart and recover the queue | auto | pass, record survived a hard kill |
| S12 | A link that is not there (404) | auto | pass, `no_file` |
| S13 | A file that is gone (410) | auto | pass, `no_file` |
| S14 | The site refusing the link (403) | auto | pass, `refused_pasted` |
| S15 | A page instead of a file | auto | **FAIL: `bad_copy_kept`, nothing saved** |
| S16 | A server that goes quiet after its headers | auto, slow (the guard is 120 s) | not measured here |
| S17 | A folder that cannot be written | auto | pass, `folder_readonly` |
| S18 | A name too long for the folder | auto | pass, the engine fitted the name (199 bytes) |

### The patch this suite needs

`Downseed.Harness` exposes `run`, `list`, `resume`, `probe`, `mirrors`, `serve`. The engine already had
`PauseRowsAsync(only)` and `CancelAsync(id, deleteBytes)`; the console front end never grew the verbs, so a pause and a
cancel could only be done by pressing a button in the window. `harness-pause-cancel.patch` adds:

```
downseed-engine pause <id>  [--queue FILE] [--system]
downseed-engine cancel <id> [--queue FILE] [--delete-bytes]
run ... [--pause-after-bytes N] [--cancel-after-bytes N]
resume <id> ... --json
```

The same patch also gives `serve` the three staging switches (`--refuse`, `--html`, `--stall`) and adds
`canPause`/`canResume`/`canRetry`/`canCancel`/`httpStatus` to the row's JSON, so a scenario can assert the press the
person is offered instead of inferring it from the state.

`pause` and `cancel` answer with the row they left behind: `0` when the engine did it, `2` when it refused, `66` for no
such row. `PAUSE affected=… skipped=… firstSkipped=…` and `CANCEL state=… reasonCode=…` are the lines a test reads.

**Why the press has to come from the process that owns the row.** A `pause <id>` from a second manager restores the
queue first, and a restored row comes back marked as stopped by the machine - so the press lands on a row that is
already `Paused`, keeps the note `interrupted`, and the row ends up saying «اتقطع في نص التحميل، مش بإيدك» about a press
the person made. Measured: `pause <id>` on a live 8 MB transfer gave `EXIT paused paused interrupted`, while
`--pause-after-bytes 1000000` in the owning process gave `EXIT paused paused user_pause` and the sentence «وقّفته إنت».
`PauseAsync` has no branch for a row already in `Paused`, which is the hole that shows. The suite therefore presses with
`--pause-after-bytes`; the verbs stay for the cases where the row is sitting in the queue.

---

## The failure screens, and how each one is staged

Until the serve command learned to answer a path differently, **every path returned the same file**: a request for
`/nope.bin` came back `done` with a good checksum, so no failure screen could be staged and most of them had never been
seen. Three switches fix that, and one server can stage all of them beside a working link:

```
downseed-engine serve --bytes 2097152 --port 8099 \
    --refuse /nope.bin:404,/gone.bin:410,/private.bin:403 \
    --html   /page.html \
    --stall  /slow.bin
```

`--refuse` gives a named path a status instead of bytes, `--html` gives it a 200 with a page instead of a file, and
`--stall` sends the headers and then nothing. Everything not named still gets the file. The banner says what is staged:
`serve: staged /nope.bin=404 /gone.bin=410 /private.bin=403 /page.html=html /slow.bin=stall`.

Measured against the engine at 47a0a13, one row per link, fresh queue and folder each time:

| Screen | Staged as | state | reasonCode | sentence | press offered |
|---|---|---|---|---|---|
| not found | `/nope.bin:404` | failed | `no_file` | مفيش ملف على الرابط ده | resume, retry |
| gone | `/gone.bin:410` | failed | `no_file` | مفيش ملف على الرابط ده | resume, retry |
| refused | `/private.bin:403` | failed | `refused_pasted` | الموقع رفض الرابط | resume, retry |
| **not a file** | `/page.html` (200 text/html) | paused | **`bad_copy_kept`** | الملف اللي نزل مش سليم، بس محفوظ. | resume, retry, cancel |
| stall | `/slow.bin` | running at 75 s, 0 bytes | - | قيد التحميل | pause, cancel |
| folder cannot be written | a folder at mode 500 | paused | `folder_readonly` | وقفنا: مقدرناش نكتب في …؛ التحميل محفوظ | resume, retry, cancel |
| name too long | a 600-character title | done | - | - | - |

Three things that table says and the code does not:

1. **A page is reported as a damaged download.** The engine has `html_page` in its sniffer («الموقع بعت صفحة ويب») and
   `not_a_file` in its copy («السيرفر بعت صفحة ويب بدل الملف»), and neither is what a person gets. They get
   `bad_copy_kept`: "the file that came down is not sound, but it is saved". At that moment `bytes=0`, `total=0`,
   `finalPath=""` and the folder holds no file at all - so the sentence promises a saved copy of something that never
   arrived. S15 asserts the two codes that name the real cause, and fails on 47a0a13.
2. **410 lands in the same screen as 404.** `file_gone_410` is emitted only for a row with an episode page, so the
   "moved" screen cannot be reached from a bare link. S13 accepts `no_file` and says why.
3. **`name_no_room` is not reachable from a long title.** A 600-character title saved fine with a 199-byte name: the
   engine fits the name instead of failing. The screen needs a folder whose own path leaves no room, which is a Windows
   path-length case, not a title case. S18 accepts either answer and records which one happened.

The stall is the one scenario that needs minutes: the engine's guard is `StallTimeout = 120.0`, and after it a stalled
row goes to the connection family (`dropped`, then `no_bytes` after three zero-byte attempts). Before 120 s a row
saying «قيد التحميل» with zero bytes is correct, which is what 75 s of measurement shows.

---

## S1 - Start a download

**Precondition.** Empty queue file and empty output folder. `serve --bytes 8388608 --port <P>` is up.

**Steps.**

```
downseed-engine run http://127.0.0.1:<P>/file.bin --out <F> --queue <Q> --json --timeout 120
```

**Expected.** The row walks `queued` -> `running` -> `done`. The file lands at `finalPath` with length 8388608 and its
byte *i* is `i % 251`. Exit code 0.

**Proof.** The last JSON row has `"state":"done"` and `"bytes":8388608,"total":8388608`, the `EXIT` line begins
`EXIT done`, the process exits 0, and the SHA-256 of the file equals the SHA-256 of the pattern (the runner computes it).

**If it fails.** The first JSON row with `"state":"failed"` carries the `reasonCode`; quote it with `reasonArabic`.

## S2 - Pause

Two halves, because they are two different promises, and the second is the one that costs a person a download.

### S2a - a server that can continue

**Precondition.** `serve --bytes 8388608 --rate-total 400000`.

**Steps.** `run <url> --out <F> --queue <Q> --json --pause-after-bytes 1000000`, then `resume <id> --queue <Q> --json`.

**Expected.** The press pauses the row at about a megabyte, keeps the bytes, says it was the person's own press, and the
resume carries on from that byte.

**Proof.** `PRESS pause at bytes=<N> fromServer=<N>`, then `PRESS result pause affected=1 skipped=0`, then a JSON row
with `"state":"paused"` and `"reasonCode":"user_pause"` (sentence «وقّفته إنت»), then `resume-from <N>` with the same
`<N>`, then `EXIT done`.

Measured: `PRESS pause at bytes=1114112`, `affected=1`, `EXIT paused paused user_pause`, `resume-from 1114112`,
`EXIT done`.

### S2b - a server that cannot continue (no range support)

**Precondition.** A server with no `Accept-Ranges` that ignores a `Range` header. The runner starts one itself; the
harness's own `serve` always supports ranges, so it cannot stand in for this.

**Steps.** Same `run`, same `--pause-after-bytes`.

**Expected.** A pause here would throw the bytes away, so the engine must **refuse** the press and let the row run on.
The row must never say it will continue from where it stopped.

**Proof.** `PRESS result pause affected=0 skipped=1 firstSkipped=<id>`, no row with `"reasonCode":"user_pause"`, and the
row reaching `EXIT done` with every byte it downloaded still in the file.

Measured: `PRESS result pause affected=0 skipped=1 firstSkipped=29437f4c`, then `EXIT done done` with
`bytes=4194304 fromServer=4194304` - the press cost nothing.

**The failure this half exists for.** A row that pauses on a non-resumable server, carries `user_pause` and the sentence
«هيكمّل من مكانه», and then starts from zero on the next resume. That is the press that is supposed to be safe turning
into the thing that loses the download.

## S3 - Resume continues from the same byte

**Precondition.** `serve --bytes 8388608 --rate-total 400000 --port <P>` (about 21 seconds of transfer).

**Steps.**

1. `run <url> --out <F> --queue <Q> --json --timeout 6` - the harness stops at 6 s and shuts the engine down (exit 4).
2. `list --queue <Q> --json` - the row is still in the queue, `state=paused`, `bytes > 0`.
3. `resume <id> --queue <Q> --timeout 120`.

**Expected.** The resume starts from the byte already on disk, the second session fetches only the remainder, the row
reaches `done`, the file hash matches the pattern.

**Proof.** `resume-from <N>` with `N` equal to the `bytes` that `list` reported and `N > 0`; then the final JSON row has
`"state":"done"`, `"bytes":8388608`, and **`bytesFromServer` strictly less than `total`** (about `total - N`). A resume
that started over shows `bytesFromServer == total`, which is exactly what this line is here to catch.

**If it fails.** A `resume-from 0` means the bytes were given up; the row's `reasonCode` says why
(`part_from_older_build`, `restore_missing`, `stale_part`, `range_lost`).

## S4 - The connection drops mid-transfer and comes back

**Precondition.** `serve --bytes 8388608 --rate-total 400000 --port <P>` (fixed port, so the server can be put back on
the same one).

**Steps.**

1. Start `run <url> --out <F> --queue <Q> --json --timeout 120` and let it run until `bytes > 0`.
2. Kill the `serve` process.
3. Wait 4 seconds, restart `serve` on the same port.
4. Let the row finish.

**Expected.** With the server gone the row stops and says so; when the server is back the row tries again on its own and
finishes; nothing on disk is lost; the file hash matches the pattern.

**Proof.** While the server is down, a JSON row with `"state":"paused"` and `"reasonCode":"dropped"` (a host that
answered and then refused gives `"busy"` instead). After the restart: `EXIT done`, `"bytes":8388608`, file hash matches.

**Manual UI variant (the one the app owns).** Same cut, but through the window with the adapters: the app writes
`net: changed online=True at=...` and then `net: wake rows=<n>`; a row waiting on the connection is woken, and the wake
is visible as a new `engine: ... attempt=` line for that row's `id`. A row parked because the **site** refused must not
be woken: the same `net:` lines appear and `net: wake rows=0`, with no new `engine:` line for it. (Measured on a06ce0d
and re-confirmed on 65eff16.)

## S5 - Cancel

**Steps.** `run <url> --out <F> --queue <Q> --json --cancel-after-bytes 1000000`.

**Expected.** The row stops at once, `state=canceled`, the bytes it already had stay on disk, and the row says one
final thing. It must not keep a sentence promising another attempt.

**Proof.** `PRESS cancel at bytes=<N>`, a JSON row with `"state":"canceled"`, exit code 3, and a `reasonArabic` with no
«بنحاول» in it. Measured: `EXIT canceled canceled cancel_kept`, sentence «اتلغى، والبايتات اللي نزلت محفوظة», 1048576
bytes kept.

**Careful with the part file's length.** The part is preallocated, so after a cancel at 1 MB the file on disk reads as
the full 8 MB. Judge what was kept by the row's `bytes`, not by the file's length.

**The defect this catches.** Found on 2026-12-15: a cancelled row kept the reason from the cut and read «ملغى» over
«النت قطع؛ بنحاول تاني لوحدنا» - a promise of another attempt on a row that will never make one.

## S6 - Disk full

**Precondition.** A volume too small for the file. The workflow makes one:

```powershell
# a 96 MB virtual disk, mounted as D:
$vhd = Join-Path $env:RUNNER_TEMP 'small.vhd'
$script = @"
create vdisk file="$vhd" maximum=96 type=fixed
select vdisk file="$vhd"
attach vdisk
create partition primary
format fs=ntfs quick label=SMALL
assign letter=D
"@
$script | diskpart
```

**Steps.** `run <url> --out D:\dl --queue <Q> --json --timeout 180` against `serve --bytes 209715200`.

**Expected.** The row stops with the disk's own reason, does not pretend to have bytes it could not write, and does not
leave a part file that claims more than the volume holds. `D:` keeps a little free space.

**Proof.** A JSON row with `"reasonCode":"no_space"` (the sentence is «مفيش مساحة في D:\dl. فضّي شوية.») and exit 2.
The part file's length is at most the free space the volume had, and the row is still resumable once space exists.

**If it fails.** A row that ends `done` on a full volume, or one whose `bytes` exceeds what the volume held, is the bug
this scenario exists for.

## S7 - Huge file

**Precondition.** `serve --bytes 209715200 --rate-total 41943040 --port <P>` (200 MB, about 5 s).

**Steps.** `run <url> --out <F> --queue <Q> --json --alloc --timeout 600`.

**Expected.** The transfer finishes, the file is exactly 200 MB and hashes to the pattern, and what the process holds
after a forced collection stays well under the file size.

**Proof.** `EXIT done`, `"bytes":209715200`, file hash matches, and the `ALLOC held <x> MiB after a forced collection`
line is under 250 MiB. `ALLOC allocated` will be larger and that is expected - it is a running total, not a footprint.

## S8 - Bad link

Two sub-cases, both auto.

**(a) Nothing listening.** Point `run` at `http://127.0.0.1:<a closed port>/file.bin`, with a short `--timeout`.
**Proof:** some row carries a `reasonCode` from the connection family (`dropped`, `no_bytes`, `busy`), nothing is
written to the output folder, and no row reaches `done`. The harness's own timeout ends this run: a connection failure
is retried on a ladder (8 s, 72 s, 142 s), so waiting for the engine to give up would put minutes into a suite for a
question the row's sentence already answers.

**(b) The address answers 404.** The runner serves 404 on every path from its own listener.
**Proof:** a JSON row with `"reasonCode":"no_file"` (a series episode row uses `file_gone_404` instead), exit 2, and
nothing left in the output folder. The sentence is «وقفنا: مفيش ملف بالرابط ده.»

## S9 - Challenge window

**Status.** MANUAL. It needs the real site, and the app is the only thing that can open the challenge. `windows.yml`
already has the experiment (`mode=shots`, "The challenge experiment"), which answers a different question (does a
`cf_clearance` cookie work from a plain `HttpClient`); this scenario is about what a person sees.

**Steps.**

1. Paste a link the site answers with its managed challenge.
2. Watch the window.
3. Read `%DOWNSEED_DIAG%\downseed.log` and `scenario-out/challenge-notes.txt`.

**What a human must see.** The window shows that the site is asking for a step, not a dead "failed" row; the row does
not retry forever in the background; and once the challenge clears the download continues by itself, or the row says
plainly that it needs the person.

**Proof.** `"reasonCode":"access_challenge"` on the row, whose sentence is «الموقع طلب تحقق. جرّب تاني بعد شوية أو
افتح اللينك في المتصفح.», plus the probe's own notes: `challenge:` lines and `earned=yes|no`. A row that reaches
`access_challenge` and then keeps counting down to a retry is a fail: the site asked for a person, and the row must say
so and stay put.

Two codes sit next to each other here and mean different things, so the run must say which one it got:
`access_challenge` is "the site asked for a verification check"; `needs_the_person` («مش بينزل من هنا؛ افتح الرابط
وحمّله بنفسك.») is "this link cannot be downloaded from the app at all". A row that shows the second when the first is
true sends the person to the browser for nothing.

## S10 - Close mid-download

**Status.** MANUAL at the window (the engine half is S11, and that one is automatic).

**Steps.**

1. Start a download that lasts at least a minute.
2. `taskkill /F /IM Downseed.exe` mid-transfer.
3. Relaunch the app.

**Expected.** The row comes back with the bytes it already had, not from zero, and says it stopped because the app
closed.

**Proof.** After the relaunch, a `row=` line whose `state=paused` and `bytes=` equals the last `bytes=` written before
the kill, whose `name="..."` contains «اتوقف لما قفلت البرنامج» (`reason.interrupted`). Then a press of «كمّل» resumes
from that byte, which the next `row=` line shows as `bytes` continuing upward from the same number.

**A run that proves the opposite.** A relaunch that shows `bytes=0`, or `name="..."` containing
«اللي نزل قبل كده من نسخة قديمة» (`part_from_older_build`), is a fail.

## S11 - Restart and recover the queue

**Precondition.** `serve --bytes 8388608 --rate-total 400000 --port <P>`.

**Steps.**

1. Start `run <url> --out <F> --queue <Q> --json` and wait for `bytes > 0`.
2. Kill the `run` process hard (no shutdown, no flush-on-exit).
3. `list --queue <Q> --json`.
4. `resume <id> --queue <Q> --timeout 120`.

**Expected.** The queue file survived a process that never got to say goodbye; the row is there with the bytes it had;
the resume continues from them.

**Proof.** The queue file's own record still holds the row with `bytes > 0`; `list` shows the row (a row that vanished,
or came back with `reasonCode` `restore_missing` or `part_from_older_build`, is a fail); then `resume-from <N>` with `N`
at least the recorded bytes, then `EXIT done` with the file hash matching the pattern. Measured: the record survived with
134920 bytes, `resume-from 134920`, hash matched.

**The kill has to land after a save.** The row's record is written periodically, so the live byte count runs ahead of
it: a run killed with 917504 bytes on screen left a record of 7690, and a resume could only continue from 7690. A kill
inside the first save interval legitimately leaves the record at zero, which is why the runner waits for the record to
hold a byte before it kills. That is not a defect - it is what a durable record costs - but it is why this scenario
waits instead of killing at a fixed time.

---

## Running it

```
python tools/scenario-suite/suite.py --exe <path to downseed-engine.exe> --out scenario-out
```

Useful switches: `--only S1,S4` runs a subset; `--small-volume D:\` turns S6 on; `--timeout-scale 2` doubles every
scenario deadline for a slow runner.

Apply the patch first: `git apply harness-pause-cancel.patch`. The runner prints one line per scenario:

```
S4  PASS    the row said dropped, then finished from the byte it had (bytes 3227648, fromServer 5160960)
S6  BLOCKED no --small-volume given: the disk-full scenario needs a volume too small for the file
```

and writes `scenario-out/suite-results.json` for the workflow to read. Any `FAIL` makes the process exit 1, so a CI
step fails on it without parsing anything. `MANUAL` and `BLOCKED` do not fail the step.

### Wiring it into the gate

`windows.yml` owns the gate; this is the shape of the job, for whoever owns that file:

```yaml
      - name: Publish the engine harness
        run: dotnet publish src/Downseed.Harness -c Release -r win-x64 --self-contained false -o harness
      - name: The end-to-end scenarios
        shell: pwsh
        run: |
          python tools/scenario-suite/suite.py --exe harness\downseed-engine.exe --out scenario-out
      - name: Keep the suite's own record
        if: always()
        uses: actions/upload-artifact@v4
        with:
          name: scenario-suite
          path: scenario-out
```

## What this suite deliberately does not do

- It does not drive the window for the automatic scenarios. The engine is where the states, the bytes and the reasons
  live, and the console harness prints exactly the rows the window draws. S2, S5, S9 and S10 are the ones that genuinely
  need a person or a window, and they say so.
- It does not assert on `statusKey` strings, which are presentation and change; it asserts on `state`, `reasonCode`,
  byte counts and file contents.
- It does not treat `bytes` and `bytesFromServer` as the same number anywhere. Every resume claim is made with
  `bytesFromServer`, which the engine keeps on the row in memory and does **not** persist: a restored row starts its
  counter at zero, so the number means "what this session took" and nothing else. The queue record's `bytes` is the
  other number, and it is what a restart can continue from.
