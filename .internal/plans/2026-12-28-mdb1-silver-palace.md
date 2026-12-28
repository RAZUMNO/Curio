# MD-b, part 1: Silver Palace and the Theme Picker, Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax; progress goes into the ledger `.superpowers/sdd/2026-12-28-mdb1-silver-palace/progress.md` (CLAUDE.md, "Task Tracking"), not into the checkboxes.

> **Build process (project instructions; they win if they change):** every task here is easy work (looks, wording, tests, docs) on Sonnet at Medium without a review of its own, except Task 3, which touches the order of settings writes and gets one quick Opus pass at Low. Code searches, test runs and mechanical edits on Haiku. Batch reviews on Opus at Low after Tasks 3 and 7 and before the pull request. The whole-milestone review (Opus High, at most two rounds) comes with the last of the three themes.

**Goal:** The user can pick Silver Palace in Settings, and every screen of Curio then has that look, without a restart and as fast as before.

**Architecture:** Silver Palace is a second `ThemePack` in `Themes/SilverPalace/`, beside Curio's. First the theme kit learns the few things that Curio's own look never needed (own text sizes and heading font, filled icons, notched shapes, a picture behind the page, a header that shows the count). Views stay the same for both themes.

**Tech Stack:** as today (.NET SDK 10.0.405, Avalonia 12.2.1, xunit.v3 with Avalonia.Headless). No new package. New fonts: Ysabeau Office, Oranienbaum (both SIL OFL 1.1).

**Spec:** `.internal/specs/2026-12-23-new-look-design.md` (**read §5–§12, §15 and its last chapter, "What a new theme pack must supply", before any task**). Drawing: `docs/design/boards/silver-palace.html` and `docs/design/pictures/silver-palace*.webp` (`node docs/design/preview.js` serves the board). `docs/lessons.md`, the Avalonia parts.

**After this plan:** Arknights: Endfield, then Blue Archive, each with a plan and a pull request of its own.

## Claude's calls (the user can overrule; list them in the pull request)

1. **Text is one or two sizes larger than in the Curio theme** (body 16, not 14), as the board draws it. Spec §5.1 wanted one set of sizes, but this font is small: its lower-case letters are 0.41 of the size, Golos Text's 0.53 (measured), so 14 looks like 11.
2. **The bright horizon at the bottom of the page never lies behind text** (white on it is 1.8 : 1). It shows under the grid and behind the sidebar's key plate. When folders fill the sidebar to the bottom, the sidebar ends dark.
3. **The count stands in the medallion** above the raven and not again beside the title. Below 1100 px of width, or 700 of height, the medallion goes and the count is beside the title, as in Curio.
4. **Windows lower than 700 px get a low header** (104 px, not 152): no raven, icon and name of a place on one line.
5. **The curls of a dialog's silver frame stay inside its window.** On the board they reach past it, which needs a see-through window.
6. The Tags page keeps its table (spec §7), on a dark plate.
7. The version is 0.2.0. If 0.1.5 has not been released by then, 0.2.0 brings its fix too.

## Global Constraints

- **The repository is public.** No picture, logo or lettering of a game, no font whose licence does not allow shipping it in a public repository (whether a game uses the font too does not matter), and nothing of the supplied city picture, in any commit, not even for a trial. The raven, gold, stars, rosette and lettering come from `docs/design/boards/assets/` and are public domain or made for Curio.
- **The Curio theme looks exactly as before.** A theme never changes what Curio does, nor the order of things.
- Views, controls and view models name no colour, font or theme (`WholeLookTests.Views_name_no_colour_font_or_theme`). "Silver Palace" stands only in `Themes/SilverPalace/`, `ThemeList.cs`, `Strings.resx`, tests and docs.
- Text at least 4.5 : 1 and icons and outlines 3 : 1 against what is really behind them. No text under 12.
- No `NoWarn`, no `#pragma`, compiled bindings, AOT; addresses as `avares://Curio/…`.
- Motion only as in spec §11; nothing moves when Windows' animation effects are off.
- At most 25 MB more idle memory than the Curio theme; the whole of MD-b at most 3 MB more app size.
- Icon-only buttons have a tooltip and an `AutomationProperties.Name`.
- Every task ends by looking at its snapshots beside the board, and fixing what differs. Snapshot names start with `sp-`.
- Existing tests are never loosened to pass. Test runs: the filter named in the task while working, `dotnet test --filter "Category!=Performance"` once at the end of a task.

