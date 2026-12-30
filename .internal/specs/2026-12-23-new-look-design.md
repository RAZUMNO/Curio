# New look: four themes (design spec)

- **Date:** 2026-12-23 · **Status:** approved (the user merged it as PR 21 on 2026-12-23)
- **Epic:** `ts-8lt` (milestone **MD**, between M2 and M3). Frame: the architecture spec
  (`.internal/specs/2026-12-09-curio-architecture-design.md`), §7, §9, §11 and §12. §17 lists every change this spec
  makes to it.
- **Drawings:** `docs/design/`. `pictures/` holds the drawn screens: library page, Tags page, empty Trash, a dialog
  and the viewer in each look; `boards/` holds the drawings themselves, and the Settings window (`node
  docs/design/preview.js` serves them, clickable). The Blue Archive drawings and the drawn picture of Settings are kept
  outside the public repository because they contain a picture whose rights are not Curio's; MD-b makes its own.
  **The boards are the reference** for colours, sizes, fonts, shapes and vector art: take
  numbers from their source, not from the pictures. Where a board and this text differ, this text wins.
- **Marks:** **(U)** decided by the user. **(C)** Claude's call; the user can overrule it in review.

## 1. Why

The user tried M2a on Windows and called the whole interface ugly. They want Curio pleasant to look at, easy to
navigate and to use, "most importantly not looking like it was AI generated", and "THE best app" (U). Today it is
default Fluent controls in grey, with text lists for navigation, no icons, no pictures beside folders and no preview.
Two of their test steps failed for reasons only a redesign can fix:

- **Step 23:** a dialog does not show which button is selected.
- **Step 50:** messages appear "in the place where no one is looking" (the bottom of the window).

## 2. Goals, non-goals, anti-goals

**Goals**

1. Four themes the user can switch in Settings at any time, without a restart: **Curio** (the default), **Silver
   Palace**, **Arknights: Endfield** and **Blue Archive** (U: these names, after the games).
2. The library page is easier to use in all of them: places to go with icons and counts, folders with a cover picture,
   a preview of the selected file, and messages where the user looks.
3. Every existing screen, dialog, panel and state is restyled in every theme. Nothing is left in stock Fluent look.
4. Everything Curio can do today still works, with the same keys, and as fast as before. **If this text does not
   mention something the app shows or does today, it stays.**

**Non-goals:** new library features; the file viewer (M3 builds it, in the look drawn here, §9); zooming the grid;
user-made themes; the command palette and the full accessibility pass (M10); a light Silver Palace (U: night only).

**Anti-goals: these would make it a failure even if it works**

- It looks generated: gradients and rounded cards without a reason, glows, emoji, stock icons, invented technical
  labels or filler text. Every word on screen is a label, a value or a message the app really has.
- A theme is a recolour. Each must have its own frame, icons, buttons, type and tile.
- A theme changes how Curio works. The same thing is in the same place, in the same order, and does the same.
- Decoration makes text harder to read, or the grid slower.

## 3. Constraints

