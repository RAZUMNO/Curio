# Backlog

Bugs and follow-ups that outlive a milestone. The steps of the milestone being built are in its plan
(`.internal/plans/`), and the roadmap is section 12 of the architecture spec.

Don't read this file whole. List the headings, then read the entry you need:

```bash
grep '^### ' docs/backlog.md                                    # the list
awk '/^##+ /{p=index($0,"### ts-ahp.44 ")==1} p' docs/backlog.md   # one entry
```

- **Add:** a heading `### B-<n> · <title>` under its priority, with the next free number, then what is wrong,
  where, and when it is done. If two branches took the same number, the one merged later changes its number.
- **Finish:** delete the entry in the commit that fixes it, and name its ID in the commit message.
- **Old IDs:** `ts-…` entries come from beads, the tracker used until 2026-12-27. Closed ones, which commits and
  comments still name, are in `docs/archive/beads-issues.jsonl`: `grep '"id":"ts-ahp.27"' docs/archive/beads-issues.jsonl`.

## Priority 2: do next

### ts-ahp.36 · Release/publish builds must embed the ffmpeg manifest

From the Task 11b quick review (2026-12-21): Curio.Media.csproj silently embeds no ffmpeg manifest when artifacts/ffmpeg is missing; a build without a manifest honours CURIO_FFMPEG_DIR and runs those exes unchecked (developer mode). A Release/publish build made without the manifest would ship that mode. Fail publish (and the Windows CI package step) when the manifest is absent, without breaking local Release test/benchmark runs. Pre-existing (Task 1); fits Task 26 packaging.

**Done when:**

- dotnet publish of Curio.App without artifacts/ffmpeg/ffmpeg-manifest.json fails with a clear error; CI publish passes; local dotnet test -c Release still works.

### ts-ahp.38 · Idle memory: 188 MB measured on Linux against the 150 MB budget; measure on Windows

From Task 25 (docs/benchmarks/m1-library.md): the NativeAOT app idles at 188 MB on the Linux container, about 52 MB of it Mesa/LLVM software OpenGL. Windows is unmeasured.

**Done when:**

- Working set measured on Windows with the M1 smoke checklist (library page open, playback off, 10 s idle).
- Under 150 MB, or the largest contributors named and reduced, or the budget changed by the user.

### ts-ahp.43 · After restoring a backup: close two small races and unclear messages

From the last M1b check (2026-12-22), none loses a file. Code: LibraryCheck.Restore.cs, LibraryCheck.cs:343-346, ImportPipeline.HoldRestoredAsync, LibraryHost.LookAtRelocatedAsync.
1. A file trashed while the look after a restore runs can become live again. 2. A resolved Import review item can be held again. Fix for both: the two mid-session looks take the maintenance gate exclusively. 3. Check library does not say what its look did, and the old Locate banner stays after a successful Locate. 4. Wrong message when the drive goes away during that look (call RequireFilesRoot first).

**Done when:**

- Tests for 1 and 2; the banner is replaced after Locate and after a completed look; the right message for 4.

### ts-ahp.44 · Locate folder is refused after a restore when files were purged since that backup

Reproduced in the final review: back up, purge or resolve a file, move the files folder, restore. Locate folder on the real folder answers MissingFiles (RelocateFilesRoot.cs:145). Workaround: put the folder back at its old path.

**Done when:**

- Missing files are accepted when the folder carries this library's mark and the library was restored; size mismatches and the source end of a move are still refused.

### ts-sla · App size is 121.3 MB, over the 120 MB limit

Measured by RAZUMNO on Windows 2026-12-23 without .pdb files: 121.34 MB (1024-based, as scripts/check-publish-size.sh counts), so the CI size check will fail once Actions runs. Largest: ffmpeg.exe and ffprobe.exe 25.9 + 25.7 million bytes with the same libraries linked in twice, app about 37, libvips 19, Skia 12. Measured on Linux: StackTraceSupport=false saves 2.1 million bytes but removes method names from logged errors; OptimizationPreference=Size saves 0.8. Sharing FFmpeg's libraries between the two exes would save most of 25.

### B-3 · Before the first release that adds a database script: failed updates must keep the first backup

`LibrarySession` notes the backup made before a version (row `version_backup`) and uses it again only for the same
version. If 0.2.0 fails to migrate and 0.2.1 and 0.2.2 fail too, each backs up what may be half migrated, and after the
first success only two "before" backups stay, so the true one from before can be deleted. No release is at risk until
one adds a database script.

**Done when:** after a chain of versions that each failed to migrate, the backup made before the first of them is still
there.

### B-25 · Endfield starts about 650 ms slower than Curio where drawing is done by the processor

Measured 2026-12-30 (`docs/benchmarks/md-look.md`, "MD-b: Endfield"): 996, 1007 and 1058 ms to the first pictures with
cold files, limit 1 s; Curio 358 to 375 ms. The time goes into `Themes/Endfield/PageGlows.cs`: four dithered gradients
over the whole page, drawn anew whenever something over them is. Not measured on a PC with a graphics card, where it
should cost little; a PC without one, or a remote session, would pay it too, also while using the app. Keeping the drawn
page as a picture would cure it at the price of its memory (about 8 MB at 1920 x 1080, 33 MB at 3840 x 2160, against the
limit of 25 MB over Curio).

**Done when:** the start is under 1 s with cold files here, or a Windows PC shows no difference to the Curio theme and the
user accepts that.

