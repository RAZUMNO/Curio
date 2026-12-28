# SDD ledger — plan: .internal/plans/2026-12-27-mu-installer-and-updates.md

- Approved: RAZUMNO merged PR 27 on 2026-12-27 07:19 UTC. Branch `claude/project-thread-xzafa9`, start commit 5b1ea2f.
- Baseline (no ffmpeg in artifacts): Core 953, Data 1876 (11 skipped), App 2458 (5 skipped) pass; Media 984 pass, 28 skipped,
  1 failed under load (`An_apng_frame_that_lasts_for_hours…`, 20 s time limit); alone it passes.
- Process (project instructions win over the skill): easy tasks get no per-task review; risky ones one quick Opus Low pass;
  batch reviews after Tasks 6, 9, 12; final review Opus High, at most two rounds.
- Another thread updates Avalonia to 12.2.2, Microsoft.Data.Sqlite to 11 and others in one pull request. When it is merged: take
  main in, run everything again, before the final review.

## Pre-flight scan

| Tasks | Shared | Found |
|---|---|---|
| 1, 2, 3, 5 | `ReleaseVersion` | one signature, fits |
| 1, 11 | version in `Directory.Build.props`; self-test steps in `ci.yml` | 11 moves the steps 1 renames and 2 adds; order is right |
| 1b, 8 | `Migrator`, `BackupService.NewestFirst`, `LibraryRestore` | with one script no format change is pending: 8 tests it through `MigrateStep` (plan says so) |
| 1b, 9 | start page failures, refused backups | 1b `TooOld` offers no restore, 9 `TooNew` does; no clash |
| 2, 3, 4 | `SignedList`, `UpdateException` | 4 uses `Damaged` and `NotInstalled`, both there |
| 2, 11, 13 | `ReleaseKeys.All` empty until 13 | Build works without keys, Sign refuses; `Every update is refused` until then |
| 4, 5, 6 | `IAppUpdater`, `UpdateService` | `UpdateState(Failed, version, Problem: NotInstalled)` against phase `NotInstalled`: different things, names kept |
| 5, 7 | `Failed(NotInstalled)` | 7 needs our own version for `UpdateFailedInstall`: `AppVersion.Text` |
| 6, 7 | `ToastMessage` | 6 shows "Close the other Curio window first." as a plain message; 7 adds `IsNews`; fits |
| 6, 9 | `ShellViewModel.OpenCoreAsync` | 9 adds a refusal before the open; order: refuse, wait for the update, open |
| 7, 9 | start page | 9 adds a link beside 7's line; both at the smallest window: 9 takes its own pictures |
| 8, 9 | `PlatformServices` optional parameters | `AppVersion` in 8, `ProgramFolder` in 9; both last |
| 10, 11 | `check-publish-notices.sh` | 11 calls it, 10 changes it first |
| each task | its own text | 1b deletes tests of old steps: named in the plan, not silent. No task contradicts itself |