## Review Focus

1. **Many folders:** names scrolled down to the bright bottom of the page stay readable (Task 5: `Text_is_readable_on_what_is_behind_it`, screen `page-many-folders`).
2. **"Light" stored, then Silver Palace, then Curio again:** it is light again, and the stored word never changed (Task 3: `A_night_only_theme_keeps_the_chosen_mode`).
3. **Switching while things are open:** a dialog with typed text, a menu, a message, a selection far down the grid: all restyled, nothing lost (Task 8: `Switching_themes_keeps_what_is_open`).
4. **Big numbers and long or foreign names:** 500,000 files in the medallion and on the ribbons; titles in Russian, Greek and Japanese, which Oranienbaum has only in part (Tasks 4 and 5: `Big_numbers_fit`, `A_title_in_any_script_has_its_letters`).
5. **A 3840 px wide window, and 125 % and 150 %:** sky and gold have no gap or hard seam (Task 4: `The_header_fills_any_width`).

## Shared interfaces (the contract between tasks)

**Theme list (`Themes/ThemeList.cs`, Tasks 1–3)**
- `sealed record ThemeEntry(string Key, string Name, bool HasLight, string Picture, Func<ThemePack> Create)`; `Picture` is an `avares://Curio/Assets/Themes/<key>.webp` address. Keys: `curio`, `silver-palace`.

**Tokens (`Themes/TokenKeys.cs`, Task 1).** The views use them through `DynamicResource`. Curio's values give today's look.
- `TextMetrics`, moved from `Shared.axaml` into each pack: `FontSizeSmall`, `FontSizeSecondary`, `FontSizeBody`, `FontSizeHeading`, `FontSizeLarge`, `FontSizeTitle`, `BodyLineHeight`, `TitleLineHeight`, `InfoNameLineHeight`, `DialogSmallLineHeight`; new: `HeadingFontFamily`, `HeadingFontWeight`.
- New solid brushes: `MessageBrush`, `MessageTextBrush`, `MessageLinkBrush` (pairs: text and link on it, 4.5).
- `Fills`, which may be gradients or see-through: `AccentFillBrush` (main and Enter-marked buttons; every stop against `OnAccentBrush` 4.5), `SidebarFillBrush`, `PageFillBrush`, `PanelFillBrush`.
- `BackdropTemplate`, a `ControlTemplate` for `Backdrop`; Curio's is empty.

**Controls (`Controls/`, Task 1)**
- `FilledIcon { Geometry Data; double Grid = 32; }`: a pack may give it under any icon key that only `ThemeIcon` draws; `ThemeIcon` then fills it instead of stroking it. `Placeholder…`, `PickGeometry` and `Window…` stay stroked geometries, because the tile painter and the caption buttons draw those.
- `PlateShape : Control { IBrush? Fill; IBrush? Stroke; double StrokeThickness; PlateEnd Left, Right; double Depth; double Cut; }`, `enum PlateEnd { Flat, Point, Notch }`. `Cut` takes off the lower right corner.
- `Backdrop : TemplatedControl { bool Art; bool Outside; }`, pseudo-classes `:plain` (Art off) and `:outside` (Start and Opening pages).
- `CardStack`: `CurioCardStack`, moved here and renamed.

**Header (`Controls/IPageHeader.cs`, Tasks 1 and 4)**
- Added: `bool ShowsCount { get; }` and `event Action? ShowsCountChanged`. While true, `LibraryPage` puts the class `countabove` on the title row, which hides `StatusText`.
- `TitleViewModel` gets `int? Count` and `string CountUnit` ("files", "file", "tags", "tag"), raised together with `CountText`; `Count` is null where `CountText` is empty.

**Tests (Task 2)**
- `PackData.PacksAndModes` (key, dark; no light for a night-only theme) and `PackData.Keys`: every theme in `ThemeList`. `LookChecks.Contrast(Window, …)` (Task 5).

## File structure

