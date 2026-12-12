# The link-handoff smoke

One Windows run proves the paste intake's OS input end to end, with no click done by hand and no site contacted.

```
publish\Downseed.exe --smoke-handoff <dir>
```

The app serves its own fixture on 127.0.0.1, starts a second copy of itself with that link, and checks:

1. the second launch fills the link box, and the second process is gone (one writer, not two);
2. the fixture has been asked nothing before the person's press;
3. the press saves the exact bytes the fixture served: the file on disk is compared with the embedded MP4 by
   sha256, and the embedded MP4 is itself checked against its recorded hash first, so a corrupted fixture fails
   loudly instead of quietly proving nothing;
4. a link arriving over words the person typed asks first, and choosing «سيب اللي مكتوب» leaves the box untouched
   and asks the fixture nothing.

The link travels in the activation only. Nothing is written to the disk to carry it, there is no second channel,
and an activation that arrives without a link is a failed handoff the smoke reports rather than hides.

The run is isolated: the smoke uses its own folder and its own queue file under `<dir>`, so the person's settings,
queue and downloads are never read or written, and the list in every screenshot is empty except for the fixture
row. The fixture is a real MP4 (h264, 64x36, 0.2 s, 1588 bytes) embedded in the app; the only URL that appears in
any screenshot or log line is 127.0.0.1 with an ephemeral port, and the log records its length and whether the box
holds it rather than printing it.

It writes `handoff-smoke.log` and four screenshots (`handoff-1-filled.png` ... `handoff-4-kept.png`) into `<dir>`,
and exits 0 on `SMOKE OK` or 1 on any failed line.

Nothing is registered on the machine, no protocol is claimed, and without the flag the app does none of this.