| Limit | Value | Today |
|---|---|---|
| Grid, wheel step / page step (UI thread, `GridPerformanceTests`) | < 8 ms / < 16 ms | see §15 |
| Cold start to first grid | < 1.0 s in every theme | |
| Idle memory | budget 150 MB, already missed (`ts-ahp.38`: 186 MB after use on the user's PC). This milestone may add at most **5 MB** with the Curio theme and **25 MB** with any other **(C)** | |
| App size | at most **3 MB** more **(C)**; the limit stays 130 MB, and M3 still has to bring it back to 120 (`ts-sla`) | 121.3 MB |
| Smallest window | 900 × 560 | same |

Also unchanged: Windows 11 only, built and tested on Linux, NativeAOT, compiled bindings, warnings are errors,
user-visible text in `Strings.resx`, no network access for fonts or pictures.

## 4. Approaches

| | How it works | For | Against |
|---|---|---|---|
| A | One set of views; each theme only swaps colours, fonts and a few pictures | least work | cannot make the frames, headers and buttons that make each theme itself; this is the "recolour" of §2 |
| **B (chosen, C)** | One set of views and view models. A theme is a **pack**: tokens, a look for every control, its icons and pictures, a tile painter, and its own header and preview frame | behaviour exists once; themes can differ as much as the drawings do; new screens (M3 and later) are written once | needs discipline: a new control or token must get a look in four packs |
| C | Four separate sets of views | total freedom | every change and every test four times; themes drift apart |

B was tried on 2026-12-23 in Avalonia 12.2.1 (throwaway test): replacing a pack in `Application.Styles` while a window
is open changes both the control templates and the resources of controls already on screen.

## 5. The theme kit

### 5.1 A pack

`src/Curio.App/Themes/<Curio|SilverPalace|Endfield|BlueArchive>/` holds:

- **Tokens:** every key of a shared list (surfaces, text, accents, lines, tag colours, spacing, sizes, font, icon
  geometries), with Light and Dark values. Silver Palace has one set, used for both.
- **Control looks** for: Button (normal, main, default, quiet, icon, link, danger), ToggleButton, TextBox, ComboBox
  and its list, CheckBox, ListBoxItem, ContextMenu, MenuFlyout, MenuItem, Separator, ToolTip, ScrollBar, ProgressBar,
  Slider, Expander, HyperlinkButton, GridSplitter, dialog window frame; and for Curio's own parts: banner, message,
  chip, tag chip, count badge, key cap, section heading, folder icon, segmented choice, empty state.
- **Header** and **preview frame:** two views per pack, all bound to the same view models.
- **Tile painter:** the drawing code of one grid tile (§8).
- **Pictures**, embedded in the app.

Rules:

- The pack is a compiled class, like `FluentTheme`, so NativeAOT needs no reflection. `FluentTheme` stays underneath
  as a safety net only.
- Only the active pack is created. Its pictures are decoded once, at the size they are drawn, and are freed when the
  user switches away.
- The spacing grid (4 px) and the text sizes are shared: 12 (the smallest anywhere; where a board says 11, use 12),
  13, 14, 15, 16, 20, 26. Body text is 14, up from 13.
- Views use tokens and style classes only. A theme's name may appear only in its pack, in the list of packs and in the
  setting.

### 5.2 Light and dark

- `Theme` (default Curio) and `ThemeMode` (Same as Windows, Light, Dark; default Same as Windows **(C)**) are stored
  in `AppSettings`, per user. A value the app does not know falls back to the default.
- Same as Windows follows a change in Windows while the app runs.
- The header's theme button **names what is on**, "Light theme" with a sun or "Dark theme" with a moon (U), with the
  tooltip "Light theme is on. Switch to dark". Pressing it sets Light or Dark, whatever Windows says.
- Silver Palace has no theme button, and ignores `ThemeMode` without changing it (U).

### 5.3 Fonts

| Theme | Text | Headings, lettering |
|---|---|---|
| Curio | Golos Text 400, 500, 600, 700 | same |
| Silver Palace | Inter 400, 500, 600, 700 (until 2026-12-29 Ysabeau Office) | EB Garamond 400, 500 (Oranienbaum) |
| Arknights: Endfield | Google Sans 400, 500, 600, 700 (until 2026-12-29 Onest). On request the game's own HarmonyOS Sans is downloaded and takes its place (U, 2026-12-29) | same; the CURIO lettering is drawn as shapes |
| Blue Archive | M PLUS 1p 500, 700, 800, 900 | same; "Curio" and the big number in Russo One, slanted |

- HarmonyOS Sans (not an open licence, and it forbids changing the font) is never in the app: three pinned files of
  OpenHarmony 4.0, Regular, Medium and Bold, fetched only on request, checked before each load and drawn with byte for
  byte; 600 is drawn by Bold. While it is in use the pack sets a few paddings for its line (MD-b Task 6).
- All embedded fonts are SIL Open Font License, embedded in the app and listed in `THIRD-PARTY.md`. All have Latin and Cyrillic
  (checked 2026-12-23). For other scripts, every font list ends with the Windows UI fonts.
- M PLUS 1p is 1.7 MB per weight because of its kanji. Ship a cut of Latin, Greek, Cyrillic, kana and punctuation
  (0.27 MB per weight, measured); kanji come from Windows. **Do not cut Russo One**: its name is
  reserved, so a changed file may not carry them.
- `Avalonia.Fonts.Inter` (1.9 MB) goes away. Together the fonts add about 0.5 MB.
- Because every theme brings its font, snapshots on Linux look like Windows.

## 6. The library page

One layout, in the same order in every theme:

```
┌ library ┬ Inbox  All files  Tags  Trash ┬ search · Add files ┬ window buttons ┐
│         │                                └ Jobs Review Check Theme Settings   │
├─────────┼ Title  count  message                          page buttons · sort ─┼─────────┤
│ Folders │                                                                     │ preview │
│ Smart   │                              grid                                   │ name    │
│ folders │                                                                     │ tags …  │
│ keys    │                                                                     │ rating  │
└─────────┴─────────────────────────────────────────────────────────────────────┴─────────┘
```

(The Curio and Silver Palace headers split the rows a little differently; the boards show how.)

### 6.1 Header

- Curio draws its own title bar: the header is the top of the window. Its empty parts drag the window, double-click
  maximizes, and Windows' snap layouts appear over the maximize button. Mica goes away.
- **Library:** the logo area opens the library menu (Close library, Open another, Restore a backup…, Settings).
  Endfield and Blue Archive show the library's name there: the name of its folder.
- **Places:** Inbox, All files, Tags, Trash: icon, name, count. The open one is marked. With a folder or smart folder
  open, none is marked. "Downloads" is not shown until M4 brings it **(C)**.
- **Search** is always there, with today's suggestions. On the Tags page, a search opens All files **(C)**.
- **Add files** opens the file picker. A small arrow at its right end (in Endfield, the dark disc) opens a menu with
  "Add files…" and "Add folder…". The boards show the arrow only in Endfield; the other three get one **(C)**.
- **Jobs, Review, Check** open that panel on the right, in place of the file information; pressing it again, or Esc in
  the panel, goes back. The open one is marked. Jobs shows a running ring while something runs; Review and Check show
  how many things wait.
- "Something waits" is a mark on the icon: files in the Inbox, items in Review, findings in Check. In Endfield it is
  the orange diamond, in Blue Archive the red badge.

### 6.2 Title row and messages

- **Title** and **count** ("Inbox", "20 files"). In a folder: its name, its parents small in front of it, a "With
  subfolders" switch when it has any, and ✕ to leave it. During a search: "Save this search"; in a smart folder whose
  search was changed, "Update '…'" and "Save as new", as today.
- **Messages appear beside the title** (step 50). They replace the toasts at the bottom right and the status bar, and
  both are removed. A message is a filled strip with a thick mark in the accent colour at its left edge, up to two
  lines; what does not fit is in its tooltip.
  - `ToastService` and its rules stay as they are (which one shows first, how long, what gives way to what); it never
    takes the keyboard focus; screen readers announce it.
  - The strip belongs to the window, not to the library page: on the Start and Opening pages it is at the top, so that
    "Restored the backup" or a failure is seen there too.
  - If the row is too narrow, the message covers the top of the grid under the title instead. It never moves the grid.
- **Work in progress** ("Importing 120 of 3,000…", with its Cancel for tag edits) uses the same place, after the
  message if there is one, as a quieter line without the mark.
- "12 more in All files" stands after the count, as a link.
- On the right: page buttons ("Restore" in the Trash, "Clear unused tags…" on Tags), then **one sort button** that
  names the order ("Newest first") and opens a menu with the keys and the direction.
- **What the search bar says under itself today** (term chips, warnings, fixes, the reason a search failed, "You
  deleted this file on …") gets a row under the title row, only when there is something to say. **Banners** (sync
  folder, disk full, restore, …) stay above the grid, restyled, with their actions.

### 6.3 Sidebar

- **Folders** with a + for a new folder, then **Smart folders**. Each folder has the theme's own drawn folder icon
  with a **cover picture** sticking out (U), its name and its count.
- The tree keeps everything it does now: subfolders with an arrow, drag and drop, menus, keys.
- The cover is the newest file the folder would show; a smart folder's is its first result. No file or no thumbnail:
  an empty folder.
- The count is how many files opening it would show.
- At the bottom, the four most used keys: T Add tag, A Archive, F Add to folder, Del Move to Trash (in the Trash:
  Ctrl+R Restore). They hide when the folders need the room.

### 6.4 File information

- **Preview** of the selected file, in the theme's frame. The small thumbnail shows at once and the large one replaces
  it. Animations and videos show a still **(C)**.
- **Name:** the file's first name, with its ending, up to two lines. The boards show an invented title above the file
  name; Curio has no titles, so there is one line of text, not two **(C)**.
- **Add-tag box**, then **tags as chips by group**, in today's group order and colours. A chip has the tag, its number
  and ✕. All that a tag row does today, a chip does: click to search, the same menu, dimmed with a "from saber"
  tooltip when only a rule adds it.
- **Facts:** type, size, dimensions, length, added, and where it is (Inbox, Archived, Trash). The rest of today's rows
  (modified, frames, sound, …), the other names with their "real type" note, and the hashes with Copy are under
  "More", closed at first **(C)**. Notes such as "cannot be decoded" stay in sight, above the facts.
- **Rating:** four buttons in a row. Pressing the chosen one takes the rating off **(C)**. With mixed ratings none is
  chosen and it says "mixed".
- **Several files:** the preview is a stack of the first three with "40 files"; a chip shows "12 of 40" with + (add to
  all) and ✕; the facts are the total size.
- **Many tags:** a group shows 60 chips and then "Show all 340". The panel must stay quick with 5,000 selected files
  that have thousands of tags; how is up to the builder.
- The panel's states stay: files in the Trash cannot be edited, "Counting tags…", no tags, tags could not be read.
- **Nothing selected:** the empty frame, and "Select a file to see its details."

### 6.5 Small and large windows

| Width | What changes |
|---|---|
| ≥ 1200 | as drawn |
| 1040–1199 | the Jobs … Settings row shows icons only, with tooltips |
| 900–1039 | also: the right side is closed; an "Info" button in the title row, or Jobs/Review/Check, opens it over the grid |

In the Endfield and Blue Archive headers the search box would get too small below 1200. When it would be narrower than
240, the logo plate gets shorter and the places show icon and count only, with tooltips. The same rule holds in every
theme.

Under 700 high, the keys at the bottom of the sidebar and the big pictures behind it hide. The sidebar and the right
side can still be dragged wider or narrower. On larger windows only the grid grows. **(C)**

## 7. Dialogs and other windows

- Dialogs get the theme's frame instead of the Windows title bar; the main window behind them dims.
- **Step 23: the button that Enter would press now always shows it:** it has the filled accent look **and** a thick
  outline with a gap. When Tab moves to another button, the outline moves with it, and Enter presses that one. Blue
  Archive also draws a small "Enter" key on it. Never more than one button has the outline. With the cursor in a text
  box it is the default button. Where Enter does nothing on purpose (a merge in the tag name dialog, a folder name
  with a choice to make, the two files folder dialogs), no button has it until one gets the focus.
- The default is Cancel where the step loses something for good, else the action. That is today's rule with two
  exceptions, which now follow it because a loud default would invite Enter: **Restore a backup** and **Abandon the
  move (C)**. `EnterGuard` stays.
- **Keyboard focus** anywhere else: a 2 px outline with a gap in the theme's focus colour, only when the keyboard
  moved there.

All of these are restyled; none loses anything:

| Where | Screens |
|---|---|
| Full window | Start page (logo, Create, Open, Restore), Opening page |
| Library page | grid, empty states, Trash, Tags page, search suggestions, drop highlight and drag label |
| Right side | file information, Jobs, Review, Check |
| Dialogs | Confirm, Settings, Import options, Export, Folder picker, Tag name (rename, synonym, parent), Clear unused tags, Restore a backup, Move the files folder, Files folder moved (relocate) |
| Tool windows | Review comparison, Make a thumbnail |

- **Tags page:** the boards draw all tags as chips in groups. The real page keeps its **table** (name, group, files,
  synonyms, parents) with several selected rows and the rules underneath, because renaming, merging and deleting among
  thousands of tags need it **(C)**. Its filter box, sort keys and the adding, renaming, recolouring and deleting of
  groups stay too. The group names keep their colours.
- **Empty states** have the theme's picture (boards: `*-trash`) and today's texts.

### 7.1 Settings

`boards/settings-appearance.html`. Settings gets four sections on the left:

- **Appearance** (new, first): the four themes as pictures with their names, and "Light or dark": Light, Dark, Same as
  Windows. With Silver Palace chosen this choice is grey and says "Silver Palace has only a night version."
- **Library folder:** files folder, old folder, backup folder.
- **Import and Trash:** days in the Trash, remember deleted files, near-match.
- **Grid and previews:** size limit for pictures, thumbnail cache, rebuild, what plays, play while scrolling.

A theme or mode applies as soon as it is picked; Save keeps it, Cancel or Esc goes back to the one before, without the
"Discard them?" question when nothing else changed **(C)**. If a value in another section is wrong, Save opens that
section and shows the error.

## 8. The grid tile

- The cell is upright: 156 × 204 at least, stretched to fill the row, gap 8 (today 168 × 168). Blue Archive's cell is
  taller by its name line.
- **The picture fills the tile if that cuts off at most 30 % of it; otherwise it is shown whole on the theme's mat
  (C).** So most portraits and squares fill; landscape pictures and videos are never cut to a strip.
- `TileView` stays **one control that draws itself**, now through the pack's painter. A painter may not create
  controls per tile, and keeps its text layout until the tile's file or width changes.
- Badge (GIF, 0:42), placeholder icons and playing loops work as now.
- **Selected** (and hovered, and focused by keyboard) must be told apart without colour alone:

| Theme | Tile | Selected |
|---|---|---|
| Curio | rounded 5, no frame | thick brass (light: teal) frame, a gap, a corner with a tick |
| Silver Palace | square, no frame | silver frame with ornament corners and a blue shadow; name on the frame |
| Endfield | square, small + marks between tiles | white (light: black) ring, yellow name bar with a tick |
| Blue Archive | framed card with two cut corners, name underneath, dashed line under each row | thick blue frame, yellow tick, name on yellow |

- Names on tiles are the file's first name without its ending, cleaned as elsewhere, cut with "…" when too long. So
  real tiles say `rousseau_tiger_buffalo`, not "Tiger and buffalo" as on the boards. `TileInfo` gets a name for this,
  in the same read as now. Every theme uses it for the accessible name of the tile.
- With several selected files, all have the selected look; only the focused one adds the focus outline.

## 9. The four looks

What must be kept. The numbers are in the boards.

**Curio** (`curio-default`, dark and light)
- Dark green with brass; pale green with teal. Calm: this is the theme for long sessions.
- Logo: **a butterfly under a glass dome** (U). It is also the app's icon for every theme (window, taskbar, exe: 16 to
  256 px, with a simpler drawing at 16 and 24).
