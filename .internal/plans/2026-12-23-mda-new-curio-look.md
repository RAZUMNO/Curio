# MD-a: The New Curio Look, Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development to implement this plan task-by-task. Each Task is one bead under epic `ts-8lt` (ids in the task list). Steps use checkbox (`- [ ]`) syntax. **Only the orchestrating session runs `bd`**, commits `.beads/` and posts pictures.

> **Build process (RAZUMNO, project instructions):** easy tasks (UI layout, wording, tests, docs) are implemented on Sonnet at Medium effort with no per-task review. Risky tasks (native code/interop, file deletion, security, concurrency) are implemented on Sonnet at Medium and get a quick single-pass Opus review at Low right after. Opus Low batch reviews at the **checkpoints after Tasks 6, 11 and 16**, covering the tasks since the last one. The final whole-milestone review runs on Opus at High, at most two rounds. Fix rounds count as implementation. If the project instructions change, they win.

**Goal:** Every screen of Curio has the new Curio look, dark and light, with the new page layout, messages beside the title, and a theme kit into which the three game themes are put next (MD-b).

**Architecture:** A theme is a compiled *pack* (tokens, control looks, header, preview frame, tile painter) that `ThemeService` puts into `Application.Styles`; views use only tokens and style classes. The library page is laid out anew over the view models it has today; what is new underneath is a file name per tile, counts and covers for the sidebar (`SidebarCounts`, off the UI thread), and one pure function that decides what narrow windows hide.

**Tech Stack:** .NET SDK 10.0.405 · Avalonia 12.2.1 · CommunityToolkit.Mvvm 8.4.2 · Microsoft.Data.Sqlite 10.0.16 · xunit.v3 3.2.2 + Avalonia.Headless.XUnit 12.2.1. No new package; `Avalonia.Fonts.Inter` is removed.

**Spec:** `.internal/specs/2026-12-23-new-look-design.md` (**read §5–§12 and §15 before any task**). Drawings: `docs/design/boards/curio-default.html` (`node docs/design/preview.js` serves them on port 8123; `--shoot DIR` saves pictures). Frame: `.internal/specs/2026-12-09-curio-architecture-design.md`.

**Start:** RAZUMNO said "go" to writing the design (2026-12-23 21:27) and merged it (PR 21, 21:59). No app code before RAZUMNO has approved this plan.

**Claude's calls in this plan (the user can overrule; list them in the PR body):**
- A number in the sidebar never depends on what is typed in the search box. The number at a folder follows "With subfolders".
- The number at Tags is all tags, as on the Tags page; the other three are files.
- "Show all" in a tag group adds at most 500 chips per press ("Show 500 more"), so that no press freezes the window.
- A folder or smart folder can be open while no place is marked (spec §6.1); today a smart folder marks Inbox, All files or Trash.
- On the Tags page the first search typed opens All files; until then the page stays.
- The theme and mode are stored as plain words. A word this version does not know means "default" and leaves every other setting alone.

**Plan format:** lean, as in M2b: files, interfaces, acceptance criteria, named failing tests, and design only where it is subtle. The boards decide pixels. Where this plan and the code disagree, the code wins and the report says so.

**KB check:** `avalonia12-gotchas` → all UI tasks. `ts-i9e.6` (theme token tests), `ts-i9e.11` (even gutters) and `ts-i9e.12` (bundled test font) are done here in Tasks 1 and 5. `ts-ahp.38` (idle memory) and `ts-sla` (size) → limits in Task 18. `ts-i9e.18` and the rest of `ts-i9e.*` stay open.

**Windows CI:** GitHub starts no jobs at the moment (billing). Push at every checkpoint. The title bar, snap layouts, "Same as Windows", the taskbar icon and real scrolling speed can only be seen on Windows: they are steps of `MDa.md`, and the PR says that they are unproven.

**Gate:** `dotnet --version` prints 10.0.405; `dotnet test --filter "Category!=Performance"` passes on the starting commit.

## Global Constraints

All Global Constraints of `.internal/plans/2026-12-22-m2a-tags.md` and `…-m2b-folders-export.md` hold (warnings as errors, AOT, no `NoWarn`/`#pragma`, dependency direction, bound SQL, no slow work on the UI thread, closing, strings in `Strings.resx`, sanitized names, shortcuts, no live network, bead ids). In addition:

- **Nothing disappears.** "If this text does not mention something the app shows or does today, it stays" (spec §2). The table "Where today's things go" is checked at every checkpoint.
- Views use tokens and style classes only: no colour, font name or theme name in `Views/`, `Controls/` or `ViewModels/`. A theme's name appears only in `Themes/<Name>/`, `Themes/ThemeList.cs` and `Strings.resx` ("Curio" as the app's own name is no theme name).
- Text sizes 12, 13, 14, 15, 16, 20, 26; body 14; nothing under 12. Spacing on the 4 px grid; the boards' other numbers become named tokens.
- Text at least 4.5 : 1, icons and outlines 3 : 1, against every surface they can stand on, in both modes.
- Motion only as in spec §11, at most 150 ms, none when `AnimationSettings.AnimationsEnabled()` is false.
- Icon-only buttons have a tooltip and an `AutomationProperties.Name`.
- Existing `x:Name`s stay where the thing stays; tests that looked at removed places are moved to the new place, never deleted because they fail.
- Every UI task ends by **looking at its snapshots** next to the board, dark and light, and fixing what differs. Snapshot names start with `mda-`; each is taken in dark and light.
- New string prefixes: `Theme…`, `Header…`, `Title…`, `Info…`; existing prefixes elsewhere. No invented technical words on screen.

## Where today's things go

| Today | New place | Task |
|---|---|---|
| Status bar: file count, activity, "Cancel" of a tag edit, "… more in All files" | title row | 4, 8 |
| Toasts bottom right | message strip | 4 |
| "Library" button and its menu | the logo in the header | 7 |
| Sidebar's Add files… / Add folder… | Add files and its arrow | 7 |
| Navigation list; disabled "Downloads" | header places; Downloads gone until M4 | 7 |
| Search box, suggestions, screen reader announcer | header | 7 |
| Two sort boxes | one sort button with a menu | 8 |
| "in Fate" with its menu and ✕ | the title, its parents, the switch, ✕ | 8 |
| Term chips, fixes, hint, "You deleted …" | row under the title row | 8 |
| Save search, Update, Save as new | title row | 8 |
| Banners | above the grid | 8 |
| Info/Jobs/Review/Check tabs | right side; the last three opened from the header | 7, 10, 12 |
| Inspector rows, names, hashes | facts and "More" | 10 |
| Add-tag box, tag rows, rating box | the box stays above; chips, four buttons | 11 |
| Drop highlight and the label of dragged files | the same, over the new page | 7, 9 |
| Trash's Restore (menu, Ctrl+R) and Tags' "Clear unused tags…" | also page buttons in the title row | 8 |
| Demo grid (`--demo-items`) | same page, without the parts that need a library | 7–10 |

## Review Focus

Inputs the spec implies and that are most likely to bite; each has its test in the task named.

1. **Settings from another version:** a `settings.json` with an unknown theme or mode must not make the whole file count as corrupt and forget the last library (Task 1: `Unknown_theme_words_keep_the_other_settings`).
2. **Very long names:** a 200-character file name, a hash as a name, a Russian folder path five levels deep: cut with "…", with the whole name in the tooltip, never pushing a button out of the window (Tasks 8, 9, 10: `Long_names_push_nothing_out`).
3. **Changes during the change:** an import of thousands of files, or deleting the open folder, while counts and covers are being read: the last state wins, and nothing is raised after closing (Task 6: `Counts_after_a_storm_equal_the_library`, `Nothing_is_raised_after_dispose`).
4. **Files without a picture:** not yet made thumbnails, undecodable files, a folder with only audio or an empty library: the drawn placeholder, no empty hole and no endless retry (Tasks 5, 9, 10: `A_file_without_a_picture_shows_its_icon`, `A_folder_without_pictures_shows_the_empty_folder`).
5. **Windows switches light/dark, or the user does, with a dialog, menu and message open:** everything on screen changes at once and the open dialog keeps what was typed (Task 16: `Switching_mode_restyles_open_dialogs_and_keeps_their_text`).