- `src/Curio.App/Themes/SilverPalace/`: `SilverPalaceTheme.axaml(.cs)`, `Tokens.axaml`, `Icons.axaml`, `Shapes.axaml` (templates and geometries: silver frame, corner curls, lozenge field), `Controls/FolderIcon.axaml`, `SilverHeader.axaml(.cs)`, `SilverHeaderLayout.cs`, `SilverPreviewFrame.axaml(.cs)`, `SilverFrame.cs` (frame that hugs a picture), `SilverTilePainter.cs`, `StarSky.cs`, `Rosette.cs`, `Wordmark.axaml`.
- `src/Curio.App/Assets/Themes/`: `curio.webp`, `silver-palace.webp`, `silver-gold.jpg`, `silver-raven.png`. `Assets/Fonts/`: `YsabeauOffice-{400,500,600,700}.ttf`, `Oranienbaum-400.ttf`.

---

### Task 1: What the theme kit cannot do yet

**Files:** create the four controls; modify `Themes/{TokenKeys.cs,Shared.axaml,ThemeList.cs,ThemeService.cs}`, `Themes/Base/*`, `Themes/Curio/*`, `Controls/{IPageHeader,ThemeIcon}.cs`, `Controls/MessageStrip.axaml`, `Views/{LibraryPage,MainWindow,StartPage,OpeningPage,Sidebar,TitleRow,…}.axaml(.cs)`, `ViewModels/TitleViewModel.cs`. Test: `ThemeKitTests.cs`, `ThemeTokenTests.cs`, `PartsTests.cs`, `PageLayoutTests.cs`.

**Interfaces:** produces everything under "Shared interfaces" but the theme's own files and the test helpers.