- Tabs that join the page; chips shaped like tags; card folders with a brass label holder.

**Silver Palace** (`silver-palace`, night)
- Midnight blue with stars, a gold-leaf band with a flying raven (public domain, 1875) and the count above it, gold
  headings, silver ornament on the selected file, blue folders with gilt corners.

**Arknights: Endfield** (`endfield-dark`, `endfield-light`)
- Black, white, `#FFF500`. Header with a light logo plate and Curio's own lettering.
- **The pink, mint and yellow line is in one place only:** under the logo plate (U).
- Places are bare icons with the count in a key cap above; the open one has a broken yellow ring. No plates behind
  them (U).
- Add files is a yellow pill with a ringed plus and a dark menu disc. The Jobs … Settings row is one hatched pill with
  round discs.
- Section headings: as the game's, a short **straight** yellow bar at the left, yellow words (light: black) and a thin line
  under them that ends in short dashes. No tilted yellow marks (U). (Until 2026-12-29 a dark hatched bar.)
- Yellow means "the main action" or "the file you picked". The open folder is marked white (light: black).
- Progress bars: bracketed ends, the bar between them, a tick at each fifth.
- Never: the game's logo, made-up technical text, a bird (U).

**Blue Archive** (`blue-archive-day`, `blue-archive-night`)
- Navy plate with "Filed" and a big percentage: the share of files that have left the Inbox, rounded down, with "5 /
  25" under it. Hidden while the library is empty.
