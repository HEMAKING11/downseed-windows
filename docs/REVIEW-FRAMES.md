# Review frames

Fourteen PNGs, one per thing to look at, each with a single line of Arabic under the window. The frames are the
app's own Downloads page with seeded rows: same XAML, same row template, same catalogue strings. Three frames
carry something the build does not have yet (the «افتح اللينك» button in variant b, and the two extraction
sentences); their captions say «مقترح».

## The run

After the existing publish step, on the same Windows runner the film already uses:

```pwsh
$dir = (Resolve-Path shots).Path
$frames = Join-Path $dir 'review'
New-Item -ItemType Directory -Force -Path $frames | Out-Null
$exe = (Resolve-Path publish\Downseed.exe).Path
$log = Join-Path $env:TEMP 'downseed-shot.log'
Remove-Item $log -ErrorAction SilentlyContinue
$p = Start-Process -FilePath $exe -ArgumentList @('--review', $frames, '--lang', 'ar') -PassThru
if (-not $p.WaitForExit(180000)) { $p.Kill(); throw 'review run was killed at 180s' }
Get-Content (Join-Path $frames 'review-report.txt') | Write-Host
if ($p.ExitCode -ne 0) { throw "review frames failed: exit $($p.ExitCode)" }
Copy-Item $log (Join-Path $frames 'review.log') -ErrorAction SilentlyContinue
```

Output directory: `shots\review\`.

Expected files, exactly:

```
shot-01.png   variant a, the sentence alone
shot-02.png   variant b, the sentence with «افتح اللينك»
shot-03.png   proposed: before the first byte
shot-04.png   proposed: the same server at 20s, «بطيء»
shot-05.png   proposed: refused, the retry countdown
shot-06.png   a row once bytes move
shot-07.png   a row paused by the person
shot-08.png   first run, empty list
shot-09.png   copy: «(404)»
shot-10.png   copy: «الخادم»
shot-11.png   copy: «لم يكن ممكنًا»
shot-12.png   copy: «اختفى من الرابط»
shot-13.png   the argument for b
shot-14.png   the question
review-report.txt
review.mp4    after assembly
```

## The check, written before the run

Every frame is measured as it is captured, and the run exits 3 if any of these fail:

- the PNG is under 20 KB — a blank or truncated encode;
- the frame has under 200 distinct colours — a flat fill;
- the caption band (bottom 92 rows) has under 300 ink pixels — the caption did not draw;
- variant a and variant b differ by under 200 pixels above the caption band — the button did not draw, and the
  two frames differ only in their captions.

`review-report.txt` carries one line per frame: bytes, ink pixels, stroke count, stroke-width spread, distinct
colours, verdict. A tofu caption (a font without Arabic) is reported as `WARN` from the stroke-width spread:
boxes are all the same width, glyphs are not. It is a warning rather than a failure because the same font
already draws Arabic in the existing film frames; the hard failures are the ones that catch blank.

## The video

```pwsh
if (Get-Command ffmpeg -ErrorAction SilentlyContinue) {
  & ffmpeg -y -framerate 2/7 -i "$frames\shot-%02d.png" -vf "scale=trunc(iw/2)*2:trunc(ih/2)*2,format=yuv420p" -c:v libx264 -crf 20 -movflags +faststart "$frames\review.mp4"
} else { Write-Host 'no ffmpeg on this runner; the PNGs are the deliverable' }
```

1366x768, 3.5 seconds a frame, about 50 seconds, h264 so it plays in WhatsApp without a codec hunt.