## Priority 3: worth doing

### ts-0pi · Export: an empty {name} leaves a space at the start of the file name

Pattern '{name} {number}' with a file that has no name gives ' 1.png'. Trim what empty tokens leave behind (Core exporter). Found while building ts-8lt.17.

### ts-7qo · Moving the files folder and reading a held copy are not kept apart

ThumbnailService.RenderStagedAsync takes no maintenance gate. On Windows a Review picture open during a move of the files folder could block deleting the old copy and leave a file behind. No data loss seen. From MD-a's final review.

### ts-8qe · Places keep offering 'Update' for a changed smart folder

After a smart folder's search was changed, going to Trash or Inbox still shows Update/Save as new in the title row (behaviour from M2b, more visible in the new look). Decide whether choosing a place should leave the smart folder.

### ts-ahp.4 · MoveAtomic empty-dir cleanup can race a concurrent move into the same new directory

FileStore.MoveAtomic (Task 3, M6 fix) removes target directories it created when the move fails. Two concurrent moves into the same new directory: if one fails (not target-exists) between the other's CreateDirectory and rename, it deletes the still-empty dir and the other gets ENOENT -> FileNotFoundException (the documented missing-source signal) although its source exists. No data loss. Fix options: pre-create the 256 shard dirs at library creation, or retry once on ENOENT when the source still exists.

Severity: Minor. Confidence: medium (reasoned from code, not reproduced). Evidence: Task 3 re-review of 85ef259, src/Curio.Media/Files/FileStore.cs:46-49,88-101.

### ts-ahp.5 · Data test hygiene: TempDir ClearAllPools masks pool leaks; re-entrancy test hangs on regression

From Task 4 re-review (f7599d0): (1) tests/Curio.Data.Tests/TempDir.cs:9 calls SqliteConnection.ClearAllPools from parallel test classes, which can close another test's pooled handles and mask a regression where the writer is pooled (Dispose_releases_the_database_files caught it 1/8 in full-suite runs vs 5/5 alone). Prefer per-database ClearPool or no global clear. (2) Re_entrant_use_from_inside_work_throws_instead_of_deadlocking: with the guard removed, the 10 s bound fires but the test's await-using dispose then waits forever on the deadlocked writer, so the suite hangs instead of failing. Bound the dispose too. (3) WriteQueue's [ThreadStatic] re-entrancy flag is shared by all queues on a thread; fine with one library.db, revisit if a second DB (thumbs.db, M1b) gets its own WriteQueue.

Severity: Minor. Confidence: high (reviewer mutation runs). Evidence: Task 4 re-review report.
Item 1 (TempDir global ClearAllPools masking leaks) done in bbc2c46: TempDir no longer clears pools and fails on Linux if any file under it is still open (/proc/self/fd); CommandDisposalTests lints undisposed SqliteCommand. Items 2–3 (re-entrancy test can hang on regression; shared [ThreadStatic] flag) remain.

### ts-ahp.6 · BackupService.SortKey int.Parse can throw on a foreign file; failed-create cleanup releases lock before deleting

From Task 5 re-review (969d21f): (1) BackupService.cs SortKey uses int.Parse on the regex's unbounded \d+ suffix; a foreign file like library-20261210-120000-99999999999.db (or non-ASCII digits, since .NET \d matches Unicode digits) makes Rotate throw until removed. Use [0-9] with RegexOptions.ECMAScript or int.TryParse and skip non-matching. (2) LibrarySession failed-create cleanup releases the lock (LS:112) before deleting the new DB files (LS:114-120); on Linux a concurrent create of the same library could have its fresh files deleted. Delete first, then release. (3) Empty files/.staging and .trash can remain after a late create failure (retry still works).

Severity: Minor. Confidence: high (code reading). Evidence: Task 5 re-review report, src/Curio.Data/Library/BackupService.cs:135, LibrarySession.cs:112-120.

### ts-ahp.10 · Harden the inside-library check against links, junctions, UNC and 8.3 names

From Task 13 fix round (ts-2km): ImportPipeline.IsInside compares Path.GetFullPath text only, so a symlink/junction, \\?\ prefix, UNC path or 8.3 short name to the files root or library root is not recognised and RecycleOriginal could recycle a library file. Resolve the final path (GetFinalPathNameByHandle on Windows / ResolveLinkTarget) or compare volume serial + file id before recycling.

### ts-ahp.11 · Resumed import whose source vanished loses the staged copy

From Task 13 fix round (ts-2km): a job paused at commit (disk full) keeps its staged copy; if the source is then deleted, the resumed job ends Skipped(original_removed) and the staging check later deletes the unreferenced staged copy, the only copy of those bytes. Fix idea: record the staged sha/ext in the job (payload update after staging) so a resumed job can finish from the staged copy, and count it as a reference in the §8 staging check.

### ts-ahp.17 · Backups: a shared backup folder's leftover sweep does not tell libraries apart

`BackupService.SweepLeftovers` deletes every `library-….db.partial` in the backup folder, also the copy another library (another process) is just writing there. Rotation, the daily check, the list and "Restore newest" already go by the library's id. Done when a sweep leaves another library's running backup alone. Severity Minor, confidence medium.

### ts-ahp.29 · Real iPhone HEIC: auxiliary alpha and nclx-only wide gamut