- "Curio" slanted, with a halo and a star. Slanted panels and buttons.
- **Add files is the yellow button of the recruit screen** (U). The default button in dialogs stays blue.
- Icons are flat with one hard-edged shade: no gradients, no gloss. The Trash is the straight-on bin (U).
- A city stands beside the folders, behind the preview, in the empty Trash and in the viewer. By day its clouds lie
  behind the header, and there is a night version. The drawings used a picture the user supplied (U); its rights are
  not Curio's, so MD-b makes its own.
- No halo runs behind text, and halos do not cross each other (U).

**Viewer:** the boards also draw the file viewer. M3 builds it, in these looks.

## 10. Counts, covers and names

- Counts and covers are read off the UI thread after the library opens and after a change, at most once every 250 ms.
  Until a number is known its place stays empty; a changing number does not flicker.
- Targets at 500,000 files and 1,000 folders: the four places in 50 ms, all folder counts in 200 ms. Covers are read
  only for rows on screen.
- A smart folder's count and cover need its search. They run one at a time when nothing else does, and an edit
  restarts only those it can have changed. If that is not practical, all are redone at the next idle moment.
- No new tables. A migration for an index is allowed if the measurements need one.

## 11. Motion

Only: a message sliding in, a panel opening, hover and press feedback, the Jobs ring. At most 150 ms, except the ring.
Nothing moves when Windows' "Animation effects" is off. No moving backgrounds.

