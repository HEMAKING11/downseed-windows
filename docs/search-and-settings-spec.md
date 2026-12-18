# Search's four states, and the settings the walker asked for

Recorded from the flow critic's spec, 15 Dec 2026. Numbers and words here are final; a value not in this
file does not exist. The order of work is: style slice 2, then the one-sentence row, then search, then settings.

## Decisions taken with the spec

- The settings row is 52 with a helper line and 48 without, **for settings rows only**, and that height is owned by
  UX-STANDARD LAY-7 and 23.5 rather than by this file. The download row is `Downseed.Size.Row`. ~~A download row
  stays 45.~~ ~~`Downseed.Size.Row.Tall = 52` is a token.~~ Struck 18 Dec: there is no `Row.Tall` token in the tree,
  and the download row has not been 45 since it was re-measured. 52 anywhere but a settings row is still a defect.

## 1. Search: four states

| State | The line | Under it | Not shown |
|---|---|---|---|
| Before typing | «اكتب اسم فيلم أو مسلسل، وهنلف على الموقع كله.» | «البحث بيلاقي الأفلام والمسلسلات والحلقات.» in muted text | no spinner, no empty grid, no button |
| Searching | «بندوّر على «{query}» في الموقع.» | the previous results stay at 60% opacity and do not respond to a press; with no previous results, three skeleton cards at the card size | no spinner over old results, no empty screen |
| No results | «مفيش حاجة اسمها «{query}» على الموقع.» + «جرّب اسم تاني، أو ابدأ من الجديد.» | one button: «شوف الأفلام الجديدة» | no "0 results", no red (nothing failed) |
| Failed | «البحث مش راجع نتيجة دلوقتي. جرّب تاني.» in `Color.Error` | one button: «جرّب تاني» | never dressed as "no results" |

- The indicator lives inside the search field, and it appears the moment the screen opens.
- «آخر بحث» is local, three at most, drawn as 32px chips; a press starts that search immediately. With no
  history it shows three categories instead.
- History is written when a search starts, not on every keystroke.

## 2. Settings: a «التحميل» card above «متقدم»

| Element | Helper | Shape | Default | The press |
|---|---|---|---|---|
| الإشعارات | نقولك لما التحميل يخلص وانت مش في التطبيق. | switch | on | the first notification asks Windows for permission; if refused, a line in `Error` «الإشعارات مقفولة من ويندوز» + «افتح إعدادات ويندوز» |
| سقف السرعة | أقصى سرعة للتحميل، عشان النت يفضل معاك. | list: بدون / 1 / 2 / 5 / 10 ميجا | بدون سقف | applies to running transfers in under a second, no restart; the queue line says «سقف 2 ميجا/ث» |
| التنظيف التلقائي | يمسح التحميلات اللي خلصت من القايمة بعد المدة. الملفات نفسها مش بتتمسح. | list: مش شغال / يوم / أسبوع / شهر | مش شغال | runs on the first launch after the period, not at the moment; the line says «مسحنا 3 تحميلات خلصت» |
| الجودة الافتراضية | الجودة اللي بنختارها لك أول ما تلزق لينك. | list: آخر جودة / 1080 / 720 / 480 | the last quality used | the quality screen opens with it chosen; when it does not exist, the nearest is chosen and the row says «مفيش 1080p للحلقة دي، اخترنا 720p» |

The four move out of «متقدم». «متقدم» keeps: connections, files at once, quality mode, and its warning.

## Rules that are not negotiable

1. Two-column grid: text `1fr`, control `Auto`, 12 between them.
2. Nothing overlaps. The frame is the judge.
3. No «…» in any text that carries information.
4. The value lives in the control, not in the helper line.
5. Numbers in the Arabic form the catalogue already uses (dual, and the singular from eleven).