Found in the Task 5 (ts-ahp.2) review. The ffmpeg image fallback is tested only with hand-built HEIFs (grid, crop, irot, ICC). Not handled: (1) alpha stored as an auxiliary image (auxl) is not composed, so such HEICs probably decode opaque; (2) HEIC/AVIF that signal wide-gamut/HDR colour with nclx and no ICC hash and render as if sRGB. Also untested: a real 48-tile iPhone HEIC.

**Done when:**

- A HEIC with an auxl alpha image decodes with its alpha (or is documented as unsupported with no pixel hash).
- nclx-only Display P3 / BT.2020 HEIC and AVIF get correct thumbnails and a pixel hash that counts the colour signalling, or no pixel hash.
- A real iPhone-style 48-tile HEIC fixture imports with pixel hash, pHash and t256.

Severity: Minor
Confidence: Medium (from code reading; no fixture with alpha or nclx)
Evidence: Task 5 review and fix round 1 reports (ts-ahp.2), FfmpegImageDecoder.cs

### ts-ahp.34 · SVG linear-time test: tighten margins for cheap kinds and assert both sizes do full work

From the ts-ahp.33 review (Approved, Minors; test-only, tests/Curio.Media.Tests/SvgPreScanTests.cs ~590-632). (1) The bestEighths*4 + 100 ms bound leaves a thin quadratic margin for cheap kinds (~45 ms full scan): scale the slack or enlarge their FullUnits. (2) TimeScans only asserts Refusal != ScanTooSlow; assert each kind's expected refusal/accept state for both sizes so an early refusal of the full file cannot make the ratio pass vacuously. (3) Comment that the 3 s absolute bound is only a gross backstop.

**Done when:**

- Each crafted kind asserts its expected outcome at both sizes; the cheap kinds still catch a reintroduced quadratic pattern; 20 loaded Media runs green.

Severity: Minor
Confidence: Medium
Evidence: ts-ahp.33 review

### ts-ahp.35 · PixelHashRecompute: yield to imports between files (betweenFiles callback)

From the Task 11b quick review (2026-12-21): PixelHashRecompute.RunAsync (src/Curio.Data/Maintenance/PixelHashRecompute.cs:53) has no between-files callback, so after a libvips/ffmpeg update the maintenance step decodes every lossy file without yielding to imports or searches. Add a betweenFiles callback like Reanalysis.RunAsync and pass MaintenanceRunner's WaitWhileBusyAsync from LibraryHost.

**Done when:**

- RunAsync(current, betweenFiles, ct) calls betweenFiles after each file; LibraryHost passes the runner's wait; a test shows the step pauses while an import is active.

### ts-ahp.37 · Library close can wait on an uncancellable backup or quick_check

From the Task 11b quick review (2026-12-21): LibraryHost.DisposeAsync waits for MaintenanceRunner, whose daily backup (VACUUM INTO) and PRAGMA quick_check cannot be cancelled, so closing the app on a large library can take long. Interrupt the connection (sqlite3_interrupt, as SearchEngine does) on cancel and treat an interrupted backup as not taken (delete the partial file).

**Done when:**

- Disposing during a long backup or quick_check returns within ~1 s; no partial backup file is left; the next run takes the backup.

### ts-ahp.39 · Name search that matches most files takes 2.4-2.9 s for the full list

From Task 25, 500k files: the first page arrives in about 0.2 s, the full id list in 2.4-2.9 s.

**Done when:**

- Cause named with a query plan; full list time reduced or accepted with a reason in docs/benchmarks/m1-library.md.

The All full-list budget (200 ms) has no margin on the Linux VM: 140 to 231 ms between runs on 2026-12-22, also on 62277a7. Measure on the user's PC.

### ts-ahp.40 · quick_check runs twice after every library open

From Task 25: once in the maintenance step and once at the end of the start-up check, 3.4 s warm and 8.5 s cold each on 500k files, in the background.

**Done when:**

- One quick_check per open, unless a write happened that needs the second; damaged libraries are still never backed up.

### ts-ahp.41 · PNG import measured slower than in M1a (83-99 against 129-141 files/s)

From Task 25, not profiled; M1b adds work per file, and the machine is shared.

**Done when:**

- Both commits measured on the same machine in one session; the cause named; fixed or accepted in docs/benchmarks/m1-library.md.

### ts-ahp.45 · Restore a backup: progress, custom backup folder, rotation

From the final review: (1) many files trashed since the backup make a long open with no progress or cancel; (2) with a damaged database header only the default backups folder is searched: remember the folder in the app settings; (3) which backup was restored last is kept in memory only; (4) daily rotation after a restore can push out older backups; (5) with custom backup and files folders and no thumbs.db an emptied database opens as new.

**Done when:**

- Each point fixed or declined with a reason.

### ts-ahp.47 · The .trash sweep deletes a purged file's leftover without verifying a held copy of the same bytes

From final review part J: LibraryCheck trash sweep, no restore involved. Needs a purge leftover plus a damaged held copy of the same bytes.

**Done when:**

- The leftover is deleted only when no Import review item holds the same SHA-256, or when that copy verifies.

### ts-b1z · Opening the Review tab adds about 37 MB that is not given back

RAZUMNO on Windows, 2026-12-23, M1 smoke 44: 184,000 K before, 222,000 K with the Review tab open and many items held, 221,000 K a minute after deleting the held copies.

### ts-i9e.1 · Silence VSTEST_ARTIFACTS_DIRECTORY notice in dotnet test output

