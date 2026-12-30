# MD-b, part 2: Arknights: Endfield, Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax; progress goes into the ledger `.superpowers/sdd/2026-12-29-mdb2-endfield/progress.md` (CLAUDE.md, "Task Tracking"), not into the checkboxes.

> **Build process (project instructions; they win if they change):** every task here is easy work (looks, wording, tests, docs) on Sonnet at Medium without a review of its own, but Task 6 (network, files): Sonnet at Medium with one quick pass on Opus at Low. Code searches, test runs and mechanical edits on Haiku. Batch reviews on Opus at Low after Tasks 3 and 7 and before the pull request. The whole-milestone review (Opus High, at most two rounds) comes with Blue Archive, the last theme.

**Goal:** The user can pick Arknights: Endfield in Settings, dark or light, and every screen of Curio then looks like the game's own menus.

**Architecture:** A third `ThemePack` in `Themes/Endfield/`, beside Curio's and Silver Palace's, the first game theme with two modes. Its rings, dots and height lines are drawn by code or from one mask picture, tinted by tokens, so both modes share them. The theme kit gets one new token. Views stay the same for all themes.

**Tech Stack:** as today (.NET SDK 10.0.405, Avalonia 12, xunit.v3 with Avalonia.Headless). No new package. New font in the app: Google Sans (SIL OFL 1.1). Downloaded on request: HarmonyOS Sans.

**Spec:** `.internal/specs/2026-12-23-new-look-design.md` (**read §5–§12, §15, "Build amendments (MD-b)" and the last chapter before any task**). Drawing: `docs/design/boards/endfield-{dark,light}.html` and `docs/design/pictures/endfield-*.webp`, **redrawn on 2026-12-29 after the game's menus** (`node docs/design/preview.js` serves them). `docs/lessons.md`, the Avalonia parts.

**After this plan:** Blue Archive, with a plan and a pull request of its own.

## What the game looks like (measured 2026-12-29)

Silver Palace took six rounds because its drawing differed from the game. So this time the game was measured first: on the seven screenshots the user sent on 2026-12-23 (main menu, icon row, title screen, loading screen, launcher, website) and on public ones of its settings, depot, upgrade and research screens at 1920 × 1080. None of them is in the repository. The drawings now follow this:

| | The game | Drawing before | Drawing now |
|---|---|---|---|
| Font | HarmonyOS Sans: rendered at the same letter height, its words are as wide as the game's to 1 px in 540 | Onest, 5 % wider, `y` with a hook | Google Sans, 3 % wider, near the same letters |
| Weight | regular and medium everywhere, bold only in the launcher | bold titles | medium |
| Page | `#03080C` to `#161817`, with soft yellow and grey glows | flat `#1F1F1F` | the same gradient and glows |
| Panels and rows | `#292A2C` to `#3A3B3D`, 1 px edge `#4B4C4E`, corners 2 px, panel `#202020` | flat `#2B2B2B` | as the game |
| Section heading | yellow words, yellow bar at the left, thin line under them that ends in short dashes | white words on a hatched dark pill | as the game; black words in the light mode |
| Choice boxes, normal buttons | white pill `#EEECED`, dark words, solid triangle | dark pill, thin arrow | as the game |
| Switches, segments | grey track `#5B5B5B`, white thumb | dark track | as the game, track darker so that the words on it are readable |
| Main button | yellow `#FFF000`, height lines on its right half, a second outline with a gap | plain yellow | as the game; the second outline marks the button Enter presses |
| Place icons | twice as high as the key cap above them, yellow ring as large as the icon, orange `#FF7500` at the upper right corner | 1.7 times, ring much larger | 2 times, ring close to the icon |
| Name of a thing | white on a black strip, thin line with two small squares under it | bold on grey | as the game |
| Behind the header, empty pages | the round black screen of the main menu: dots, thin circles, broken white ring, crosses | height lines | round screen, without the game's ship |