## 12. Accessibility

- Text has at least 4.5 : 1 against what is behind it, icons and outlines 3 : 1, in every theme and mode. Tests check
  this for every pair of tokens that meets on screen. Two colours on the boards are known to fail and get darker: the
  artist colour on Curio's light header (3.9) and white on Blue Archive's red badge (4.3).
- Text over a picture has a plate or a solid veil behind it.
- Everything works by keyboard as today. The order is header, sidebar, title row, grid, right side.
- Names for screen readers stay; icon-only buttons have one and a tooltip.

## 13. Pictures and rights

- The raven (an 1875 print) and the sample pictures on the boards (Cleveland Museum of Art, CC0) are public domain;
  [`docs/design/README.md`](../../docs/design/README.md) lists each one. Icons, lettering, ornaments, gold leaf and
  patterns were made for Curio.
- **Blue Archive's city in the drawings is not Curio's** and looks like official art. It is not in the public
  repository, and Curio does not ship it: MD-b makes its own picture.
- `THIRD-PARTY.md` also says that the three themes are inspired by games and not connected with their makers.
- The sample pictures are for the boards only and are not shipped, except inside the four small theme pictures in
  Settings.

## 14. Order of work

One milestone, two phases, one PR each; the user tests on Windows after each **(C)**.
Between the two phases comes the installer and updates milestone, MU (U, 2026-12-27: `2026-12-27-auto-update-design.md`).

- **MD-a, the new Curio:** theme kit, new page layout, messages, dialogs, tile, counts and covers, Settings sections
  with Light or dark, and the **Curio** theme on every screen. The old look is gone. Checklist
  `docs/windows-smoke/MDa.md`, with steps 23 and 50 again.
- **MD-b, the game themes:** Silver Palace, Endfield, Blue Archive, and the theme pictures in Settings. Checklist
  `MDb.md`.

**The user sees each screen while it is built, not only at the end (C).** Many screens are not drawn (panels, most
dialogs, menus, banners, several files selected, narrow windows). The builder designs them in the look of the boards
and posts pictures of the real app in the milestone's thread, and goes on working meanwhile; what the user wants
changed is fixed before the phase's PR. In MD-a: after the library page, after the panels and Tags page, after the
dialogs. In MD-b: after each theme.

## 15. Testing

- **Pack tests**, run for every theme and mode: every shared token exists; contrast (§12); the header and preview have
  every named part with its command; switching themes back and forth with a window open leaves no control in the old
  look and frees the old pictures.
- **Snapshots:** every screen of §7 in Curio dark and light. In the other themes: library page (one file, several,
  nothing selected), Tags page, Trash empty, a dialog, Settings, each right-hand panel, a message with an action, a
  banner of each kind, and a **gallery** window with every control in every state. Compare them with the boards by
  eye.
- **Sizes:** 900 × 560, 1200 × 760 and 1440 × 900, with Russian file and folder names and one very long name.
- **Speed:** `GridPerformanceTests` run with each painter; cold start and idle memory for each theme.

The tile was tried on 2026-12-23 in the real grid, with a throwaway painter heavier than any on the boards (shadow,
frame, clip, four corner crosses, name with ellipsis, badge) at the new size. Debug build, 4-core cloud VM, layout and
UI-thread work:

| | Today's tile (1 run) | Heavy tile (3 runs) | Budget |
|---|---|---|---|
| Wheel step, thumbnails | 1.48 ms | 0.61–1.10 ms | 8 ms |
| Page step, thumbnails | 5.06 ms | 3.64, 4.09, 11.03 ms | 16 ms |
| Wheel step, everything playing | 1.58 ms | 1.60–1.66 ms | 8 ms |
| Page step, everything playing | 2.47 ms | 1.96–2.24 ms | 16 ms |

It is not slower because fewer of the taller tiles fit on a page. The 11 ms run was one of three and is unexplained;
it is still inside the budget. Drawing itself cannot be judged here (software rendering took 12–22 ms a step, against
10–12 before); the Windows checklists ask for a scroll test with a full grid in each theme.

## 16. Left to the builder

Class and file names; how packs share templates; how header parts are laid out inside; vector or bitmap for each
picture (within the size limit); how the chips stay quick; the queries for counts and covers; everything about pixels
that the boards already answer.

## 17. Changes to the architecture spec

Applied on 2026-12-23, after the approval:

