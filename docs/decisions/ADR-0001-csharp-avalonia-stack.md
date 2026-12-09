# ADR-0001: C# / .NET 10 + Avalonia 12 + SQLite as the application stack

- **Status:** Accepted (2026-12-09) · **Beads:** `ts-bx2` (brainstorm), `ts-ivh` (stress-test)
- **Spec:** `.internal/specs/2026-12-09-tag-system-architecture-design.md` §3

## Context

Tag-System is a Windows 11-only desktop media tagger that must be fast, small and
native-looking (no Electron). The user allowed C# or Rust. All AI development
happens in **Linux cloud sessions**, so code must build, run and be tested on Linux
while shipping for Windows. The app needs a virtualized thumbnail grid, tag
autocomplete, drag & drop, embedded video, and an embedded browser for site logins
(cookie capture).

## Decision

C# on .NET 10, UI in Avalonia 12 (MVVM, compiled bindings), SQLite as the database,
NativeAOT for release builds, with the AOT publish gated in Windows CI from M0.

## Rationale

- **WinUI 3 / WPF rejected:** they build only on Windows, so cloud sessions could not
  compile or test the UI at all.
- **Rust + Slint/iced rejected:** smallest footprint (≈30–60 MB vs ≈70–130 MB RAM),
  but the grid, autocomplete, drag & drop, video surface and WebView login would be
  hand-built, which costs more tokens per feature on a limited budget. There is also
  more framework API churn.
- **Rust core + Avalonia over FFI rejected:** two toolchains and an FFI layer to maintain.
- **Avalonia:** builds and renders headless on Linux (PNG snapshots for agents);
  WebView2 control with cookie access; mature, stable APIs. The one missing piece (a
  virtualizing grid) is a single custom panel.
- **SQLite:** a single file, no server, a few MB of RAM, proven at Hydrus scale.

## Consequences

- About 50–70 MB more idle RAM than a Rust build would use; an idle-RAM budget
  (< 150 MB) is tested in CI.
- NativeAOT can only be built on Windows, so a CI job is mandatory and AOT-unsafe
  libraries (e.g. plain Dapper) are banned.
- Windows-only services (DPAPI, WebView2, DirectML, the mpv GL surface) sit behind
  interfaces with Linux fakes; the user runs a short Windows smoke checklist per milestone.
- Reversing this means rewriting the UI layer, so revisit only if footprint becomes the
  dominant complaint.