Not as in the game, on purpose: no plates behind the places, the pink, mint and yellow line once only, no tilted yellow marks (all three the user's decisions, 2026-12-23), and no made-up technical text.

## Claude's calls (the user can overrule; list them in the pull request)

1. **Google Sans is built in; the game's font comes on request** (the user's decision, 2026-12-29 15:18 UTC). HarmonyOS Sans is the game's font. It may be used and shipped unchanged, but is not an open licence, which SignPath's free signing for open projects asks of every part. So Curio contains only Google Sans, and asks once, when the user picks Endfield, whether to download HarmonyOS Sans (Task 6). Claude's call: it comes from the OpenHarmony project's resources, where Huawei's own people publish it with its licence beside it, as one file under a release's name. Huawei's own page has it only in a 62 MB archive without a licence, and its terms of use forbid programs to fetch from the site.
2. **Google Sans is cut to Latin, Greek, Cyrillic, punctuation and signs**, about 0.1 MB a weight instead of 2 MB. Its licence reserves no name, so a cut file may keep it. Other scripts come from Windows.
3. **Yellow words only for section headings in the dark mode.** In the light mode they are black (yellow on light grey is 1.1 : 1). Else yellow stays for the main button, the open place and the picked file.
4. **The open place in the light mode** is told by a black key cap and a bold name, because the yellow ring alone is too faint there.
5. **Low windows (under 700 px) get a header of 92 px** instead of 116: places without names, buttons of the lower row as discs. Below 1200 px of width the lower row is discs too.
6. The Tags page keeps its table (spec §7), in rows with the game's edge.
7. The version is 0.3.0; if 0.2.0 has not been released by then, 0.3.0 brings both themes.

## Global Constraints

- **The repository is public.** No picture, logo, icon or lettering of the game, and no screenshot of it, in any commit, not even for a trial. Icons, rings, dots and height lines are Curio's own (`docs/design/boards/`, `contour.png`). Comparisons with the game stay in the project's private folder.
- **The Curio and Silver Palace themes look exactly as before.** A theme never changes what Curio does, nor the order of things.
- Views, controls and view models name no colour, font or theme. "Endfield" stands only in `Themes/Endfield/`, `ThemeList.cs`, `Strings.resx`, tests and docs. A pack uses nothing of another pack's.
- Text at least 4.5 : 1 and icons and outlines 3 : 1 against what is really behind them, in both modes. No text under 12.
- State looks of `/template/` parts are plain styles, never nested in a `ControlTheme`.
- **HarmonyOS Sans is in no commit**, also not in tests: its licence forbids passing it on by itself.
- No `NoWarn`, no `#pragma`, compiled bindings, AOT; addresses as `avares://Curio/…`.
- Motion only as in spec §11; nothing moves when Windows' animation effects are off.
- At most 25 MB more idle memory than the Curio theme; Silver Palace and this theme together at most 3 MB more app size (1.2 MB are used).
- Icon-only buttons have a tooltip and an `AutomationProperties.Name`.
- Every task ends by laying its snapshots beside the drawing at 3 times the size, and fixing what differs by 2 px or more. Snapshot names start with `ef-dark-` and `ef-light-`.
- Existing tests are never loosened to pass. Test runs: the filter named in the task while working, `dotnet test tests/Curio.App.Tests --filter "Category!=Performance"` once at the end of a task, the whole solution in Task 8.

## Review Focus

1. **Light and dark switched while the page is open:** rings, dots, height lines and tiles change with it, none stays in the old mode (Task 2: `The_field_follows_the_mode`; Task 4: `A_tile_follows_the_mode`).
2. **Yellow in the light mode:** nothing that must be seen is yellow on light grey (Task 1: contrast pairs; Task 7: `No_yellow_word_or_mark_on_light`).
3. **White pills in the dark mode, disabled, hovered and as a danger button:** the words stay readable (Task 1: `Pill_words_are_readable_in_every_state`).
4. **Big numbers and long or foreign names:** 500,000 in the key caps at 900 px; a long Russian name on the black strip (Task 2: `Big_numbers_fit`; Task 3: `A_long_name_wraps_inside_the_strip`).
5. **A 3840 px wide window, and 125 % and 150 %:** the header's field has no gap, and 1 px lines stay sharp (Task 2: `The_header_fills_any_width`).
6. **The font's server is slow, gone, or sends something else:** Curio stays usable, nothing wrong is kept or loaded, and the theme stays in Google Sans (Task 6: `Only_the_pinned_file_is_kept`, `A_failed_download_leaves_the_theme_as_it_was`).

## Shared interfaces (the contract between tasks)

**Token (`Themes/TokenKeys.cs`, Task 1)**
- New in `Brushes`: `OnAccentFillBrush`, the words and icons on `AccentFillBrush`. Today `OnAccentBrush` stands on both `AccentBrush` (marks, ticks) and `AccentFillBrush` (main buttons). In Endfield's light mode the first is black with white, the second yellow with black. In Curio and Silver Palace both have the same value.