- **§9, visual language:** replaced by a pointer to this spec. Gone: Mica, Segoe UI Variable, system accent colour,
  Fluent icons, neutral chrome, "no gradients". Kept: 4 px grid, no emoji, no glass effects, motion ≤ 150 ms and only
  with meaning. "Status-bar activity indicator; toasts" becomes "messages beside the page title".
- **§9, three panes:** preview, counts and covers as in §6; Downloads appears with M4.
- **§11:** snapshots use each theme's own font.
- **§12:** new row **MD, New look**, after M2; M3 and every later milestone build their screens with the theme kit, in
  all four themes.
- `CLAUDE.md`: the token rule names the packs.

## Build amendments (MD-a)

What MD-a built differently from the text above, or decided while building (**(C)** unless marked; the user can
overrule any of them).

**Window, header, title row**
- The window keeps a Windows resize frame and no system title bar (`BorderOnly`); Curio draws the three window buttons.
  Curio adds back Windows' own window menu (right click on the top row, Alt+Space), also over a focused control.
- The shared text sizes are 12, 13, 14, 16, 20 and 26: §5.1's 15 is used nowhere.
- The search box says "Search tags and files"; the syntax example is its tooltip.
- "Something waits" is a small accent dot at the icon's upper right in Curio (its board draws none).
- Places drop their names also when long numbers leave no room, not only when the search box is under 240.
- A sidebar dragged wide gives way to the header; widths the user dragged come back when there is room.
- A title row too narrow for all its parts lets the message go first, then shortens the parents and the name, then
  wraps the buttons. The folder's name keeps at least 240.
- Tags on the Tags page sort by "By name" and seven more named orders, in the one sort button.
- A message in a narrow window lies over the top of the grid; on the Tags page under the column titles. An action
  in it goes under its text only when the text would get less than 200.
- Narrowing the window always closes the right side. An import or export picks Jobs without opening it.
- Outside the library (Start, Opening) the header is only the window buttons.

**Sidebar**
- Two lists (folders, smart folders) in one scrolling area; arrow keys stay inside one list, as before.
- A smart folder's icon has a magnifying lens where a folder's has its label holder, so that the two differ in shape.
- In the Trash only "Ctrl+R Restore" is shown.
- A folder that shows no file has the number 0; a number not read yet is blank.

**Right side**
- One scrolling column: preview, name, tag box, chips, facts, rating. "Imported" is called "Added".
- The large preview is read after 150 ms on a file, and only while the information is on screen.
- Name 16 (board 18: not one of the shared sizes).
- Delete on a focused chip takes the tag off; the menu key opens its menu.
- "mixed" stands above the rating buttons, not beside them.
- Review shows the two pictures side by side when exactly one item is selected. Every import batch is titled "Import".

**Grid, lists, Tags page**
- A selected list row has a fill and heavier text, no stripe at its edge. A hovered row has its own
  lighter fill (`RowHoverBrush`).
- A picture that fills its tile loses 30 % of the cut at the top and 70 % at the bottom. The badge is at the lower left.
- The Tags page's hint "Select a tag to see its rules…" and the word "Groups" are no longer on screen.
- A kind of rule shows 60 chips, then "Show N more".
- The Tags list keeps its rows and their content while scrolling (`RowListBox`): a page step over 100,000 tags
  missed 16 ms otherwise.

**Dialogs and settings**
- Fields have a 3 : 1 outline (`FieldLineBrush`) and links their own colour (`LinkBrush`): §12 beats the boards.
- A dialog has a close button and a 20 px title; fixed dialogs are at most 544 high and scroll inside.
- An unmarked danger button is outlined; it is filled only when it has the mark.
- Restore a backup: Enter in the list now cancels (before, it did nothing).
- Settings' Save stays enabled with a wrong value; it opens the section and puts the cursor in the field.
- If the library part of a save fails, the mode is already stored, and Cancel in Settings leaves it stored.
- Toggles, check boxes, list rows and combo boxes take Enter themselves, so no button is marked while they have the focus.
- A tool window (Compare, Make a thumbnail) has no minimize button: both are modal. No modal window can be minimized
  from the window menu or the taskbar either.

**Motion and states**
- Indeterminate progress stands still (§11 names no motion for it); a changing text stands beside it.
- Opening shows nothing for 200 ms, so that a quick opening does not flash.
- The empty Inbox and empty library also have "Add files…" and "Add folder…" buttons.
- Not built, although §7.1 names them for the theme choice: the theme pictures and the sentence about Silver Palace's
  night version (MD-b).

## Build amendments (MD-b)

What Silver Palace, the second theme, built differently from the text above (**(C)** unless marked; the user can overrule
any of them). Blue Archive follows with a plan of its own; Endfield's part is below Silver Palace's.

**Theme kit and Settings**
- Text sizes are each pack's, not shared (§5.1).
- A pack also gives its heading font, four fills that may be gradients or see-through, a backdrop template, the message's
  colours, the grid's padding and the start logo's two sizes.
- A night-only theme keeps the stored mode as it is. Settings says why the choice is off.
- A theme's picture in Settings is made from the real library page over public-domain samples.
- State looks of `/template/` parts are plain styles, never nested in a `ControlTheme`: Avalonia keeps the latter's
  parts subscribed after a template is replaced, and with them the pack that left.
