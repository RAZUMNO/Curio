# SDD ledger — plan: .internal/plans/2026-12-28-mdb1-silver-palace.md

- Approved: RAZUMNO, decision card, 2026-12-28 22:22 UTC. Branch `claude/project-thread-tr219n`, start commit 0ad18a4.
- Process (project instructions win over the skill): Task 3 is risky (order of settings writes): Sonnet Medium, one quick Opus
  Low pass. All others are easy: Sonnet Medium, no per-task review. Searches, test runs, mechanical edits: Haiku. Batch reviews
  Opus Low after Tasks 3 and 7 and before the pull request.
- Fonts are judged by their licence, not by whether a game uses them (RAZUMNO's question, 2026-12-28).

## Pre-flight scan

| Tasks | Shared | Found |
|---|---|---|
| 1, 2, 3 | `ThemeEntry` | `Picture` names files that only Task 3 makes: ruling 1 |
| 1, 2 | tokens, `FilledIcon`, `PlateShape` | names and types agree; Task 2 gives values only |
| 1, 4 | `ShowsCount`, `Count`, `CountUnit`, `Backdrop` | fits; 4 is the first real user, 1 tests with a stand-in header |
| 1, 5 | `Backdrop`, `Border#Sidebar.keys`, fills | fits |
| 2, 4, 5, 6 | stand-ins for header, preview frame, painter | each replaced in its task; Task 8 proves none is left |
| 2, 3 | `HasLight` | the list's value and the pack's must agree: tested in 3 |
| 3, 9 | theme pictures | made in 3, made again in 9 from the finished look |
| 4, 7 | `Rosette`, `StarSky`, raven | 4 makes them, 7 uses them on empty pages and the start page |
| 5, 7 | `LookChecks.Contrast`, its screens | 5 lists screens that 7 builds: ruling 2 |
| 5, 7 | `SilverFrame.cs`, `Shapes.axaml` | the dialog frame of 7 reuses 5's frame |
| 6, 8 | `GridPerformanceTests`, `WholeLook` | different files, fits |
| each task | its own text | 1: "same pixel for pixel" against new code paths: the check is there. No task contradicts itself |

## Rulings

- Ruling 1: `ThemeEntry.Picture` is added in Task 3 with the files, not in Task 1 — no address may point at nothing — costs
  nothing if wrong.
- Ruling 2: Task 5's readability test runs Silver Palace on the screens Task 5 finishes; the Tags page, the empty Trash and
  Settings join in Task 7 — they have no final look before — costs one late finding if wrong.

## Progress

- Baseline on 0ad18a4 (no ffmpeg in artifacts), 8.5 min: Core 972, Online 173, Data 1954 (11 skipped), App 2939 (43 skipped)
  pass; Media 984 pass, 28 skipped, 1 failed under load (`An_apng_frame_that_lasts_for_hours…`, known from MU and TD).
- Ruling 3: at the end of a task only `Curio.App.Tests` runs whole (8.5 min); the libraries are not touched. The whole
  solution runs in Task 9 and in CI.
- 0.1.5 was released 2026-12-28 22:24 UTC, so 0.2.0 stands on its own.
- Task 1: complete (9e54c3e, easy: no review of its own; new controls and the report read by the controller). 2956 pass. Curio's
  pictures are the same apart from noise: 77 of 453 already differ between two runs of the old code.
  - One token more than planned: `AppNameFontWeight` ("Curio" on the start page is Bold, other headings SemiBold).
  - Carried into Task 5: in narrow windows the right side lies over the grid with `PanelFillBrush`; a see-through fill shows it.
- Task 2: complete (73c6864, easy: no review of its own; gallery and popups looked at by the controller). 3014 pass.
  - Ruling 4: `TextCentreTests` lets Silver Palace's capitals stand up to 1.2 px off the middle (1.6 device px at 200 %), Curio's
    bounds are unchanged — its font puts capitals 0.65 px low and layout rounds to whole px — costs a barely lower label.
  - Skipped: seeing a tokens-only pack fail by name (the failing names were seen in Task 1's tests instead).
  - Carried into Task 5: `PanelFillBrush` is nearly solid (F2) instead of the board's .8, for narrow windows.
- Task 3: built (7adcf09), 3040 pass, 1 (a Tab-stop count, the list is a new stop) corrected after it. Settings pictures looked at.
  Quick Opus Low pass: approved, four Minor. Checkpoint A (Opus Low over Tasks 1 to 3): no Critical, three Important (packs kept
  in memory while a scroll bar or slider shows; close cross unreadable under the pointer; a sentence in THIRD-PARTY.md).
  Fix round A (`fix-a-brief.md`) takes all three and the Minor ones.
  - Carried into Task 7: Start and Opening pages set only `Outside`, `Art` stays true in low windows.
- Fix round A: complete (32f6a76, f6a7c24; diff of `ThemeService` and the report read by the controller). 3059 pass. The leak is
  Avalonia's: parts selected by a ControlTheme's state styles stay subscribed after their template is replaced. **Rule for later
  packs: state looks of `/template/` parts go into plain styles (`Base/States.axaml`), not nested in a `ControlTheme`.**
  - Left: a combo box opened once keeps one old pack until it opens again (one pack, not one per switch).
- Task 3: complete (7adcf09, f6a7c24). Checkpoint A done.
- Task 4: complete (5f1c5c5, easy: no review of its own; pictures at seven sizes compared with the board by the controller).
  3094 pass, 1 corrected after the run. Two flaws go into Task 5 as its first commit: the lower ends of g and j are cut off in
  the place names, the waiting star is cut at the window's edge in the low header.
- Task 5: complete (58644a9, 03bd7fe, easy: no review of its own; page pictures compared with the board by the controller).
  3148 pass. Header flaws fixed in the first commit. Carried into Task 7: `NotYetInSilverPalace` in `PageSnapshotTests` goes.
- Task 6: complete (4a15b9b, easy: no review of its own; tiles looked at by the controller). 3156 pass; worst grid step 9.4 ms (all
  tiles selected, a page; budget 16; Curio 6.4). `GridPadding` is per pack now. Pictures posted in the thread.
- Task 7: built (9fc1c03, easy: no review of its own; all 17 dialogs, empty pages, Tags and start page looked at by the controller).
  3192 pass, 1 (an unused token) corrected after the run. One flaw seen: on the start page a lighter bar with a hard edge lies
  behind the window buttons. Goes into fix round B with what checkpoint B finds.
- Checkpoint B (Opus Low over Tasks 4 to 7): approve after a small fix round; no Critical, two Important (low start logo never
  applied, long counts over the place icons), four Minor. Fix round B (`fix-b-brief.md`) takes all, and Task 8 is done by the
  same implementer after it.
- Fix round B and Task 8: built (ebfa279, a08f275). 3404 pass. WholeLook: 232 tests in 26 s before, 428 in about 55 s now.
  `ThemeService.MakeAnew` reaches into hidden controls to free old packs: shared code, so it gets a quick Opus Low pass.
- Review of `MakeAnew` (Opus Low, measured in five variants): no fault found, but too much code for one pack (about 1 MB, bounded).
  Ruling 5: the simple version of 32f6a76, only during a switch; at most one old pack may stay — less risk of a blank control —
  costs about 1 MB until the hidden panel shows again. Goes in as fix round C before Task 9, same implementer.
- Task 8: complete with it.
- Fix round C and Task 9: built (72d3d76, d950e72, ebebb86). Whole solution on Linux passes but the known APNG test under load (passes
  alone). NativeAOT publish for linux-x64 without warnings. Cold start 343 to 387 ms (Curio), 478 to 504 ms (Silver Palace), idle
  memory 198 to 203 and 205 to 206 MB, size +1.2 MiB, grid steps inside the budgets. New backlog: B-19, B-20.
- Last batch review (Opus Low over Tasks 8 and 9, and the Review Focus): ready after one small fix; one Important (text centring too
  tight for Windows), five Minor. All fixed (6e0bd75 and the commit with this line). The new seam test showed that the gold band was
  drawn 20 px too low, with an edge across it: fixed, pictures made again.
- CI on GitHub's Linux machine: `A_title_in_any_script_has_its_letters` failed, it has no Japanese font. The Japanese name is now
  only asked for where the system has one.
- CI on Windows: two text centring cases failed because the test gave one button Curio's text size in Silver Palace. With the right
  size the text stands within 0.51 px at 100 %, so Ruling 4's bounds are tighter now: 0.6 at 100 %, 1.05 at 125 and 150 %.
  On Windows the red button reads 0.76 at 100 % (Linux 0.51): bounds there 0.85, 1.2 and 1.75 as measured in two CI runs.
- RAZUMNO's Windows look (2026-12-29): spacing differs from the board (counts, lettering, raven, search, Folders line), tag text
  thinner than drawn, plates too dark, dark line in a selected tile. Board and app were overlaid pixel by pixel; fixed, with
  `The_spaces_are_the_drawings` as the test. Cause of most: sizes shared by all packs (`Shared.axaml`) were kept where the board
  differs, and the page's text was Normal where the board says Medium. On purpose not as drawn: plates 76 % dark instead of 88 % and
  the lettering 4 px lower (both asked for), icons 29 px instead of 32 and 36 (long counts would cover them), no colour squares
  in a file's tags (the board has none). Next packs: overlay the board and the app before handing over.
- With it a fault older than this fix: narrowing the window could leave the count under the folder switch in the title row
  (`TitlePanel` was measured but not arranged again). Fixed in the panel.
- RAZUMNO sent a screenshot of the game's menu (2026-12-29, not in the repository): the theme is too purple, the plates look
  different, and the counts should look like the game's "New". Measured: the game's blues lie at hue 210 to 220, ours at 230 to 235.
  All blues of the pack are turned to about 218 at the same luminance, so every contrast stays; the medallion's violet is duller;
  plates are a warm black at 62 % with a light hover; counts and tile badges are cream leaves with two round corners. From here
  on the colours of `docs/design/boards/silver-palace.html` are out of date; its sizes and places still hold.
- CI of 3464b00 failed on Windows in `SvgPreScanTests.A_cancelled_token_stops_the_scan` (not this plan's code): its 20 ms timer
  came after the scan's end on the busy runner. The test now cancels by the scan's own clock, at a fixed read.
- RAZUMNO asked for the counts where the game has them (2026-12-29 09:25 UTC): inside the plate, 3 px down, right edge flush
  (measured: 5 % down, 19 % of the plate high, flush). Plates 64 instead of 62, icons 26, tile badges flush as well.
- RAZUMNO (2026-12-29 09:43 to 09:46 UTC): the icons differ from the game's, adjust whatever else differs, the background is flat.
  Done inline: icons, fonts, painted pictures, plates, red dot (spec, "Build amendments (MD-b)"). Ruling: tile mats are 80 %
  night, no less, so that text on them stays readable on white. Ruling: in fields at 125 and 150 % the capitals stand up to
  1.2 px high, because layout and text both round; at 100 % they are centred.
- RAZUMNO (2026-12-29 13:12 UTC): icons look squashed; larger and higher, counts may cover them. Done inline, Inbox and Trash redrawn
  less wide. Ruling: in a low window the icon stays beside the name, in the middle of the plate; there is no room above it.