**The pack (`Themes/Endfield/`)**
- `EndfieldTheme : ThemePack { const string ThemeKey = "endfield"; HasLight => true }`. Name in `Strings.resx`: `ThemeEndfield` = "Arknights: Endfield".
- `RadarField : Control { IBrush? Ink; IBrush? Disk; IBrush? Line; RadarPart Part }`, `enum RadarPart { Header, Page }`: draws dots, circles, broken ring and crosses with `DrawingContext`. No bitmap; its geometries are made once per size. Decoration only: no hit test, no automation peer.
- `ContourLines : Control { IBrush? Ink; Vector Origin; double Zoom }`: the height lines, from `Assets/Themes/endfield-contour.png` as an opacity mask, decoded once for the pack and freed by `Release()`.
- `readonly record struct EndfieldHeaderLayout(bool Low, bool Names, bool Words) { static EndfieldHeaderLayout For(double width, bool art); }`: `Low = !art`; `Names = !Low && width >= 1040`; `Words = !Low && width >= 1200`.

**The font on request (Task 6)**
- `Curio.Online.Downloads.PinnedFile(Uri Address, long Size, string Sha256)`; `PinnedDownload(HttpMessageHandler handler, Version current, TimeProvider? time = null)` with `Task FetchAsync(PinnedFile what, string file, CancellationToken ct)`, over `HttpsFetch.FileAsync`; fails with `UpdateException`.
- `ThemePack`: `virtual OptionalFont? OptionalFont => null`; `sealed record OptionalFont(string Key, string Family, PinnedFile File, Uri Licence)`. `void UseFont(FontFamily? family)` puts it before the pack's own font list, for text and headings; null takes it out.
- `ThemeFonts` (`Services/`): `State(OptionalFont)` = `Missing | Loading | Ready | Failed`, `DownloadAsync`, `Remove`, `event Changed`. File: `fonts/<key>.ttf` beside the app settings file.
- `AppSettings.FontsAsked` : the keys of the fonts the question was answered for.

## File structure

- `src/Curio.App/Themes/Endfield/`: `EndfieldTheme.axaml(.cs)`, `Tokens.axaml` (Light and Dark), `Icons.axaml`, `Shapes.axaml` (templates), `Controls/FolderIcon.axaml`, `Wordmark.axaml`, `RadarField.cs`, `ContourLines.cs`, `EndfieldHeader.axaml(.cs)`, `EndfieldHeaderLayout.cs`, `EndfieldPreviewFrame.axaml(.cs)`, `EndfieldTilePainter.cs`, `RoundNote.cs` (the empty page).
- `src/Curio.App/Assets/Themes/`: `endfield.webp`, `endfield-contour.png`. `Assets/Fonts/`: `GoogleSans-{400,500,600,700}.ttf`.
- `tests/Curio.App.Tests/`: `EndfieldHeaderTests.cs`, `EndfieldScreensTests.cs`; the shared theories take the new pack from `ThemeList` by themselves.

---

### Task 1: Colours, font, icons and ordinary controls

**Files:** create `EndfieldTheme.axaml(.cs)`, `Tokens.axaml`, `Icons.axaml`, `Shapes.axaml`, `Controls/FolderIcon.axaml`, the fonts, `licenses/google-sans-ofl.txt`, `docs/design/icon/cut-font.py`; modify `TokenKeys.cs`, `ThemeList.cs`, both other `Tokens.axaml`, `Themes/Base/{Enter,Buttons}.axaml`, `Strings.resx`, `THIRD-PARTY.md`, `ThemeKitTests.cs`, `ThemeSnapshotTests.cs`.

**Interfaces:** produces the token and `EndfieldTheme`; header, preview frame and tile painter are stand-ins until Tasks 2 to 4, and gone by Task 7.

