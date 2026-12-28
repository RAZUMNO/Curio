# Installer and updates (design spec)

- **Date:** 2026-12-27 · **Status:** approved by the user 2026-12-27 (PR 23)
- **Plan:** `.internal/plans/2026-12-27-mu-installer-and-updates.md`; it lists the few places where it decides more than this text
- **Milestone:** **MU**, after the new Curio look (MD-a, merged) and **before the three game themes** (MD-b) and the viewer
  (M3) (U, 2026-12-27; this replaces the earlier choice "after the game themes"). Frame: the architecture spec
  (`.internal/specs/2026-12-09-curio-architecture-design.md`), §3, §7, §10 and §12. §14 lists what changes there.
- **Marks:** **(U)** decided by the user. **(C)** Claude's call; the user can overrule it in review. **(C, built)** is
  Claude's change to this text to say what was built.
- **Tracking:** no beads (U, 2026-12-27). Steps live in the build plan; what outlasts it goes to `docs/backlog.md`.

## 1. Why

Today every new version is a folder the user builds or downloads, unpacks and starts by hand. The user asked for
auto-update sooner than M10 (U, 2026-12-27). I think the reason is that each later milestone should simply arrive, so
that testing it takes one click.

## 2. Goals, non-goals, anti-goals

**Goals**

1. Curio is installed once, with one file. From then on it finds, downloads and installs new versions itself.
2. An update never interrupts work and never loses any: not a library, not a setting, not a running import.
3. An update that was changed on its way, or was not made by the user's own release, is refused.
4. Making a release is one action, and does not depend on GitHub Actions being available.
5. A bad version can be undone: the old version can be installed again and the library restored.

**Non-goals:** a bought code signing certificate (§9); a portable zip (stays in M10, with the question where its settings
live); downloading only the changed parts of a version (§4); other channels than "released" and "test"; Linux builds;
statistics about who updates.

**Anti-goals**

- Curio restarts, or asks to, while the user is working, or asks again and again.
- Uninstalling or updating deletes anything of the user's.
- An update stops a second Curio window that is in the middle of an import.
- Curio tells anyone more than that some copy of version X asked for the list of versions.

## 3. What was found

| Finding | What it means here |
|---|---|
| The repository is private and has no releases | the app cannot download from it without signing in; it becomes public: §5 |
| All 627 commits, searched on 2026-12-27 for keys, tokens and private addresses in files: none. But the Blue Archive city picture is in the history since 2026-12-23, and the user's own e-mail address is on 16 merge commits | what must happen before going public: §5.2 |
| GitHub starts no Actions runs (billing; until the new year) | a release must also be possible from the user's PC: §8 |
| Settings are in `%LOCALAPPDATA%\Curio\settings.json`, and the update tool installs into `%LOCALAPPDATA%\<id>` and **deletes that whole folder on uninstall** | the id must not be `Curio`: §6 |
| A library is backed up before its database format changes, but not when a version changes without that | §7.4 |
| A library made by a newer Curio is refused with "Update Curio to open it", on the start page, where no Settings can be opened | the start page must offer the update too: §7.2 |
| The program file is `Curio.App.exe`, named after the code project, and Windows takes the name it shows in Task Manager and in the file's properties from there too | the program becomes `Curio.exe`, before shortcuts and updates depend on the name: §6.1 |
| Velopack 1.2.161 in a NativeAOT build: no warnings with warnings as errors, and it runs (Linux trial, 2026-12-27) | it passes the ST-1 gate; the Windows build is still unproven |
| `vpk` packs a Windows build, also on Linux; its `Update.exe` is 4.0 MB | size: §10 |
| Velopack checks a download against the SHA-256 in the list of versions, but the list itself is not signed | our own signature: §9 |
| Velopack installs a downloaded update at the next start by default, and stops every process that runs from the app folder | switched off, and a check for other windows: §7.3 |

## 4. Approaches

| | How it works | For | Against |
|---|---|---|---|
| **A (chosen, C): Velopack** | an MIT library in the app plus the `vpk` tool that makes `Setup.exe` and the packages | built for this; installs without administrator rights; works with NativeAOT; replaces the app folder and starts the app again, which is the hard part | a new dependency, a 4 MB helper program |
| B: our own updater | the app downloads a zip, a small second program swaps the folders | nothing new to trust | we would write and test locked files, half-finished swaps, shortcuts and uninstalling ourselves |
| C: MSIX with Windows' App Installer | Windows installs and updates | clean uninstall | the package must be signed with a trusted certificate, which costs money every year; Windows decides when to update |

