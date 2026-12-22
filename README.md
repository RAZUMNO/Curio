# Curio

**A fast, local-first media library for Windows 11.** Curio collects your images and
videos into one place, remembers every file it has ever seen, and lets you tag and search
them. Finding duplicates and the original source of a file is planned.

It is built for big collections: designed and benchmarked against half a million
files, with a native UI and no Electron.

> **Status: early development.** You can import, browse, tag, search and clean up a
> library. There are no folders, export or full-size viewer yet. See
> [Where it stands](#where-it-stands).

---

## What Curio does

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
- Deleted files go to a trash folder you can restore from (for 30 days by default).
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
- Curio keeps daily and weekly backups, and **Restore a backup…** goes back to one.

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
```

### Where it is going

- **Folders and export:** virtual and smart folders, and export to real folders.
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
| M0 Foundation | App shell, Windows 11 look (Mica, dark/light), a thumbnail grid that scrolls 500,000 items smoothly, CI with a NativeAOT Windows build | **Done** |
| M1a Library engine | Library folder, database, import pipeline, all hashes, near-duplicate hold, trash, library check, backups | **Done** |
| M1b See and find | Thumbnails for images and videos, previews that play in the grid, import and review screens, search, settings | **Built**, not yet tested on Windows |
| M2a Tags | Tags, groups, synonyms and parents, suggestions, bulk tagging, rating, Inbox and archive, tag search, restoring a backup | **Built**, not yet tested on Windows |
| M2b Organize | Folders, smart folders, folder import, export | Planned |
| M3 Viewer | In-app image and video viewer, external viewers | Planned |
| M4–M6 Online | Accounts, downloads, booru sites, reverse image search | Planned |
| M7–M8 Duplicates and AI | Compare screen, alternates, "find similar" | Planned |
| M9 More sources | Pixiv, X and others | Planned |
| M11 Linked folders | Index in place, versions, readable mirror | Planned |
| M10 Release | Portable zip and installer, settings, accessibility pass | Planned |

### Performance targets

Measured on a synthetic library of 500,000 files, not assumed:

- a 3-tag search in under **30 ms**, autocomplete in under **10 ms**
- cold start to the first grid paint in under **1 second**
- under **150 MB** of memory when idle with the grid open
- an install of **120 MB** or less

Results so far are in [docs/benchmarks](docs/benchmarks/), all measured on Linux. Not met
yet: idle memory (about 190 MB without tags, more with many tags), and one rare tag search
(50,000 matches at the far end of the sort, 36–53 ms). Windows has not been measured.

The Windows checks of M1 ([M1.md](docs/windows-smoke/M1.md)) and of M2a
([M2a.md](docs/windows-smoke/M2a.md)) are still open. GitHub CI has stopped running, and
nothing built since has run on Windows.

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

Windows builds come from the CI workflow (the `Curio-win-x64` artifact of a green run
under **Actions**). CI is not running at the moment, so there is no build of the current
code.

---

Curio is a personal project and is not affiliated with Hydrus Network, TagStudio, or
any of the sites it plans to support.