**Acceptance criteria**
- The font is cut by `cut-font.py` from the files Google Fonts serves; version, SHA-256 of source and result, and licence stand in `THIRD-PARTY.md` and the published notices. The font list ends with the Windows fonts.
- Text sizes and line heights are Curio's; the title is 22, the file's name 20. Headings and names are Medium (500). Nothing is bold but the open place and "Curio" on the start page.
- Dark tokens: page `#0D1011`, raised `#2C2D2F`, hover `#3A3B3D`, field `#000000`, line `#45474A`, text `#F4F4F4` and `#ADADAD`, accent `#FFF500` with `#191919`. Light: page `#E4E4E3`, raised `#FFFFFF`, hover `#E0E0DF`, field `#FFFFFF`, line `#C6C6C5`, text `#191919` and `#5A5A5A`, accent `#191919` with `#FFFFFF`, accent fill `#FFF500` with `#191919`. `AccentFillBrush` is the same yellow in both. A value that fails `TokenKeys.Pairs` moves in lightness only.
- Buttons, combo boxes and text boxes are pills (radius half their height); panels, rows, chips and menus have corners of 2 to 4 px. Combo boxes have the solid triangle. The button that Enter presses has a second outline, 2 px wide after a gap of 2, and height lines on its right half.
- Switches, segments, sliders, check boxes, menus, tooltips, scroll bars (4 px, light on a thin track), progress bars (bracketed ends, a tick at each fifth), expanders, chips: in the game's manner, with no part left in Curio's green or brass.
- Icons are the drawing's: solid blocks with cut corners, on a 40 grid. What it does not draw follows the same manner. Placeholders and window buttons stay stroked. Folders are light card with a yellow foot; a smart folder has a lens.

- [ ] **Step 1: Split the token.** Write `The_words_of_a_main_button_stand_on_its_fill` (every stop of `AccentFillBrush` against `OnAccentFillBrush` 4.5, every pack and mode) in place of today's `OnAccentBrush` check, and point the main and Enter-marked buttons at the new token. Run `--filter "FullyQualifiedName~ThemeKit|ThemeToken|EnterMark|DialogTab"` → PASS, and the Curio and Silver Palace snapshots are the same as before the step.
- [ ] **Step 2: Add the entry to `ThemeList`** with a pack that has only its tokens file; run `--filter "FullyQualifiedName~ThemeKit|ThemeToken"` → the Endfield cases FAIL with the names of what is missing.
- [ ] **Step 3: Write the failing test**

```csharp
[AvaloniaTheory] // dark, light
Pill_words_are_readable_in_every_state(bool dark)
    // Button, Button.danger, ComboBox, ToggleButton.segment: normal, :pointerover, :pressed: words on their own fill >= 4.5;
    // :disabled: seen (>= 2) and different from normal in grey
```
- [ ] **Step 4: Implement** until `--filter "FullyQualifiedName~ThemeKit|ThemeSnapshot|TextCentre|Licence|Localization"` passes. `TextCentreTests` get no wider bounds for this font without the measured number in the ledger.
- [ ] **Step 5: Look** at `ef-*-gallery`, `ef-*-popups`, `ef-*-enter-default` beside the drawing. **Commit** `feat(mdb2-1): Endfield's colours, font, icons and controls`.

### Task 2: The header

**Files:** create `RadarField.cs`, `EndfieldHeader.axaml(.cs)`, `EndfieldHeaderLayout.cs`, `Wordmark.axaml`. Test: `HeaderTests.cs`, `KeyboardOrderTests.cs`, `EndfieldHeaderTests.cs`.

**Interfaces:** consumes Task 1. `ShowsCount` is false; `PageSidebarReach` is 0.

**Acceptance criteria**
- 116 px: light logo plate with a slanted right edge, 240 px wide, the drawn CURIO lettering, the library menu, and the colour line (80 px each of `#F03CC8`, `#35E6B0`, `#FFF500`) under it, nowhere else in the app. The plate stays light in both modes.
- Places: key cap with the count 21 px high, icon 42 px, name; 100 px apart, down to 74 as the window narrows. The open one has the broken yellow ring behind its icon, a filled key cap and a bold name. No plate behind any. What waits is the orange square on its corner with a thin outline, at the icon's upper right.
- Search is a pill; Add files is the yellow pill with the ringed plus and the dark menu disc. Jobs, Review, Check, theme and Settings share one hatched pill, each with a round disc that turns yellow under the pointer. The Jobs ring turns while something runs.
- The black disc of the field begins right of the places, so that no thick line runs behind a name.
- The search box is never narrower than 240. Order, names, commands, tooltips and the library menu are those of Curio's header. Empty parts drag the window, also over plate and field.

- [ ] **Step 1: Write the failing tests** (`HeaderTests` and `KeyboardOrderTests` run the new pack by themselves)