Whole versions are downloaded, not differences (C). A release comes about once per milestone, and differences would add steps to every release. They can be added later.

## 5. Where versions are published

### 5.1 Releases of the public repository

The code becomes public (U, 2026-12-27), and versions are ordinary **releases of that repository**. The app reads them
without signing in, and GitHub charges no build minutes for public repositories.

Each release has the tag `v<version>` and these files:

| File | For |
|---|---|
| `Curio-Setup.exe` | the first install, by hand; `vpk` makes it as `CurioApp-win-Setup.exe`, the script renames it |
| `CurioApp-<version>-full.nupkg` | what an installed Curio downloads |
| `releases.win.json` | the list: version, size and SHA-256 of the package |
| `releases.win.json.sig` | our signature of that list |

- A release is uploaded as a **draft** and published only when all four files are there, so no copy sees half of one.
- The app looks only at tags that begin with `v`.
- A release marked **pre-release** on GitHub is a **test version**: only copies that ask for test versions get it (§7.1). When
  a finished version passes the Windows checklist, the user removes the mark, and the same files become the released
  version. A version on the way to one, as 0.x before 1.0, keeps the mark.
- The repository's address is one constant in the app. It must be final before 0.1.0, because installed copies look there.

### 5.2 Going public

**How (U, 2026-12-27):** a **new** public repository `RAZUMNO/Curio` gets the history without the city picture and with the user's
GitHub no-reply address instead of the private one; today's repository is renamed `Curio-archive` and stays private. Cleaning
today's repository and opening it would not be enough: GitHub keeps old commits reachable through old pull requests (the
picture is in 21 and 22), and only its support can remove those.

Order, all before the first release:

1. **The city picture is left out, not replaced.** The app does not contain it: MD-a uses no picture of the game themes. Only
   the drawings do, and they are not needed before MD-b. So nothing new has to be drawn before the first release. The
   drawings stay in the private archive and in the project's files, and MD-b makes a picture that may be public (C).
2. A cleaned copy of the history is made and checked. Out of every commit go, all under `docs/design/`:
   - the picture, `boards/assets/art-day.webp` and `art-night.webp`, and the clouds cut out of it, `cloud-l.webp`,
     `cloud-m.webp` and `cloud-r.webp`;
   - what shows it: `boards/assets/previews/blue-archive-*.webp`, `pictures/blue-archive-*.webp` and
     `pictures/settings-appearance.webp`;
   - the boards that use it: `boards/blue-archive-day.html` and `blue-archive-night.html`.

   The private address goes from every commit too. What pointed to these files is mended (`boards/settings-appearance.html`,
   `preview.js`, the links in the new-look design). Then the search for keys is repeated, a search by file content confirms
   that none of the pictures is left under another name, and the checks pass on the copy.
3. The fonts and pictures in the app are listed with their licences in `THIRD-PARTY.md`. The sample
   pictures of the drawings in `docs/design/boards/assets/` were chosen as public museum works, but nobody has checked each
   one yet; that happens here.
4. A `LICENSE` file, chosen by the user. Without one, others may look but not reuse anything (C, until the user chooses).
   An open-source licence would also let Curio ask for free code signing (§9).
   **Chosen (U, 2026-12-27):** the GNU GPL version 3 (`GPL-3.0-only`), copyright "RAZUMNO".
5. **Everything is merged and nothing works on the old repository any more:** no open branch or pull request that is still
   wanted, no thread that still pushes. GitHub sends the old address to the renamed repository only until a new one takes
   the name. After that, an old copy that still points to `RAZUMNO/Curio` would push the private history into the public
   repository.
6. The user renames today's repository to `Curio-archive`, makes a new **private** repository `Curio`, and points the
   project's settings to it. The cleaned history is pushed there from a fresh copy. The copy on the user's PC is made anew.
7. With the new repository still private, its branches and history are checked once more: nothing but the cleaned history.
   Then the user makes it public. **No Claude session does this step**, because it cannot be taken back.
8. The README says how to install.