- One hidden button may keep one left pack until it shows again (about 1 MB, not growing).

**Silver Palace's library page**
- The horizon at the bottom of the page never lies behind text (white on it is 1.8 : 1). With folders down to the bottom
  the sidebar ends dark.
- The count stands in the medallion above the raven and not again beside the title. Below 1100 px of width or 700 of
  height the medallion goes and the count is beside the title.
- Windows lower than 700 px get a low header (104 px, not 152): no raven, icon and name of a place on one line.
- Below 1200 the header's tools are icons only.
- The file's name is 24 (board 26). The facts stay a labelled list, so in a 900 px high window the rating can end below
  the fold when a file has many tags.
- **(U)** Colours after the game's menu, not the board's (2026-12-29): blues at hue 218 instead of 233, places on warm black
  plates at 62 %, counts and tile badges as cream leaves (two round corners, two square) instead of notched ribbons, no dark
  line in a selected tile. The leaves lie where the game has its "New": inside the plate or tile, a twentieth of its height
  down, the right edge on the plate's. So plates are 64 px high (board 62) with 26 px icons, and a number of five digits
  or more just touches the icon. Other sizes and places stay the board's; the lettering is 4 px lower.
- **(U)** "Learn more from the screenshots, so the theme is more accurate", and "the background is kinda flat" (2026-12-29). So:
  Inter and EB Garamond, whose letters are those of the game's menu as far as two screenshots show; new filled icons, solid
  beside outlined, with a shadow; a painted night behind the pages and in the header, with clouds, birds and pale ground;
  a gold band with mosaics, scrolls and arches; a worn surface and a gold foot line on the plates; the game's red dot, not a
  star, where something waits. All of it is drawn by `docs/design/icon/silver-icons.py` and `silver-paint.py`, nothing is the
  game's. Text sizes are Curio's again (12 to 14).
- **(U)** Icons stand in the upper part of their plate, as in the game, and a count may cover a corner of them (2026-12-29): 30 px
  high, 6 px down, 4 px over the name. The count never covers the name.
- A file without a name has no name plate on its tile. A picture shown whole does not move when selected.
- The board's brighter picture under the pointer is not built.

**Dialogs and other pages**
- The curls of a dialog's silver frame stay inside its window (on the board they reach past it, which needs a
  see-through window). They are smaller than the board's and have no stars.
- The Tags page keeps its table (§7), on a dark plate.
- The horizon also shows on the Start and Opening pages in high windows.

**Arknights: Endfield** (version 0.3.0; **(U)** where marked)
- Look: after the game's menus, measured on screenshots (plan `2026-12-29-mdb2-endfield.md`), not after §9's first
  drawings. Panels and edged rows have faint height lines; the page is a dark gradient with soft glows, drawn by the pack
  with dithering so that it shows no bands. Behind the header, the Start and Opening pages and the empty pages lies the
  round black screen: dots, thin circles, a broken white ring, crosses.
- Font: Google Sans is built in, cut to Latin, Greek, Cyrillic and signs; the game's HarmonyOS Sans comes on request
  (**(U)**, §5.3).
- Header: a place's icon stands in a box of 46 px, about twice as high as its key cap. Below 1200 px of width the lower
  row (Jobs … Settings) is discs without words, below 1040 the places lose their names, and in a window under 700 px high
  the header is 92 px instead of 116. Where one row is too narrow, Add files moves down beside the tools, and at last loses
  its words. "Add files" is 15 Medium.
- Main button: height lines from 45 % of its width; the second outline, yellow (light: black), marks the button Enter
  presses. Add files has its lines at the left.
- Yellow words are only headings in the dark mode; in the light mode they are black. The open place in the light mode has
  a black key cap and a bold name.
- Tiles are 218 high, rows 234 apart; the picked one has a 3 px ring after a 2 px gap and a yellow bar. Pictures fill or
  stay whole as in §8, not all cropped as drawn.
- File information: the name without its ending on a black strip of up to three lines (38 px for one line), a line, then
  the full name. No pink, mint and yellow line there (**(U)**: in one place only).
- The segment track is darker than the game's, so that its words stay readable. No dash, chevron or other made-up mark
  on buttons.
- Tags page: the table of §7 in edged rows; group names keep their colours; a chosen row is lighter (light: darker) with a
  white (black) bar.
- Dialogs: a yellow band with height lines, 470 wide where others are narrower, buttons 40 high.
- Start page: the drawn lettering CURIO is the page's title, its column centred on the round screen. The header's strip is
  see-through there.
- The panes' first widths are 240 and 336, against 220 and 316 elsewhere.

## What a new theme pack must supply

From `ThemePack`, `TokenKeys` and the three packs as they are after Endfield.

1. **A class from `ThemePack`** in `Themes/<Name>/`: `Key`, `HasLight` (false hides the header's theme button and keeps
   the pack dark), `TilePainter` (set by a property initializer: the base constructor reads it), `CreateHeader()`,
   `CreatePreviewFrame()`, and `Release()` if it decodes or draws pictures. It may also give `OptionalFont` (a font that
   is downloaded on request: key, family, pinned files and licence) and then `Fit(bool)`, which sets the paddings that
   keep words in the middle while that font is in use.