```csharp
Layout_by_width_and_height()   // (1440,art) names, words; (1199,art) no words; (1039,art) no names; (1440,low) only Low
The_spaces_are_the_drawings()  // at 1440 x 900: plate 240 x 116; first cap centred at x 325, y 19; icon 42; search 708..1125 x 10..48; within 1 px
Big_numbers_fit()              // 500,000 files, 1,000,000 tags at 900, 1040, 1440: no cap cut or touching its neighbour
The_header_fills_any_width()   // 3840 at 100, 125, 150 %: field to the right edge, no pixel of the window's own background
The_field_follows_the_mode()   // dark -> light while open: the pixel in the disc goes from #000000 to #FFFFFF
The_colour_line_is_there_once()   // pink pixels only under the plate, on library, Tags, Trash and start page
```
- [ ] **Step 2: Run** → FAIL. **Step 3: Implement.** **Step 4: Look** at `ef-*-header-{1440,1200,1040,900,low}`. **Step 5: Commit** `feat(mdb2-2): Endfield's header`.

### Task 3: The page around the grid

**Files:** create `ContourLines.cs`, `EndfieldPreviewFrame.axaml(.cs)`, `endfield-contour.png` (from `docs/design/boards/assets/contour.png`); modify the pack's styles; `LookChecks.cs`, `PageSnapshotTests.cs`, `InspectorSnapshotTests.cs`, `PanelSnapshots.cs`.

**Acceptance criteria**
- `BackdropTemplate`: the gradient with its three glows, over sidebar and page as one, without a seam at the splitter; no visible steps in it (a fine noise if there are). Light: grey-white with faint lines 3 px apart.
- Sidebar headings: yellow bar 6 × 24 at the window's edge, words in 16 Medium, line with the dashes at its end, the round New folder button above the line. The open folder has a lighter row and a white (light: black) bar.
- Preview: light grey with height lines and the yellow slope, the picture in a 4 px white frame, the file's kind at the upper right. Several files as cards. The file's name on the black strip, up to three lines; the line with two squares; the file name; facts in the edged box in two columns; rating as grey track with a white (light: black) thumb.
- Messages, all three banners, Jobs, Review and Check with something in them and empty.

- [ ] **Step 1: Add the Endfield cases** to `Text_is_readable_on_what_is_behind_it` (page, many folders, few files, each panel, both modes), and write `A_long_name_wraps_inside_the_strip` (80 Russian letters without a space; the strip grows, nothing is cut or leaves the panel at 280 px) and `The_page_has_no_seam_at_the_splitter` (pixels left and right of it differ by at most 3).
- [ ] **Step 2: Run** → FAIL. **Step 3: Implement.** **Step 4: Look** at `ef-*-page`, `-several`, `-nothing`, `-many-folders`, `-900`, `-panel-*`, `-message`, `-banners`. **Step 5: Commit** `feat(mdb2-3): Endfield's page, sidebar and file information`.

**Checkpoint A:** Opus Low over Tasks 1–3. Push.

### Task 4: The grid tile

**Files:** create `EndfieldTilePainter.cs`. Test: `TilePainterTests.cs`, `GridSnapshotTests.cs`, `GridPerformanceTests.cs`.

**Acceptance criteria**
- Cell 164 × 232 (tile 148 × 216, gap 16), square, a faint 1 px edge; a small + in the middle of each crossing of the gaps. The badge is dark with corners of 3 px, 7 px in from the upper left.
- Selected: ring 3 px white (light: black) after a gap of 2, yellow name bar 30 px high with the name and a tick. Hovered: a grey ring. Keyboard focus: an outline outside the ring. All told apart in grey.
- No controls and no geometry made per paint; the name's text layout is kept until file or width changes.

- [ ] **Step 1: Write the failing test** `A_tile_follows_the_mode` (selected tile, dark → light while shown: ring pixel white → `#191919`); the shared painter and performance theories run the pack by themselves.
- [ ] **Step 2: Run** → FAIL. **Step 3: Implement.** **Step 4: Run** also `--filter "FullyQualifiedName~GridPerformance"`: under 8 ms a wheel step and 16 ms a page. **Step 5: Look** at `ef-*-tiles`. **Commit** `feat(mdb2-4): Endfield's tile`.
- [ ] **Step 6: Post pictures** of the real library page in the project thread, dark and light, beside the drawing. Go on meanwhile.

### Task 5: The other screens