From then on everything is built in public. The game themes carry the games' names, but no picture, logo or font file of the
games may be committed or shipped.

### 5.3 Room for Linux later

The user is thinking about supporting Linux too (2026-12-27). It is an idea, not part of this milestone, but installed copies
keep the rules of 0.1.0, so these are chosen now to allow it:

- The lists are separate per system: Velopack calls them `releases.win.json` and `releases.linux.json`, each with its own
  signature file. Both can hang on the same release.
- The app takes the newest release that has all files **for its own system**, and ignores files and releases it does not
  know. So a version can come out for one system alone.
- The signature and the keys are the same for every system, and use only what .NET has on Linux as well.
- What only Windows can do (a second window from the same folder, waiting for the update program) stands behind an interface.

## 6. Installing

- `Curio-Setup.exe` installs without questions or administrator rights, adds "Curio" to the Start menu (no desktop
  icon, C) and to Windows' list of apps, and starts Curio.
- The update tool also needs an internal id, which names the program folder and the download package: **`CurioApp`** (C).
  It cannot be `Curio`, because that folder holds the user's settings and an uninstall would delete them. It can never
  change after the first release, or installed copies stop finding updates.

```
%LOCALAPPDATA%\CurioApp\          the program; deleted by uninstall
    current\                      the app, replaced as a whole by an update
    packages\                     the downloaded version, its signed list, and curio.lock
    Update.exe
%LOCALAPPDATA%\Curio\             the user's settings; never touched
```

- Libraries are wherever the user made them; install, update and uninstall never touch them. Because uninstalling deletes
  the program folder, Curio **refuses a library, a files folder or a backup folder inside it**, with a sentence that says
  why.
- An installed Curio finds the settings and the last library of the copies used until now. The old unpacked folder can be
  deleted by hand.
- Curio gets a real version number, one place in `Directory.Build.props`. The first release is **0.1.0** (C).

### 6.1 The program is called Curio (U, 2026-12-27)

The program file becomes **`Curio.exe`**, and a person sees "Curio" everywhere: window, taskbar, Task Manager, Start menu,
Windows' list of apps, setup file and file properties. `CurioApp` is left only in the program folder's name and in the
name of the package that Curio downloads itself.

- `Curio.App.csproj` gets `AssemblyName` `Curio` and the title and product name "Curio". The code project, its folder and its
  namespaces stay `Curio.App`; renaming those was not asked for.
- Avalonia finds its styles and fonts by the assembly's name, so every `avares://Curio.App/` becomes `avares://Curio/`
  (18 files today). A test fails if the old form comes back.
- Also changed: `app.manifest`, the self-test steps in `ci.yml`, `THIRD-PARTY.md` and the Windows checklists.
- This is the **first step** of the milestone, before anything is packed. The library and the settings do not depend on the
  file's name.

## 7. Updating

### 7.1 Looking and downloading

- With **Get updates automatically** on (default, C), Curio looks 30 seconds after the first page is shown and then every
  24 hours while it runs, but not within 12 hours of the last automatic look. The time is kept in the app settings.
- It asks GitHub for the last thirty releases (C, built), takes the newest published one (test versions only if wanted) that has all
  files for Windows, checks the signature of the list (§9), and compares the version with its own. An older or equal
  version is never installed.
