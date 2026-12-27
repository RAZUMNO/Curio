# MU: Installer and Updates, Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development to implement this plan task-by-task. The steps live here and nowhere else (no tracker). Progress goes into `.superpowers/sdd/2026-12-27-mu-installer-and-updates/progress.md`, committed with each finished task; do not tick the boxes here. Leftovers go to `docs/backlog.md` as `B-<n>`.

> **Build process (RAZUMNO, project instructions):** easy tasks are implemented on Sonnet at Medium effort with no per-task review. Risky tasks (security, native code, file deletion, concurrency) are implemented on Sonnet at Medium and get a quick single-pass Opus review at Low right after. Opus Low batch reviews at the **checkpoints after Tasks 6, 9 and 12**, covering the tasks since the last one. The final whole-milestone review runs on Opus at High, at most two rounds. Searches, test runs and mechanical edits go to Haiku. If the project instructions change, they win.

**Goal:** Curio is installed with one file, is called Curio everywhere, and from then on finds, checks, downloads and installs its own new versions, with the library backed up first.

**Architecture:** `Curio.Online/Updates` asks GitHub for releases, decides trust (our own ECDSA signature over the list of versions) and downloads. `Curio.App` holds the one place that touches Velopack (`VelopackUpdater`, behind `IAppUpdater`), an `UpdateService` with the timing and the state, and installs at the end of the closing path that exists today. `Curio.Data` makes the backup before a new version touches a library. A script makes a release, on the PC and in GitHub Actions alike.

**Tech Stack:** .NET SDK 10.0.405 · Avalonia 12.2.1 · CommunityToolkit.Mvvm 8.4.2 · xunit.v3 3.2.2. **New:** NuGet `Velopack` 1.2.161 (MIT, `Curio.App` only) and the dotnet tool `vpk` 1.2.161 (`.config/dotnet-tools.json`, never shipped).

**Spec:** `.internal/specs/2026-12-27-auto-update-design.md` (**read §5–§12 before any task**). Frame: `.internal/specs/2026-12-09-curio-architecture-design.md`.

**Start:** RAZUMNO approved the design by merging it (PR 23, 2026-12-27). No app code before RAZUMNO has approved this plan.

**Claude's calls in this plan (the user can overrule):**
- Velopack is used in `Curio.App` only; `Curio.Online` does the asking, checking and downloading without it. The spec had it in both.
- An automatic look that failed is tried again after an hour, not a day later: a laptop that starts before its Wi-Fi would otherwise never update.
- A version that could not be installed is not tried again at every close, only with **Restart now**, or when a newer one comes.
- If the backup before a new version fails (and the format does not change), it is not tried again at the next start: by then the new version has changed the library, and the name "Before Curio 0.2.0" would be untrue.
- The start page offers "Restore a backup…" for a library that is too new. Today it does not, so going back would be a dead end.
- The library database starts clean, as RAZUMNO asked (2026-12-27): the seven steps it grew by become one. The new start **keeps number 7 and makes exactly today's tables**, so a library that today's Curio has opened still opens and nobody has to make a new one. Starting again at 1 would be worse: a library from before would look too new, and later, once the numbers came round to 7 again, it would open with the wrong tables.
- The full licence texts go into the program folder (backlog `ts-ahp.46`), because this milestone makes the first public release.

**Plan format:** lean, as in M2b and MD-a: files, interfaces, acceptance criteria, named failing tests, and design only where it is subtle. Where this plan and the code disagree, the code wins and the report says so.

**Read before working:** `docs/lessons.md` (the part that fits the task). Decompiled facts about Velopack that the tasks rely on are in "What Velopack does".

**Windows CI:** GitHub starts no jobs until the new year (billing). Everything here is built and tested on Linux; what only Windows shows is in `docs/windows-smoke/MU.md` (Task 12), and the PR says that it is unproven.

**Gate:** `dotnet --version` prints 10.0.405; `dotnet test --filter "Category!=Performance"` passes on the starting commit.

## Global Constraints

All Global Constraints of `.internal/plans/2026-12-22-m2a-tags.md`, `…-m2b-folders-export.md` and `2026-12-23-mda-new-curio-look.md` hold (warnings as errors, AOT, no `NoWarn`/`#pragma`, dependency direction, bound SQL, no slow work on the UI thread, strings in `Strings.resx`, tokens and style classes only), except what they say about bead ids. In addition:

- The install id is `CurioApp`, never `Curio`, and never changes. The settings stay in `%LOCALAPPDATA%\Curio`.
- Nothing is installed that a key in `ReleaseKeys.All` did not sign. No setting, environment variable or argument changes the address, the keys or the check. With no keys built in, nothing is ever accepted.
- HTTPS only, also after each redirect (at most 5). List at most 64 KB, signature 1 KB, GitHub's answer 2 MB, package exactly as long as signed and at most 500 MB.
- A request carries `User-Agent: Curio/<version>` and nothing else about the user. Nothing private in logs, tests, fixtures or docs: no real e-mail address, no key. Test keys are made when the test runs.
- Versions are `X.Y.Z`, read only by `ReleaseVersion.Parse`.
- An update never deletes anything outside `<program folder>\packages`.
- No live network in tests: a fake `HttpMessageHandler`.
- Commit messages name plan and task: `feat(mu-3): …`. Docs-only commits end with `[skip ci]`.
- New string prefix: `Update…`; existing prefixes elsewhere.

## Review Focus

Inputs the spec implies and that are most likely to bite; each has its test in the task named.

1. **A hotel or company network answers for GitHub** with a web page and status 200: "GitHub sent an answer Curio could not read", no crash, nothing changed (Task 3: `A_web_page_instead_of_the_answer_is_a_problem_and_not_a_crash`).
2. **The clock is wrong, or the PC slept for days:** a last look in the future counts as due, and there is one look after waking, not one per missed day (Task 5: `A_last_look_in_the_future_is_due`, `After_a_long_sleep_there_is_one_look`).
3. **Two things at once:** Check now during an automatic download, a switch flipped during it, or the window closed in the middle: one download, and closing does not wait for it (Task 5: `Check_now_joins_a_running_look`, `Closing_does_not_wait_for_a_download`).
4. **The disk is full, or a virus scanner holds the package:** the reason is shown, the half file is gone or replaced at the next look, and the old version keeps working (Task 4: `A_full_disk_is_told_and_leaves_no_package`).
5. **`settings.json` edited by hand or from another version:** odd values for the new entries give their defaults and keep the last library (Task 5: `Odd_update_settings_keep_the_other_settings`).

## What Velopack does (1.2.161, decompiled 2026-12-27)

- `UpdateManager.DownloadUpdatesAsync` returns at once when `<packages>\<file>` exists, **without checking it**, and on Windows then unpacks a new `Update.exe` from it. So a file that is already there must be checked, and deleted when wrong, **before** this call.
- After a download it checks size and SHA-256 (`Ordinal`: the hash must be uppercase), renames `.partial`, and deletes every other `*.nupkg` and `*.partial` in `packages`. Other files there stay.
- `UpdatePendingRestart` returns any newer package lying there. We never use it: only a package with our signed list beside it counts.
- `VelopackApp.Build().Run()` handles the installer's `--veloapp-…` arguments and ends the process; by default it also installs a waiting package at start (switched off with `SetAutoApplyOnStartup(false)`).
- `WaitExitThenApplyUpdates(asset, silent, restart, args)` only starts `Update.exe`, which waits 60 seconds for our process to end. So it is called when nothing slow is left to do.
- `TestVelopackLocator(appId, version, packagesDir, appDir, rootDir, updateExe, …)` lets all of it run on Linux.
- `vpk '[win]' pack` works on Linux; `-r win-x64` must be given, or it makes an x86 package.

## Shared interfaces (the contract between tasks)

Every task uses these names and signatures exactly. A task that finds one unworkable stops and reports it.

**Core (`src/Curio.Core/Updates`, Task 1)**
- `static class ReleaseVersion { static Version? Parse(string? text); static string Text(Version version); }`. Exactly `X.Y.Z`, ASCII digits, no leading zeros, each part at most 65535; anything else is null.