**Files:** create `RoundNote.cs`; modify `Shapes.axaml` (`DialogTemplate`, `EmptyNoteTemplate`) and the pack's styles. Test: the snapshot tests of these screens, `EndfieldScreensTests.cs`.

**Acceptance criteria**
- **Dialogs** (all of spec §7's list, Delete permanently, Empty Trash): a 22 px yellow band with height lines on top, title in Medium, square panel. The marked button has the second outline; a danger button is red with the same shape.
- **Empty pages:** the round screen with icon and title in its middle, hint and buttons under it, still inside the disc where they fit. 464, 400 or 340 px wide, as the room allows. In a low window and in the narrow panels icon and text alone, as in Curio. Texts are today's.
- **Tags page:** table, rules strip and group editor in edged rows; group names keep their colours.
- **Start and Opening pages:** the round screen behind the lettering CURIO; the update line and the progress readable. **Settings:** its rows edged, headings yellow. **Tool windows:** Review comparison, Make a thumbnail.

- [ ] **Step 1: Add the Endfield cases** to the snapshot tests and to `Text_is_readable_on_what_is_behind_it`; write `The_round_screen_leaves_room_for_the_buttons` (900 × 560 and 1440 × 900, Inbox empty: nothing overlaps or is cut). Run → FAIL.
- [ ] **Step 2: Implement.** **Step 3: Look** at each, both modes. **Step 4: Commit** `feat(mdb2-5): Endfield's dialogs, empty pages, Tags page and start page`. **Step 5: Post pictures** of these screens in the thread.

### Task 6: The game's font on request

**Built otherwise than written below (2026-12-29, rulings 3 and 10 in the ledger):** the font is the three single-weight files (Regular, Medium, Bold, 0.44 MB) and the licence file of the OpenHarmony **4.0** release, not the variable file of 5.0. The licence forbids changing the font, and the one file could only be drawn in its weights by changing it in memory. The question therefore says 0.4 MB.

**Files:** create `src/Curio.Online/Downloads/{PinnedFile,PinnedDownload}.cs`, `src/Curio.App/Services/ThemeFonts.cs`, `tests/Curio.Online.Tests/PinnedDownloadTests.cs`, `tests/Curio.App.Tests/ThemeFontsTests.cs`; modify `ThemePack.cs`, `ThemeService.cs`, `EndfieldTheme.axaml.cs`, `AppSettings.cs`, the Settings view and its `AppearanceViewModel`, `Strings.resx`, `THIRD-PARTY.md`, design spec §5.3 and architecture spec §10 (one line each).

**The file:** `https://raw.gitcode.com/openharmony/global_system_resources/raw/OpenHarmony-v5.0.0-Release/fonts/HarmonyOS_Sans.ttf`, 342,076 bytes, SHA-256 `72d5adb60242fae60686ca94c27e10b89cb7ed2008531390d3f22ac61ad64593`: one variable font, axis `wght` 40 to 900, Latin and Cyrillic. Licence: `LICENSE_Fonts` in the same release.

**Acceptance criteria**
- **Asked once:** saving Settings with Endfield picked for the first time shows a question: the game's font is HarmonyOS Sans, 0.3 MB, from the OpenHarmony project, under Huawei's licence (a link that opens it), Google Sans is used otherwise. Buttons "Download font" (default) and "Use Google Sans". Either answer is remembered; Esc counts as "Use Google Sans". Never asked at the start of the app, and nothing is fetched without the answer.
- **In Settings**, under the theme list, only while a theme with such a font is picked: one line that says which font is in use, with "Download font", or "Remove" when it is there; while loading a progress line with Cancel; after a failure why, in the words the update line uses, with "Try again".
- When the file is there the open window changes its font at once, without a restart, and at every later start before the window shows. Headings, names and buttons are drawn in the font's real weights 500 and 700, not thickened by the renderer.
- The file is used only when size and SHA-256 are right, checked before each load, not only after the download. A wrong or cut file is deleted and Google Sans shows. Only HTTPS; no cookie, no library data, no user name: the request carries only Curio's name and version.
- Settings names the font while it is used ("prominent notice" of its licence), and `THIRD-PARTY.md` says it is not part of Curio, where it comes from and under what terms.
- Leaving the theme frees the font; removing it while it shows goes back to Google Sans without an error on Windows, where an open file cannot be deleted (load it from memory).

- [ ] **Step 1: Write the failing tests** (no live network: the recorded handler of `ReleaseFeedTests`; the stand-in font is Curio's own Google Sans file with its own size and hash)

```csharp
// Curio.Online.Tests
Only_the_pinned_file_is_kept()          // right bytes: kept; one byte other, too short, too long, empty 200, 404, redirect to http: UpdateException, no file left
The_request_says_only_curio_and_version()
// Curio.App.Tests
Picking_the_theme_asks_once()           // save with Endfield: asked; save again, and after "Use Google Sans" and a restart: not asked; other themes: never
Nothing_is_fetched_without_a_yes()      // handler sees no request at start, at picking, at Cancel of Settings, at Esc
The_open_window_takes_the_font()        // after the download the text's GlyphTypeface family is the downloaded one, in Medium with weight 500
A_changed_file_is_not_loaded()          // one byte changed on disk: Google Sans, file gone, state Missing
A_failed_download_leaves_the_theme_as_it_was()   // state Failed with a reason; Try again works
Removing_goes_back_to_the_built_in_font()
Switching_away_frees_the_font()
```
- [ ] **Step 2: Run** `--filter "FullyQualifiedName~PinnedDownload|ThemeFonts"` → FAIL. **Step 3: Implement.**
- [ ] **Step 4: Look** at `ef-*-settings-font-{ask,missing,loading,ready,failed}`. With the real file, fetched by hand to `/tmp` and never committed: library page and dialog in both fonts, words centred in buttons and nothing cut off; the pictures go to the private folder.
- [ ] **Step 5: Commit** `feat(mdb2-6): the game's font on request`. **Quick review** (Opus Low, one pass).

### Task 7: Beside the game, every screen, and switching

**Files:** `WholeLookScreens.cs`, `WholeLookTests.cs`, `ThemeKitTests.cs`, whatever the comparison finds.

**Acceptance criteria**
- With HarmonyOS Sans loaded, the real app's library page, dialog, Settings and empty Trash lie beside the game's icon row, main menu, settings, depot and upgrade screens at 3 times the size, in the project's private folder. Icon size and place, letter height and weight, colours (by pixel), edges and surfaces are compared one by one; each difference is fixed, or listed with its reason in the ledger. **This comes before the user is asked to look.**
- `WholeLook` runs for the theme in both modes at 900 × 560 and 1440 × 900 (its time before and after in the ledger). No stand-in of Task 1 is left.

- [ ] **Step 1: Write the failing test** `No_yellow_word_or_mark_on_light` (light mode, every `WholeLook` screen: no visible `TextBlock` or `ThemeIcon` has the yellow, but on `AccentFillBrush` or beside a black sign of the same meaning). Extend `Switching_themes_keeps_what_is_open`, `Real_packs_leave_nothing_behind` and `Packs_use_nothing_of_each_other` to all three packs, Endfield in both modes.
- [ ] **Step 2: Run**, fix what it finds. **Step 3: Compare and fix.** **Step 4: Commit** `fix(mdb2-7): Endfield beside the game, on every screen`.

**Checkpoint B:** Opus Low over Tasks 4–7. Push.

### Task 8: Measure, write down, hand over

**Files:** `docs/benchmarks/md-look.md`, `docs/windows-smoke/MDb-endfield.md`, `README.md` with one picture, `docs/pictures/`, `THIRD-PARTY.md`, the design spec (§5.3, §9 and "Build amendments (MD-b)"), `docs/lessons.md`, `docs/backlog.md`, `Directory.Build.props`, `docs/releases/0.3.0.md`.

**Acceptance criteria**
- Release build, same machine, three runs each, Curio and Endfield: grid steps, cold start (< 1.0 s), idle memory, size of the published Linux app. A miss is fixed or reported with its number.
- `MDb-endfield.md` takes about 10 minutes: picking and cancelling the theme, light, dark and Same as Windows, restart without a flash of another look, dialogs' corners, dragging by plate and field, snap layouts, 125 or 150 %, scrolling a full grid with loops playing, a narrow and a low window; downloading the font, once with the network off, and removing it; a question what differs from the game.
- Theme pictures made again from the finished look.

- [ ] **Step 1: Measure and write.** **Step 2: Whole solution's tests and `dotnet publish -r linux-x64`**, no warnings. **Step 3: Commit** `docs(mdb2-8): Endfield measured and documented`.
- [ ] **Step 4: Batch review** (Opus Low) over Task 8 and the Review Focus, fix, then the pull request with Claude's calls, pictures, and what only Windows can show.