## Shared interfaces (the contract between tasks)

Every task uses these names and signatures exactly. A task that finds one unworkable stops and reports it.

**Themes (`src/Curio.App/Themes`, Task 1)**
- `ThemePack.cs`: `abstract class ThemePack : Styles { abstract string Key { get; } virtual bool HasLight => true; abstract Control CreateHeader(); abstract Control CreatePreviewFrame(); abstract ITilePainter TilePainter { get; } virtual void Release(); }`. `Release` frees decoded pictures; it is called after the next pack is in place. The header's `DataContext` is the `LibraryPageViewModel`, the frame's the `PreviewViewModel`.
- `ThemeList.cs`: `sealed record ThemeEntry(string Key, string Name, Func<ThemePack> Create)`; `static class ThemeList { static IReadOnlyList<ThemeEntry> All { get; } static ThemeEntry Default { get; } static ThemeEntry Find(string? key); }`. `Find` never fails. MD-a has one entry, `curio`.
- `ThemeService.cs`: `enum ThemeMode { System, Light, Dark }`; `sealed class ThemeService(Application app, AppSettingsStore? store) { ThemePack Pack { get; } string Theme { get; } ThemeMode Mode { get; } bool IsDark { get; } void Apply(string theme, ThemeMode mode); void Save(); void Toggle(); event Action? Changed; }`. `Apply` shows without saving; `Save` writes what shows; `Toggle` = the opposite of `IsDark`, applied and saved. `Changed` also comes when Windows changes while the mode is System. UI thread only.
- `App.Themes` (`ThemeService`), set in `App.Initialize` (default pack, so that tests and tools have one), then `Apply` of the stored choice before the first window. `UiContext.Themes` hands it to view models.
- `AppSettings`: `string Theme { get; set; } = "curio"`, `string ThemeMode { get; set; } = "system"` (`set`, as `IncludeSubfolders`; words, not an enum, see Review Focus 1).
- `Themes/Shared.axaml`: spacing, sizes, text sizes: the same for every theme. `Themes/Curio/{CurioTheme.axaml(.cs),Tokens.axaml,Icons.axaml,Controls/*.axaml}`. `Themes/Tokens.axaml` is deleted when Task 17 finds no user of it.
- `Themes/TokenKeys.cs`: `static class TokenKeys { IReadOnlyList<string> Brushes; IReadOnlyList<string> Icons; IReadOnlyList<string> Metrics; IReadOnlyList<(string Text, string Surface, double Least)> Pairs; }`: the list every pack must fill, and the pairs whose contrast is tested.

**Brush tokens** (board name in brackets). Kept names: `SurfaceBaseBrush` (page), `SurfaceRaisedBrush` (panel), `SeparatorBrush` (line), `TextPrimaryBrush` (ink), `TextSecondaryBrush` (dim), `Banner{Info,Warning,Error}Brush`, `ErrorTextBrush`, `DropHighlightBrush`, `Badge{Background,Text}Brush`, `Tag{Blue,Red,Green,Purple,Amber,Teal,Pink,Grey}Brush`. New: `ChromeBrush` (chrome), `FieldBrush` (fld), `HoverBrush` (hov), `SelectedBrush` (sel), `AccentBrush`, `OnAccentBrush`, `ChipBrush` (tag), `MatBrush` (mat, replaces `TilePlaceholderBrush`), `ShadeBrush` (shade), `FocusBrush` (ink), `DangerBrush`, `OnDangerBrush`, `FolderBackBrush` (fb), `FolderFrontBrush` (ff).

Values are the board's `.app` variables, dark and light, with these tag colours, which keep 4.5 : 1 on every surface (computed 2026-12-23):

| | Red | Purple | Green | Blue | Grey | Amber | Teal | Pink |
|---|---|---|---|---|---|---|---|---|
| Dark | F2917C | C3A2F0 | 7FCF92 | 7DB7F2 | B7C6C3 | E3BE7A | 74CBC4 | EE9CC0 |
| Light | 9E3420 | 6D40B0 | 19622E | 195C9F | 4D5B58 | 7D5300 | 09625C | A02F68 |

**Style classes** (Tasks 2, 3): Button `main`, `quiet`, `icon`, `link`, `danger`, and `enter` (set by code only); ToggleButton `place`, `panel`, `switch`; `Border.chip` (`error`, `warning`), `Button.fix`, `Border.banner` (`info`, `warning`, `error`), `Border.badge`, `Border.keycap`, `TextBlock.heading`, `TextBlock.secondary`, `ListBox.segments`.

**Controls (`src/Curio.App/Controls`)**
- `ThemeIcon.cs` (Task 2): `Control` with `IconKey` (a key of `TokenKeys.Icons`), `Size`, `Foreground`; draws the pack's geometry and follows a theme change.
- `TagChip.cs` (Task 3): `TemplatedControl` with `Text`, `ColorKey`, `CountText`, `IsImplied`, `RemoveCommand`, `RemoveName`, `AddCommand`, `AddName`, `Command`.
- `FolderIcon.cs` (Task 3): `Cover` (`Bitmap?`), `IsSmart`.
- `EmptyNote.cs` (Task 3): `IconKey`, `Title`, `Text`, optional `Content` for buttons.
- `EnterMark.cs` (Task 3): `static class EnterMark { static void Attach(Window window, Func<bool>? enterWorks = null); }`: spec §7's outline rule. Sets the class `enter` on the one button Enter would press.
- `ITilePainter.cs` (Task 5): `interface ITilePainter { Size CellSize { get; } void Measure(TileView tile, Size size); void Paint(DrawingContext context, TileView tile, in TileState state); }`, `readonly record struct TileState(bool Selected, bool Hovered, bool Focused)`.
- `MessageStrip.axaml` (Task 4), over `ToastHostViewModel`.

**Data (`src/Curio.Data`)**
- `Queries/FileQueries.cs` (Task 5): `TileInfo` gains a last parameter `string? Name = null` (the first arrival name with its ending, `ORDER BY id LIMIT 1` as `ExportPlanner` does).
- `Queries/LibraryCounts.cs` (Task 6): `sealed record PlaceCounts(int Inbox, int All, int Tags, int Trash)`; `static class LibraryCounts { static Task<PlaceCounts> PlacesAsync(SqliteDatabase db, CancellationToken ct); static Task<IReadOnlyDictionary<long, int>> FoldersAsync(SqliteDatabase db, FolderTree tree, bool withSubfolders, CancellationToken ct); static Task<IReadOnlyDictionary<long, long>> CoversAsync(SqliteDatabase db, FolderTree tree, IReadOnlyList<long> folders, bool withSubfolders, CancellationToken ct); }`. Files in the Trash count only in `Trash`. A file in two subfolders counts once.

