# The byte-exact passing baseline

One run of `save-path-retarget-settings` against a fixture that tells the truth about itself, kept here so a
later red can be told apart from a regression.

- Branch commit: `3bdbf99`, parent `60d7bdc` (the same product source as the diagnostic that failed).
- Run: `49026191653`, one scenario in `batch-rules.json`.
- Clean-download control: a direct press into a good folder landed 262,144 bytes with the server sha256.
- Blocked phase: row paused at `0/262144`, preflight `kind=RetargetsBlockedRow wouldRetarget=True`.
- Press: `route=same state=Done afterState=Done started=True afterBytes=262144`; `route=same` is the app's
  field for "this press reused the existing row", which is what a retarget of a blocked row is.
- Server asked for after the press: episode +1, download +1, filepage +2, gateway +2, file +4, 1,048,576 bytes.
- Media answer: 200, `video/mp4`, `Content-Length` 262144, no `Accept-Ranges`, body hash equal to the fixture's.
- On disk: `<retarget-folder>\<series id>\<series>\<series> - 480p.mp4`, 262,144 bytes, sha256
  `1c3403ed742bb2cc169c8159baf07c91b5ffcbf79cf5c41156fbddc4cf948945`.
- Fixture body: ftyp(24) + moov(116, one mvhd) + mdat(262,004) = 262,144 bytes, which the page advertises as
  "256 KB", so the advertised size and the served length agree.

## Corrections recorded for the next run

- `folder` and `persisted` in `press-outcome.json` are already codes (`asked`, `asked-subfolder`, `other`,
  `unknown`, and `yes`/`no`/`unknown`). They are printed as themselves now. The old remapping turned a
  `persisted=yes` into `other` and hid a fact.
- `appShowsNewFolder` compares the folder's leaf name as well as the full path, because the window shortens a
  long folder to what fits. The old full-path comparison reported "not shown" while the frame showed it.
- A page that names a size the body does not have is a fixture lie: the app refuses the copy as a bad copy and
  every later step measures the lie. The page's size and the served length are now the same number by
  construction.
