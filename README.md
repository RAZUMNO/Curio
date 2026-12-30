# Curio

**A fast, local-first media library for Windows 11.** Curio collects your images and
videos into one place, remembers every file it has ever seen, and lets you tag, sort into
folders, search and export them. Finding duplicates and the original source of a file is planned.

It is built for big collections: designed and benchmarked against half a million
files, with a native UI and no Electron.

> **Status: early development.** You can import, browse, tag, search, organize, export
> and clean up a library. There is no full-size viewer yet. See
> [Where it stands](#where-it-stands).

![The library page in the dark look: folders with cover pictures on the left, the grid, and the selected file with its tags on the right](docs/pictures/library-dark.webp)

Settings has two more themes, Silver Palace and Arknights: Endfield, each inspired by the game of that name and not
connected with its makers:

![The library page in the Silver Palace theme: a gilded header with a raven and the file count, the grid on a night blue page, and the selected file in a silver frame](docs/pictures/silver-palace.webp)

![The library page in the Arknights: Endfield theme, dark: the places with their counts in a black header with a yellow Add files button, folders on the left, the grid, and the selected file with its tags on a yellow and grey panel](docs/pictures/endfield.webp)

<details>
<summary>More pictures: the light look and the Tags page</summary>

![The library page in the light look](docs/pictures/library-light.webp)

![The Tags page, with one tag chosen and its synonyms and parents below](docs/pictures/tags-dark.webp)

</details>

The pictures are from the automated screen tests; the artworks in them are public domain
(Cleveland Museum of Art).

---

## Installing

Download `Curio-Setup.exe` from the [releases page](https://github.com/RAZUMNO/Curio/releases) and start it. It asks no
questions and needs no administrator rights. It adds **Curio** to the Start menu and to Windows' list of apps.

**Windows warns about an unknown publisher** ("Windows protected your PC"), because Curio is not signed with a
certificate, which costs money every year. Click **More info**, then **Run anyway**. On a PC with **Smart App Control**
switched on, Windows blocks unsigned apps altogether.

The program is in `%LOCALAPPDATA%\CurioApp`, which uninstalling deletes. Your libraries are where you made them, and
Curio's settings are in `%LOCALAPPDATA%\Curio`; installing, updating and uninstalling leave both alone.

### Updates

Curio looks for a new version on GitHub once a day, downloads it, and installs it when you close Curio, or at once
with **Restart now**. A version is installed only if it carries Curio's own signature. Before a new version first
opens a library, it backs the library up.

- **Switch it off:** **Settings…** → **Updates**, untick **Get updates automatically**. **Check now** still looks when
  you ask, and downloads what it finds.
- **What GitHub sees:** your network address, as with any download, and the name `Curio/<version>`. Nothing about you
  or your files is sent.
- **An old version again:** [going back](docs/going-back.md).

---

## What Curio does

### A page made for looking

- Inbox, All files, Tags and Trash across the top, each with its count; **Add files** and the
  search box are always there.
- Folders and smart folders on the left, each with a picture from inside it and a count.
- The selected file on the right: a preview, its name, its tags as coloured chips, a rating and
  the facts about it.
- Messages appear beside the page's title, where you are looking.
- Light and dark, or the same as Windows. Curio draws its own title bar, and its dialogs show
  which button Enter will press.
- Narrow windows keep working: labels become icons and the right side opens over the grid.

### One library, every file once

Curio keeps your files in a content-addressed store, the way
[Hydrus Network](https://hydrusnetwork.github.io/hydrus/) does. Each file is named by
its SHA-256 hash, so the same file can never be stored twice, and the library can move
between drives without breaking anything.

- **Exact duplicates are caught on import.** Drop the same picture in twice, under a
  different name, and Curio keeps one copy and remembers both names.
- **Same picture, different file.** A PNG re-saved with different compression still
  has the same pixels. Curio hashes the decoded image too, so it spots these as well.
- **Near-duplicates are held for review.** Resized or re-encoded copies are found by
  perceptual hash and set aside for you to decide on, so an import never stops to ask.
- **It remembers what you deleted.** Delete a file and Curio can recognise it if it
  turns up again, instead of quietly importing it a second time.

### Safe with your files

- Imports **copy** your files; the originals stay where they were unless you choose to
  send them to the Recycle Bin after the import has finished.
- Every write follows a crash-safe order (copy, flush, commit, then rename), so a
  crash or power cut never leaves the library half-written. A background check repairs
  or reports anything out of place.
- Deleted files go to a trash folder you can restore from (for 30 days by default). To free the space sooner, delete
  them from the Trash for good, the selected ones or all of them.
- Executables and scripts are never stored with a runnable extension, and files that
  are too large to decode safely are refused a full decode.

### Tag your files

- Tags in groups (`artist:`, `character:`, `series:`, `meta`, and your own), with
  suggestions as you type. Japanese and other names work.
- Tag one file or thousands at once, rate files, and archive them out of the Inbox.
- A synonym or a parent tag applies to every file without changing its tags, and removing
  the rule undoes it.
- Rename, merge and delete tags on the Tags page. Ctrl+Z undoes changes made since the
  library was opened.
- Copy the tags of one file and paste them onto others.
- Curio keeps daily and weekly backups, and one from before each new version of Curio; **Restore a backup…** goes back
  to one.

### Sort into folders

- A tree of folders in the sidebar. A file can be in as many folders as you like, and
  deleting a folder deletes no file.
- Drag files onto a folder, or press **F** and type its name. Shift+Del takes them out of the
  open folder.
- Keep your own order inside a folder by dragging.
- Save a search as a smart folder. It follows when you rename a tag or a folder.
- Adding a folder from your disk can rebuild its subfolders in Curio.

### Get your files back out

- Export a selection, or a folder with its subfolders, as ordinary files.
- Build file names from a pattern such as `{artist}/{name}`, with a preview, and optionally
  write a text file with the tags beside each file.
- An export never overwrites a file and never writes into the library. Files downloaded from
  the internet keep Windows' mark saying so on NTFS drives.
- Exports run in the background and go on after a restart. If the target drive is pulled out,
  the export pauses, Curio tells you, and it waits until you press **Continue**.

### Find anything

Search uses a small query language:

```text
type:video duration:>2m              videos longer than two minutes
width:>=3840 -type:gif               4K-wide images that are not GIFs
( type:png | type:webp ) size:<1mb   small PNG or WebP files
imported:7d name:"wallpaper"         imported this week, with "wallpaper" in a file name
md5:3b5d…                            look up a file by hash (it even tells you if you deleted it)
```

Tags are part of the same language:

```text
saber -sketch                        files tagged saber and not sketch
character:saber rating:g             a tag in one group, rated general
blue_*                               any tag that starts with blue_
tags:0                               files with no tags yet
folder:Art/Sketches                  files in that folder or below it
folder:none                          files in no folder
```

### Where it is going

- **A real viewer:** zoom and pan, animated images, video playback through libmpv, and
  "open in IrfanView / mpv / VLC" that steps through files in grid order.
- **Online sources:** search and download from Danbooru, Gelbooru, yande.re, then Pixiv
  and X, keeping their tags and source links. Site logins stay encrypted on your PC.
- **Find the original:** reverse image search through IQDB, SauceNAO and ascii2d, then
  replace a low-quality copy with the original in one step, carrying its tags over.
- **Duplicates and alternates:** side-by-side comparison with synced zoom, an overlay
  diff, and merged tags for the copy you keep.
- **Light AI:** on-device "find similar" and smarter duplicate suggestions (optional).
- **Linked folders:** index work-in-progress folders in place, with versions and a
  readable mirror of your library for other apps.

---

## How an import works

```mermaid
flowchart LR
    A[Your file] --> B[Copy and hash<br/>SHA-256 + MD5]
    B --> C{Seen this<br/>hash before?}
    C -- yes --> D[Keep one copy,<br/>remember the name]
    C -- no --> E[Detect type,<br/>decode safely]
    E --> F{Same pixels or<br/>a near match?}
    F -- same pixels --> D
    F -- near match --> G[Hold for<br/>your review]
    F -- new --> H[Commit to the<br/>library]
```

Every step is a resumable job: close the app or lose power, and the import picks up
where it left off. An import you cancel stops and does not resume.

---

## Where it stands

| Milestone | What it brings | State |
|---|---|---|
| M0 Foundation | App shell, dark and light, a thumbnail grid that scrolls 500,000 items smoothly, CI with a NativeAOT Windows build | **Done** |
| M1a Library engine | Library folder, database, import pipeline, all hashes, near-duplicate hold, trash, library check, backups | **Done** |
| M1b See and find | Thumbnails for images and videos, previews that play in the grid, import and review screens, search, settings | **Done** |
| M2a Tags | Tags, groups, synonyms and parents, suggestions, bulk tagging, rating, Inbox and archive, tag search, restoring a backup | **Done** |
| M2b Organize | Folders, smart folders, folder import, export | **Done** |
| MD-a New look | A new page layout and the Curio theme on every screen, light and dark | **Done** |
| MU Installer and updates | One setup file; Curio finds, checks and installs its own new versions | **Done** |
| MD-b Themes | Three more themes to choose from in Settings | Silver Palace done, two to come |
| M3 Viewer | In-app image and video viewer, external viewers | Planned |
| M4–M6 Online | Accounts, downloads, booru sites, reverse image search | Planned |
| M7–M8 Duplicates and AI | Compare screen, alternates, "find similar" | Planned |
| M9 More sources | Pixiv, X and others | Planned |
| M11 Linked folders | Index in place, versions, readable mirror | Planned |
| M10 Release | Portable zip, settings, accessibility pass | Planned |

### Performance targets

Measured on a synthetic library of 500,000 files, not assumed:

- a 3-tag search in under **30 ms**, autocomplete in under **10 ms**
- cold start to the first grid paint in under **1 second**
- under **150 MB** of memory when idle with the grid open
- an install of **120 MB** or less (130 MB until the M3 video player settles how FFmpeg is shared)

Results so far are in [docs/benchmarks](docs/benchmarks/), all measured on Linux. Not met
yet: idle memory (about 190 MB without tags, more with many tags), and one rare tag search
(50,000 matches at the far end of the sort, 36–53 ms). The speed targets have not been measured
on Windows. There, on 2026-12-23, idle memory was about 180 MB and the program folder 121 MB.

The Windows checklists of every finished milestone since M1, and the one for deleting files for
good, have passed. They are in [docs/windows-smoke](docs/windows-smoke/).

---

## Built with

- **C# on .NET 10**, compiled with **NativeAOT** for a fast start and a small footprint
- **[Avalonia 12](https://avaloniaui.net/)** for the UI, with a custom virtualizing
  thumbnail grid
- **SQLite** (WAL mode) for the library database
- **[libvips](https://www.libvips.org/)** through NetVips for decoding, hashing and
  thumbnails; a minimal LGPL **FFmpeg** build for video
- Planned: **libmpv** for playback, **ONNX Runtime** (DirectML) for the AI features

Curio targets Windows 11. It is developed and tested on Linux too, so it also runs
there, but Windows is the platform it is designed for.

Supported image formats are listed in [docs/media-formats.md](docs/media-formats.md),
and the reasoning behind the stack in [docs/decisions](docs/decisions/INDEX.md).

---

## Building from source

You need the [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0)
(the exact version is pinned in `global.json`). On a fresh Linux machine,
`bash scripts/dotnet-setup.sh` installs it.

```bash
dotnet build
dotnet test --filter "Category!=Performance"     # the tests CI runs
dotnet test --filter "Category=Performance"      # the 500k-file benchmarks
```

UI tests run headless and save screenshots to `artifacts/snapshots/`.

Releases are made with `scripts/release.ps1`, on a Windows PC or in GitHub Actions
([docs/releasing.md](docs/releasing.md)). The CI workflow also builds Windows (the `Curio-win-x64` artifact of a green
run under **Actions**).

---

## Licence

Curio is free software under the [GNU General Public License version 3](LICENSE). It comes without any warranty. The
libraries in it keep their own licences ([THIRD-PARTY.md](THIRD-PARTY.md)). The themes named after games are inspired by
them and are not connected with the games or their makers.

---

Curio is a personal project and is not affiliated with Hydrus Network, TagStudio, or
any of the sites it plans to support.