2. **Its XAML**, as `CurioTheme.axaml`: merged tokens, icons and folder icon; the `LogoTemplate` data template;
   `StyleInclude Base/Base.axaml` first, its own styles, `Base/Enter.axaml` last. A `ThemeEntry` in `ThemeList` (key,
   name in `Strings.resx`, `HasLight`, picture, how to make the pack).
3. **Its picture** for Settings, `Assets/Themes/<key>.webp`, at most 60 KB, made by the `ThemePictures` test
   (`CURIO_MAKE_THEME_PICTURES=1`), which also makes the README's picture in `docs/pictures/`.
4. **Every `TokenKeys.Brushes`** (the message's and the start page's name among them), in Light and Dark unless the theme
   is dark only, passing `TokenKeys.Pairs`.
5. **Every `TokenKeys.Fills`** (main buttons, sidebar, page, panels): solid, gradient or see-through. Every stop of the
   main buttons' fill is checked against `OnAccentFillBrush`, the words on it (`OnAccentBrush` is for marks and ticks on
   `AccentBrush`).
6. **Every `TokenKeys.TextMetrics`**: the text sizes and line heights, the headings' font and weight.
7. **Every `TokenKeys.PackMetrics`** that the class does not set from its painter: the font
   (`ContentControlThemeFontFamily`), `GridPadding`, the radii, `PageSidebarReach`, `RaisedShadow`, the start logo's two
   sizes, `BesideButtonPadding` (a button beside a field, which depends on the font), `SidebarWidth` and
   `InspectorWidth` (the side panes' first widths).
8. **Every `TokenKeys.Icons`**: stroked geometries on a 20 grid. Where only `ThemeIcon` draws a key, a `FilledIcon`
   (filled, on a grid of its own) may stand instead; placeholders and window buttons stay stroked.
9. **Every `TokenKeys.Pictures`**: `LogoTemplate` and the six empty-page geometries. The app icon is not a pack's.
10. **`BackdropTemplate`**: what lies behind the panes and behind Start and Opening; empty if there is nothing. `Art`
    (`:plain` when off) says the window has room for big pictures, `Outside` that no library page shows.
11. **The folder icon**: `FolderIconTemplate` and the `ControlTheme` for `FolderIcon`.
12. **A tile painter** (`ITilePainter`: `CellSize`, `Measure`, `Paint`): everything a tile shows, with selected,
    hovered and keyboard focus; it creates no controls and keeps its text layout.
13. **A header** from `PageHeader`, data context `LibraryPageViewModel`, implementing `IPageHeader` (with `ShowsCount`: a
    header that shows the count itself hides the title row's). It hosts `SearchBox`, `ImportCommands`, `WindowButtons`,
    the four places, Jobs, Review, Check, the theme button and Settings, each with a name and tooltip, marks its empty
    background as the title bar, and hides what `page.Layout` says. A header whose search box depends on the place names
    must give `PageLayout.For` the width it would have with names, or it can swing.
14. **A preview frame**, data context `PreviewViewModel`: picture, placeholder icon, and for several files the stack
    (`CardStack`) and the count.

Optional, only where it draws differently:
- Marks round the sidebar's headings (`TemplatedControl.headingMark`) and the line under the file's name
  (`TemplatedControl#NameRule`): Base gives both an empty template, so that no pack keeps another's.
- Slots for height lines or other art on larger surfaces (`TemplatedControl.surfaceArt`: theme cards and sections of
  Settings, the Tags page's strip of rules and group editor): no look without a pack's template.
- Dialogs: the classes `narrow` (a dialog of the common width) and `message` (its question), to draw them wider or
  larger; `bands` for the Settings window.
- Parts that Base hides and a pack may show: the message's diamond, the tag groups' dot, the file's full name.
- The sizes and margins of the Start and Opening pages: plain styles in `Base/Base.axaml` that a pack overrides.
- A control's shape, by giving a `ControlTemplate` of that key and keeping its part names: `ButtonTemplate`,
  `SwitchTemplate`, `TextBoxTemplate`, `ComboBoxTemplate`, `CheckBoxTemplate`, `SliderTemplate`, `SliderFillTemplate`,
  `SliderThumbTemplate`, `ListBoxItemTemplate`, `SegmentTemplate`, `ExpanderTemplate`, `ExpanderHeaderTemplate`,
  `MenuTemplate`, `MenuItemTemplate`, `SeparatorTemplate`, `ToolTipTemplate`, `ScrollBarTemplate`, `ScrollThumbTemplate`,
  `ScrollPageTemplate`, `ProgressBarTemplate`, `GridSplitterTemplate`, `TagChipTemplate`, `TagChipButtonTemplate`,
  `EmptyNoteTemplate`.
- The small radii and the chip's point: the keys in `Base/Shapes.axaml`. Notched and pointed plates: `PlateShape`.

Rules:
- State looks of `/template/` parts are plain styles (as `Base/States.axaml`), never nested in a `ControlTheme`.
- A pack uses nothing of another pack's; what two packs need goes to `Controls/` or `Themes/Base/`.
- A pack that lacks a look for a control the pack before styled keeps that old pack alive: cover every control.

**What the kit cannot do yet**
- The empty pages' pictures are geometries. A bitmap (Blue Archive's city in the empty Trash) needs the pack's own
  `EmptyNoteTemplate` or control.
- The dialog frame cannot reach past its window.
- A theme's header cannot be shorter or taller by setting: it decides its own rows from the window's size.