Every dotnet test run ends with: 'VSTEST_ARTIFACTS_DIRECTORY environment variable was not found, falling back to a user-private temporary directory. This is most likely caused by an outdated Microsoft.NET.Test.Sdk package reference'. Cause: Microsoft.NET.Test.Sdk 18.13.0 (pinned in Directory.Packages.props, a plan global constraint) under SDK 10.0.405. Check whether a newer Test.Sdk works with xunit.v3 3.2.x + Avalonia.Headless.XUnit 12.2.1; otherwise record it as accepted noise.

**Done when:**

dotnet test output has no VSTEST_ARTIFACTS_DIRECTORY notice, or a recorded decision accepts it.

Severity: Minor. Confidence: high. Evidence: M0 T2 task review (406b6ce), reproduced by reviewer.

### ts-i9e.3 · Snapshot harness test hygiene (Task 6 review minors)

From the M0 T6 review (521c1c1), all Minor: (1) tests/Curio.App.Tests/Snapshots.cs null-frame message blames only UseHeadlessDrawing; CaptureRenderedFrame also returns null when the TopLevel was never shown or has no size. (2) DistinctColors assumes 32 bpp (reads Width ints per row); add a BitsPerPixel guard. (3) SnapshotHarnessTests can pass on a stale PNG left by an earlier run (File.Exists); delete before capture or compare write time. (4) frame (WriteableBitmap) is never disposed and window.Close() is skipped on assertion failure; use using + try/finally, since later snapshot tests copy this pattern. Note: the reviewer also called the explicit ForceRenderTimerTick() redundant; the M0 spike found it necessary, so verify before removing.

**Done when:**

The four items are fixed or explicitly rejected with evidence; snapshot tests still pass.

Severity: Minor. Confidence: high. Evidence: M0 T6 task review.
Final M0 review, Minor 4: tests/Curio.App.Tests/LocalizationTests.cs:62 creates a temp tree under Path.GetTempPath() and its directory/file setup runs before the try at :67, so a setup failure leaves the tree behind; it is also the only test writing outside artifacts/.

### ts-i9e.4 · Widen the hard-coded UI text lint (ST-11)

From the M0 T4 review: tests/Curio.App.Tests/LocalizationTests.cs only checks double-quoted values of Text/Title/Content/Header/PlaceholderText/Watermark/ToolTip.Tip. It misses element content (<TextBlock>Hello</TextBlock>), single-quoted values, spaces around '=', the {} escape (Text="{}Hello"), OnContent/OffContent, AutomationProperties.Name, <Setter Property="Text" Value="..."/>, and values without an ASCII letter (non-Latin text). Decide which matter for ST-11 and extend the lint (XAML-aware parsing may beat regex).

**Done when:**

Each listed form is either caught by a committed test or explicitly accepted.

Severity: Minor. Confidence: high. Evidence: M0 T4 task review (a6d28f4), reviewer ran the pattern.

### ts-i9e.8 · Grid keyboard navigation edge cases (no current item, wrap on partial rows)

From the M0 T7 review: src/Curio.App/Controls/VirtualizingUniformGrid.cs GetControl sends every direction to item 0 when there is no current item (Last/End should go to the last item); with wrap on, Up/Down wrap by modulo over the item count, so on a partial last row they land in a different column. Decide the intended behaviour and pin it with tests.

**Done when:**

End with no current item focuses the last item; wrap behaviour on a partial last row is defined and tested.

Severity: Minor. Confidence: high. Evidence: M0 T7 task review.

### ts-i9e.14 · Benchmark the grid in the shipped ListBox configuration

Final M0 review, Minor 3. tests/Curio.App.Tests/GridHost.cs:20-23 measures an ItemsControl with ContentPresenter containers, 160 px cells, 8 columns; the shell's FileGrid (MainWindow.axaml:62-66) is a ListBox (heavier ListBoxItem containers, Multiple selection), 168 px tiles, about 4 columns. docs/benchmarks/m0-grid.md presents its numbers as ST-10 evidence and says to re-measure when the tile template grows; the shipped container is already heavier. Add a performance case (or switch GridHost) for the shipped configuration and update the benchmark doc. Windows smoke step 6 is the real 60 fps check meanwhile.

Review of ts-i9e.17: each resize step now prepares about 2x the containers (one pass at the stale offset, one after the anchor correction; 38-46 then 54-70 containers with ~60 realized). No resize budget exists; with M1 thumbnails the stale pass would start image loads for rows never shown. Measure a drag-resize in the shipped ListBox configuration and decide whether to realize the predicted range in measure (removed in ts-i9e.17 so a pending anchor can never blank the view).

### ts-i9e.18 · Keep the focused tile in view when the window is resized