**Acceptance criteria**
- Headings (page title, sidebar headings, panel, dialog, tool window and empty page titles, the file's name, the section titles of Settings, "Curio" on the start page) take `HeadingFontFamily` and `HeadingFontWeight`. No other text does.
- `Backdrop` lies behind the panes of the library page (with `Art` from `PageLayout.Art`, which nothing reads today) and behind the Start and Opening pages. The panes use the three new fills. `Border#Sidebar` has the class `keys` while the keys at its bottom show.
- `ThemeService.Toggle` does nothing in a theme without a light version.
- `ts-i9e.6` is done: a missing spacing key is named, and a pack with two modes whose brushes are all alike fails.

- [ ] **Step 1: Save today's pictures.** Run the snapshot tests on the starting commit (`--filter "FullyQualifiedName~Snapshot"`) and copy `artifacts/snapshots` to `/tmp/before`.
- [ ] **Step 2: Write the failing tests**

```csharp
A_pack_has_its_own_text_sizes()            // a test pack with FontSizeBody 16: an open window's TextBlock and TextBox go 14 → 16 on Apply
A_filled_icon_is_filled_and_a_line_is_drawn()   // pixels in the middle of a filled square on grid 32; empty in the middle of the stroked one
Plate_ends_point_and_notch()               // PlateShape 100 x 30, Depth 10: Point leaves (1, 1) empty and fills (1, 15); Notch the other way round
Toggle_does_nothing_in_a_night_only_theme()    // mode, stored word and screen unchanged; Written completes
The_count_moves_to_a_header_that_shows_it()    // stand-in header, ShowsCount true: StatusText hidden, "12 more in All files" still there; false: back
The_title_gives_its_number_and_unit()      // 1 file, 1,234 files, 1 tag, 91 tags; null while CountText is empty
A_missing_spacing_key_is_named(); A_pack_whose_modes_are_alike_fails()
```
- [ ] **Step 3: Run** `--filter "FullyQualifiedName~ThemeKit|ThemeToken|Parts|PageLayout"` → FAIL.
- [ ] **Step 4: Implement.** The change from `StaticResource` to `DynamicResource` for the text metrics is mechanical (about 110 places): Haiku. A resource in the application's own dictionary wins over a pack's, so the moved keys must be gone from `Shared.axaml`.
- [ ] **Step 5: Compare** the new snapshots with `/tmp/before`: every Curio picture is the same, pixel for pixel. Any difference is a bug of this task.
- [ ] **Step 6: Run** the full tests → PASS. Remove `ts-i9e.6` from the backlog. **Commit** `feat(mdb-1): the theme kit takes own text sizes, filled icons, notched shapes and a backdrop`.

### Task 2: Silver Palace's colours, fonts, icons and ordinary controls

**Files:** create `Themes/SilverPalace/{SilverPalaceTheme.axaml,SilverPalaceTheme.axaml.cs,Tokens.axaml,Icons.axaml,Shapes.axaml,Controls/FolderIcon.axaml}`, the fonts, `licenses/{ysabeau-office-ofl,oranienbaum-ofl}.txt`, `tests/Curio.App.Tests/PackData.cs`; modify `ThemeList.cs`, `Strings.resx` (`ThemeSilverPalace` = "Silver Palace"), `THIRD-PARTY.md`, `ThemeKitTests.cs`, `ThemeSnapshotTests.cs`, `TextCentreTests.cs`.

**Interfaces:** consumes Task 1. Produces `SilverPalaceTheme.ThemeKey = "silver-palace"` with `HasLight => false`; header, preview frame and tile painter borrow Curio's drawing until Tasks 4–6 (stand-ins, gone by Task 6).

**Acceptance criteria**
- The fonts are the static files Google Fonts serves, unchanged, with version, SHA-256 and licence in `THIRD-PARTY.md` and the published notices. Oranienbaum is not cut (reserved name). Both lists end with the Windows fonts, as Curio's does; the heading list has Ysabeau Office second.
- Text sizes 13, 15, 16, 20, 28, 34; line heights 21, 32, 26, 20 (body, title, file name, small dialog line); headings weight Normal, because Oranienbaum has no bold and a made-up one looks smeared (seen in a trial).
- Colours are the board's, for both variants the same set. Known to fail and changed: small grey text `#A9AED8` on the brightest blue under text (4.3), and text and tag colours on the board's bright selected blue `#2C49C4` (down to 3.4): `SelectedBrush` is darker, and the open folder keeps the bright band with white text.
- Corners are square. Main and Enter-marked buttons are gold; sliders, switches, check boxes, menus, tooltips, segments (blue when chosen), scroll bars, expanders and progress bars are drawn in the board's manner, with no part left in Curio's green or brass.
- Icons: the board's filled ones for places, Jobs, Review, Check, Settings and Trash; its thin lines for search, plus, arrow, close. What it does not draw (warning, error, sun, moon, placeholders) follows the same two manners.
- Chips have the notch at the left, folders are blue with gilt corners and a star; a smart folder has a lens instead of the star.

- [ ] **Step 1: Turn the pack tests into theories** over `PackData`: tokens, contrast, listed controls, fonts, greys (`Disabled_and_checked_look_different_in_grey`), text centring at all scales. Run → the Curio cases PASS.
- [ ] **Step 2: Add the entry to `ThemeList`** with a pack that has only its tokens file, run → the Silver Palace cases FAIL with the names of what is missing.
- [ ] **Step 3: Implement** until `--filter "FullyQualifiedName~ThemeKit|ThemeSnapshot|TextCentre|Licence|Localization"` passes.
- [ ] **Step 4: Look** at `sp-gallery`, `sp-popups`, `sp-enter-default` beside the board. **Commit** `feat(mdb-2): Silver Palace's colours, fonts, icons and controls`.

### Task 3: The theme choice in Settings (quick Opus review)

**Files:** modify `Views/SettingsSections.axaml(.cs)`, `ViewModels/AppearanceViewModel.cs`, `Themes/ThemeService.cs`, `Shared.axaml`, `Strings.resx`, `docs/backlog.md`; create `Assets/Themes/{curio,silver-palace}.webp` and the test that makes them. Test: `AppearanceTests.cs`, `SettingsWindowTests.cs`, `SettingsSnapshotTests.cs`.

**Interfaces:** `AppearanceViewModel.SelectedTheme : ThemeEntry` (two-way), `string? ModeNote`. Strings: `ThemeHeading` "Theme", `ThemeNightOnly` "Night only", `ThemeNoLight` "{0} has only a night version.".

**Acceptance criteria**
- As `docs/design/boards/settings-appearance.html`: two columns of pictures with names, a tick and a thick frame on the chosen one, "Night only" beside Silver Palace. Room for four; it scrolls in the smallest window.
- Picking applies at once, by click or arrow keys, with the focus staying on the list; Save keeps, Cancel and Esc go back to the stored theme and mode, without the "Discard them?" question.
- With Silver Palace, "Light or dark" is grey, still shows the stored choice, and `ThemeNoLight` stands under it.
- The pictures are screens of the real app with the CC0 sample pictures, 656 × 410, at most 60 KB each. They are made by a test that is skipped unless `CURIO_MAKE_THEME_PICTURES` is set, and made again in Task 9.
- `ts-2t3` is done: Cancel right after the header's theme button leaves screen and file the same, also while the settings file is locked.

- [ ] **Step 1: Write the failing tests**

```csharp
Picking_a_theme_shows_it_at_once_and_cancel_brings_the_old_one_back()
Save_keeps_the_theme_for_the_next_start()          // settings.json says "silver-palace"; a new ThemeService.ApplyStored shows it
A_night_only_theme_keeps_the_chosen_mode()         // light stored → Silver Palace: IsDark, mode word still "light" → Curio: light
Arrow_keys_pick_and_enter_saves()
Every_theme_has_a_picture_that_opens()             // each ThemeEntry.Picture, 656 x 410; HasLight equals the pack's
Cancel_waits_for_the_theme_buttons_write()         // store whose write blocks: after Undo, Stored == what shows == what the file says
```
- [ ] **Step 2: Run** `--filter "FullyQualifiedName~Appearance|Settings"` → FAIL. **Step 3: Implement.** `Undo` waits for the running writes, as `Save` does.
- [ ] **Step 4: Run** the same → PASS; look at `sp-settings`, `sp-settings-curio-dark`, `sp-settings-small`. Remove `ts-2t3` from the backlog. **Commit** `feat(mdb-3): themes can be picked in Settings`.

**Checkpoint A:** Opus Low over Tasks 1–3. Push.

### Task 4: The header

**Files:** create `SilverHeader.axaml(.cs)`, `SilverHeaderLayout.cs`, `StarSky.cs`, `Rosette.cs`, `Wordmark.axaml`, the gold and raven files; move what both headers need from `CurioHeader.axaml.cs` (following the theme, the Jobs ring) into a shared base in `Controls/`. Test: `HeaderTests.cs`, `KeyboardOrderTests.cs`, `SilverHeaderTests.cs`.

**Interfaces:** `readonly record struct SilverHeaderLayout(bool Medallion, bool Raven, bool Low) { static SilverHeaderLayout For(double width, bool art); }`: `Low = !art`; `Medallion = !Low && width >= 1100`; `Raven = !Low && width >= 1200`. `ShowsCount == Medallion`. `PageSidebarReach` is 0, `SidebarRoom` infinite.

**Acceptance criteria**
- Order, names, commands, tooltips, marks and the library menu are those of Curio's header; no theme button. Add files has its arrow part, inside the gold lozenge.
- 72 px of starry sky with lettering, medallion, search, Add files and window buttons; 80 px of gold band with raven, places and Jobs … Settings as plates with a count ribbon. Low: 48 and 56.
- The search box is never narrower than 240: the medallion gives way first (nothing of it lies under the search box's text). Place names hide only when their own row is too full.
- "Something waits" is a mark of its own shape on the plate, not only a colour. The Jobs ring turns while something runs. The open place is the light plate with a blue ribbon.
- Empty parts of the header drag the window, also over the raven, medallion and gold.
- Sky and rosette are drawn from shapes, not shipped as bitmaps; the rosette is drawn once per size and scale and then reused. Gold and raven are decoded at the size they are drawn; `Release()` frees them.

- [ ] **Step 1: Make `HeaderTests` and `KeyboardOrderTests` theories** over `PackData.Keys` (named parts, commands, Tab order, narrow windows), and write:

```csharp
Layout_by_width_and_height()      // (1440,art) all; (1199,art) no raven; (1099,art) no medallion; (1440,low) only Low
Big_numbers_fit()                 // 500,000 files and 1,000,000 tags: nothing cut or overlapping at 900, 1100, 1440
The_header_fills_any_width()      // 3840 wide at 100, 125, 150 %: no pixel of the window's own background in either band
The_count_is_said_once()          // one visible live text with the count at 1440 and at 1000
The_pictures_are_freed_with_the_pack()
```
- [ ] **Step 2: Run** → the Silver Palace cases FAIL. **Step 3: Implement**, then look at `sp-header-{1440,1200,1040,900,low}`. **Step 4: Commit** `feat(mdb-4): Silver Palace's header`.

### Task 5: The page around the grid

**Files:** create `SilverPreviewFrame.axaml(.cs)`, `SilverFrame.cs`; modify the pack's styles; `LookChecks.cs`, `PageSnapshotTests.cs`, `InspectorSnapshotTests.cs`, `PanelSnapshots.cs`.

**Acceptance criteria**
- Backdrop: the board's gradient over sidebar and page as one, without a seam at the splitter; the horizon as in Claude's call 2. `:plain` ends at the dark blue.
- Sidebar: gold headings over a blue line that fades out, the open folder as a notched blue band, the keys on their plate. Title row: the title in Oranienbaum 28. Messages: the light notched strip with dark text and its action as a link. Banners of all three kinds.
- Preview: silver frame with curls and blue shadow, hugging the picture; several files as cards; nothing selected and a file without a picture as an empty frame. Name, lozenge tag box, chips, facts, rating.
- Jobs, Review and Check, with something in them and empty.

- [ ] **Step 1: Write the failing tests**

```csharp
Text_is_readable_on_what_is_behind_it(string key, bool dark, string screen)
    // LookChecks.Contrast: capture the window with every TextBlock at Opacity 0; for each visible, enabled one compare its
    // Foreground with the pixels in its bounds; at most 2 % of them under 4.5. Screens: page, page-many-folders (60 folders,
    // scrolled to the end, keys hidden), page-few-files, tags, trash-empty, settings, each panel. Every theme and mode.
A_title_in_any_script_has_its_letters()   // "Ελληνικά", "Отпуск", "日本の版画" as folder names: no missing glyph in title or name
The_sidebar_ends_dark_without_its_keys()  // pixel at the sidebar's bottom left: horizon with keys, dark without
```
- [ ] **Step 2: Run** → FAIL. **Step 3: Implement**; if a Curio case fails too, that is an old fault: fix the token, or list it in the backlog. **Step 4: Look** at `sp-page`, `sp-page-several`, `sp-page-nothing`, `sp-page-many-folders`, `sp-page-900`, `sp-panel-*`, `sp-message`, `sp-banners`. **Step 5: Commit** `feat(mdb-5): Silver Palace's page, sidebar and file information`.

### Task 6: The grid tile

**Files:** create `SilverTilePainter.cs`; modify `Views/TileStyles.axaml` (a selected tile lies over its neighbours), `GridPerformanceTests.cs`. Test: `TilePainterTests.cs`, `GridSnapshotTests.cs`.

**Acceptance criteria**
- Cell 164 × 212 (tile 156 × 204, gap 8), square, no frame; what fills and what is shown whole is decided by `TileView.Fills`. The badge is a light notched ribbon at the upper right, 4 px past the edge.
- Selected: 5 px silver frame, blue shadow to the lower left, curls at the upper left, name on a light plate with "…". Hovered: a thin silver line. Keyboard focus: an outline with a gap, outside the frame. All three can be told apart in grey.
- No controls and no geometry made per paint; the name's text layout is kept until file or width changes.

- [ ] **Step 1: Write the failing tests:** `A_selected_tile_shows_its_name_and_frame`, `States_differ_in_grey` (plain, hovered, focused, selected, selected and focused), `A_long_name_is_cut_with_an_ellipsis`, `A_file_without_a_picture_shows_its_icon`; `GridPerformanceTests` as theories over `PackData.Keys`, with a case where every tile is selected.
- [ ] **Step 2: Run** → FAIL. **Step 3: Implement.** **Step 4: Run** also `--filter "FullyQualifiedName~GridPerformance"`: under 8 ms a wheel step and 16 ms a page. **Step 5: Look** at `sp-tiles`. **Commit** `feat(mdb-6): Silver Palace's tile`.
- [ ] **Step 6: Post pictures** of the real library page in the project thread, wide and at 900 × 560, beside the drawing. Go on meanwhile.

### Task 7: The other screens

**Files:** the pack's styles and `Shapes.axaml` (`DialogTemplate`, `EmptyNoteTemplate`); snapshot tests of the screens below.

**Acceptance criteria**
- **Dialogs** (all of spec §7's list, and Delete permanently, Empty Trash): dark blue in a silver frame with curls in two corners; the marked button gold with the white outline; square corners that also look right where Windows 11 rounds the window.
- **Empty pages:** the rosette with the title in its middle; hint and buttons under it. The rosette shrinks with the room. In a low window and in the narrow panels: icon and text, as in Curio. Texts are today's.
- **Tags page:** table, rules strip and group editor on a dark plate, group names in their colours.
- **Start and Opening pages:** the starry sky, a small rosette with the raven as the logo, "Curio" in gold; the update line and Settings' Updates section readable.
- **Tool windows:** Review comparison and Make a thumbnail.

- [ ] **Step 1: Add the Silver Palace cases** to the snapshot tests of these screens and to `Text_is_readable_on_what_is_behind_it`; write `The_rosette_leaves_room_for_the_buttons` (900 × 560 and 1440 × 900, Inbox empty: nothing overlaps or is cut). Run → FAIL.
- [ ] **Step 2: Implement.** **Step 3: Look** at each. **Step 4: Commit** `feat(mdb-7): Silver Palace's dialogs, empty pages, Tags page and start page`. **Step 5: Post pictures** of these screens in the thread.

**Checkpoint B:** Opus Low over Tasks 4–7. Push.

### Task 8: Every screen, every size, and switching

**Files:** `WholeLookTests.cs`, `WholeLookScreens.cs`, `ThemeKitTests.cs`.

**Acceptance criteria**
- `WholeLook` runs for every theme; for others than the default at 900 × 560 and 1440 × 900 only, so that CI on Windows does not get much slower (note its time before and after in the ledger).
- No stand-in of Task 2 is left, and nothing of Curio's pack is used by Silver Palace (`Packs_use_nothing_of_each_other`: no file in `Themes/<A>/` names `Themes/<B>`).

- [ ] **Step 1: Write the failing tests**

```csharp
Switching_themes_keeps_what_is_open()   // export dialog with a typed pattern, open menu, message with an action, tile 5,000 selected, sidebar dragged to 280:
                                        // curio → silver-palace → curio; text, selection, scroll place and width as before
Real_packs_leave_nothing_behind()       // A_pack_that_left_is_released_and_not_kept with the two real packs, over a whole library page
Packs_use_nothing_of_each_other()
```
- [ ] **Step 2: Run** → FAIL or PASS, and fix what the walk over all screens finds. **Step 3: Commit** `test(mdb-8): every screen in every theme, and switching between them`.

### Task 9: Measure, write down, hand over

**Files:** `docs/benchmarks/md-look.md`, `Performance/{ColdStartTests,IdleMemoryTests,RealApp}.cs` (a theme to start with), `docs/windows-smoke/MDb-silver-palace.md`, `README.md` with one picture, `docs/pictures/`, `THIRD-PARTY.md`, the design spec ("Build amendments (MD-b)": the calls above; its lists "What a new theme pack must supply" and "What the kit cannot do yet"), `docs/lessons.md`, `docs/backlog.md`, `Directory.Build.props`, `docs/releases/0.2.0.md`.

**Acceptance criteria**
- Release build, same machine, three runs each, Curio before this plan, Curio now, Silver Palace: grid steps, cold start (< 1.0 s), idle memory (Curio within 5 MB of before, Silver Palace at most 25 MB more), size of the published Linux app. A miss is fixed or reported with its number, never hidden by a new limit.
- `THIRD-PARTY.md` and the README say that the themes named after games are inspired by them and not connected with their makers.
- `MDb-silver-palace.md` takes about 10 minutes: picking and cancelling the theme, restart, "Light" and back, dialogs' corners and frame, dragging the window by the gold band, snap layouts, 125 or 150 %, scrolling a full grid with loops playing, a narrow and a low window, memory; a question what looks wrong or generated.
- Theme pictures made again from the finished look.

- [ ] **Step 1: Measure and write.** **Step 2: Full tests and `dotnet publish -r linux-x64`**, no warnings. **Step 3: Commit** `docs(mdb-9): Silver Palace measured and documented`.
- [ ] **Step 4: Batch review** (Opus Low) over Task 8 and 9, fix, then the pull request with Claude's calls, pictures, and what only Windows can show.