**App services and view models (`src/Curio.App`)**
- `Services/SidebarCounts.cs` (Task 6): `sealed class SidebarCounts : IAsyncDisposable { SidebarCounts(LibraryHost host, Func<TimeSpan, CancellationToken, Task> delay); static readonly TimeSpan Gap; void Start(); void FilesChanged(); void FoldersChanged(); void SmartChanged(IReadOnlyCollection<long>? ids); bool WithSubfolders { get; set; } void Want(IReadOnlyCollection<long> folders, IReadOnlyCollection<long> smart); event Action<SidebarNumbers>? Changed; }`; `sealed record SidebarNumbers(PlaceCounts? Places, IReadOnlyDictionary<long, int> Folders, IReadOnlyDictionary<long, int> Smart, IReadOnlyDictionary<long, long> Covers)`. `Gap` = 250 ms. `Changed` comes on a worker thread. `Want` names the rows on screen, whose covers are read.
- `Services/CoverLoader.cs` (Task 9): `Task<Bitmap?> GetAsync(long fileId, CancellationToken ct)`: the T256 thumbnail decoded small, at most 200 kept.
- `ViewModels/PlaceViewModel.cs` (Task 7): `Key`, `Title`, `IconKey`, `Count` (`int?`), `CountText`, `Waits`, `IsCurrent`, `OpenCommand`. `LibraryPageViewModel.Places` replaces `NavItems` in the view; `SelectedView` stays the state behind it and is null while a folder or smart folder is open.
- `ViewModels/RightPaneViewModel.cs` (Task 7): gains `void Toggle(RightPaneTab tab)` (open again = back to Info), `bool IsOpen` (narrow windows), `ShowInfoCommand`.
- `ViewModels/PageLayout.cs` (Task 7): `sealed record PageLayout(bool PanelLabels, bool RightOverlay, bool PlaceLabels, bool SidebarKeys, bool Art) { static PageLayout For(double width, double height, double searchWidth); }`: spec §6.5 as one pure function.
- `ViewModels/TitleViewModel.cs` (Task 8): `Title`, `Parents`, `CountText`, `HasSubfoldersSwitch`, `IncludeSubfolders`, `CloseCommand`, `CloseName`, `SortText`, `Buttons`.
- `ViewModels/PreviewViewModel.cs` (Task 10): `Picture`, `Placeholder`, `FileName`, `Stack` (up to three `Bitmap`s), `CountText`, `State` (`Nothing`, `One`, `Several`), `void Show(IReadOnlyList<long> selected, long? focused)`, `Task CloseAsync()`.

## File Structure

| File | Responsibility |
|---|---|
| `src/Curio.App/Themes/{ThemePack,ThemeList,ThemeService,TokenKeys}.cs`, `Shared.axaml` | the kit: what a pack is, which there are, which one is on |
| `src/Curio.App/Themes/Curio/**` | the Curio pack: tokens, icons, control looks, header, preview frame, tile painter |
| `src/Curio.App/Assets/Fonts/GolosText-{400,500,600,700}.ttf`, `Assets/curio.ico` | font and app icon |
| `src/Curio.App/Controls/{ThemeIcon,TagChip,FolderIcon,EmptyNote,EnterMark,ITilePainter}.cs`, `MessageStrip.axaml(.cs)` | parts every theme styles |
| `src/Curio.App/Services/{SidebarCounts,CoverLoader}.cs`, `src/Curio.Data/Queries/LibraryCounts.cs` | numbers and covers |
| `src/Curio.App/ViewModels/{Place,Title,Preview}ViewModel.cs`, `PageLayout.cs` | what the new page shows |
| `src/Curio.App/Views/{TitleRow,Sidebar,PreviewPanel,FactsPanel,SettingsSections}.axaml` | page parts taken out of `LibraryPage.axaml` and `SettingsWindow.axaml` |
| `tests/Curio.App.Tests/{ThemeKitTests,ThemeGallery,ThemeSnapshotTests,…}.cs` | pack tests, gallery, pictures |
| `docs/windows-smoke/MDa.md`, `docs/benchmarks/md-look.md` | the user's checklist, measurements |

## Task list