**Online (`src/Curio.Online/Updates`)**
- `ReleaseKeys.cs` (Task 2): `static class ReleaseKeys { static IReadOnlyList<string> All { get; } }`: Base64 of the SubjectPublicKeyInfo, the everyday key and the spare. Empty until Task 13.
- `ReleaseSignature.cs` (Task 2): `static class ReleaseSignature { static bool IsValid(ReadOnlySpan<byte> list, string signature, IReadOnlyList<string> publicKeys); }`: ECDSA P-256, SHA-256, IEEE P1363, Base64. False for anything malformed; never throws.
- `SignedList.cs` (Task 2): `sealed record SignedList(Version Version, string FileName, long Size, string Sha256, byte[] Bytes, string Signature) { static SignedList Read(byte[] list, string signature, IReadOnlyList<string> keys); }`: checks the signature **before** parsing. Throws `UpdateException`.
- `UpdateException.cs` (Task 2): `enum UpdateProblem { Offline, Limit, Server, Unreadable, NotSigned, Damaged, DiskFull, Disk, NotInstalled }`; `sealed class UpdateException(UpdateProblem problem, Exception? inner = null) : Exception { UpdateProblem Problem { get; } }`.
- `ReleaseFeed.cs` (Task 3): `sealed class ReleaseFeed(HttpMessageHandler handler, Version current, IReadOnlyList<string> keys) { const string Repository = "RAZUMNO/Curio"; Task<ReleaseOffer?> FindAsync(bool tests, CancellationToken ct); Task DownloadAsync(ReleaseOffer offer, string file, IProgress<int>? progress, CancellationToken ct); static Uri Page(Version version); }`; `sealed record ReleaseOffer(SignedList List, Uri Package)`.

**Data (`src/Curio.Data/Migrations`, Task 1b)**
- `sealed class DatabaseTooOldException(int databaseVersion, int oldest) : Exception`; `Migrator.Oldest(string resourcePrefix)` (the number of the first script); `LibraryRestore.TooOld = "restore.too_old"`; `OpenFailure.TooOld`.

**App services (`src/Curio.App/Services`)**
- `AppVersion.cs` (Task 1): `static class AppVersion { static Version Current { get; } static string Text { get; } }`, from the assembly's version.
- `IAppUpdater.cs` (Task 4):
  ```csharp
  public sealed record ReadyUpdate(Version Version, string Sha256);
  public interface IAppUpdater
  {
      bool IsInstalled { get; }
      string? ProgramFolder { get; }                                   // …\CurioApp, null when not installed
      Task<ReadyUpdate?> ReadyAsync(CancellationToken ct);             // downloaded, signed and checked now; deletes what does not fit
      Task<ReleaseOffer?> FindAsync(bool tests, CancellationToken ct);
      Task<ReadyUpdate> DownloadAsync(ReleaseOffer offer, IProgress<int>? progress, CancellationToken ct);
      Task DiscardAsync();
      Task InstallAsync(ReadyUpdate update, bool restart);             // checks once more, then starts the update program
      bool OtherCopyRuns();                                            // another Curio from the same program folder
      bool UpdateRuns();                                               // the update program of this program folder
  }
  ```
  `VelopackUpdater` implements it; `NoUpdater` (not installed, does nothing) is what tests and tools get by default.