- A newer version is downloaded in the background. Nothing is shown while that happens, except in Settings.
- If looking or downloading fails by itself (no network, GitHub's limit of 60 questions an hour, disk full), Curio says
  nothing and tries at the next time. After **Check now** the reason is shown.
- **A test version leads to its own finished version** (U, 2026-12-28). The box **Get test versions too** is the user's choice,
  and only a click stores it. As long as nobody chose, the running version decides, by its mark on GitHub. **A tick on a test
  version** is the same as never touching the box (U, 2026-12-28): who unticks it by mistake and ticks it again gets the
  finished version and stops there. A tick made before GitHub said what the running version is, as right after an update,
  is decided by that answer, while this Curio runs (C, 0.1.5).

  | The box | Running | Offered |
  |---|---|---|
  | ticked on a finished version | any | the newest version, test or finished |
  | unticked by hand | any | the newest finished version |
  | never touched, or ticked on a test version | a finished version | the newest finished version |
  | never touched, or ticked on a test version | a test version | a finished version that is newer; while there is none, the newest test version |

  So 0.9 (test) goes to 0.9.1 (test), then to 1.0, and not on to 1.1 (test). While somebody gets test versions this way the
  box shows ticked, with "You use a test version, so you get newer ones until the finished version is out." The mark is
  stored with the version it was seen for; after an update the first start looks for it (C). The number of a version says
  nothing here. **A mark that is removed ends the test versions there** for all who did not tick the box on a finished version.
  Before the mark of the running version was ever seen, a tick counts as one on a finished version (C).
- **A version can be withdrawn.** When a look succeeds and the downloaded version is no longer offered, because its release
  was removed or test versions were switched off, the download is deleted and its message goes away. Without a network a
  downloaded version stays good.
- With test versions switched off while automatic updates are off, nothing is downloaded. A ready released version that
  is older than the one now offered stays; a ready test version is deleted (after a restart of Curio, any ready one that
  is not the one now offered counts as such). If a released version newer than the running one is offered and none is
  ready, the state says "Curio 0.2.0 is out. Check for updates to get it." and not "Up to date" (C, built).
- Every window of Curio works in the one `packages` folder, so whoever reads or changes it holds `curio.lock` there; a
  window that cannot get it says that an update is already running (C, built: the problem `InUse`).
- The signed list is kept beside the download. Signature and file are checked once more right before installing, because
  Velopack does not check a file that is already there.
- A copy that was not installed (a build started from a folder) never looks. Settings says so.

### 7.2 What the user sees

**A message beside the page title**, once per version and run, when the download is complete and checked:

```
┃ Curio 0.2.0 is ready.                      [Restart now]  [What's new]  ✕
```

It waits its turn behind an undo or an error, does not hide by itself, and does not come back after ✕ until Curio is
started again. When its version is withdrawn it goes, and it comes back with it. **What's new** opens the release's page in the browser.

**Settings → Updates**, a new last section (after Grid and previews):

```
Curio 0.1.0

[x] Get updates automatically
    Looks once a day on GitHub. A new version is installed when you close Curio.
[ ] Get test versions too
    They come first and are less tested.

Up to date. Last checked today at 14:05.                      [Check now]
```

The last line is the state: "Checking…", "Downloading Curio 0.2.0, 45 %", "Curio 0.2.0 is ready", "Up to date", the
reason it failed, or "This copy was not installed, so it does not update itself." **Check now** stays beside it, and
**Restart now** comes beside that while a version is ready (C, built).
The two switches act at once, like the theme; they are not part of Save.

**The start page** shows the version and **Check for updates** in one quiet line, with the same states. So a library that
needs a newer Curio is not a dead end. While a version is ready the line has **Restart now** in place of **Check for
updates** (C, built).

With updates switched off, **Check now** still looks, and downloads what it finds.

### 7.3 Installing the update

- **Restart now** closes the library the way closing the window does: unsaved settings are asked about, running work stops
  at a safe place and goes on after the restart. If the user cancels, nothing is installed. When the library is let go, the
  update program is started, Curio ends, the app folder is replaced and Curio starts again with the last library.
- **Closing Curio normally** with a version ready installs it the same way without starting Curio again.
- **When Windows shuts down** nothing is installed. The downloaded version stays, and the next run offers it again without
  a second download. Velopack's own "install at the next start" is off, so a start is never slowed by an update.
- **With a second Curio open** (another library) nothing is installed, because replacing the folder would stop it.
  **Restart now** then says "Close the other Curio window first."; after a normal close, the last window installs.
- The update program shows its small progress window, also after a normal close, so it is visible that Curio is still busy.
- **Curio started again while that runs:** it opens no library until the update program has ended. The update program may
  stop this waiting copy, which harms nothing, because it has nothing open yet. The user then starts Curio once more
  (seen on Windows 2026-12-28; backlog B-18).
- If the folder cannot be replaced, the old version stays. After **Restart now** it starts again by itself, otherwise at the
  user's next start, and Settings says that the update did not work.
- Turning **Get updates automatically** off with a version ready: it is not installed on closing, only with **Restart now**.

### 7.4 The library is backed up first

Curio backs up a library **the first time a new version opens it**, before the new version changes anything in it.
This covers every library, not only the one that was open during the update, and also a version installed by hand.

- The library remembers which version opened it last (one row in its settings table). A different version, newer or older,
  means: back up, then remember the new one.
- If the database format changes too, the backup that Curio already makes before that is the one; there are never two.
- It uses the existing backup folder with its fallback to the default folder. The opening page says that the library is
  being updated, as it does today.
- **These backups have their own name**, `library-before-<version>-<date>-<time>.db`, so the daily rotation (7 newest,
  4 weekly) never deletes them; the two newest are kept (C). "Restore a backup…" lists them as "Before Curio 0.2.0", so the
  right one for going back is easy to find.
- If this backup fails and the format does not change, the library opens anyway and a message says that there is no backup
  (C): a full backup drive must not lock the user out. If the format changes, opening fails as it does today.

### 7.5 Going back

`docs/going-back.md`, linked from the README, in four steps: turn off automatic updates, download the older
`Setup.exe` from the releases page, install it over the new one, and, if it says the library was made by a newer Curio,
use "Restore a backup…" with the backup from before the update. Restoring must work for a library that is too new to open;
the plan checks that and fixes it if it does not. There is no button for going back (C).

### 7.6 The library database starts clean (U, 2026-12-27)

Before the first public version, the seven steps the library database grew by become **one starting schema**. How a library
is updated later (one step per format change, with a backup first) stays.

- The start keeps the number 7 and makes exactly today's tables (C). So a library that today's Curio has opened **still opens,
  and nobody has to make a new one**.
- A library or backup from an earlier test version (1 to 6) is refused, unchanged, with a sentence that says why. The
  library's files stay where they are.
- Someone who wants an empty library anyway makes it with the installed 0.1.0, in another folder, and keeps the old one until
  the new one is complete. The old library may hold the only copies of its files, named by their hash. So first **Export…**
  them to an ordinary folder, with "Write a text file with tags" on, then add that folder to the new library. Curio does not
  read those text files back: tags, ratings, synonyms, smart folders and the list of deleted files do not come along.

## 8. Making a release

One script, `scripts/release.ps1`, does all of it, on the user's PC and in GitHub Actions alike:

1. refuses a version that is not newer than the last release, a working copy with changes, or a version without
   `docs/releases/<version>.md`: a few plain sentences on what is new, written with the milestone (C). They become the text
   that **What's new** opens;
2. takes the FFmpeg build from `artifacts/ffmpeg`, as every Windows build does today (in Actions the job of `ci.yml` makes
   it; on the PC it is the unpacked zip), and refuses one whose hashes are not those of the pinned build;
3. publishes the NativeAOT build and runs the checks CI runs on it (size, licence notices, self-tests);
4. packs it with `vpk`, whose version is pinned in the repository;
5. signs the list and checks the result with the public key that is built into that very app;
6. uploads the four files as a draft and then publishes it as a test version. On a PC without
   upload rights it stops before this and says where the files are, so they can be uploaded in the browser.

The PC needs what a local build needs today: the .NET SDK, the C++ build tools and Git (whose bash runs the check scripts).

`.github/workflows/release.yml` runs the script, started only by hand with a version number. It publishes with the token that
GitHub gives each run, so there is no access key to renew.

**What only the user can do, once** (the plan gives exact steps):

- going public (§5.2, steps 4, 6 and 7);
- run the key tool on their PC, keep the private keys somewhere safe, and add the first as the secret `CURIO_UPDATE_KEY` of a
  protected environment `release`, so that a run waits for the user's approval before it can read the key.

## 9. Security

- **Signature.** The list of versions is signed with ECDSA P-256 over SHA-256, using what .NET has built in. The app
  carries the public keys and accepts a list only if one of them fits. The list holds the package's SHA-256, so the
  package is covered too. A missing or wrong signature means: not installed, and said so after **Check now**.
- **Two keys.** The app accepts an everyday key and a spare. The spare's private half never goes online. If the everyday
  key is lost or leaks, the next version is signed with the spare and brings new keys. Every release after that is signed with the spare too, because a copy that missed one knows
  only the first keys; the release script refuses a signature that does not fit every released version (C, built). If both are lost, everyone has to
  install by hand once.
- **What this does not protect against:** whoever can approve a release run in the repository can sign a version. Runs for
  other people's pull requests get no secrets.
- **Limits:** HTTPS only, also after a redirect; the list at most 64 KB; the package exactly as long as the signed list
  says; the file is checked again after it is written.
- **Privacy:** the request carries `Curio/<version>` as its name and nothing else about the user. GitHub sees the
  computer's network address, as with any download.
- **Windows' own warnings.** Without a bought certificate, Windows shows "Windows protected your PC" for the first
  `Setup.exe` ("More info", "Run anyway"). Updates that Curio downloads itself should not show it; the checklist checks
  that. On a PC with **Smart App Control** on, Windows blocks unsigned apps with no exception for a single one. A
  certificate costs roughly $150 to $300 a year outside the USA and Canada. SignPath Foundation signs qualifying open-source
  projects for free, which depends on the licence (§5.2). Looked at again in M10 (C).
- **Licences.** Velopack goes into `THIRD-PARTY.md`. FFmpeg's notice sends people to the build scripts in the repository,
  which works once that is public.

## 10. Limits

| Limit | Value |
|---|---|
| App folder (`current`) | within the 130 MB that CI checks today; Velopack may add at most 3 MB (C) |
| Whole program folder with `Update.exe` and the kept package | measured and written down, no limit |
| Cold start | no slower than before by more than 20 ms: the updater's start-up call runs first in `Main` |
| Work on the UI thread | none for network, checking or backup |

## 11. Parts

| Part | Where | Does |
|---|---|---|
| `ReleaseSignature` | `Curio.Online/Updates` | checks a list against the accepted public keys; no other part decides trust |
| `ReleaseFeed` | `Curio.Online/Updates` | asks GitHub, picks the release, returns only a checked list, downloads the package |
| `IAppUpdater`, `VelopackUpdater` | `Curio.App/Services` | everything that touches Velopack's manager, behind an interface that tests replace |
| `UpdateService` | `Curio.App/Services` | when to look, the state, one download at a time, "is another Curio open", what closing does |
| `UpdatesViewModel` | `Curio.App/ViewModels` | the state as text and buttons, for Settings and the start page |
| Version backup | `Curio.Data/Library/LibrarySession.cs` | §7.4 |
| Key and signing tool | `tools/Curio.Release` | `keygen`, `sign`; never part of the app. The signature is checked by the app itself (§8, step 5) (C, built) |

Only `Curio.App` gets the package `Velopack`; the direction between projects stays as it is. `Program.Main`
calls Velopack first, before the self-tests and Avalonia, because the installer starts the app with its own arguments.

## 12. Testing

- **On Linux, without network:** the signature (right, wrong key, spare key, one changed byte, missing), choosing a release
  (draft, test version, missing files, older, equal), limits and redirects, cancelled and cut downloads, each state, each
  way of closing, two windows, a withdrawn version, a clock that jumps, unknown values in the settings file, the version backup with and without
  a format change and with a backup folder that is gone.
- **The published Windows app** gets a self-test that checks a signed sample list, as the other native paths have.
- **On the user's PC**, `docs/windows-smoke/MU.md`, with 0.1.0 and a test version 0.1.1: install over nothing; the name
  "Curio" in each place of §6.1; the old settings and library are there; update with **Restart now**; update by closing;
  during an import; with two windows; start Curio again while it updates; pull the network; uninstall and see that settings
  and library are still there; go back to 0.1.0.

## 13. Order and size

After **MD-a** and before **MD-b** (U, 2026-12-27). The Updates section and the start page line are built in the Curio theme,
the only one there is, from the shared controls, so MD-b gives them its three looks together with the rest. The game themes
then reach the user as updates.

About one session: roughly ten steps, of which signing, downloading, installing and the version backup are "risky" in the
sense of the project instructions, plus going public.

## 14. Changes to the architecture spec

- §12: a row **MU** after MD; M10 keeps the portable zip and loses the installer. *(done with this spec)*
- §3, §4, §9 and §10 (packaging, `tools/`, the section in Settings, signed updates, the public repository) are written when MU is built, together
  with `ADR-0002` for Velopack.

## 15. Follow-ups that outlast this milestone

- MD-b: a public picture for Blue Archive's city, new drawings that show it (§5.2, step 1), and its looks for the Updates
  section and the start page line.
- M10: portable zip and where its settings live; code signing; downloading only the differences.
- M4: the update check uses its own small HTTP client; move it onto M4's shared one.