From the review of the ts-i9e.17 resize fix. Resizing keeps the first item of the top visible row in place (spec: keep the user's place). A focused tile lower on screen can move off-screen when narrowing (probe: focused tile ended at y=2216 in an 800 px viewport); focus itself is kept and arrow keys still work. Decide whether the anchor should prefer the focused (or selected) tile when it is in view, as some file browsers do; add tests in tests/Curio.App.Tests/VirtualizingUniformGridResizeTests.cs.

Re-review of ts-i9e.17 (Minor, still present): a ScrollIntoView issued in the same layout pass but before the width change is measured loses to the resize anchor (probe P16: Window.Width set then ScrollIntoView(200) with no layout between leaves item 200 unrealized; P17: a Grid column change plus ScrollIntoView leaves the target at y=693-863 in an 800 px viewport). ScrollIntoView only clears an anchor that is already pending. No M0 trigger; an inspector that opens on selection could hit it. Probes: /tmp scratchpad review-resize-probe Probes5/6 (session-local).

### ts-uee.25 · Search and tag box: treat full-width ＊ ＞ ＜ ＝ and quotes like the plain characters

A Japanese input method types full-width signs. The colon is handled (ts-uee.12); a full-width star ends up as a literal * in the tag name.

**Done when:**

- blue_＊ is the pattern blue_*, size:＞5mb works, full-width quotes quote.

### ts-uee.26 · Offer 'Skip this step' when the same undo fails twice

A step that keeps failing blocks older ones, because it stays newest. From the review of ts-uee.11.

**Done when:**

- When the same step fails twice in a row with nothing restored, the failure message offers 'Skip this step'; only the user discards a step.

### ts-uee.27 · Tag undo: three rare out-of-order cases

From the re-review of Task 10 round 2 (2026-12-22). All fail safe, no file tags are lost.
1. A delete or merge whose undo returns NameTaken leaves UndoHistory but stays in TagService._standing: older structure steps are then blocked for the session.
2. x->z exists; add y->z, merge x->y (drops x->z as duplicate); undoing the add while the merge stands leaves y without z.
3. Remove a->b, add b->a, remove b->a, undo step 1, undo step 3: Gone 1, the rule is not put back.

**Done when:**

- Each case either restores exactly or stays Blocked and retryable; tests in TagServiceStructureTests.

### ts-uee.28 · Search: far end of the sort with 50,000 matches takes 36-53 ms (budget 30)

Measured in Task 21 (docs/benchmarks/m2-tags.md). The id list alone takes 27-32 ms at 50,000 matches; no value of the three constants fixes it. Option: cached id arrays per sort (spec fallback).

**Done when:**

- First page under 30 ms with 50,000 matches all at the far end, 500,000 files, other budgets kept.

### ts-uee.29 · Tags: small leftovers from the M2a reviews

From the reviews of 2026-12-22, none blocking:
1. Tags page sorted by Files: a focused tag that moves out of view loses the focus to the row now in its place (selection stays).
2. Suggestions for long names no tag has take 13 ms at 9-10 characters and 30 ms from 11 (close-name search).
3. 1,000 files to the Trash one by one: 1.3-1.6 s with ix_tags_count, 0.96 s without.
4. quick_check cannot be cancelled mid-statement; closing waits for it on a very large library (see ts-ahp.37).
5. A copied grouped tag near 200 characters, or the tags of a file with more than 200, cannot be pasted.
6. Looping rules are shown per tag; nothing lists the loop itself.

**Done when:**

- Each point fixed or closed with a reason.

### ts-uee.50 · Folder tree: idle memory grows by about 8 MB (budget 5)

Measured in Task 19 with 2,000 folders (docs/benchmarks/m2-tags.md): about +8 MB (8-11 across runs), the tree itself is 780 KB, also without memberships. The rest is unexplained.

**Done when:**

- The cause is known, and the growth is under 5 MB or the budget is changed with the user.

### ts-uee.52 · Files-folder move that waits for an export: status text and start toast

Final review M2b round 2, minors 3 and 4: (a) a move continued or abandoned from the banner waits without saying why while a long export runs (only the window from Settings says it); (b) an export started meanwhile says it starts after the running one, though the move comes first (LibraryHost.IsMovingFiles looks at the gate, which is entered after the holds).

**Done when:**

- Both texts say what is waited for.

### ts-uee.53 · Export: Cancel at the moment an export sets itself aside needs a second press

Batch fix report M2b: a Cancel pressed exactly while a running export sets itself aside (target missing or full) can be lost.

**Done when:**

- One press of Cancel always ends the export.

### ts-zre · ArchiveTests.Shift_a_right_after_a_in_the_inbox_brings_the_tile_back timed out once

Once on Linux 2026-12-23 with all four test projects running at once: timed out after 30 s waiting for the tile. Passed in 16 repeats (4 at a time) and on Windows. Either a lost grid refresh (a real race) or load; not found out.

### B-1 · Bundled ffmpeg: update dav1d from 1.5.5 to 1.6.0

Dependabot does not watch `scripts/ffmpeg/versions.sh`. On 2026-12-27 FFmpeg 9.1 was the newest release and dav1d 1.6.0 was out. The other pins there were not checked.

**Done when:** the pins are current, the ffmpeg build passes on Linux and win64, and its effect on stored pixel hashes (the build's config hash is part of the decoder id) is known.

### B-2 · After 0.1.0: try moving Curio from .NET 10 to .NET 11

RAZUMNO decided on 2026-12-27 to release 0.1.0 on .NET 10 and try .NET 11 afterwards. There is no hurry: Microsoft supports both until 2028-11-14. Check that Avalonia, NativeAOT and Velopack work on net11.0. .NET 11 raises the minimum x64 processor to x86-64-v2 ([What's new in the .NET 11 runtime](https://learn.microsoft.com/en-us/dotnet/core/whats-new/dotnet-11/runtime)), which Windows 11 needs anyway.

**Done when:** it was tried and measured. Switch if the tests pass and Curio is at least as fast as on .NET 10; otherwise write down why not.

### B-4 · A library whose stored paths lie inside the program folder gets no warning

Curio refuses a library, files folder or backup folder inside `%LOCALAPPDATA%\CurioApp` when it is picked or opened. A
files or backup folder that the library already stores there (set by an unpacked copy), or a move still pending, is not
looked at, and uninstalling would delete it.

**Done when:** opening such a library shows a banner that says so.

### B-5 · Backups: a library without an id fills a custom backup folder

In a backup folder that is not the default one, only backups that carry this library's id are rotated. A library
without an id rotates nothing there, so the folder grows without end (`BackupService.Rotate`).

**Done when:** the number of such a library's backups there stays bounded, and no other library's are deleted.

### B-6 · Two Curio processes can lose each other's change to settings.json

`AppSettingsStore.Update` reads, changes and replaces the file under a lock of its own process only. Two windows that
write at once keep one change. Older than the updates; they write it more often.

**Done when:** a change by one window survives a write by another at the same time.

### B-7 · "None of the backups can be read" when they are only too old

Restoring the newest backup skips every one from an early test version and then says
`ToastBackupUnusable`, which is untrue: they can be read (`LibraryRestore.Restore`).

**Done when:** when all of them are too old, the message says so.

### B-8 · The Blue Archive theme needs a public picture and the updates lines (MD-b)

The city picture was left out of the public repository (auto-update spec §5.2, step 1).

**Done when:** MD-b has made a picture that may be public and new drawings that show it, and the Updates section and the
start page line have their looks in Blue Archive (Silver Palace and Endfield have them).

### B-14 · A library in a very long folder path breaks on Windows

Found on 2026-12-27 when CI ran on Windows again. libvips opens no path over 260 characters unless Windows' own
LongPathsEnabled is on (off by default), and it reads the stored files by their full path (`ImageProbe.Read`,
`ImageReads.ShrinkRead`, `PixelHashReader`, `PreviewLoopMaker`). So a files folder longer than about 180 characters can make
every picture in it unreadable; a still longer one also the database. Importing files with long paths is fine. ffmpeg's
side is not checked.

**Done when:** such a folder is refused with a clear sentence when it is chosen, or the files in it can be read.

### B-13 · Before 0.1.0 leaves its test phase: keep copies of the LGPL sources?

The sources of the LGPL libraries in the app (FFmpeg, libvips and what is in it) are only linked on other people's
servers (`THIRD-PARTY.md`, the FFmpeg notices). A link that dies leaves a release without the sources it must offer.

**Done when:** it is decided whether to keep copies beside the releases, and if so they are there.

### B-15 · CI: the app's speed measurements on Windows run out of disk space

`IdleMemory…` and `ColdStart…` end with "There is not enough space on the disk": their library with real pictures does not
fit on D: either, where the temp folder is since 0.1.3 (before, it was C:). So nobody measures the app's start and idle
memory on Windows.

The other half is done (run 52364639287, 2026-12-28): with the temp folder on D: and one test project after another, the
tests take 13 minutes instead of 24, the speed step 24 instead of 49, and a tag on 10,000 files 2.3 s instead of 32 s (1.4 s
on GitHub's Linux machine, 0.86 s on RAZUMNO's PC). Still over their budgets there:
`TagChipsPerformanceTests.Thousands_of_tags_do_not_freeze_the_panel` (longest step 59 ms), that tag, and the far end of the
sort (ts-uee.28: 51 ms).

**Done when:** those two measure something on Windows, with a smaller library or files deleted before they start.

### B-18 · Curio started while its update runs may just vanish

RAZUMNO's update test, 2026-12-28 (step 10 of `docs/windows-smoke/MU.md`). Closing Curio with a version ready starts the update
program without a restart. When the user starts Curio again in those seconds, the update program stops that copy, because it
runs from the folder that is replaced, and nothing starts Curio afterwards. No data is at risk: the copy has no library open.

Whether Curio starts again is fixed when the update program is started (`IAppUpdater.InstallAsync`, `restart`), so the second
copy cannot change it any more. Ideas: something outside the program folder that waits for the update program and then
starts Curio, or the `start` command of the update program, if it can wait for another one.

**Done when:** Curio opens by itself after an update during which the user started it.

### B-19 · Each theme switch keeps a little memory

A switch keeps about 0.3 MB with the file information open, 0.15 MB without (120 switches: +37 MB). No theme packs are held,
apart from one while a closed panel holds a button (about 1 MB, gone when the panel shows). With three themes, switching
through all of them while such a panel stays closed can hold one old pack for each hidden button: a test that went
through three in one cycle had 2 to 4 packs alive (MD-b part 2, `ThemeKitTests`, which now tries Endfield by itself). Suspected: Avalonia 12.2.2 leaves
replaced template parts subscribed. To report upstream:

- After a template is applied again, the old parts keep the frames of the `ControlTheme`'s nested `/template/` styles and
  stay subscribed to the templated parent (hence `Themes/Base/States.axaml`).
- A drop-down's items keep their old template until it opens again; with the drop-down open during the change, the old items
  panel stays subscribed to the control's items.

**Done when:** 120 switches leave no more memory than 20, or the cause is reported upstream and accepted here.

### B-20 · After a switch to Silver Palace the chosen tile is only partly in view

The grid keeps its scroll offset over a switch and Silver Palace's tiles are larger. Back in Curio everything is as before.
Scrolling to the tile after the switch is not enough: the way back would then end elsewhere, which
`Switching_themes_keeps_what_is_open` refuses.

**Done when:** a chosen tile that was wholly in view is so after a switch, and switching back ends where it began.

### B-21 · Curio and Silver Palace: the keyboard outline is hard to see on the chosen theme and light/dark choice

From the last review of the Endfield theme. The outline is under 3 : 1 on Curio's chosen theme card and chosen segment of
its **Light or dark** box (both modes), and on Silver Palace's chosen theme card. Endfield is fixed. `DialogTabTests`
lists these as exceptions (`Reported`).

**Done when:** the outline is at least 3 : 1 there and the exceptions are gone.

### B-22 · The header's tools move when the Check count arrives late

The count comes from a check that runs in the background. When it arrives, the right-aligned tools (Jobs … Settings) grow
and the labels left of it move, under the pointer too. Seen in Endfield's header; the reading of the code says any header
that shows the count can do it. It also made a readability test fail under load (fixed in the test).

**Done when:** a count that arrives after the header is shown moves nothing, or room is kept for it.

### B-23 · Endfield at 900 px: four numbers of a million overlap the search box

With all four places at 1,000,000 and a window 900 px wide, the search box overlaps the last place. At 900 px and 125 %
the places are crowded with any numbers. `EndfieldHeaderTests` covers one million in Tags and half a million elsewhere.

**Done when:** nothing overlaps with four numbers of a million at 900 px, at 100 and 125 %.

### B-24 · The two game themes add 3.55 MiB to the app, not at most 3

Measured 2026-12-30 (`docs/benchmarks/md-look.md`, "MD-b: Endfield"): Silver Palace as released in 0.2.0 takes 1.93 MiB
and Endfield 1.62 MiB. The plan expected 1.2 MiB for Silver Palace, which was its size before the later art. Blue Archive
brings a picture and two fonts on top. The whole app's limit is ts-sla.

**Done when:** the themes are within 3 MiB, or the user has set another limit.

### B-26 · The APNG frame that lasts for hours makes no loop with ffmpeg 6.1.1

`PreviewLoopIntegrationTests.An_apng_frame_that_lasts_for_hours_is_cut_at_10_seconds_in_time` fails in the cloud
container, also alone: after 20 s there is no loop. The test ran with the container's ffmpeg 6.1.1, not the one Curio
ships. Seen 2026-12-30 while finishing MD-b part 2; `Curio.Media` and its tests were as in 0.2.0. Not looked into.

**Done when:** the test passes in the container, or is skipped there for a stated reason.

## Priority 4: maybe

### ts-9yq · ThemeKitTests.A_pack_that_left_is_released_and_not_kept depends on garbage collection

May flake on a slow machine; waits up to 20 s today.

### ts-ahp.8 · Sniffer edge cases: ftyp largesize not read; DOCTYPE subset ends at first ] even inside quotes

From Task 7 re-review (69df9f8), crafted-file only: (1) FileTypeSniffer ftyp size=1 (64-bit largesize) never reads the largesize, so brand scan runs to end of head rather than end of box and no minimum-size check (crafted size=1,largesize=24 'crx ' + next box with aligned 'avif' -> avif; largesize 0 + isom -> mp4). (2) SkipSvgDoctype ends the internal subset at the first ']' even inside a quoted entity value (<!DOCTYPE svg [ <!ENTITY a "]><svg>"> ]><html/> -> svg; same as pre-fix). (3) ar-SA culture test in MarkOfTheWebTests would pass with current-culture parsing too.

Severity: Minor. Confidence: high (probe). Evidence: Task 7 re-review report.

### ts-ahp.16 · Split MoveFilesRoot (740 lines) into copy, cleanup and validation parts

From Task 17 review: MoveFilesRoot.cs ~740 lines and MoveFilesRootTests.cs ~1160 lines after the data-safety fixes. Cohesive but large; split the cleanup (CleanUpAsync, IsAccountedForAsync, DropStaleCopies) and validation into internal helpers with their own tests when next touched.

### ts-ahp.30 · SVG rendering in a helper process (residual risk of in-process librsvg)

From Task 6 (ts-ahp.3). On 2026-12-19 the user chose pre-scan then draw in-process over a helper process. Residual risk accepted: librsvg cannot be stopped mid-draw (a render past 10 s is abandoned and keeps a core busy until it returns), and memory past the gate is possible for SVG shapes the pre-scan does not model (markers, patterns, style cascades, font fallback). A crash during a render quarantines the file on the next start once Task 11 reads leftover markers. Revisit if real-world SVGs hit these: render in a child process (the app exe in a helper mode) with kill on timeout and a job-object memory cap.

**Done when:**

- Decision recorded (keep in-process, or build the helper) after real-world use; if built: a hostile SVG cannot crash or stall the app, and render cost per SVG is measured.

Severity: Minor
Confidence: High (measured in Task 6 rounds 0-4)
Evidence: .internal/sdd task-6 reports (local), docs/media-formats.md SVG section, user decision card 2026-12-19
Final M1b review 2026-12-22: data: references and XInclude are now refused or weighed (SvgReferences.cs). Left: many <use> of one large embedded picture draw slowly until abandoned at 10 s; SVGs stored Ok before the new rules keep their state but get no new thumbnails.

### ts-i9e.2 · Harden architecture test beyond literal ProjectReference items

tests/Curio.App.Tests/ArchitectureTests.cs reads only literal <ProjectReference Include> items in each csproj: references injected via Directory.Build.props/.targets, Import, or property-built paths bypass it, and an item using Update/Remove throws NullReferenceException (Attribute("Include")!) instead of a readable assertion. Option: also assert on Assembly.GetReferencedAssemblies() of the built assemblies.

**Done when:**

A reference added via an imported props file is caught; malformed items fail with a readable assertion.

Severity: Minor. Confidence: high. Evidence: M0 T2 task review (406b6ce).

### ts-tm3 · Cloud sync folder as files location

Optional (user-approved backlog, 2026-12-10). Let the files root (spec §5 'Locations') live inside a cloud sync folder such as Google Drive, Yandex Disk or MEGA, while library.db and thumbs.db stay on local disk. Hash-named files never change or move after import, which suits sync clients.

**Done when:**

- The files root can point into a sync folder; import, open and trash work there (sharing-violation retry covers files locked by the sync app).
- Online-only (cloud placeholder) files are detected; the grid never opens them (thumbnails come from thumbs.db); opening one shows a downloading state.
- Reconciliation and 'check library' never hash online-only files (that would download the whole library); they check existence and size only.
- Missing or offline files root (drive not mounted, sync app stopped) is reported clearly, without marking files as deleted.
- Windows smoke check with at least one real sync client.

### B-9 · Small leftovers of the update service

From the reviews of the milestone "Installer and updates". None of them installs anything unsigned.

- A look that starts between the cancel and the gate of a restart makes the restart wait for a download.
- A version that could not be installed is hashed again at every close.
- A window with an older answer from GitHub can replace a newer download by an older one (costs a download).
- The same version published again with another hash deletes the ready package before the new one is downloaded (our
  script never replaces a release).
- "Restart now" refused while Settings is open is told in the main window, behind the veil.
- "Curio {0} is out. Check for updates to get it." is not kept: the next start says "Up to date" with the old time.

**Done when:** each is fixed or dropped for a stated reason.

### B-10 · M10: portable zip, code signing, downloading only the differences

From the auto-update spec §15. The portable zip comes with the question where its settings live.

**Done when:** M10's spec decides each of the three.

### B-11 · M4: move the update check onto the shared HTTP client

`Curio.Online/Updates/HttpsFetch.cs` is a small client of its own. Its limits and its HTTPS-only redirects must stay.

**Done when:** the update check uses M4's client and its tests still pass.

### B-12 · Two small leftovers of the release script and the settings file

From the final review of MU (2026-12-27).

- `scripts/release.ps1`, `Assert-ReleasedKeys`: `git ls-remote … 'v*'` also finds tags like `old/v1`, and any `v…` tag that
  is no version stops every release. It fails safe, and no such tag exists.
- `AppSettingsStore`: an unknown entry whose *name* holds half of a surrogate pair still counts as a corrupt file, so the
  settings are the defaults again. Only a file damaged by hand can have one.

**Done when:** only tags `v<n>.<n>.<n>` are read, as `Assert-Newer` does; the test
`An_unknown_entry_that_is_no_text_stops_neither_reading_nor_writing` also covers a name and asserts that the last library is kept.

### B-16 · A delete can end `IsWorking` too soon for an Undo queued behind it

From the trash-delete plan (2026-12-27). `TileCommands._busy` (`src/Curio.App/ViewModels`) has no count of holders. An
Undo queued while a delete runs shares ids with it, and `ShowDeleted` takes them out early, so `IsWorking` can go false
too soon and a stale tile can show until the grid is read again. Nothing is lost, because each move reads the row again.

**Done when:** ids are held until the last request that has them ends, with a test.

### B-17 · A trashed file with a damaged copy in `.trash` cannot be deleted by the user

From the trash-delete plan (2026-12-27). A trashed file whose good copy is still in the store, while `.trash` holds other
bytes under its name (damage): `TrashPlacement` (`src/Curio.Data/Library`) throws on each try, so
`TrashService.DeleteAsync` keeps the file in the Trash and only the 30-day clean-up removes it. Do not simply let such
files into the batch: with a locked stored copy the library check would bring the file back in Review.

**Done when:** the user can delete such a file, with a test.

## Notes for later milestones

### M3 · Opening a file in an external viewer

Scope addition approved by user 2026-12-10: 'Open in external viewer' keeps grid order for the viewer's arrow keys. Make a temporary .view/ folder of hard links to the files around the clicked one (up to ~1,000, or exactly the selection), named with a zero-padded grid-order prefix (00042_name.ext), and open the clicked file from there. Clear it on the next open and at exit, retrying files a viewer still holds. Same volume as the files root; never create links inside a cloud sync folder (fall back to list presets, or symlinks if Windows allows them). Presets that pass an exact list: IrfanView /filelist=, mpv playlist with --playlist-start, VLC playlist. An 'images only' option. Windows smoke check: Photos (it may only enable arrows when opened from Explorer; if so, try LauncherOptions.NeighboringFilesQuery), Windows Photo Viewer, IrfanView. Shares hard-link code with the planned mirror.

### M11 · When linked folders and the mirror are done

- A Blender project with relative texture paths in a linked folder opens, edits and keeps its tags after saves.
- Krita's Open Recent keeps working for a file made with Edit a copy.
- Save version to library creates a stored snapshot linked to earlier versions.
- The mirror shows readable names, protects stored files, and asks before acting on deletions made in it.
- Windows smoke checklist passes.

Decided 2026-12-10: no block cloning.
