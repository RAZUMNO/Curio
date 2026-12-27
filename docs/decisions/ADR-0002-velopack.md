# ADR-0002: Velopack for installing and updating

- **Status:** Accepted · 2026-12-27 (design approved by the user, PR 23)
- **Design:** `.internal/specs/2026-12-27-auto-update-design.md` §4, §7, §9, §11

## Context

Curio is to be installed with one file and then to find and install its own new versions, without administrator rights,
in a NativeAOT build. Replacing the folder of a running program and starting it again is the hard part.

## Decision

Velopack 1.2.161 (MIT) in `Curio.App` only, and its tool `vpk` of the same version to make the setup file and packages.

- **Only `VelopackUpdater` and `Program.Main` touch it**, behind `IAppUpdater`.
- **Velopack decides nothing about trust.** It checks a package against a list that nobody signed. `Curio.Online` asks
  GitHub, checks our ECDSA signature over the list and downloads; Velopack is handed a source that gives it that one
  package and no list, so it never looks for updates itself.
- **The signed list is kept beside the package** (`signed-list.json`, `.sig`) and both are checked again before a package
  counts and before it is installed.
- **No installing at start** (`SetAutoApplyOnStartup(false)`); closing Curio installs.

## Alternatives

Our own updater (locked files, half-finished swaps, shortcuts and uninstalling would be ours to write and test); MSIX with
App Installer (needs a paid certificate, and Windows decides when to update).

## Consequences

- A 4 MB `Update.exe` in the program folder.
- After a download, and after one that failed, Velopack deletes every other package in `packages`, the running version's
  among them.
- **Velopack writes a log**, which cannot be switched off through the locator it makes: on Windows
  `%LOCALAPPDATA%\velopack\velopack_CurioApp.log` (`velopack.log` when not installed), on Linux `/tmp/velopack.log`. It holds
  versions, package names and paths of the program folder (which contain the Windows user name), and the arguments given to
  `Update.exe`. Curio passes it no library path and no restart argument. It stays on the PC.