| # | Task | Kind | Bead | Depends on |
|---|---|---|---|---|
| 1 | Theme kit, Curio's tokens and font, light and dark | easy | ts-8lt.2 | — |
| 2 | Looks of the ordinary controls, icons, gallery | easy | ts-8lt.3 | 1 |
| 3 | Curio's own parts and the Enter outline | easy | ts-8lt.4 | 2 |
| 4 | Window frame and messages | easy (window chrome through Avalonia's own API) | ts-8lt.5 | 3 |
| 5 | The grid tile, with names | easy | ts-8lt.6 | 2 |
| 6 | Counts and covers underneath | **risky** (concurrency) | ts-8lt.7 | — |
| | **Checkpoint A: Opus Low batch review of Tasks 1–6, push** | | | |
| 7 | Header: library, places, search, Add files, panels, theme | easy | ts-8lt.8 | 4, 6 |
| 8 | Title row, sort, search feedback, banners | easy | ts-8lt.9 | 7 |
| 9 | Sidebar: folders with covers and counts, keys | easy | ts-8lt.10 | 6, 7 |
| 10 | Right side: preview, name, facts | easy | ts-8lt.11 | 7 |
| 11 | Tags as chips, rating, several files | easy | ts-8lt.12 | 10 |
| | **Checkpoint B: Opus Low batch review of Tasks 7–11, push. Pictures of the library page to RAZUMNO** | | | |
| 12 | Jobs, Review and Check | easy | ts-8lt.13 | 7 |
| 13 | Tags page | easy | ts-8lt.14 | 8 |
| | **Pictures of the panels and the Tags page to RAZUMNO** | | | |
| 14 | Start, Opening, empty states, tool windows, app icon | easy | ts-8lt.15 | 4 |
| 15 | Dialogs | easy | ts-8lt.16 | 3, 4 |
| 16 | Settings in sections, light or dark | easy | ts-8lt.17 | 15 |
| | **Checkpoint C: Opus Low batch review of Tasks 12–16, push. Pictures of the dialogs to RAZUMNO** | | | |
| 17 | Sizes, long names, keyboard; no old look left | easy | ts-8lt.18 | all above |
| 18 | Speed, memory, size | easy | ts-8lt.19 | 17 |
| 19 | Windows checklist `MDa.md`, README, docs | easy | ts-8lt.20 | 17 |
| | **Final whole-milestone review: Opus High, at most two rounds** | | | |

The work goes on while RAZUMNO looks at pictures. What they want changed becomes a bead and is fixed before the PR.

---

### Task 1: Theme kit, Curio's tokens and font, light and dark (`ts-8lt.2`)

**Files:**
- Create: `Themes/{ThemePack,ThemeList,ThemeService,TokenKeys}.cs`, `Themes/Shared.axaml`, `Themes/Curio/{CurioTheme.axaml,CurioTheme.axaml.cs,Tokens.axaml}`, `Assets/Fonts/GolosText-*.ttf` (all in `src/Curio.App`)
- Modify: `App.axaml(.cs)`, `Program.cs`, `Curio.App.csproj`, `Directory.Packages.props`, `Services/{AppSettings,AppSettingsStore,IUiDispatcher}.cs` (`UiContext`), `THIRD-PARTY.md`, `tests/Curio.App.Tests/{TestAppBuilder,ThemeTokenTests}.cs`
- Test: `tests/Curio.App.Tests/ThemeKitTests.cs`

**Interfaces:** Produces the Themes block and the brush tokens. `CreateHeader`, `CreatePreviewFrame` and `TilePainter` return simple stand-ins until Tasks 7, 10 and 5.

**Acceptance Criteria:**
- The app starts in the stored theme and mode without a flash of another one; nothing stored means Curio, as Windows is.
- Golos Text (static files 400, 500, 600, 700 from Google Fonts, Latin and Cyrillic, unchanged) is the font everywhere, then `Segoe UI`, `Yu Gothic UI`, `Microsoft YaHei UI`, `Malgun Gothic`. `THIRD-PARTY.md` has its version, SHA-256 per file and licence text. The Inter package and `WithInterFont` are gone.
- Old token keys that later tasks remove still resolve, so that the app looks whole after every task.
- Swapping packs while a window is open changes every control, and the pack that left is garbage.

- [ ] **Step 1: Write the failing tests**

```csharp
[AvaloniaTheory, MemberData(nameof(PacksAndModes))] public void A_pack_has_every_token(string key, bool dark)       // TokenKeys.Brushes, Icons, Metrics
[AvaloniaTheory, MemberData(nameof(PacksAndModes))] public void Text_and_icons_are_readable(string key, bool dark)  // every TokenKeys.Pairs: contrast >= Least
[AvaloniaFact] public void Unknown_theme_words_keep_the_other_settings()  // {"LastLibraryPath":"x","Theme":"zz","ThemeMode":"zz"} → "x" kept, Curio, System, no settings.corrupt.json
[AvaloniaFact] public void Toggle_sets_the_opposite_of_what_is_on_and_saves_it()
[AvaloniaFact] public void System_follows_the_platform_and_a_chosen_mode_does_not()   // app.PlatformSettings colour values raised by the test
[AvaloniaFact] public void Swapping_packs_restyles_an_open_window_and_frees_the_old_pack()  // test-only second pack; WeakReference dead after GC
[AvaloniaFact] public void Text_is_drawn_in_the_packs_font()   // TextBlock's glyph typeface family is "Golos Text" for "Aa" and "Жд"
```
`Pairs` holds: `TextPrimary`, `TextSecondary` and all tag colours on Chrome, SurfaceBase, SurfaceRaised, Field, Hover, Selected, Chip, Mat at 4.5; `TextPrimary` on the three banners at 4.5; `ErrorText` on SurfaceBase and SurfaceRaised at 4.5; `OnAccent` on Accent, `OnDanger` on Danger, `BadgeText` on BadgeBackground over white and over black at 4.5; Accent and Focus on Chrome, SurfaceBase, SurfaceRaised, Hover, Selected at 3.

- [ ] **Step 2: Run** `dotnet test tests/Curio.App.Tests --filter "FullyQualifiedName~ThemeKit"` → FAIL (types missing).
- [ ] **Step 3: Implement.** `ThemePack` derives from `Styles` and is loaded by its compiled XAML; `ThemeService.Apply` inserts the new pack after `FluentTheme`, then removes the old one, then calls `Release`.
- [ ] **Step 4: Run** the same, then `--filter "Category!=Performance"` → PASS.
- [ ] **Step 5: Commit** `feat(ts-8lt.2): theme kit with Curio's colours and font`.

---

### Task 2: Looks of the ordinary controls, icons, gallery (`ts-8lt.3`)

**Files:**
- Create: `Themes/Curio/Icons.axaml`, `Themes/Curio/Controls/{Buttons,Inputs,Lists,Menus,Bars}.axaml`, `Controls/ThemeIcon.cs`, `tests/Curio.App.Tests/{ThemeGallery,ThemeSnapshotTests}.cs`

**Acceptance Criteria:**
- Every control of spec §5.1's list has a Curio `ControlTheme`: Button (normal, `main`, `quiet`, `icon`, `link`, `danger`), ToggleButton (`place`, `panel`, `switch`), TextBox, ComboBox and items, CheckBox, ListBoxItem, ContextMenu, MenuFlyout, MenuItem (with check mark and key text), Separator, ToolTip, ScrollBar, ProgressBar, Slider, Expander, HyperlinkButton, GridSplitter (drawn 1 px wide, 5 px to grab), and `ListBox.segments`.
- States differ without colour alone where it matters: checked, selected, disabled. A 2 px outline with a 2 px gap in `FocusBrush` shows only after keyboard use (`:focus-visible`).
- Icons are Curio's own from the board, as geometries on a 20 × 20 grid with one stroke width: inbox, files, tags, trash, search, plus, arrow, jobs, review, check, sun, moon, settings, close, sort, folder, info, more, copy, restore, undo, warning, error, pick, and the tile placeholders.
- `ThemeGallery` (test project) builds a window with every control in every state from code; MD-b runs it with its packs.

- [ ] **Step 1: Write the failing tests:** `Every_listed_control_has_a_look_of_the_pack` (for each type of the list, the resolved `ControlTheme` belongs to the pack, not to `FluentTheme`), `Keyboard_focus_shows_an_outline_and_a_click_does_not`, `An_icon_follows_a_theme_change`, `Disabled_and_checked_look_different_in_grey` (rendered to greyscale, differ from the plain state), snapshots `mda-gallery-{dark,light}`.
- [ ] **Step 2: Run** `--filter "FullyQualifiedName~ThemeKit|FullyQualifiedName~ThemeSnapshot"` → FAIL. - [ ] **Step 3: Implement.** - [ ] **Step 4: Run** the same → PASS; look at both pictures.
- [ ] **Step 5: Commit** `feat(ts-8lt.3): Curio's buttons, fields, lists, menus and icons`.

---

### Task 3: Curio's own parts and the Enter outline (`ts-8lt.4`)

**Files:**
- Create: `Controls/{TagChip,FolderIcon,EmptyNote,EnterMark}.cs`, `Themes/Curio/Controls/Parts.axaml`
- Modify: `Views/EnterGuard.cs` (says whether Enter works), `ThemeGallery.cs`
- Test: `tests/Curio.App.Tests/{EnterMarkTests,PartsTests}.cs`

**Acceptance Criteria:**
- Banner, chip, fix chip, tag chip (tag-shaped, as on the board), count badge, key cap, section heading, folder icon (a card folder with a brass label holder and the cover sticking out; empty without a cover; smart folders told apart by shape), empty state: all in the gallery.
- **Enter outline (step 23):** exactly one button has the class `enter`: the focused button, else the window's default button. It moves with Tab. It is not there when Enter does nothing: while no button has the focus and `enterWorks` says false, or there is no default button. It has the filled accent look **and** a 3 px outline with a 3 px gap in `FocusBrush`; a danger button keeps its red fill and gets the outline.
- `EnterGuard` holding back an Enter does not hide the outline (it lasts a moment and would flicker).

- [ ] **Step 1: Write the failing tests:** `The_default_button_is_marked_when_the_window_opens`, `The_mark_follows_Tab_and_Enter_presses_the_marked_button`, `In_a_text_box_the_default_button_is_marked`, `Nothing_is_marked_while_Enter_does_nothing`, `Never_two_buttons_are_marked` (walk all focusable controls of a dialog), `A_chip_runs_its_commands_by_mouse_and_keyboard`.
- [ ] **Step 2: Run** `--filter "FullyQualifiedName~EnterMark|FullyQualifiedName~Parts"` → FAIL. - [ ] **Step 3: Implement.** - [ ] **Step 4: Run** the same → PASS.
- [ ] **Step 5: Commit** `feat(ts-8lt.4): chips, folder icons and the button Enter presses`.

---

### Task 4: Window frame and messages (`ts-8lt.5`)

**Files:**
- Create: `Controls/MessageStrip.axaml(.cs)`, `Views/TitleRow.axaml(.cs)` (for now: the count, "… more in All files", the message, activity and Cancel; Task 8 completes it)
- Modify: `Views/MainWindow.axaml(.cs)`, `Views/LibraryPage.axaml(.cs)`, `ViewModels/{LibraryPageViewModel,ShellViewModel}.cs`
- Delete: `Views/ToastHost.axaml(.cs)`, the status bar
- Test: `MainWindowTests.cs`, `ToastHostTests.cs`

**Interfaces:** Consumes `ToastHostViewModel` unchanged. Produces `LibraryPageViewModel.Messages` (`ToastHostViewModel`) and the header area `HeaderSlot` (56 high as on the board).

**Acceptance Criteria:**
- `ExtendClientAreaToDecorationsHint` with Curio's own minimize, maximize and close buttons, marked with `WindowDecorationProperties.ElementRole`, so that Windows drags, double-clicks, snaps and closes them as its own. Mica is gone. On Linux the window opens as before.
- Every page's top strip drags the window: Start and Opening have one too.
- A message shows in **one** place: beside the title on the library page, at the top on Start and Opening. It outlives the page it was shown on ("Restored the backup"). A filled strip with a thick accent mark at its left, at most two lines, the whole text in its tooltip, its actions as links, and a close button.
- `ToastService`'s rules, times and texts stay; the strip never takes the focus; `AutomationProperties.LiveSetting` is polite as today.
- When less than 280 px is free beside the title, the strip lies over the top of the grid. It never moves the grid.
- Work in progress (`ActivityText`, with Cancel for tag edits) stands in the same place, behind a message if there is one, quieter and without the mark.
- It slides in within 150 ms, or appears at once when Windows' animations are off.

- [ ] **Step 1: Write the failing tests:** `A_message_shows_beside_the_title_and_nowhere_else`, `A_message_outlives_the_library_page`, `A_message_shows_on_the_start_and_opening_pages`, `A_narrow_title_row_puts_the_message_over_the_grid_without_moving_it` (grid's bounds equal before and after), `A_message_never_takes_the_focus`, `Work_and_its_Cancel_stand_behind_the_message`, `The_window_buttons_have_roles_and_names`; snapshots `mda-message-{start,library,undo}`.
- [ ] **Step 2: Run** `--filter "FullyQualifiedName~MainWindow|FullyQualifiedName~Toast"` → FAIL. - [ ] **Step 3: Implement.** - [ ] **Step 4: Run** the same and `~Shell` → PASS.
- [ ] **Step 5: Commit** `feat(ts-8lt.5): own title bar, messages where one looks`.

---

### Task 5: The grid tile, with names (`ts-8lt.6`)

**Files:**
- Create: `Controls/ITilePainter.cs`, `Themes/Curio/CurioTilePainter.cs`
- Modify: `src/Curio.Data/Queries/FileQueries.cs`, `Controls/{TileView,VirtualizingUniformGrid}.cs`, `ViewModels/FileTile.cs`, `Views/ResultsGrid.axaml(.cs)`, `Views/LibraryPage.axaml` (demo grid)
- Test: `tests/Curio.Data.Tests/FileQueriesTests.cs`, `tests/Curio.App.Tests/{TilePainterTests,GridSnapshotTests,GridPerformanceTests}.cs`

**Acceptance Criteria:**
- Cells at least 156 × 204, stretched to the row, gap 8, whole pixels at 100, 125, 150 and 175 % (closes `ts-i9e.11`).
- The picture fills the tile when that cuts off at most 30 % of it, else it is shown whole on the mat. The rule is one pure function: `static bool Fills(Size picture, Size tile)`; a picture with a side of 0 does not fill.
- Curio's tile: corners 5, no frame; selected: thick accent frame, a gap, a corner with a tick; hovered: thin frame; keyboard focus adds the outline on the focused tile only. Badge, placeholder icons, playing loops and the quarantine tooltip as now.
- The name (first arrival name without its ending, `DisplayText.SanitizeName`) is the tile's accessible name; Curio does not draw it. It is read in the same statement as the rest.
- A painter makes no controls; text layouts live until the tile's file or width changes.
- Dragging, the drop line, the scroll place and arrow keys work with cells that are not square.

- [ ] **Step 1: Write the failing tests:** Data: `GetTiles_returns_the_first_arrival_name`, `A_file_without_names_has_none`. App: `[InlineData(156,204,true)][InlineData(300,200,false)][InlineData(200,200,true)][InlineData(0,10,false)] A_picture_fills_only_when_little_is_cut`, `Selected_hovered_and_focused_look_different_in_grey`, `A_file_without_a_picture_shows_its_icon`, `Gaps_are_equal_at_every_scale`, `A_tile_is_named_after_its_file`; snapshots `mda-grid-{dark,light,150}`. `GridPerformanceTests` run with the painter at the new size, budgets 8 and 16 ms unchanged.
- [ ] **Step 2: Run** `--filter "FullyQualifiedName~FileQueries|FullyQualifiedName~Tile|FullyQualifiedName~Grid"` → FAIL. - [ ] **Step 3: Implement.** - [ ] **Step 4: Run** the same, and `--filter "FullyQualifiedName~GridPerformance"` → PASS.
- [ ] **Step 5: Commit** `feat(ts-8lt.6): upright tiles drawn by the theme`.

---

### Task 6: Counts and covers underneath (`ts-8lt.7`), risky

**Files:**
- Create: `src/Curio.Data/Queries/LibraryCounts.cs`, `src/Curio.App/Services/SidebarCounts.cs`
- Modify: `ViewModels/{LibraryPageViewModel,ShellViewModel}.cs` (start, news, closing)
- Test: `tests/Curio.Data.Tests/{LibraryCountsTests,Performance/LibraryCountsBenchmark}.cs`, `tests/Curio.App.Tests/SidebarCountsTests.cs`

**Acceptance Criteria:**
- The numbers equal what opening the place, folder or smart folder shows. The cover is the newest file (by import) that the folder shows; a smart folder's is its first result.
- News comes from: imports, Trash and restore, archive, folder and tag changes, purge. At most one reading per 250 ms; the last change always gets one. An edit that cannot change a smart folder need not recount it; when that cannot be told, all are recounted.
- Smart folders are counted one at a time, only while no search, edit or import runs, and each reading can be cancelled.
- A reading failure is logged and leaves the old numbers; the next change reads again.
- After `DisposeAsync` nothing is raised and nothing runs; closing waits for it before the host is disposed.
- 500,000 files, 1,000 folders with 500,000 places: the four places ≤ 50 ms, all folders ≤ 200 ms. If the measurements need an index, it is `0008_counts.sql`.

**Design:** one lock, "dirty" flags and one running reader, as `MatchCounter` does it; the `Changed` record is complete each time, so a listener never has to merge. Folders with subfolders need distinct unions: read `folder_files` once in key order into `FileSet`s and unite upwards through the tree; without subfolders a `GROUP BY` does. Do not fill `TagIndex`'s cache from here (use its internal `ReadAsync` if at all).

- [ ] **Step 1: Write the failing tests:** Data: `Places_count_each_status`, `Folder_counts_equal_the_search` (random trees and files, 200 rounds, compared with `ISearchEngine` in both modes), `A_file_in_two_subfolders_counts_once`, `Trashed_files_count_nowhere_else`, `The_cover_is_the_newest_file`. App: `A_storm_of_changes_reads_at_most_every_250_ms` (fake delay), `Counts_after_a_storm_equal_the_library`, `Smart_folders_wait_for_the_users_work`, `A_failed_reading_keeps_the_old_numbers`, `Nothing_is_raised_after_dispose`, `Closing_the_library_waits_for_the_reader`.
- [ ] **Step 2: Run** `--filter "FullyQualifiedName~LibraryCounts|FullyQualifiedName~SidebarCounts"` → FAIL. - [ ] **Step 3: Implement.** - [ ] **Step 4: Run** the same and the benchmark → PASS; numbers into `docs/benchmarks/md-look.md`.
- [ ] **Step 5: Commit** `feat(ts-8lt.7): counts and covers for the sidebar`. Quick Opus Low review.

**Checkpoint A.**

---

### Task 7: Header (`ts-8lt.8`)

**Files:**
- Create: `Themes/Curio/CurioHeader.axaml(.cs)`, `ViewModels/{PlaceViewModel,PageLayout}.cs`
- Modify: `Views/{LibraryPage,SearchBar,ImportCommands}.axaml(.cs)`, `ViewModels/{LibraryPageViewModel,RightPaneViewModel,SearchBarViewModel}.cs`, `Strings.resx`
- Test: `tests/Curio.App.Tests/{HeaderTests,PageLayoutTests}.cs`, `SearchPageTests.cs`

**Interfaces:** Consumes `SidebarCounts.Changed`, `ThemeService`. Produces `Places`, `RightPane.Toggle`, `PageLayout`.

**Acceptance Criteria:**
- As drawn: the logo (butterfly under glass) with the library menu; Inbox, All files, Tags, Trash as tabs that join the page, with icon and number; the search box; Add files with its arrow (Add files…, Add folder…); Jobs, Review, Check; theme button; Settings.
- Places open what they open today; numbers appear when known, without a jump of the layout, grouped by culture ("12 480"). The Inbox place, Review and Check carry a mark while something waits there.
- Search with its suggestions works from every page; Escape, arrows, Tab and IME behave as in today's tests. From the Tags page the first search opens All files.
- Jobs, Review, Check show their panel; pressing again or Esc in the panel goes back to the file information; Jobs shows a turning ring while something runs (still when animations are off).
- The theme button says "Dark theme" or "Light theme" (what is on), its tooltip "Dark theme is on. Switch to light".
- `PageLayout.For`: panel labels from 1200 up; right side as an overlay under 1040; places without names while the search box would be under 240; sidebar keys and art from 700 high.
- Tab goes through the header in reading order.

- [ ] **Step 1: Write the failing tests:** `[InlineData(1440,900,400)] … PageLayout_follows_the_table` (each edge: 1199/1200, 1039/1040, 239/240, 699/700), `A_place_opens_its_view_and_is_marked`, `With_a_folder_or_smart_folder_open_no_place_is_marked`, `A_search_on_the_Tags_page_opens_All_files`, `A_panel_button_opens_and_closes_its_panel`, `Escape_in_a_panel_goes_back_to_the_file`, `The_theme_button_names_what_is_on`, `Every_header_part_has_a_command_and_a_name`, `Closed_library_leaves_no_listener`; snapshots `mda-header-{900,1040,1200,1440}`.
- [ ] **Step 2: Run** `--filter "FullyQualifiedName~Header|FullyQualifiedName~PageLayout|FullyQualifiedName~SearchPage"` → FAIL. - [ ] **Step 3: Implement.** - [ ] **Step 4: Run** the same and `~LibraryPage|~ImportCommands` → PASS.
- [ ] **Step 5: Commit** `feat(ts-8lt.8): the header`.

---

### Task 8: Title row, sort, search feedback, banners (`ts-8lt.9`)

**Files:**
- Create: `ViewModels/TitleViewModel.cs`
- Modify: `Views/{TitleRow,LibraryPage,SearchBar}.axaml(.cs)`, `ViewModels/{LibraryPageViewModel,SearchBarViewModel,FolderScopeViewModel}.cs`, `Strings.resx`
- Test: `tests/Curio.App.Tests/TitleRowTests.cs`, `FolderScopeTests.cs`, `SmartFolderPageTests.cs`

**Acceptance Criteria:**
- Title and number as in spec §6.2; in a folder its parents small in front, "With subfolders" when it has any, ✕ to leave. A number that changes does not flicker.
- "Save this search", "Update '…'", "Save as new" appear as today.
- Page buttons: Restore in the Trash (for the selection), Clear unused tags… on Tags.
- One sort button names the order ("Newest first", "Largest first", "Longest first", "Most pixels first", their opposites, "My order"); its menu has the keys and the direction, "My order" only while offered, the direction off with it. On the Tags page it sorts tags.
- Term chips, fixes, hint and "You deleted this file on …" have a row under the title row, only when there is something to say. Banners stay above the grid, with their actions and Dismiss.
- At most: title, parents and message shrink with "…"; buttons never leave the window.

- [ ] **Step 1: Write the failing tests:** `The_title_names_the_place_folder_or_smart_folder`, `Parents_stand_before_a_subfolder`, `Leaving_the_folder_keeps_the_search_text`, `The_sort_button_names_the_order` (every key × direction), `My_order_is_offered_only_in_one_folder`, `The_feedback_row_is_gone_when_there_is_nothing_to_say`, `Long_names_push_nothing_out` (900 px, 200-character folder five levels deep, a message showing: every button's bounds lie inside the window), `Restore_in_the_title_row_restores_the_selection`; snapshots `mda-title-{inbox,folder,smart,search-warning,banners}`.
- [ ] **Step 2: Run** `--filter "FullyQualifiedName~TitleRow|FullyQualifiedName~FolderScope|FullyQualifiedName~SmartFolder"` → FAIL. - [ ] **Step 3: Implement.** - [ ] **Step 4: Run** the same and `~Search|~Banner` → PASS.
- [ ] **Step 5: Commit** `feat(ts-8lt.9): title row, one sort button, search feedback`.

---

### Task 9: Sidebar (`ts-8lt.10`)

**Files:**
- Create: `Views/Sidebar.axaml(.cs)`, `Services/CoverLoader.cs`
- Modify: `Views/{FolderTree,SmartFolders,LibraryPage}.axaml(.cs)`, `ViewModels/{FolderTreeViewModel,SmartFoldersViewModel}.cs` (rows gain `CountText`, `Cover`)
- Test: `tests/Curio.App.Tests/{SidebarTests,CoverLoaderTests}.cs`, `FolderTreeTests.cs`

**Acceptance Criteria:**
- Folders with a +, then Smart folders, each row with drawn icon, cover, name and number. Tree arrows, indent, menus, keys, dragging, 700 ms opening and drop marks work as in today's tests.
- Covers are asked only for rows on screen (`SidebarCounts.Want`), decoded at twice their drawn size, and at most 200 are kept. A cover that comes late for a row that shows another folder by then is dropped.
- 10,000 folders still scroll (one virtualized list).
- At the bottom T, A, F, Del with their words, in the Trash Ctrl+R; hidden when the folders would get less than 200 px or the window is under 700 high.
- The long name is cut with "…" before the number and stands whole in the tooltip.

- [ ] **Step 1: Write the failing tests:** `A_row_shows_its_number_and_cover`, `A_folder_without_pictures_shows_the_empty_folder`, `Only_rows_on_screen_ask_for_covers`, `A_late_cover_does_not_land_on_another_folder`, `The_keys_change_in_the_Trash`, `The_keys_give_way_to_the_folders`, `Long_names_push_nothing_out`, `At_most_200_covers_are_kept`; snapshots `mda-sidebar-{dark,light,russian}`.
- [ ] **Step 2: Run** `--filter "FullyQualifiedName~Sidebar|FullyQualifiedName~Cover|FullyQualifiedName~FolderTree"` → FAIL. - [ ] **Step 3: Implement.** - [ ] **Step 4: Run** the same and `~TileDrag|~SmartFolder` → PASS.
- [ ] **Step 5: Commit** `feat(ts-8lt.10): folders with covers and numbers`.

---

### Task 10: Right side: preview, name, facts (`ts-8lt.11`)

**Files:**
- Create: `ViewModels/PreviewViewModel.cs`, `Views/{PreviewPanel,FactsPanel}.axaml(.cs)`, `Themes/Curio/CurioPreviewFrame.axaml(.cs)`
- Modify: `Views/{InspectorPanel,LibraryPage}.axaml(.cs)`, `ViewModels/{InspectorViewModel,LibraryPageViewModel}.cs`
- Test: `tests/Curio.App.Tests/{PreviewViewModelTests,RightSideTests}.cs`, `InspectorPageTests.cs`

**Acceptance Criteria:**
- One file: the T256 thumbnail at once, then the T768 one in the same place, without a jump. Videos and animations show a still. Fast arrow keys: a picture of a file no longer selected is never shown, and T768 is asked only after the selection has rested 150 ms.
- Under it the file's first name with its ending, two lines at most, whole in the tooltip.
- Facts: type, size, dimensions, length, added, where it is. "More" (closed at first; its state is kept while the app runs) has the other rows, names with "real type", and hashes with Copy. "Cannot be decoded" and the like stand above the facts.
- Nothing selected: the empty frame and "Select a file to see its details."
- Between 900 and 1039 px the right side is closed; "Info" in the title row, or Jobs/Review/Check, opens it over the grid; Esc and a press outside close it and the focus goes back to the grid. `T` opens it too.
- On closing the library, bitmaps are released.

- [ ] **Step 1: Write the failing tests:** `The_small_picture_shows_before_the_large_one`, `A_late_picture_of_another_file_is_dropped`, `Holding_an_arrow_key_asks_for_no_large_pictures`, `A_file_without_a_picture_shows_its_icon`, `Six_facts_show_and_the_rest_is_under_More` (all rows of today's inspector are found in one of the two), `A_narrow_window_opens_the_right_side_over_the_grid`, `T_opens_the_closed_right_side_and_focuses_the_box`, `Closing_frees_the_pictures`, `Long_names_push_nothing_out`; snapshots `mda-info-{one,nothing,undecodable,overlay}`.
- [ ] **Step 2: Run** `--filter "FullyQualifiedName~Preview|FullyQualifiedName~RightSide|FullyQualifiedName~Inspector"` → FAIL. - [ ] **Step 3: Implement.** - [ ] **Step 4: Run** the same → PASS.
- [ ] **Step 5: Commit** `feat(ts-8lt.11): preview and facts`.

---

### Task 11: Tags as chips, rating, several files (`ts-8lt.12`)

**Files:**
- Modify: `Views/{TagPanel,TagBox}.axaml(.cs)`, `ViewModels/{TagPanelViewModel,PreviewViewModel}.cs`, `Strings.resx`
- Test: `tests/Curio.App.Tests/{TagChipsTests,TagPanelPageTests,TagPanelViewModelTests}.cs`

**Acceptance Criteria:**
- Groups in today's order with their colour on the group's name; each tag a chip with its number and ✕. Click, Ctrl+click, right-click menu, rename, synonym, parent, "from saber" for implied tags (dimmed, tooltip, no ✕): all as today's rows.
- A group shows 60 chips, then "Show all 340" (up to 500), or "Show 500 more". Another selection closes it again.
- Rating: four buttons; pressing the chosen one takes it off; with mixed ratings none is chosen and "mixed" stands beside them. Undo as today.
- Several files: a stack of the first three pictures with "40 files"; chips "12 of 40" with + and ✕; the facts are the total size.
- 5,000 files with 3,000 different tags: the panel is ready within 100 ms of its data on the UI thread (measured in a test like `GridPerformanceTests`).
- The states stay: Trash note, "Counting tags…", no tags, tags could not be read.

- [ ] **Step 1: Write the failing tests:** `A_group_shows_60_chips_until_asked`, `More_than_500_come_in_steps`, `Another_selection_folds_the_group`, `Pressing_the_chosen_rating_takes_it_off`, `Mixed_ratings_choose_none_and_say_so`, `A_chip_does_all_a_row_did` (every command of `TagPanelItem`), `Several_files_show_a_stack_and_a_number`, `Thousands_of_tags_do_not_freeze_the_panel` (Category Performance); snapshots `mda-tags-{one,several,many,trash}`.
- [ ] **Step 2: Run** `--filter "FullyQualifiedName~TagChips|FullyQualifiedName~TagPanel|FullyQualifiedName~TagBox"` → FAIL. - [ ] **Step 3: Implement.** - [ ] **Step 4: Run** the same and `~BulkEdit` → PASS.
- [ ] **Step 5: Commit** `feat(ts-8lt.12): tags as chips, rating as buttons`.

**Checkpoint B.** The orchestrator takes `mda-page-{dark,light}` (1440 × 900, real pictures, one file, several files) and posts them.

---

### Task 12: Jobs, Review and Check (`ts-8lt.13`)

**Files:** Modify `Views/{JobsPanel,ImportReviewPanel,LibraryCheckPanel}.axaml(.cs)`; tests `{JobsSnapshotTests,ReviewSnapshotTests,CheckSnapshotTests}.cs`.

**Acceptance Criteria:** Each panel has the board's section heading, a back button to the file information, and its empty state as `EmptyNote`. Jobs: running work first, a bar with the percentage, reports and problems as today, with Cancel, Continue, Dismiss and "Clear finished". Review: the two pictures side by side in the preview frame, the reason, and today's buttons, with the one that deletes as `danger`. Check: findings grouped as today with their actions. Every button and text of today is there.

- [ ] **Step 1: Write the failing tests:** `Every_command_of_the_panel_is_on_screen` per panel (reflection-free list of today's commands), snapshots `mda-{jobs,review,check}-{full,empty}`. - [ ] **Step 2: Run** `--filter "FullyQualifiedName~Jobs|FullyQualifiedName~Review|FullyQualifiedName~Check"` → FAIL. - [ ] **Step 3: Implement.** - [ ] **Step 4: Run** the same → PASS.
- [ ] **Step 5: Commit** `feat(ts-8lt.13): Jobs, Review and Check in the new look`.

---

### Task 13: Tags page (`ts-8lt.14`)

**Files:** Modify `Views/TagsPage.axaml(.cs)`, `ViewModels/TagsPageViewModel.cs` (its sort goes to the title row); tests `{TagsPageSnapshotTests,TagsPageViewModelTests}.cs`.

**Acceptance Criteria:** The table (name, group, files, synonyms, parents) with several selected rows, filter, groups with their colours and their adding, renaming, recolouring and deleting, and the chosen tag's rules and buttons underneath are all there. The right side stays as it is today. 100,000 tags still scroll. Column heads line up with their cells at every width from 900 up.

- [ ] **Step 1: Write the failing tests:** `Every_command_of_the_Tags_page_is_on_screen`, `Heads_line_up_with_cells` (900, 1200, 1440), `The_title_rows_sort_sorts_tags`, snapshots `mda-tagspage-{dark,light,900,empty}`. - [ ] **Step 2: Run** `--filter "FullyQualifiedName~TagsPage"` → FAIL. - [ ] **Step 3: Implement.** - [ ] **Step 4: Run** the same and `~TagActions` → PASS.
- [ ] **Step 5: Commit** `feat(ts-8lt.14): the Tags page in the new look`. Pictures to RAZUMNO.

---

### Task 14: Start, Opening, empty states, tool windows, app icon (`ts-8lt.15`)

**Files:**
- Create: `src/Curio.App/Assets/curio.ico`, `docs/design/icon/{curio.svg,curio-small.svg,make-icon.js}`
- Modify: `Views/{StartPage,OpeningPage,ReviewPeekWindow,MakeThumbnailWindow,ResultsGrid}.axaml(.cs)`, `Curio.App.csproj` (`ApplicationIcon`)
- Test: `tests/Curio.App.Tests/{StartSnapshotTests,AppIconTests}.cs`

**Acceptance Criteria:** Start has the logo, Create (with the Enter outline), Open, Restore, and today's messages for a damaged or missing library. Opening shows its stage and bar. Every `EmptyReason` has the theme's picture and today's text; the empty Inbox and an empty library keep their Add buttons. Review comparison and Make a thumbnail have the themed frame. The icon has 16, 20, 24, 32, 40, 48, 64, 128 and 256 px, the simpler drawing up to 24, for the window, the taskbar and the exe; `make-icon.js` builds it from the two SVGs.

- [ ] **Step 1: Write the failing tests:** `The_icon_has_every_size`, `Each_empty_reason_has_a_picture_and_a_text`, snapshots `mda-{start,start-damaged,opening,empty-inbox,empty-trash,empty-search,peek,make-thumbnail}`. - [ ] **Step 2: Run** `--filter "FullyQualifiedName~Start|FullyQualifiedName~AppIcon|FullyQualifiedName~Empty|FullyQualifiedName~MakeThumbnail"` → FAIL. - [ ] **Step 3: Implement.** - [ ] **Step 4: Run** the same and `~ReviewInteraction` → PASS.
- [ ] **Step 5: Commit** `feat(ts-8lt.15): start page, empty pages and the butterfly icon`.

---

### Task 15: Dialogs (`ts-8lt.16`)

**Files:**
- Create: `Views/DialogWindow.cs` (`class DialogWindow : Window`: themed frame, title, close, drag, `EnterMark`, dims its owner while open)
- Modify: `Views/{ConfirmDialog,ImportOptionsDialog,ExportDialog,FolderPickerDialog,TagNameDialog,UnusedTagsDialog,RestoreBackupDialog,MoveFilesRootDialog,RelocateDialog}.axaml(.cs)`, `MainWindow.axaml` (veil), the callers of Restore and Abandon
- Test: `tests/Curio.App.Tests/DialogLookTests.cs` and each dialog's tests

**Acceptance Criteria:**
- **Step 23 in every dialog:** the button Enter would press is filled and outlined, the outline follows Tab, and Enter presses it. No outline where Enter does nothing: a merge in the tag name dialog, a folder name with a choice to make, the two files folder dialogs.
- The default is Cancel where something is lost for good: as today, and now also Abandon the move and every question before a backup is restored (the list of backups has Cancel already). `EnterGuard` stays in every dialog that has it.
- The owner dims while a dialog is open, also under a second dialog, and is clear again after the last one closes, however it closes.
- Dialogs fit 900 × 560 and scroll inside when their text is long; their buttons stay in sight.
- Texts, choices, checks and refusals are today's.

- [ ] **Step 1: Write the failing tests:** `[MemberData(AllDialogs)] The_button_Enter_presses_is_the_marked_one` (press Enter, compare), `[MemberData(AllDialogs)] A_dialog_fits_the_smallest_window`, `Restore_and_Abandon_start_on_Cancel`, `The_owner_dims_until_the_last_dialog_closes`; one snapshot per dialog, `mda-dialog-*`. - [ ] **Step 2: Run** `--filter "FullyQualifiedName~Dialog"` → FAIL. - [ ] **Step 3: Implement.** - [ ] **Step 4: Run** the same and `~ShellMove|~RestoreBackup|~Unused` → PASS.
- [ ] **Step 5: Commit** `feat(ts-8lt.16): dialogs that show what Enter does`.

---

### Task 16: Settings in sections, light or dark (`ts-8lt.17`)

**Files:**
- Create: `Views/SettingsSections.axaml(.cs)`, `ViewModels/AppearanceViewModel.cs`
- Modify: `Views/SettingsWindow.axaml(.cs)`, `ViewModels/SettingsViewModel.cs`, `Strings.resx`
- Test: `tests/Curio.App.Tests/{AppearanceTests,SettingsSnapshotTests,SettingsViewModelTests}.cs`

**Interfaces:** `AppearanceViewModel(ThemeService themes) { IReadOnlyList<ThemeEntry> Themes; bool HasChoice; string Theme { get; set; } ThemeMode Mode { get; set; } bool CanPickMode; bool IsDirty; void Keep(); void Undo(); }`.

**Acceptance Criteria:**
- Four sections on the left: Appearance (first), Library folder, Import and Trash, Grid and previews, with the settings of spec §7.1; every setting and button of today is in one. In MD-a Appearance has "Light or dark" only: the theme pictures stay hidden while the list has one theme.
- A mode applies when picked; Save keeps it; Cancel, Esc and closing go back, without "Discard them?" when nothing else changed.
- When a value in another section is wrong, Save opens that section and puts the cursor in the field with the error under it.
- Up and Down move through the sections; the window remembers nothing of the section.

- [ ] **Step 1: Write the failing tests:** `A_mode_applies_at_once_and_Cancel_goes_back`, `Save_keeps_the_mode`, `Changing_only_the_mode_asks_nothing_on_Cancel`, `Save_opens_the_section_with_the_error`, `Every_setting_is_in_a_section`, `Switching_mode_restyles_open_dialogs_and_keeps_their_text`, `The_header_button_and_Settings_agree`; snapshots `mda-settings-{appearance,library,import,grid,error}`. - [ ] **Step 2: Run** `--filter "FullyQualifiedName~Settings|FullyQualifiedName~Appearance"` → FAIL. - [ ] **Step 3: Implement.** - [ ] **Step 4: Run** the same → PASS.
- [ ] **Step 5: Commit** `feat(ts-8lt.17): Settings in sections, with light or dark`.

**Checkpoint C.** Pictures of the dialogs and Settings to RAZUMNO.

---

### Task 17: Sizes, long names, keyboard; no old look left (`ts-8lt.18`)

**Files:** Delete `Themes/Tokens.axaml` and unused tokens and strings; modify what the tests find. Test: `tests/Curio.App.Tests/{WholeLookTests,KeyboardOrderTests}.cs`.

**Acceptance Criteria:** Every screen at 900 × 560, 1200 × 760 and 1440 × 900 with Russian names and one 200-character name: nothing overlaps or is cut without "…". The keyboard order is header, sidebar, title row, grid, right side; focus never gets lost when a panel, overlay or dialog closes. No control on any screen has a look from `FluentTheme`. No view names a colour, font or theme.

- [ ] **Step 1: Write the failing tests:** `[MemberData(Screens × Sizes)] Nothing_leaves_the_window_or_overlaps` (interactive controls' bounds), `[MemberData(Screens)] No_control_has_a_stock_look`, `Views_name_no_colour_font_or_theme` (reads the `.axaml` files), `Every_token_is_used`, `Tab_goes_round_in_the_order_of_the_page`, `Icon_buttons_have_a_name_and_a_tooltip`; snapshots `mda-size-*`. - [ ] **Step 2: Run** `--filter "FullyQualifiedName~WholeLook|FullyQualifiedName~KeyboardOrder"` → FAIL. - [ ] **Step 3: Fix what they find.** - [ ] **Step 4: Run** `--filter "Category!=Performance"` → PASS.
- [ ] **Step 5: Commit** `fix(ts-8lt.18): the new look at every size`.

---

### Task 18: Speed, memory, size (`ts-8lt.19`)

**Files:** Modify `tests/Curio.App.Tests/{GridPerformanceTests,Performance/ColdStartTests,Performance/IdleMemoryTests}.cs`; create `docs/benchmarks/md-look.md`.

**Acceptance Criteria:** Measured on the same machine at `ab96bea` and here, three runs each: grid steps under 8 and 16 ms; cold start under 1.0 s; idle memory at most 5 MB more; the Linux AOT publish at most 3 MB larger; counts within Task 6's targets. What is missed is fixed or reported to RAZUMNO with numbers, never hidden by a higher budget.

- [ ] **Step 1: Run** `dotnet test --filter "Category=Performance" --logger "console;verbosity=detailed"` on both commits. - [ ] **Step 2: Write** the table. - [ ] **Step 3: Fix** misses; run what failed again.
- [ ] **Step 4: Commit** `perf(ts-8lt.19): the new look measured`.

---

### Task 19: Windows checklist, README, docs (`ts-8lt.20`)

**Files:** Create `docs/windows-smoke/MDa.md`; modify `README.md` (pictures, features), `CLAUDE.md` if paths changed, `THIRD-PARTY.md`, the design spec ("Build amendments (MD-a)"), `docs/windows-smoke/{M1,M2a,M2b}.md` (a note at the top: names of moved things).

**Acceptance Criteria:** `MDa.md` takes about 20 minutes, written for a local build (`Test Curio locally on Windows` steps) and for the CI artifact. It covers: dragging, double-click, snap layouts, edges and maximizing on two screens and at 150 %; the taskbar icon; Windows changed from dark to light while Curio runs; the theme button; **step 23 and step 50 again**; scrolling a full grid, with loops playing; a narrow window; folder covers and numbers during an import; Settings' sections; memory as in M2a; a question what looks wrong or generated. Each step has its expected result, and there is a results table.

- [ ] **Step 1: Write.** - [ ] **Step 2: Follow** every step that Linux allows. - [ ] **Step 3: Commit** `docs(ts-8lt.20): Windows checklist for the new look`.

---

## After Task 19

Final whole-milestone review (Opus High, at most two rounds, fixes on Sonnet Medium), then the PR with Claude's calls, what is unproven on Windows, and pictures of every screen. RAZUMNO runs `MDa.md`. MD-b (Silver Palace, Endfield, Blue Archive, theme pictures in Settings) gets its own plan after that test.