- `UpdateService.cs` (Task 5): `enum UpdatePhase { NotInstalled, Idle, Checking, Downloading, Ready, Failed }`; `sealed record UpdateState(UpdatePhase Phase, Version? Version = null, int Percent = 0, UpdateProblem? Problem = null)`; `sealed class UpdateService : IAsyncDisposable { UpdateService(IAppUpdater updater, AppSettingsStore settings, IClock clock, IUiDispatcher ui, Func<TimeSpan, CancellationToken, Task>? delay = null); UpdateState State { get; } ReadyUpdate? Ready { get; } long? LastLook { get; } bool Automatic { get; } bool Tests { get; } event Action? Changed; void Start(); Task SetAutomaticAsync(bool on); Task SetTestsAsync(bool on); Task CheckNowAsync(); bool InstallsOnClose { get; } Task<UpdateProblem?> InstallAsync(bool restart); bool OtherCopyRuns(); Task WaitForUpdateAsync(CancellationToken ct); }`. `Changed` comes on the UI thread.
- `AppSettings` (Task 5): `bool GetUpdates { get; set; } = true`, `bool GetTestVersions { get; set; }`, `long? LastUpdateLook { get; set; }`, `string? UpdateTried { get; set; }`.
- `IWebPages.cs` (Task 7): `interface IWebPages { Task<bool> OpenAsync(Uri page); }` (Avalonia's launcher; https only).
- `ToastMessage` (Task 7): `bool IsNews { get; init; }`; `ToastAction` gains `bool KeepsMessage { get; init; }`.
- `PlatformServices` (Task 8, 9): last optional parameters `string? AppVersion = null, string? ProgramFolder = null`.

**App shell (Task 6):** `ShellViewModel` gains a last optional constructor parameter `UpdateService? updates = null`, `bool InstallsOnClose`, `Task RestartToUpdateAsync()`, `event Action? CloseWanted`, and `RequestCloseAsync(bool install = true)`.

**Data (`src/Curio.Data/Library`, Task 8)**
- `BackupKind.BeforeUpdate`; `BackupFile(string Path, long TimeMs, long Bytes, BackupKind Kind, string? Version = null)`; `BackupService.Create(string reason, string? beforeVersion = null)`; `BackupService.RotateBefore(string? made, int keep = 2)`.
- `LibrarySession.CreateAsync(root, clock, files, string? appVersion = null)`, `OpenAsync(root, clock, files, Action onMigrating, string? appVersion = null)`; `string? VersionBackupError { get; }`; `SettingsRepository.LastVersionKey = "last_version"`.
- `LibraryRestore.List(string libraryRoot, IFileStore files)` (Task 9): what can be restored for a library that is not open.

## File Structure

| File | Responsibility |
|---|---|
| `src/Curio.Core/Updates/ReleaseVersion.cs` | what a version number is |
| `src/Curio.Online/Updates/{ReleaseKeys,ReleaseSignature,SignedList,UpdateException}.cs` | trust |
| `src/Curio.Online/Updates/{ReleaseFeed,HttpsFetch}.cs` | asking GitHub, choosing, downloading, limits |
| `src/Curio.App/Services/{IAppUpdater,VelopackUpdater,CurioProcesses}.cs` | everything that touches Velopack and other processes |
| `src/Curio.App/Services/UpdateService.cs` | when to look, the state, what closing does |
| `src/Curio.App/ViewModels/UpdatesViewModel.cs` | the state as text and buttons |
| `src/Curio.Data/Library/{BackupService,LibrarySession,LibraryRestore}.cs` | the backup before a new version, and restoring it |
| `tools/Curio.Release/` | `keygen`, `sign`; never part of the app |
| `scripts/release.ps1`, `.github/workflows/{release,ffmpeg}.yml`, `.config/dotnet-tools.json`, `docs/releases/` | making a release |
| `docs/windows-smoke/MU.md`, `docs/going-back.md`, `docs/decisions/ADR-0002-velopack.md`, `docs/benchmarks/mu-updates.md` | checklist, going back, decision, numbers |

## Task list

| # | Task | Kind | Depends on |
|---|---|---|---|
| 1 | The program is `Curio.exe`, with a version number | easy | — |
| 1b | The library database starts clean | **risky** (user data) | — |
| 2 | Signature, signed list, key tool | **risky** (security) | 1 |
| 3 | Finding and downloading a release | **risky** (security) | 2 |
| 4 | Velopack in the app | **risky** (native, file deletion) | 3 |
| 5 | When to look, and the state | **risky** (concurrency) | 4 |
| 6 | Installing when Curio closes or restarts | **risky** (concurrency) | 5 |
| | **Checkpoint A: Opus Low batch review of Tasks 1–6 with 1b, push** | | |
| 7 | What the user sees: message, Settings, start page | easy | 6 |
| | **Pictures of the three places to RAZUMNO** | | |
| 8 | The library is backed up before a new version touches it | **risky** (file deletion) | 1, 1b |
| 9 | Going back, and no library inside the program folder | **risky** (file deletion) | 7, 8 |
| | **Checkpoint B: Opus Low batch review of Tasks 7–9, push** | | |
| 10 | Full licence texts with the program | easy | 4 |
| 11 | Making a release: script and workflow | **risky** (security) | 2, 10 |
| 12 | Checklist, going back, README, specs, measurements | easy | all above |
| | **Checkpoint C: Opus Low batch review of Tasks 10–12, push** | | |
| | **Final whole-milestone review: Opus High, at most two rounds. Pull request, RAZUMNO runs part 1 of `MU.md`, merges** | | |
| 13 | The cleaned copy for the public repository | **risky** (nothing private may slip through) | merge |
| 14 | Going public, then 0.1.0 and the test version 0.1.1 | RAZUMNO's steps, with help | 13 |

## What RAZUMNO has to do or decide

| When | What |
|---|---|
| now | approve this plan |
| after Task 7 | look at three pictures (the work goes on meanwhile) |
| after the pull request | part 1 of the checklist on the PC: install, names, uninstall (no internet release needed). A new library is **not** needed; whoever wants one makes it after this step, see spec §7.6 |
| Task 13 | make the two signing keys on the PC; choose the licence of the public code (Claude lists the choices with their effects then) |
| Task 14 | rename the repository, make the new one, push the cleaned copy, make it public, run part 2 of the checklist |

---

### Task 1: The program is `Curio.exe`, with a version number (easy)

**Files:**
- Create: `src/Curio.Core/Updates/ReleaseVersion.cs`, `src/Curio.App/Services/AppVersion.cs`
- Modify: `Directory.Build.props`, `src/Curio.App/{Curio.App.csproj,app.manifest,Program.cs,App.axaml}`, every file with `avares://Curio.App/` (`git grep -l "avares://Curio.App"`), `.github/workflows/ci.yml`, `THIRD-PARTY.md`, `docs/windows-smoke/{M0,M1,M2a,M2b,MDa}.md`
- Test: `tests/Curio.Core.Tests/ReleaseVersionTests.cs`, `tests/Curio.App.Tests/ProgramNameTests.cs`

**Interfaces:** Produces `ReleaseVersion`, `AppVersion`.

**Acceptance Criteria:**
- `AssemblyName` is `Curio`; `AssemblyTitle` and `Product` are "Curio"; `RootNamespace` stays `Curio.App`. The manifest's identity is named `Curio`.
- `<Version>0.1.0</Version>` stands once, in `Directory.Build.props`.
- `InternalsVisibleTo`, the tests' project reference and the published notices still work. `scripts/check-publish-notices.sh` already passes `Curio.*`.
- Closed plans and the archive keep the old name; everything a reader follows today has the new one.

- [ ] **Step 1: Write the failing tests**

```csharp
[Theory] public void Only_plain_versions_are_read(string? text, bool good)   // "0.1.0","10.20.30" good; null,"","1.2","1.2.3.4","v1.2.3","1.2.3-beta","01.2.3","1.2.70000"," 1.2.3","1.2.3\n","١.2.3" (Arabic digit) not
[Fact] public void A_version_is_written_as_it_is_read()
[Fact] public void The_program_is_called_Curio()          // typeof(App).Assembly.GetName().Name == "Curio"; AssemblyProductAttribute and AssemblyTitleAttribute "Curio"
[Fact] public void The_version_has_one_place()            // AppVersion.Text equals <Version> of Directory.Build.props; no csproj under src/ or tools/ has a Version
[Fact] public void The_old_name_is_gone()                 // no "avares://Curio.App/" and no "Curio.App.exe" in src/, tests/, scripts/, .github/, docs/windows-smoke/, THIRD-PARTY.md (this test's own file aside)
```

- [ ] **Step 2: Run** `dotnet test tests/Curio.App.Tests --filter "FullyQualifiedName~ProgramName"` → FAIL.
- [ ] **Step 3: Implement**, renaming with `git grep -l | xargs sed`. Avalonia finds resources by the assembly's name, so a missed address shows as a missing font or style.
- [ ] **Step 4: Run** the whole App test project (the snapshots prove the fonts and styles) and `dotnet publish src/Curio.App -c Release -r linux-x64 -o artifacts/publish/linux-x64`; the folder holds `Curio`, and `./Curio --self-test-tag-search` prints `tag search ok: 334 of 1000`.
- [ ] **Step 5: Commit** `feat(mu-1): the program is Curio.exe, version 0.1.0`.

---

### Task 1b: The library database starts clean (risky: user data)

RAZUMNO, 2026-12-27: "Also if we did have db migrations, we probably need to clean them? It will be the first public version and mine library I'll just recreate from scratch."

**Files:**
- Create: `src/Curio.Data/Migrations/Library/0007_start.sql`, `tests/fixtures/library/version-7.db`
- Delete: `src/Curio.Data/Migrations/Library/{0001_initial,0002_search,0003_quarantine,0004_tags,0005_folders,0006_folder_moves,0007_tag_sort_key}.sql`, `src/Curio.Data/Migrations/TagSortKeys.cs`, `tests/Curio.Data.Tests/Performance/TagMigrationBudgetTests.cs`
- Modify: `Migrations/Migrator.cs`, `Library/LibraryRestore.cs`, `src/Curio.App/Services/{LibraryHost,HostModels}.cs`, `src/Curio.App/ViewModels/{StartPageViewModel,ShellViewModel}.cs`, `Resources/Strings.resx`, comments in `src/` that name a migration by its old number
- Test: `tests/Curio.Data.Tests/{StartSchemaTests,MigratorTests,TagSchemaTests,FolderSchemaTests,FolderMovesTests,LibraryRestoreTests}.cs`, `tests/Curio.App.Tests/{LibraryHostTests,StartPageViewModelTests}.cs`

**Design:**
- **First**, before anything is deleted: make `version-7.db` with today's code (a few files, tags with a synonym and a parent, a folder, a smart folder, a finding, a held file), checkpointed into one file, with no path of this machine in it.
- `0007_start.sql` is what the seven scripts leave, written once and in a readable order: same tables, columns in the same order, constraints, indexes, triggers, search tables, and the built-in tag groups and origins. The useful comments of the old files come along. A trial on 2026-12-27 replayed the final tables as one script and got the same schema (82 objects).
- The machinery stays: the migrator, the backup before a format change, the "updating" page. Only the `-- @code` hook goes, because its one user goes. The next format change is `0008_…`. **`0007_start.sql` is never edited again**: libraries at version 7 exist.
- `thumbs.db` has one script already and is not touched.
- A library below 7 (tables, and a `user_version` from 1 to 6) is refused with `DatabaseTooOldException` **before** any backup or change. The start page says so and offers no restore. `LibraryRestore` refuses such a backup the same way (`TooOld`); the repair of a damaged library passes over it to the next one.
- Code that reads values older versions wrote (a held file's folder without `Since`, a status without a time) stays: a library at version 7 may hold them.
- Tests that only prove an old step (0004 to 0007 on filled tables) are deleted with the step. Tests of what the tables do, and of the migrator itself, stay; those that need a pending format change use the `MigrateStep` seam or `TestMigrations/`.

**Strings:** `StartErrorTooOld` "This library was made by an early test version of Curio and can't be opened any more." · `RestoreRefusedTooOld` "This backup is from an early test version of Curio and can't be restored any more."

- [ ] **Step 1: Make the fixture, then write the failing tests**

```csharp
[Fact] public void A_new_library_has_the_tables_of_the_old_steps()          // against version-7.db: every sqlite_master entry (white space and comments aside), table_xinfo, index_xinfo, foreign_key_list, the built-in rows
[Fact] public Task A_library_of_today_opens_unchanged()                     // version-7.db: no backup, no "updating", files, tags, folders and search all there
[Theory] public Task An_early_library_is_refused_and_left_alone(int version) // 1..6: TooOld; not a byte of library.db changes, no backup, no new file but the lock
[AvaloniaFact] public Task The_start_page_says_that_an_early_library_is_too_old()
[Fact] public Task An_early_backup_is_refused_and_changes_nothing()
[Fact] public Task Repairing_passes_over_an_early_backup()                  // one of version 6, an older-stamped one of version 7 → the latter
[Fact] public void The_first_script_is_seven_and_there_is_one()
```

- [ ] **Step 2: Run** `dotnet test tests/Curio.Data.Tests --filter "FullyQualifiedName~StartSchema"` → FAIL.
- [ ] **Step 3: Implement. Step 4: Run** the whole Data and App projects, and the search performance tests (`Category=Performance`) before and after: the same query plans, no slower.
- [ ] **Step 5: Commit** `feat(mu-1b): the library database starts with one schema`. Opus Low review.

---

### Task 2: Signature, signed list, key tool (risky: security)

**Files:**
- Create: `src/Curio.Online/Updates/{ReleaseKeys,ReleaseSignature,SignedList,UpdateException}.cs`, `tools/Curio.Release/{Curio.Release.csproj,Program.cs}`, `tests/Curio.Online.Tests/` (new project, in `Curio.slnx`), `tests/fixtures/updates/{releases.win.json,releases.win.json.sig,test-key.pub}`
- Modify: `Curio.slnx`, `src/Curio.App/SelfTests.cs`, `.github/workflows/ci.yml`, `tests/Curio.App.Tests/{ArchitectureTests,SelfTestsTests}.cs`

**Interfaces:** Consumes `ReleaseVersion`. Produces `ReleaseKeys`, `ReleaseSignature`, `SignedList`, `UpdateException`, and the program `Curio.Release`:
- `keygen <private.pem>`: writes a PKCS#8 PEM, refuses a file that exists, prints the public key line for `ReleaseKeys.cs`.
- `sign <list> [--key <private.pem>]`: without `--key` the PEM comes from the environment variable `CURIO_UPDATE_KEY`. Writes `<list>.sig`. Never prints a key; an error names no part of it.
- App self-test `--self-test-update-list <list> <sig> [<public key file>]`: without the third argument the built-in keys. Prints `list=ok version=0.1.0`, else one reason and 1. It installs nothing, so naming another key here opens nothing.

**Acceptance Criteria:**
- The signature is over the exact bytes of `releases.win.json`. Nothing is parsed before it fits.
- A list is good only if it holds exactly one `Full` asset of `CurioApp`, a plain version, the file name `CurioApp-<version>-full.nupkg`, a size from 1 to 500 MB and 64 hex digits of SHA-256 (kept uppercase). Else `Unreadable`.
- A wrong or missing signature is `NotSigned`. No keys built in: always `NotSigned`.
- The private half of the fixture's key is thrown away when the fixture is made; the commit holds only the public one.
- `Curio.Release` is referenced by nothing under `src/`.

- [ ] **Step 1: Write the failing tests** (`tests/Curio.Online.Tests/{ReleaseSignatureTests,SignedListTests}.cs`, `tests/Curio.App.Tests/{SelfTestsTests,ArchitectureTests}.cs`)

```csharp
[Fact] public void The_everyday_key_and_the_spare_are_both_accepted()
[Fact] public void Another_key_is_refused()
[Fact] public void One_changed_byte_is_refused()                    // every byte of a short list in turn
[Theory] public void A_malformed_signature_or_key_is_false_and_never_throws(string signature, string key)  // "", "x", Base64 of 63 and 65 bytes, a P-384 key, a DER signature
[Fact] public void Without_keys_nothing_is_accepted()
[Fact] public void The_signature_is_checked_before_the_list_is_read()   // broken JSON with a wrong signature gives NotSigned
[Theory] public void A_signed_list_that_does_not_fit_is_unreadable(string list)  // two Full assets, id "Curio", only a delta, "..\\x.nupkg", size 0, 501 MB, short hash, version "1.2.3-x", not JSON
[Fact] public void The_sample_list_passes_the_self_test()           // fixture + test-key.pub → "list=ok version=0.1.0"
[Fact] public void The_sample_list_fails_with_the_built_in_keys()
[Fact] public void Nothing_in_src_refers_to_the_tools()
[Fact] public async Task Keygen_never_overwrites_a_key_and_sign_verifies()   // runs the built tool in a temp folder
```

- [ ] **Step 2: Run** `dotnet test tests/Curio.Online.Tests` → FAIL.
- [ ] **Step 3: Implement** with `ECDsa.ImportSubjectPublicKeyInfo` and `VerifyData(…, HashAlgorithmName.SHA256, DSASignatureFormat.IeeeP1363FixedFieldConcatenation)`; refuse a key whose curve is not P-256. The list is read with source-generated JSON.
- [ ] **Step 4:** Add the Windows self-test step to `ci.yml` after the tag search one, with the fixture and `test-key.pub`.
- [ ] **Step 5: Run** the new tests and the Linux AOT publish with the self-test on the fixture → PASS, no warnings.
- [ ] **Step 6: Commit** `feat(mu-2): signed list of versions and the key tool`. Opus Low review.

---

### Task 3: Finding and downloading a release (risky: security)

**Files:**
- Create: `src/Curio.Online/Updates/{HttpsFetch,ReleaseFeed}.cs`, `tests/Curio.Online.Tests/{ReleaseFeedTests,FakeGitHub}.cs`, `tests/fixtures/updates/github-releases.json` (GitHub's documented answer, our names)

**Interfaces:** Consumes Task 2. Produces `ReleaseFeed`, `ReleaseOffer`.

**Design:**
- `GET https://api.github.com/repos/RAZUMNO/Curio/releases?per_page=10`, `Accept: application/vnd.github+json`. The handler does not follow redirects by itself (`AllowAutoRedirect = false` in the app); `HttpsFetch` follows them, so that each one is checked for https.
- Candidates: not a draft; tag `v` + a plain version; a pre-release only with `tests`; the assets `releases.win.json`, `releases.win.json.sig` and `CurioApp-<version>-full.nupkg` all there. **The highest version wins**, not the newest date. Not higher than `current`: null, and nothing more is asked.
- Then the list and its signature are fetched and read. The version in the list must be the one in the tag, else `Unreadable`. A bad signature on the winner is told; it does not fall back to an older release.
- `DownloadAsync` writes to `file`, counts bytes while writing, stops at the first byte too many, and checks length and SHA-256 at the end. A wrong file is deleted (`Damaged`).
- 30 seconds for each small answer, and 60 seconds without a byte ends a download. Both are `Offline`. 403 or 429 with `x-ratelimit-remaining: 0` or `retry-after` is `Limit`; another status `Server`; a full disk (`0x80070070`, `0x80070027`, Linux `ENOSPC`) `DiskFull`; another `IOException` of the file `Disk`.
- The user's cancel stays an `OperationCanceledException`.

- [ ] **Step 1: Write the failing tests**

```csharp
[Fact] public Task The_highest_version_with_all_files_wins()            // 0.3.0 without .sig, 0.2.0 whole, 0.2.1 draft, "nightly", "v0.9" → 0.2.0
[Fact] public Task A_release_for_linux_only_is_passed_over()
[Fact] public Task A_test_version_is_found_only_when_asked_for()
[Theory] public Task The_same_or_an_older_version_is_never_offered(string current)
[Fact] public Task No_list_is_fetched_when_there_is_nothing_newer()     // one request
[Fact] public Task A_list_for_another_version_than_the_tag_is_refused()
[Fact] public Task A_wrong_signature_is_told_and_nothing_older_is_taken()
[Fact] public Task A_web_page_instead_of_the_answer_is_a_problem_and_not_a_crash()   // text/html, 200 → Unreadable
[Theory] public Task A_redirect_away_from_https_is_refused(string to)   // http://, file://, a sixth redirect
[Fact] public Task Answers_over_the_limit_are_cut_off()                 // 64 KB + 1 list without a Content-Length; reading stops there
[Fact] public Task A_package_one_byte_too_long_or_too_short_is_deleted()
[Fact] public Task A_changed_package_is_deleted()
[Theory] public Task Each_failure_has_its_reason(HttpStatusCode status, string? header, UpdateProblem problem)
[Fact] public Task A_download_that_stands_still_ends()                  // fake time
[Fact] public Task The_request_says_Curio_and_its_version_only()        // User-Agent "Curio/0.1.0"; no cookie, no authorization
```

- [ ] **Step 2: Run** → FAIL. **Step 3: Implement. Step 4: Run** `dotnet test tests/Curio.Online.Tests` → PASS.
- [ ] **Step 5: Commit** `feat(mu-3): find and download a signed release`. Opus Low review.

---

### Task 4: Velopack in the app (risky: native, file deletion)

**Files:**
- Create: `src/Curio.App/Services/{IAppUpdater,VelopackUpdater,CurioProcesses}.cs`, `docs/decisions/ADR-0002-velopack.md`, `tests/Curio.App.Tests/{VelopackUpdaterTests,CurioProcessesTests}.cs`
- Modify: `Directory.Packages.props`, `src/Curio.App/{Curio.App.csproj,Program.cs}`, `THIRD-PARTY.md`, `docs/decisions/INDEX.md`

**Interfaces:** Consumes `ReleaseFeed`. Produces `IAppUpdater`, `ReadyUpdate`, `VelopackUpdater(ReleaseFeed feed, IReadOnlyList<string> keys, IVelopackLocator? locator = null, CurioProcesses? processes = null)`, `NoUpdater`.

**Design:**
- First line of `Main`: `VelopackApp.Build().SetAutoApplyOnStartup(false).Run();`, before the self-tests.
- `DownloadAsync`: a package already there is checked against the signed list first and deleted when wrong (see "What Velopack does"). Then `DownloadUpdatesAsync` with a private `IUpdateSource` whose `DownloadReleaseEntry` calls `ReleaseFeed.DownloadAsync`. At the end the list and its signature are written beside it as `signed-list.json` and `signed-list.json.sig` (temporary file, flush, rename; signature first), and only then is it ready.
- `ReadyAsync`: reads both, checks the signature with today's keys, wants a version above our own and a package with the right length and hash. A newer package that fails any of this is deleted, with the two files. The package of our own version, which Velopack keeps, is left alone.
- `InstallAsync`: runs `ReadyAsync` again; not the same version and hash: `UpdateException(Damaged)`. Then `WaitExitThenApplyUpdates(asset, silent: false, restart, null)`. A missing or blocked `Update.exe` is `NotInstalled`.
- `DiscardAsync` deletes the newer package and the two files, nothing else. Every path is built from `packages` plus a name checked by `SignedList`, never taken from outside.
- `CurioProcesses`: other processes with our program's name and a path inside the program folder, except ourselves; one whose path cannot be read counts as another copy. The update program: name `Update`, path exactly `<program folder>\Update.exe`; one that cannot be read does not count, because other apps have an `Update.exe` too. Not on Windows: neither.
- Known and accepted: a second Curio started in the fraction of a second between the check and the start of the update program may be stopped by it. The database survives that (SQLite), and the import goes on at the next start.

- [ ] **Step 1: Write the failing tests** (Linux, `TestVelopackLocator` over a temp folder)

```csharp
[Fact] public Task A_download_becomes_ready_and_survives_a_new_start()
[Fact] public Task A_package_without_its_signed_list_is_not_ready_and_goes()
[Fact] public Task A_changed_package_is_not_ready_and_goes()
[Fact] public Task A_wrong_package_already_there_is_replaced_before_Velopack_sees_it()
[Fact] public Task A_list_signed_with_a_key_that_is_gone_is_not_ready()
[Fact] public Task The_package_of_our_own_version_stays()
[Fact] public Task Discarding_deletes_nothing_else_in_the_folder()      // Setup log, own version's package, a stranger's file
[Fact] public Task Installing_checks_the_package_once_more()            // changed after ReadyAsync → Damaged, no process started
[Theory] public Task Installing_starts_the_update_program_as_asked(bool restart)   // arguments: apply, --package, --waitPid, --norestart only without restart; never --silent
[Fact] public Task A_missing_update_program_is_told()
[Fact] public Task A_full_disk_is_told_and_leaves_no_package()
[Fact] public void A_copy_that_was_not_installed_can_do_nothing()
[Theory] public void Other_copies_and_the_update_program_are_told_apart(string name, string? path, bool copy, bool update)
```

- [ ] **Step 2: Run** → FAIL. **Step 3: Implement. Step 4: Run** the tests and the Linux AOT publish with warnings as errors → PASS.
- [ ] **Step 5: Measure** before and after on the published Linux app: size of the folder, and the median of 20 runs of `./Curio --self-test-tag-search` (what `Main` gained). Limits: +3 MB, +20 ms. Numbers go to `docs/benchmarks/mu-updates.md`.
- [ ] **Step 6: Commit** `feat(mu-4): Velopack behind IAppUpdater`. Opus Low review.

---

### Task 5: When to look, and the state (risky: concurrency)

**Files:**
- Create: `src/Curio.App/Services/UpdateService.cs`, `tests/Curio.App.Tests/{UpdateServiceTests,FakeUpdater}.cs`
- Modify: `src/Curio.App/Services/{AppSettings,AppSettingsStore}.cs`, `tests/Curio.App.Tests/AppSettingsStoreTests.cs`

**Interfaces:** Consumes `IAppUpdater`. Produces `UpdateService`, `UpdateState`, the four settings.

**Design:**
- `Start()` (once, after the first page): `ReadyAsync`; then the look 30 seconds later, and a check every hour whether one is due. Due at start: no look in the last 12 hours. Due later: none in the last 24 hours. A last look in the future is due.
- One look at a time: a second request joins the running one. A look finds, compares with what is ready, downloads:

| Offered | Ready | Then |
|---|---|---|
| none | — | up to date |
| none | 0.2.0 | withdrawn: delete it |
| 0.2.0 | same version and hash | stays ready |
| anything else | — or another | download, which replaces it |

- `LastUpdateLook` is written after a look that got an answer, by itself or by hand. A failed look by itself changes nothing on screen (the state goes back to what it was) and is tried again an hour later. After `CheckNowAsync` the state is `Failed` with the reason; what was ready stays ready.
- `SetTestsAsync` starts a look when automatic updates are on; `SetAutomaticAsync(true)` does when one is due. Both write the setting off the UI thread, in the order of the clicks. If it cannot be written they throw what the store threw, and the switch goes back.
- `UpdateTried` is written right before installing. At `Start()`: our version is that or newer: cleared. Else the state is `Failed(NotInstalled, that version)`, and `InstallsOnClose` stays false for it.
- `InstallsOnClose` = installed, `Automatic`, something ready, not `UpdateTried`, no other copy running. `InstallAsync` returns null when the update program was started, else the reason; it never throws.
- `WaitForUpdateAsync`: asks `UpdateRuns()` every half second until it is false.
- `DisposeAsync` cancels a look and does not wait for more than its cancel.

- [ ] **Step 1: Write the failing tests** (`FakeUpdater`, `FakeClock`, a hand-run delay)

```csharp
[Theory] public void When_a_look_is_due(string? last, string now, bool atStart, bool due)
[Fact] public Task A_last_look_in_the_future_is_due()
[Fact] public Task After_a_long_sleep_there_is_one_look()
[Fact] public Task A_failed_look_says_nothing_and_is_tried_again_after_an_hour()
[Fact] public Task Check_now_tells_the_reason()
[Fact] public Task Check_now_joins_a_running_look()                       // one FindAsync, one DownloadAsync
[Fact] public Task Check_now_downloads_with_automatic_updates_off()
[Fact] public Task A_withdrawn_version_is_deleted_and_without_network_it_stays()
[Fact] public Task A_newer_version_replaces_the_ready_one()
[Fact] public Task Switching_test_versions_off_drops_a_ready_test_version()
[Fact] public Task A_version_that_was_not_installed_is_told_and_not_tried_at_every_close()
[Theory] public Task What_installs_on_close(bool automatic, bool ready, bool other, bool tried, bool installs)
[Fact] public Task Closing_does_not_wait_for_a_download()
[Fact] public Task Changed_comes_on_the_ui_thread_with_the_last_state()
[Fact] public void Odd_update_settings_keep_the_other_settings()          // "GetUpdates":"yes", "LastUpdateLook":"x", "UpdateTried":7 → defaults, LastLibraryPath kept, no settings.corrupt.json
[Fact] public Task A_copy_that_was_not_installed_never_looks()
```

- [ ] **Step 2: Run** → FAIL. **Step 3: Implement.** For the odd settings: a lenient converter on the four new entries only. **Step 4: Run** → PASS, then 20 times with `--filter "FullyQualifiedName~UpdateService"`.
- [ ] **Step 5: Commit** `feat(mu-5): when Curio looks for a new version`. Opus Low review.

---

### Task 6: Installing when Curio closes or restarts (risky: concurrency)

**Files:**
- Modify: `src/Curio.App/{App.axaml.cs}`, `ViewModels/{ShellViewModel,OpeningPageViewModel}.cs`, `Views/MainWindow.axaml.cs`, `Resources/Strings.resx`
- Test: `tests/Curio.App.Tests/{ShellUpdateTests,ShellCloseTests}.cs`

**Interfaces:** Consumes `UpdateService`. Produces the shell members above.

**Design:**
- `App` builds `VelopackUpdater` and `UpdateService`, calls `updates.Start()` when the first page shows, and disposes it on exit. A demo grid (`--demo-items`) gets `NoUpdater`.
- `RequestCloseAsync(install)`: as today; after the library was let go, and only then, `InstallAsync(restart)` when a restart was asked for or `InstallsOnClose`. Checking the package takes up to a second and runs off the UI thread; the page keeps saying "Closing…".
- `MainWindow.OnClosing`: at `WindowCloseReason.OSShutdown` it passes `install: false`, and an update alone never holds up Windows. Otherwise the window also waits when only an update has to be started (no library open).
- `RestartToUpdateAsync`: another copy runs: the message "Close the other Curio window first." and nothing else. Else it remembers "restart" and raises `CloseWanted`; `MainWindow` closes itself the ordinary way. If the user cancels the question about unsaved settings, "restart" is forgotten.
- If the update program cannot be started after **Restart now**, the window stays, the last library opens again and a message gives the reason. After an ordinary close Curio just closes; `UpdateTried` makes the next start say so.
- `OpenCoreAsync` waits for `WaitForUpdateAsync` before it touches the library. The opening page says "Curio is being updated…", and Cancel goes to the start page.

**Strings:** `UpdateOtherCopy` "Close the other Curio window first." · `OpenStageUpdating` "Curio is being updated…"

- [ ] **Step 1: Write the failing tests**

```csharp
[AvaloniaFact] public Task Closing_installs_after_the_library_was_let_go()      // order: host disposed, then InstallAsync(restart: false), then closed
[AvaloniaFact] public Task Closing_without_a_library_installs_too()
[AvaloniaFact] public Task Windows_shutting_down_installs_nothing_and_is_not_held_up()
[AvaloniaFact] public Task Restart_now_closes_and_asks_for_a_restart()
[AvaloniaFact] public Task Keeping_unsaved_settings_forgets_the_restart()       // and a later ordinary close does not restart
[AvaloniaFact] public Task Restart_now_with_another_copy_open_says_so_and_closes_nothing()
[AvaloniaFact] public Task A_restart_that_cannot_start_opens_the_library_again()
[AvaloniaFact] public Task An_import_stops_at_a_safe_place_before_the_update()
[AvaloniaFact] public Task No_library_opens_while_the_update_program_runs()     // also from the start page's buttons
[AvaloniaFact] public Task Waiting_for_the_update_can_be_cancelled()
[AvaloniaFact] public Task Closing_twice_installs_once()
```

- [ ] **Step 2: Run** → FAIL. **Step 3: Implement. Step 4: Run** `--filter "FullyQualifiedName~Shell"` → PASS.
- [ ] **Step 5: Commit** `feat(mu-6): install on close and on restart`. Opus Low review.

**Checkpoint A:** whole suite, push, Opus Low batch review of Tasks 1–6 with 1b.

---

### Task 7: What the user sees (easy)

**Files:**
- Create: `src/Curio.App/ViewModels/UpdatesViewModel.cs`, `src/Curio.App/Services/IWebPages.cs`, `tests/Curio.App.Tests/{UpdatesViewModelTests,UpdateMessageTests,UpdateSnapshotTests}.cs`
- Modify: `Services/{IUiServices,ToastService,IUiDispatcher}.cs`, `ViewModels/{SettingsViewModel,StartPageViewModel,ShellViewModel,ToastHostViewModel}.cs`, `Views/{SettingsSections.axaml,SettingsSections.axaml.cs,StartPage.axaml}`, `Resources/Strings.resx`

**Interfaces:** Consumes `UpdateService`, `ShellViewModel.RestartToUpdateAsync`, `ReleaseFeed.Page`. Produces `UpdatesViewModel { VersionText, StateText, Automatic, Tests, IsInstalled, CanCheck, CanRestart, CheckCommand, RestartCommand }`, the same object for `SettingsViewModel.Updates` and `StartPageViewModel.Updates`.

**Acceptance Criteria:**
- The message comes when a version becomes ready, and at the start when one is still ready and automatic updates are on: once per version and run. It goes through the shell's own message service, so that closing a library does not take it away, and it disappears when the version is withdrawn.
- `IsNews` rules, added to `ToastService`: it shows only while nothing else does, any other message takes its place at once, it comes back after it, it never hides by itself, and an import report does not replace it. `KeepsMessage`: pressing the button leaves the message there (both buttons).
- Settings → **Updates** is the last section, after Grid and previews, laid out as in spec §7.2 with today's section and note styles. The switches act at once and are not part of Save; a switch that could not be saved goes back, and the state line says why.
- The start page has one quiet line under the buttons: the version, then **Check for updates**, and the same states. With a version ready the button is **Restart now**.
- `StateText` is announced politely. Times are in the user's own format ("today at 14:05", "yesterday at …", else the date).
- An app not installed: the switches and the button are off, and the line says why.

**Strings:**

| Key | Text |
|---|---|
| `SettingsSectionUpdates` | Updates |
| `UpdateVersion` | Curio {0} |
| `UpdateAutomatic` / `…Hint` | Get updates automatically / Looks once a day on GitHub. A new version is installed when you close Curio. |
| `UpdateTests` / `…Hint` | Get test versions too / They come first and are less tested. |
| `UpdateCheckNow`, `UpdateCheckStart` | Check now, Check for updates |
| `UpdateRestart`, `UpdateNews` | Restart now, What's new |
| `UpdateReady` | Curio {0} is ready. |
| `UpdateChecking`, `UpdateDownloading` | Checking…, Downloading Curio {0}, {1} % |
| `UpdateNone`, `UpdateNever` | Up to date. Last checked {0}., Not checked yet. |
| `UpdateNotInstalled` | This copy was not installed, so it does not update itself. |
| `UpdateFailedOffline` | GitHub could not be reached. Check the internet connection. |
| `UpdateFailedLimit` | GitHub answers only so many questions an hour. Try again later. |
| `UpdateFailedServer` | GitHub had a problem. Try again later. |
| `UpdateFailedUnreadable` | GitHub sent an answer Curio could not read. |
| `UpdateFailedNotSigned` | The new version is not signed by Curio's maker, so it was not installed. |
| `UpdateFailedDamaged` | The download was damaged. Try again. |
| `UpdateFailedDiskFull`, `UpdateFailedDisk` | There is not enough space for the new version., The new version could not be saved. |
| `UpdateFailedInstall` | Curio {0} could not be installed. You still have {1}. |

- [ ] **Step 1: Write the failing tests**

```csharp
[AvaloniaFact] public Task The_message_comes_once_per_version_and_run()          // not again after ✕, nor after the next look
[AvaloniaFact] public Task The_message_waits_behind_an_undo_and_an_error_and_comes_back()
[AvaloniaFact] public Task An_import_report_does_not_replace_the_message()
[AvaloniaFact] public Task Closing_the_library_keeps_the_message()
[AvaloniaFact] public Task A_withdrawn_version_takes_its_message_away()
[AvaloniaFact] public Task What_is_new_opens_the_release_page_and_keeps_the_message()   // https://github.com/RAZUMNO/Curio/releases/tag/v0.2.0
[AvaloniaTheory] public void Each_state_has_its_text(UpdateState state, string text)    // every phase and every problem
[AvaloniaFact] public Task The_switches_act_at_once_and_are_not_unsaved_changes()
[AvaloniaFact] public Task A_switch_that_cannot_be_saved_goes_back()
[AvaloniaFact] public Task A_library_that_needs_a_newer_Curio_can_be_updated_from_the_start_page()
[AvaloniaFact] public void Update_snapshots()   // mu-message, mu-settings-{idle,ready,failed,not-installed}, mu-start-{idle,too-new,ready}; dark and light; narrow window
```

- [ ] **Step 2: Run** → FAIL. **Step 3: Implement. Step 4: Run**, then look at every `mu-*.png`: nothing cut off, one line on the start page also at the smallest window.
- [ ] **Step 5: Commit** `feat(mu-7): updates in the message line, Settings and the start page`. Pictures to RAZUMNO; go on.

---

### Task 8: The library is backed up before a new version touches it (risky: file deletion)

**Files:**
- Modify: `src/Curio.Data/Library/{BackupService,LibrarySession,SettingsRepository}.cs`, `src/Curio.App/Services/{LibraryHost,HostModels,PlatformFactory}.cs`, `src/Curio.App/ViewModels/{RestoreBackupViewModel,HostNoticeText}.cs`, `Resources/Strings.resx`
- Test: `tests/Curio.Data.Tests/VersionBackupTests.cs`, `tests/Curio.Data.Tests/BackupServiceTests.cs`, `tests/Curio.App.Tests/{LibraryHostTests,RestoreBackupDialogTests}.cs`

**Interfaces:** Consumes `AppVersion.Text`. Produces the Data block, `VersionBackupFailedNotice(string Detail)`.

**Design:**
- Name: `library-before-<X.Y.Z>-<yyyyMMdd-HHmmss>[-N].db`, with its own strict pattern; the version must pass `ReleaseVersion.Parse`. The pattern of the daily backups does not change, so `Rotate` and `IsDailyDue` never see these files.
- `RotateBefore`: keeps the two newest by the time in the name, never deletes `made`, touches nothing else. Files stamped in the future follow the rule of `Rotate`.
- `NewestFirst` (used to repair a damaged library) and `List` include them. `List` also looks in the default folder when another one is set, because the backup falls back to it.
- In `OpenCoreAsync`, with `appVersion` given: read `last_version` before migrating (the table may not exist yet). If it differs:
  - a migration is due: its backup takes the new name, and there is no second one. If it fails, opening fails as today;
  - none is due: after `ForgetRestoreMarkAsync`, `onMigrating` is called and one backup is made, with the fallback to the default folder. If that fails too, the library opens and `VersionBackupError` says why.
  - Then `last_version` is written, also after a failed backup, and `RotateBefore` runs.
- A new library gets the row and no backup. `appVersion` null (tests, tools): nothing of this happens.
- Restore list: "Before Curio 0.2.0, 27.12.2026 14:05" (`RestoreBeforeVersion` "Before Curio {0}, {1}"). Notice (`BannerVersionBackupFailed`): "No backup could be made before this version opened the library: {0}"; it can be dismissed.

- [ ] **Step 1: Write the failing tests**

```csharp
[Fact] public Task The_first_open_by_another_version_makes_one_backup()       // newer, and older too
[Fact] public Task The_same_version_makes_none()
[Fact] public Task A_library_that_never_saw_a_version_is_backed_up()          // every library of today
[Fact] public Task A_new_library_is_not_backed_up()
[Fact] public Task A_format_change_makes_one_backup_and_not_two()          // through the MigrateStep seam
[Fact] public Task The_backup_is_what_the_old_version_left()                  // last_version in it is the old one; no restore mark
[Fact] public Task Without_the_backup_folder_it_goes_to_the_default_one_and_is_listed()
[Fact] public Task A_backup_that_fails_does_not_lock_the_library()            // full disk; told; next open makes none
[Fact] public Task A_backup_that_fails_before_a_format_change_does()
[Fact] public void Two_are_kept_and_the_daily_rotation_leaves_them_alone()
[Theory] public void Names_that_are_not_ours_are_never_deleted(string name)   // library-before-1.2-…, library-before-1.2.3-20261399-…, library-before-1.2.3-….db.bak
[Fact] public Task A_damaged_library_can_be_repaired_from_it()
[AvaloniaFact] public void The_restore_list_says_which_version()
```

- [ ] **Step 2: Run** → FAIL. **Step 3: Implement. Step 4: Run** the whole Data project and the App's `LibraryHost`, `Restore` and `Damaged` tests → PASS.
- [ ] **Step 5: Commit** `feat(mu-8): back up a library before a new version opens it`. Opus Low review.

---

### Task 9: Going back, and no library inside the program folder (risky: file deletion)

**Files:**
- Modify: `src/Curio.Data/Library/LibraryRestore.cs`, `src/Curio.App/Services/{LibraryHost,HostModels,PlatformFactory}.cs`, `src/Curio.App/ViewModels/{ShellViewModel,StartPageViewModel,SettingsViewModel}.cs`, `Resources/Strings.resx`
- Test: `tests/Curio.Data.Tests/LibraryRestoreTests.cs`, `tests/Curio.App.Tests/{GoingBackTests,ProgramFolderTests}.cs`

**Interfaces:** Consumes Tasks 7 and 8. Produces `LibraryRestore.List`, `OpenFailure.InProgramFolder`.

**Design:**
- Too new: the start page shows its sentence, the update line and the link "Restore a backup…", which opens the same window as in Settings, filled by `LibraryRestore.List`, and restores with `RestoreBackupAsync`. The library that was too new stays beside it as `library-replaced-…`. The first line selected is the newest "Before Curio …", because that is the one that will open.
- In the program folder (`LibraryPaths.IsSameOrInside(path, ProgramFolder)`, after `Normalize`) nothing may be: a library, new or opened; the target of a move of the files folder; a folder picked with "Locate folder"; the backup folder. Checked where the path is chosen, before anything is written. A folder that *contains* the program folder is fine.

**Strings:** `StartErrorInProgramFolder` "This folder is inside Curio's own program folder, which is deleted when Curio is uninstalled. Choose another folder." · `SettingsFolderInProgram` "This folder is deleted when Curio is uninstalled. Choose another one." · the link reuses `BannerRestoreBackup`.

- [ ] **Step 1: Write the failing tests**

```csharp
[Fact] public Task A_library_that_is_too_new_can_be_replaced_by_a_backup()        // user_version + 1, a different backup folder set in it
[Fact] public Task The_backups_of_a_closed_library_are_listed()                   // configured folder and default folder
[Fact] public Task A_backup_that_is_too_new_as_well_is_refused_and_changes_nothing()
[AvaloniaFact] public Task Going_back_from_the_start_page()                       // too new → link → choose → library open, message, old database beside it
[AvaloniaTheory] public Task Nothing_goes_into_the_program_folder(string what)    // create, open, move files, locate files, backup folder; also "…\CURIOAPP\x" and "…\CurioApp"
[AvaloniaFact] public Task A_neighbour_with_a_similar_name_is_allowed()           // …\CurioApp2, …\Curio
[AvaloniaFact] public Task A_copy_that_was_not_installed_has_no_such_folder()
```

- [ ] **Step 2: Run** → FAIL. **Step 3: Implement. Step 4: Run** → PASS.
- [ ] **Step 5: Commit** `feat(mu-9): going back to an older version, and folders that are safe from uninstall`. Opus Low review.

**Checkpoint B:** whole suite, push, Opus Low batch review of Tasks 7–9.

---

### Task 10: Full licence texts with the program (easy; backlog `ts-ahp.46`)

**Files:**
- Create: `licenses/` (one text per licence, taken unchanged from each project's own release)
- Modify: `THIRD-PARTY.md`, `src/Curio.App/Curio.App.csproj`, `scripts/check-publish-notices.sh`, `docs/backlog.md`
- Test: `tests/Curio.App.Tests/LicenceTests.cs`

**Acceptance Criteria:**
- Every row of `THIRD-PARTY.md` names a text that is in the published folder: MIT with each project's own copyright line, Apache-2.0 (with NOTICE files where a project has one), OFL 1.1, LGPL for libvips and FFmpeg, and Velopack. The source of each text is written in `THIRD-PARTY.md`.
- `check-publish-notices.sh` fails when one is missing or empty.
- `ts-ahp.46` is deleted from the backlog; `ts-ahp.36` too, if its "Done when" is met today (the csproj target seems to do it): check, do not assume.

- [ ] **Step 1: Failing test** `[Fact] public void Every_licence_named_has_its_text()`. **Step 2: Run** → FAIL. **Step 3: Implement. Step 4: Run** the test, the Linux publish and `bash scripts/check-publish-notices.sh` on it.
- [ ] **Step 5: Commit** `feat(mu-10): full licence texts with the program (ts-ahp.46)`.

---

### Task 11: Making a release (risky: security)

**Files:**
- Create: `scripts/release.ps1`, `.github/workflows/{release.yml,ffmpeg.yml}`, `.config/dotnet-tools.json`, `docs/releases/0.1.0.md`, `docs/releasing.md`
- Modify: `.github/workflows/ci.yml` (its FFmpeg job becomes a call of `ffmpeg.yml`), `.gitignore` (`artifacts/release/`, `*.pem`)
- Test: `tests/Curio.App.Tests/ReleaseScriptTests.cs`

**Interfaces:** Consumes `Curio.Release sign`, `--self-test-update-list`. Produces `scripts/release.ps1 -Version 0.1.0 [-Phase All|Build|Sign|Publish] [-KeyFile <pem>] [-From <folder>]`.

**Design:**
- **Build** refuses: a version that is not `Directory.Build.props`' own or not above the newest `v*` tag of `origin`; uncommitted changes; no `docs/releases/<version>.md`; FFmpeg files whose hashes are not those of their manifest, or a manifest not made from today's `scripts/ffmpeg`. Then: publish, size, notices, all self-tests with `ci.yml`'s expected lines (moved to `scripts/self-tests.ps1`, which both use), and `dotnet vpk '[win]' pack -r win-x64 --packId CurioApp --packTitle Curio --packVersion <v> --mainExe Curio.exe --packAuthors RAZUMNO --icon src/Curio.App/Assets/curio.ico --shortcuts StartMenuRoot --delta None --noPortable` into an **empty** `artifacts/release/<v>`, so that the list holds one package.
- **Sign** refuses when `ReleaseKeys.All` is empty (Build does not: part 1 of the checklist runs before there are keys). It signs `releases.win.json` and lets the published `Curio.exe --self-test-update-list` check it with the keys built into it. Not `list=ok version=<v>`: stop.
- **Publish**: exactly the four files of spec §5.1, as a draft pre-release on today's commit with the text of `docs/releases/<v>.md`, then `draft=false`. Without `gh` or rights it stops before that and says where the files are and which page to open.
- `-From` packs a folder that is there already (a trial on Linux) and never uploads.
- `release.yml`: started by hand on `main` only; `environment: release`; `contents: write` for the last job alone; the secret is given to the Sign step only; actions pinned by commit. No `pull_request` trigger.
- The key is never an argument, never printed, and the script never writes it to a file.

- [ ] **Step 1: Write the failing tests** (they read the files and run the script's checks with `pwsh` where it is installed; `dotnet tool install --global PowerShell` in the container)

```csharp
[Fact] public void The_vpk_tool_and_the_Velopack_package_have_one_version()
[Fact] public void The_release_workflow_starts_by_hand_and_gives_the_key_to_one_step()
[Fact] public void Every_action_of_the_release_workflow_is_pinned_by_commit()
[Fact] public void CI_and_the_release_run_the_same_self_tests()
[Theory] public void The_script_refuses(string what)      // dirty copy, version not newer, other than the props, no notes, no FFmpeg, changed FFmpeg, signing without built-in keys
[Fact] public void A_trial_makes_the_four_files_and_uploads_nothing()   // -From a small folder, a key made by the test; the list has one Full asset
```

- [ ] **Step 2: Run** → FAIL. **Step 3: Implement. Step 4: Run** the tests, and once by hand `-From` the Linux trial folder; look at the four files and at what `releases.win.json` holds.
- [ ] **Step 5: Commit** `feat(mu-11): one script makes a release`. Opus Low review.

---

### Task 12: Checklist, going back, README, specs, measurements (easy)

**Files:**
- Create: `docs/windows-smoke/MU.md`, `docs/going-back.md`
- Modify: `README.md`, `.internal/specs/2026-12-09-curio-architecture-design.md` (§3, §4, §9, §10, amendments), `CLAUDE.md` (code layout: `tools/`, `Curio.Online.Tests`; releasing), `docs/benchmarks/mu-updates.md`, `docs/backlog.md`

**Acceptance Criteria:**
- `MU.md`, in plain steps with what should happen, as `MDa.md`:
  - **Part 1, before the repository is public:** `release.ps1 -Phase Build` on the PC; `Curio-Setup.exe` over nothing (and what Windows warns); "Curio" in the window, the taskbar, Task Manager, the Start menu, the list of apps, the setup file and the properties of the file; the settings and the last library are there and it opens; "Before Curio 0.1.0" in the restore list; the Updates section; a library folder inside `CurioApp` is refused; uninstall, and the settings and the library are still there; the size of `CurioApp`.
  - **Part 2, with 0.1.0 and the test version 0.1.1:** the rest of spec §12's list, and that no warning of Windows shows for an update.
- `going-back.md`: the four steps of spec §7.5, tried in Task 9.
- README: how to install, what Windows' warning means, how updates work and how to switch them off, what GitHub sees; "Where it stands" gets its line.
- Follow-ups of spec §15 are in `docs/backlog.md`.

- [ ] **Step 1: Write. Step 2:** whole suite, performance tests, Linux publish with size and notices. **Step 3: Commit** `docs(mu-12): checklist, going back, README [skip ci]`.

**Checkpoint C**, then the **final review** (Opus High, at most two rounds), then the pull request. Its text says what only Windows can show. RAZUMNO runs part 1 and merges.

---

### Task 13: The cleaned copy for the public repository (risky: nothing private may slip through)

Only after the merge, and after the coordinator has confirmed that no thread has work that is not merged. Nothing here changes `RAZUMNO/Curio`, except ordinary commits in a pull request.

- [ ] **Step 1 (RAZUMNO, PC):** `dotnet run --project tools/Curio.Release -- keygen` twice: `everyday.pem` and `spare.pem`. Both go into a password manager; the spare is never uploaded. RAZUMNO sends the two **public** lines, and Claude puts them into `ReleaseKeys.cs` with a test that two different keys are there. **No Claude session sees a private key.**
- [ ] **Step 2:** Copy what leaves the public history (spec §5.2 step 2) to `/mnt/project-files/design-directions/private-originals/`. In a pull request: delete those files, take the claude.ai session links out of the one plan that has them; mend `docs/design/boards/settings-appearance.html`, `docs/design/preview.js` and the links in the new-look design; check the origin of each sample picture in `docs/design/boards/assets/` and write it down (one without a public source goes too); add `LICENSE` with the licence RAZUMNO chose. The keys of step 1 go into the same pull request.
- [ ] **Step 3:** In a fresh clone outside the repository: `git filter-repo` with the list of paths (`--invert-paths`) and a mailmap that puts the GitHub no-reply address in place of the private one. The mailmap stays in the container's temp folder: the address is never written into a commit, a file of the project, or a message.
- [ ] **Step 4:** Check the result, all commits and all blobs, with a script whose output names no private value:

| Check | Expected |
|---|---|
| private address in authors, committers, messages, blobs | 0 |
| keys, tokens, private hosts, personal paths (the search of 2026-12-27, repeated; also `docs/archive/beads-issues.jsonl`) | 0 |
| the removed pictures by content: blob ids, and a pixel hash of every picture in the history | 0 |
| links to claude.ai sessions in files, all commits | 0; those in commit messages open for nobody else and stay (C) |
| tree of the last commit, compared with `main` | the same |
| number of commits | the same, less those that became empty |

- [ ] **Step 5:** In the copy: `dotnet build`, the whole suite, the Linux publish.
- [ ] **Step 6:** `git bundle create` of `main` alone, put into `/mnt/project-files/going-public/`, with its SHA-256. Opus Low review of the check script and its output. Tell RAZUMNO what was checked.

---

### Task 14: Going public, then 0.1.0 and 0.1.1 (RAZUMNO's steps, with help)

Each step is given to RAZUMNO one at a time, with the exact clicks or commands, when the one before is done. **No Claude session renames, makes public, or handles a private key.**

- [ ] **Step 1 (coordinator):** every thread stops pushing. Old containers must not push any more: their address would lead to the public repository.
- [ ] **Step 2 (RAZUMNO, GitHub):** rename the repository to `Curio-archive`; make a new **private** `Curio`, empty; push the bundle from the PC; let the Claude GitHub App reach it and point the project's settings to it; clone it anew on the PC, and move `artifacts/ffmpeg` over.
- [ ] **Step 3 (Claude, a new thread with a fresh copy):** the checks of Task 13 on what GitHub now has: branches, tags, history. Report.
- [ ] **Step 4 (RAZUMNO):** make it public. Then in its settings: the environment `release` (RAZUMNO must approve; `main` only), the secret `CURIO_UPDATE_KEY` in it, and approval for workflow runs of outside contributors.
- [ ] **Step 5:** release 0.1.0 as a test version, by the workflow or by the script on the PC. RAZUMNO installs it from GitHub.
- [ ] **Step 6:** set 0.1.1 with one small visible change and release it as a test version. RAZUMNO runs part 2 of `MU.md`. What fails is fixed in 0.1.2.
- [ ] **Step 7 (RAZUMNO):** remove the "pre-release" mark of the version that passed. Memory and the coordinator are told: MD-b can begin.

## Self-review (done 2026-12-27)

| Spec | Task |
|---|---|
| §5.1 files, draft, tags, test versions, address | 3, 11 |
| §5.2 going public | 13, 14 |
| §5.3 room for Linux | 3 (own files only), 4 (`IAppUpdater`, `CurioProcesses`) |
| §6 installing, id, refused folders, version | 1, 9, 11, 12 |
| §6.1 the name | 1 |
| §7.1 looking and downloading | 3, 4, 5 |
| §7.2 message, Settings, start page | 7 |
| §7.3 installing | 4, 5, 6 |
| §7.4 backup | 8 |
| §7.6 the database starts clean | 1b |
| §7.5 going back | 9, 12 |
| §8 making a release | 11 |
| §9 security | 2, 3, 4, 10, 11 |
| §10 limits | 4, 12 |
| §12 testing | each task; `MU.md` in 12 |
| §14, §15 specs and follow-ups | 4 (ADR), 12 |