## Rulings
- Task 1: complete (9c76489, easy: no review of its own; read by the controller)
- Task 1b: complete (5961ad0..02ae3d6), Opus Low review: approved. Controller compared schema, columns and built-in rows of the seven old scripts with the new one: identical (82 objects).
  - minor, carried into Task 8: a database locked by another program takes 60 s instead of 30 to fail (the read-only first look waits too): pass a busy error on at once.
  - minor (deferred): "None of the backups can be read" when all of them are only too old.
  - Ruling: a restore of an early backup cut off in the middle and finished by the new version ends in "too old" with the good library beside it as library-replaced — not fixed; needs a crash right before the upgrade, deletes nothing, and no one but RAZUMNO has such backups.
  - Core has 974 tests (the report's 972 was a slip).
- Task 2: complete (cdc97ce..f2d257c), Opus Low review: approved, no Critical or Important.
  - carried into Task 3 as its first commit: refuse duplicate JSON properties; refuse an asset type other than Full or Delta; null signature or key entry is false.
  - Ruling: no `verify` command in the key tool — the published app's self-test checks with the keys built into it, which is the check that counts; spec §11 is aligned in Task 12.
  - for Task 11: check with the built-in keys before publishing. For Task 13: tell RAZUMNO to make the keys inside the user folder (Windows inherits the folder's rights).
  - for Task 4: SignedList has a public constructor, so read list and signature again with SignedList.Read before installing.
- Task 3: complete (43985e3..b893b2c), Opus Low review: approved, no Critical or Important.
  - carried into Task 4 as its first commit: write the package beside its name (.partial) and move it once the hash fits; map errors of ReadAsStreamAsync too.
  - for Task 4: the real handler sets AllowAutoRedirect = false and UseCookies = false, no credentials, with a test on its properties.
  - Ruling: the .partial step of Task 3's review is dropped — Velopack already hands DownloadReleaseEntry a .partial path and renames it only after checking size and hash itself; Task 4 has a test for a left-over file. Costs nothing if wrong but a second hash check, which ReadyAsync does anyway.
- Task 4: built (c8878b7..62be670); Opus Low review: needs fixes. Round 1 fixes I1 (package released between check and install), I2 (a failed download deletes the ready version) and M1–M4, all in task-4-findings.md.
  - for Task 5: the updater does not serialize its calls; UpdateService must (never ReadyAsync, InstallAsync or DiscardAsync during a download).
  - for Task 10: Update.exe and Setup.exe are Rust programs with third-party code of their own.
- Task 4: fix round 1/5 (I1, I2, M1–M4 addressed; open: a test that cannot clean up on Windows because the package stays open; commits 0a599db..750ea51).
- Task 4: complete (c8878b7..750ea51); the rest goes as first commit into Task 5 and is reviewed with it: VelopackUpdater is IDisposable and the tests dispose it; the remark in IAppUpdater names the exception; <package>.partial left by a killed process is cleaned up.
  - deferred minor: the same version published again with another hash deletes the ready package before its download starts (a release is never replaced by our script).
  - for Task 5: call ReadyAsync after a Damaged from InstallAsync.
  - for Task 12 (MU.md): Update.exe installs while Curio holds the package and then ends; its window comes to the front; start Curio again while the update runs.
- Task 5: built (e2e5de5..f45f96a; includes the rests of Task 4: fine); Opus Low review: needs fixes, 1 Important (a failed check at install marks the version as tried for good) and 7 Minor, all in task-5-findings.md.
  - Ruling: the fixes are the first commit of Task 6's implementer, who builds on this class, and are re-reviewed with Task 6 — saves one full context; Task 6 starts only after that commit passes its tests.
- Task 5: fix round 1/5 (8 addressed, 0 open; commits 8b39b16..1e4cdf5). Task 5: complete (e2e5de5..1e4cdf5).
- Task 6: built (1e4cdf5..d1f49b1); Opus Low review: needs fixes, 3 Important (start during a Windows shutdown, a hanging install keeps the window, other copies checked too early), 4 Minor, all in task-6-findings.md.
  - Ruling: IAppUpdater.InstallAsync and UpdateService.InstallAsync get a CancellationToken, UpdateProblem gets InUse — the plan's interface could not stop a start once Windows shuts down; costs nothing for later tasks but one more sentence in Task 7.
- Task 6: fix round 1/5 (I1–I3, M1–M4 addressed, 0 open; commits 834a71b..cf00d67), re-review: approved. Task 6: complete (1e4cdf5..cf00d67).
  - accepted: an install still stuck when the process ends leaves UpdateTried set (the safe direction); a slow one that is cancelled at 14 s is tried again at every close.
- Checkpoint A: pushed cf00d67. Whole suite at d1f49b1: Core 972 (+2 Performance), Online 145, Data 1872, App 2631 pass; Media 984 pass with the known load failure, which passes alone. App again at cf00d67: 2656 pass.
- Checkpoint A batch review (Opus Low): go on, with 2 Important (two windows act on old values; a lasting fault downloads every hour) and 6 small ones, in checkpoint-a-findings.md. Ruling: fixed as a dispatch of its own before Task 7, because it is concurrency and Task 7 is an easy task without a review.
- Checkpoint A fixes, round 1 (a7bc21a..7ee6f07; all 8 addressed); re-review: needs fixes: I1 a missing or corrupt settings file turns updates on in a running window, I2 two windows share packages without a lock; round 2 in checkpoint-a2-findings.md with M1, M2, M7.
  - deferred minors: a look that starts between the cancel and the gate of a restart makes it wait for a download; a version that failed before is hashed again at every close; two processes can lose each other's change to settings.json (older than MU); the lock orders file work, not decisions: a window with an older answer from GitHub can replace a newer download by an older one (costs a download, never safety).
  - for Task 7: Restart now only while something is ready, off while it is being checked; a sentence for InUse.
- Checkpoint A fixes, round 2 (1dfb0c8..687a871, pushed); re-review: I1, I2 with all 8 rules, M1, M2, M7 addressed; 1 new Important (a write to a gone settings file can bring back what the user removed) and 3 Minor, in checkpoint-a3-findings.md. Ruling: they are the first commit of Task 8's implementer and are reviewed with Task 8 (small, and Task 8 is reviewed anyway).
- Task 7: complete (687a871..014bc26), easy, no review of its own (checkpoint B). Controller looked at the pictures: nothing cut off, looks like its neighbours. Suite: App 2753 pass, all others pass but the known load failure.
  - minor (deferred): a restart refused while Settings is open is told in the main window, behind the veil.
  - Ruling: with automatic updates off, a version left ready from an earlier run gives no message (the state lines still say it) — as the brief says.
- Checkpoint A fixes, round 3 (899bd11): all 4 addressed (reviewed with Task 8). Checkpoint A is closed.
- Task 8: built (5cc1aed..df82984); Opus Low review: needs fixes, 2 Important (an interrupted or failing update makes more backups and can lose the true one; the rotation deletes other libraries' backups in a shared folder), 4 Minor, in task-8-findings.md. Ruling: fixed as the first commit of Task 9's implementer, re-reviewed with Task 9.
  - backlog: the daily rotation has the same shared-folder hazard (already ts-ahp.17).
- Task 8: fix round 1/5 (1, 2, 4, 5, 6 addressed; commits f2b7fdb..d62f91a). Task 8: complete.
- Task 9: built (d62f91a..e03e22f, pushed). Suite at e03e22f: Core 972, Online 146, Data 1918, Media 985, App 2780 pass, 0 failed.
- Checkpoint B (Opus Low, two reviewers): Task 9 needs fixes (3 Important: another library's backup restored or rotated away in a shared folder, an older backup selected for a damaged library); Task 7 fix first (4 Important: focus lost after Check now, a refused or impossible restart says nothing, no way to look again). All in checkpoint-b-findings.md, two fix dispatches, then one re-review.
  - Ruling: ts-ahp.17 (rotation in a shared backup folder) is taken into this milestone although it is older: it loses backups for good, and this is the first public release.
  - backlog later: before the first release that adds a database script, a chain of versions that each fail to migrate must keep the first backup (LibrarySession, row version_backup); a library whose stored paths lie inside the program folder gets a banner at open.
  - for Task 12 (MU.md): short names, subst and junctions for the program folder check.
- Checkpoint B, part 1 (d450240..72305d2): D1–D6 fixed; Data 1930, App 2783 pass. ts-ahp.17 is narrowed, not deleted (the .partial sweep still ignores the owner). The list that opens in place of "Restore newest" gets a sentence in part 2 (U10).
- Checkpoint B, part 2 (1e82b2f..9438cb8, pushed): U1–U10 fixed; App 2809 pass. Spec §7.2 (Check now beside Restart now) is aligned in Task 12.
- Checkpoint B re-review: approved, all of D1–D6 and U1–U10 addressed. Tasks 7 and 9: complete (687a871..014bc26, d62f91a..9438cb8).
  - 3 Minor go as a first commit into Task 12: (1) test versions off with automatic updates off can delete a ready stable version and then say "Up to date": keep what is ready when it is older than the offer, and don't say up to date when a newer one was seen; (2) the sentence that the download is gone ends when Ready is there again; (4) with RestoreChooseOne the first line selected is not a replaced database.
  - backlog: a library without an id fills a custom backup folder (no rotation there).
- Task 10: complete (9e1745e..HEAD), easy; App 2810 pass. Velopack's installer and ANGLE publish no list of their parts: ours is made from Cargo.lock and from the DLL.
  - for RAZUMNO at Task 13: LGPL sources are links to other people's servers; the choice is to mirror them beside the release or not.
  - after the library update (PR 28): fetch the texts of Avalonia, SQLite, SQLitePCLRaw again.
  - ts-ahp.36 stays: a CI publish has to pass first.
- Merged main (PR 28: Avalonia 12.2.2, Microsoft.Data.Sqlite 11.0.1, SQLite 3.55.0, SQLitePCLRaw 3.0.5): one conflict, THIRD-PARTY.md; licence texts and sources moved to the new versions. The whole suite runs again before the final review.
- Task 11: built (1ad52c0..5eac4a2); Opus Low review: needs fixes, 4 Important (FFmpeg from a cache others can write, instructions that allow a stranger's FFmpeg, a failed vpk step passes, key not limited to main) and 5 Minor, in task-11-findings.md.
  - Ruling: Build gets -Trial, because part 1 of the checklist runs before the merge and a normal Build wants origin/main.
- Task 11: fix round 1/5 (I1–I4, M1–M5 addressed; commit 90d7a40); App 2848 pass on the merged libraries. The re-review is part of checkpoint C.
  - accepted: FFmpeg for a release made on the PC comes from a CI run on main, which may use the cache; every action is pinned now.
- After the merge: tell the thread that adds permanent delete and Empty Trash that it can start, and whether to wait for the move to the new repository.
- Task 12: complete (9f92918..90751f8), easy. Three Minor of checkpoint B fixed first. Suite on the merged libraries: Core 972, Media 984 (+1 known load failure), Data 1929 (+1 load failure, passes alone), Online 146, App 2853 pass. Publish 68.27 to 71.26 MiB, start within noise. B-12: focus tests that fail now and then.
- Checkpoint C (Opus Low, pushed 3242f78): Task 11's fixes all addressed. Fix first: 1 Important (B-12 is a real focus bug: one pass of notifications shows two states) and 6 Minor, mostly wording of the checklist, in checkpoint-c-findings.md.
- Checkpoint C fixes (1a054b1..08dac68): all 7 fixed; App 2863, Online 146 pass, the update and restore filters 100 of 100. Final review round 1 starts at 08dac68.
- Final review round 1 (Opus High): fix first, 0 Critical, 3 Important (a browser started by Curio can hold the program folder; an unknown word in settings.json resets everything after going back; changing the keys could strand installed copies) and 6 Minor, in final-findings.md. It also read the Rust source of Update.exe. Deferred minors triaged: none must be fixed before the merge; they are in the backlog (B-3 to B-9).
  - Ruling: unknown settings are kept too (JsonExtensionData), because only 0.1.0 can carry that for its own users.
  - for Task 13: README lines on CI and Windows must be true on the day; the ledger's thread id must not go public.
- Final review fixes (c78588b..f3684df): F1–F8 fixed. Suite at HEAD: Core 972, Online 146, Data 1930, App 2879 pass; Media 984 and the known load failure. Linux AOT publish 0 warnings, runs. Round 2 (scoped, Opus High) starts.
- Final review round 2 (Opus High, scoped): F1–F8 all addressed, ready to merge; 2 Minor to the backlog (B-12). The pull request is opened. Next: RAZUMNO runs part 1 of docs/windows-smoke/MU.md and merges; then Tasks 13 and 14.
- RAZUMNO's Windows run of MU.md part 1 (2026-12-27, trial build): setup file made on the PC; step 6: file description and product name Curio, product version 0.1.0, on both files; step 14: CurioApp is 195,121,844 bytes (186 MB). Answers to the other steps asked for.
  - for Task 13, with the licence: Curio.exe has no copyright line (the setup file says Copyright 2026 RAZUMNO); its original file name reads Curio.dll, harmless.
- PR 29 merged by RAZUMNO 2026-12-27 19:14 UTC. Task 13 starts. RAZUMNO chose GPL 3.0 and made the two keys on the PC; only the public halves were sent.
- Task 13, steps 1 and 2 (92e062b..4353c4f): drawings with the city picture out of the tree, sample pictures compared with the museum's copies (25 of 25, CC0), session links out, keys, LICENSE, LICENSE.txt in the program folder, Copyright. Opus Low review: no Critical; its 2 Important and 4 of 7 Minor were gaps in the check script, closed.
  - Ruling: the name of another repository of RAZUMNO's leaves the files and the history too (private or not is unknown here; costs nothing).
  - Ruling: GPL-3.0-only, because RAZUMNO chose "GPL 3.0"; as the only author RAZUMNO can add "or later" at any time.
  - The scripts that clean and check are not in the repository (they are kept in the project's files). The final run is made from main after this pull request is merged.
- Task 13: complete. PR 30 of the archive merged; the cleaned copy was made from it, checked, built and tested, and is the first history of this repository.
- Task 14, steps 1 to 4: moved and public since 2026-12-27; what GitHub holds was compared object by object with the checked copy first. The environment `release` is set up by RAZUMNO.
- CI runs again: main failed 143 tests on Windows and 1 on Linux. 11 fixes (d95fbd2..9045d18): one fault of the app (a public key off the curve threw on Windows instead of being refused), the rest in the tests. B-14 to the backlog. Read by the controller (Opus): approved.
- Task 14, step 5: 0.1.0 released as a test version by RAZUMNO (run 52277944433, 2026-12-28). Its files were downloaded and checked: hashes, signature with the everyday key, Curio's own reading of the list. Not run here: the setup file.
- A tag on 10,000 files took 32 s on GitHub's Windows machine; RAZUMNO's PC takes 0.86 s, so it is that machine (B-15).
- Task 14, step 6: 0.1.1 is ts-i9e.10 (the sidebar's least width, 160). Ruling: ts-ahp.42 is closed by the green Windows run 52184613306; ts-ahp.36 stays open by itself.
- Task 14, step 6: PR 3 merged and 0.1.1 released as a test version by RAZUMNO (run 52305812879, main 4bae4bc, 2026-12-28); files, signature and list checked as for 0.1.0. RAZUMNO runs part 2 of MU.md from step 3. The Trash thread was told that PR 2 need not wait any longer.
- Task 14, step 6: RAZUMNO ran part 2 of MU.md on 2026-12-28: all as expected but step 5 (message gone after step 4) and step 10 (a copy started during the update vanishes: known limit, B-18, checklist corrected).
- Task 15 (new, from that test): complete (2e98978, cc3145d; Sonnet Medium), read by the controller (Opus): approved. Online 154, App 2901 pass.
  - Ruling: a test version switches test versions on once and stores it, so removing its mark later does not end them - RAZUMNO's wish read as 'stay on that track' - cost if wrong: testers untick once.
  - Ruling: a stored false of 0.1.0/0.1.1 counts as a choice, though those versions wrote it unasked - only copies of the first day are affected - cost: they tick the box once.
- 0.1.2 released by RAZUMNO (run 52315792944, main 9dfb4fb, 2026-12-28); files, signature and list checked.
- Task 16 (new): complete (011a4f5; Sonnet Medium), read by the controller (Opus): approved. Online 173, App 2918 pass. RAZUMNO saw that Task 15's rule takes a 0.9 tester past 1.0 to 1.1 alpha; the running version's mark decides now, and only a click is a choice.
  - Ruling: a finished version ends the test versions for who never chose - RAZUMNO's example - cost if wrong: testers tick the box by hand.
  - Ruling: step 7 of Task 14 (remove the pre-release mark) waits for 1.0, unless RAZUMNO decides otherwise: a mark removed from a 0.x would end the test versions there.
- PR 5, first CI run (e34751b): Linux green, Windows 2 failures, both in tests and not in the diff. Closing a shell with a library raced with a worker, because `ImmediateUiDispatcher` runs the UI's work on the worker's thread: every test with a shell and a library now runs on the UI thread (shown before: closing on thread 6, tracking on thread 8; after: all 102 calls on the UI thread). `ProcessRunnerTests`: PowerShell gave no output within the 60 s limit; the limit is 5 min and the test now says when it was reached. App 2,912 pass and 6 fail, those 6 pass after the same change; no app code changed.
- 2026-12-28: main with the Trash work (PR 2, 432de1e) merged in, no conflicts; its tests and the shell tests pass together (App 141, Data 142). 0.1.3's notes name the Trash too.
- PR 5, run on aa38d6c (with the Trash work): Windows tests green; Linux 1 failure, `Shift_a_right_after_a_in_the_inbox_brings_the_tile_back`: a stall between the two key presses let the archiving finish first, and with its tile gone nothing is selected for Shift+A (as designed). Shown with a pause of 0.5 s; the test now holds the archiving until both keys were pressed.
- PR 5, run on c3e35a9: Linux green; Windows 1 failure, `JobsViewModelTests.Progress_is_throttled` (1,000 jobs, 1.0 s here) over its 30 s. Database writes are 25 to 35 times slower there (B-15): the temp folder is on C:, the slow disk. CI now gives the tests the temp folder on D:, and the wait counts from the last job that ended.
- PR 5, run on 5e908ea: Windows tests in 9.5 min instead of 24.5 with the temp folder on D:, but 4 failures, all time limits (Core 1, Media 3): the disk no longer slowed the four test programs, so they fought for 4 cores. CI runs them one after another now (`-m:1`); two of the tests waited for a time where they meant an event.
- PR 5 merged by RAZUMNO 2026-12-28 19:57 UTC (c891318), CI fully green: Windows tests 13 min, speed step 24 min. B-15 rewritten with the new numbers. Next: RAZUMNO releases 0.1.3, then its files are checked.
- 0.1.3 released by RAZUMNO 2026-12-28 20:13 UTC (c891318); files, hashes, signature and list checked. Part 3 of MU.md: "done" (RAZUMNO, 20:18 UTC).
- Task 17 (new, RAZUMNO's wish and choice on a card, "Tick lasts until 1.0"): "Get test versions too" ticked on a test version stores no choice, so it ends with the finished version; ticked on a finished version it means every test version. Update and settings tests 405 pass. Version 0.1.4.
  - Ruling: a tick before the running version's mark was ever seen counts as one on a finished version - the mark is asked for at the first start after an update, so this needs a start without a network - cost if wrong: that tester unticks and ticks once.
  - Ruling: a tick stored by 0.1.3 or earlier keeps meaning every test version - it cannot be told from one made on a finished version; the notes of 0.1.4 say how to change it.
- PR 6 (0.1.4) merged by RAZUMNO 2026-12-28 20:45 UTC (394e41c), tests green on Linux and Windows. **MU is done.** Left over: B-13, B-14, B-15, B-18. README brought up to date.
- PR 7 (README) merged 2026-12-28 20:48 UTC; 0.1.4 released by RAZUMNO 21:05 UTC (d785604); files, hashes, signature and list checked.
- Task 18 (new, bug found by RAZUMNO in 0.1.4): complete (b8d6a4a; Sonnet Medium), read by the controller (Opus): approved. Unticked and quickly ticked again right after an update, the box stored "every test version": with a stored choice nothing asks for the new version's mark at the start, so the tick counted as one on a finished version. The answer decides such a tick now. 5 new tests failed before; Update and Settings tests 476 pass. Version 0.1.5.
  - Corrects the ruling of Task 17: it needed no missing network, only a quick click. Left as it is: a tick made without a network, when Curio is closed before GitHub answered.
