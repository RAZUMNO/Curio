# Third-party software in Curio

Curio itself is free software under the GNU General Public License version 3 (`LICENSE.txt` beside the app, `LICENSE` in
the repository); what is listed here keeps its own licence.

What the published Windows app ships besides Curio itself, and what its installer brings. Versions are pinned in
`Directory.Packages.props` (NuGet packages) and `scripts/ffmpeg/versions.sh` (ffmpeg). Files named below lie next to the
app; the full licence texts are in `licenses/`, and [where each comes from](#where-the-texts-come-from) is listed below.

| Component | Ships as | Version source | Licence | Project |
|---|---|---|---|---|
| libvips and the libraries built into it ([below](#inside-libvips-42dll)) | `libvips-42.dll` | NuGet `NetVips.Native`; each library's version in the package's `versions.json` | LGPL-3.0-or-later and others: `libvips-THIRD-PARTY-NOTICES.md`, `licenses/libvips/libvips.txt`, `licenses/lgpl-3.0.txt`, `licenses/gpl-3.0.txt` and the table below | https://github.com/libvips/libvips · https://github.com/kleisauke/libvips-packaging |
| NetVips | in `Curio.exe` | NuGet `NetVips` | MIT: `licenses/netvips.txt` | https://github.com/kleisauke/net-vips |
| Skia, SkiaSharp | `libSkiaSharp.dll` | NuGet `SkiaSharp` (through `Avalonia.Desktop`) | BSD-3-Clause (Skia), MIT (SkiaSharp): `SkiaSharp-HarfBuzzSharp-THIRD-PARTY-NOTICES.txt`, `licenses/skiasharp-harfbuzzsharp.txt` | https://skia.org · https://github.com/mono/SkiaSharp |
| HarfBuzz, HarfBuzzSharp | `libHarfBuzzSharp.dll` | NuGet `HarfBuzzSharp` (through `Avalonia.Desktop`) | MIT ("Old MIT", HarfBuzz; MIT, HarfBuzzSharp): `SkiaSharp-HarfBuzzSharp-THIRD-PARTY-NOTICES.txt`, `licenses/skiasharp-harfbuzzsharp.txt` | https://harfbuzz.github.io · https://github.com/mono/SkiaSharp |
| ANGLE, with Abseil, LLVM libc++, zlib, xxHash and Chromium base code | `av_libglesv2.dll` | NuGet `Avalonia.Angle.Windows.Natives` | BSD-3-Clause and others: `ANGLE-LICENSE.txt`, `licenses/angle-abseil.txt`, `licenses/libvips/llvm-libcxx.txt`, `licenses/angle-zlib.txt`, `licenses/angle-xxhash.txt`, `licenses/angle-chromium-base.txt` | https://chromium.googlesource.com/angle/angle · https://github.com/AvaloniaUI/angle |
| SQLite | `e_sqlite3.dll` | NuGet `SQLite` | public domain: `licenses/sqlite.txt` | https://sqlite.org |
| SQLitePCLRaw | in `Curio.exe` | NuGet (through `Microsoft.Data.Sqlite`) | Apache-2.0: `licenses/sqlitepclraw.txt`, `licenses/sqlitepclraw-notice.txt` | https://github.com/ericsink/SQLitePCL.raw |
| Microsoft.Data.Sqlite | in `Curio.exe` | NuGet `Microsoft.Data.Sqlite` | MIT: `licenses/microsoft-data-sqlite.txt` | https://github.com/dotnet/efcore |
| Avalonia, with the code of other projects it holds | in `Curio.exe` | NuGet `Avalonia` | MIT and others: `licenses/avalonia.txt`, `licenses/avalonia-notice.txt` | https://github.com/AvaloniaUI/Avalonia |
| MicroCom | in `Curio.exe` | NuGet `MicroCom.Runtime` (through `Avalonia`) | MIT: `licenses/microcom.txt` | https://github.com/kekekeks/MicroCom |
| Tmds.DBus.Protocol | in `Curio.exe` | NuGet `Tmds.DBus.Protocol` (through `Avalonia.Desktop`) | MIT: `licenses/tmds-dbus.txt` | https://github.com/tmds/Tmds.DBus |
| Golos Text typeface | in `Curio.exe` | `src/Curio.App/Assets/Fonts` ([Fonts](#fonts)) | SIL Open Font License 1.1: `licenses/golos-text-ofl.txt` | https://github.com/googlefonts/golos-text |
| Inter typeface | in `Curio.exe` | `src/Curio.App/Assets/Fonts` ([Fonts](#fonts)) | SIL Open Font License 1.1: `licenses/inter-ofl.txt` | https://github.com/rsms/inter |
| EB Garamond typeface | in `Curio.exe` | `src/Curio.App/Assets/Fonts` ([Fonts](#fonts)) | SIL Open Font License 1.1: `licenses/eb-garamond-ofl.txt` | https://github.com/octaviopardo/EBGaramond12 |
| Google Sans typeface | in `Curio.exe` | `src/Curio.App/Assets/Fonts` ([Fonts](#fonts)) | SIL Open Font License 1.1: `licenses/google-sans-ofl.txt` | https://github.com/googlefonts/googlesans |
| Velopack | in `Curio.exe` | NuGet `Velopack` | MIT: `licenses/velopack.txt` | https://github.com/velopack/velopack |
| Velopack's installer and updater, with their Rust crates and the WebView2 loader ([below](#velopacks-programs)) | `Setup.exe`, `Update.exe`, the start stub | the same version as NuGet `Velopack` (the `vpk` tool) | MIT and others: `licenses/velopack.txt`, `licenses/velopack-crates.txt`, `licenses/rust-crates-missing.txt`, `licenses/webview2.txt`, `licenses/webview2-notice.txt`, `licenses/rust-mit.txt`, `licenses/rust-apache.txt`, `licenses/rust-copyright.txt`, `licenses/mpl-2.0.txt` | https://github.com/velopack/velopack |
| CommunityToolkit.Mvvm | in `Curio.exe` | NuGet `CommunityToolkit.Mvvm` | MIT: `licenses/communitytoolkit.txt`, `licenses/communitytoolkit-notices.txt` | https://github.com/CommunityToolkit/dotnet |
| .NET runtime and libraries | in `Curio.exe` (NativeAOT) | `global.json` (SDK) | MIT and others: `licenses/dotnet.txt`, `licenses/dotnet-notices.txt` | https://github.com/dotnet/runtime |
| FFmpeg, with dav1d, libjxl, Highway, Brotli, Little CMS, zlib and the mingw-w64 runtime | `ffmpeg.exe`, `ffprobe.exe` | `scripts/ffmpeg/versions.sh` | LGPL-2.1-or-later and others: `ffmpeg-LICENSES.txt`; sources in `ffmpeg-SOURCE.txt` | https://ffmpeg.org |

The app icon (`Assets/curio.ico`), the icons, the logo, the folder icon and the empty pages' drawings were made for
Curio. The artworks in the README's pictures and in the theme pictures of Settings are public domain (Cleveland Museum
of Art, CC0); of them only the small copies inside the theme pictures are shipped.
Silver Palace's raven (`Assets/Themes/silver-raven.png`) is the silhouette of a flying raven that Édouard Manet (died
1883) drew for "The Raven", 1875; it is in the public domain by age. Its other pictures (`silver-gold.jpg`, `silver-night.jpg`,
`silver-sky.jpg` and `silver-plate.webp` in `Assets/Themes`) and its icons were made for Curio by the scripts in
`docs/design/icon`.
Endfield's height lines (`Assets/Themes/endfield-contour.png`) and its icons were made for Curio.
The themes named after games, today Silver Palace and Arknights: Endfield, are inspired by them and are not connected with the games or their
makers. No picture or logo of a game is in Curio, and the fonts it contains are all under the SIL Open Font License.

**HarmonyOS Sans is not part of Curio.** The Endfield theme offers it for download, and Curio fetches it only when you
ask ([how](#harmonyos-sans-on-request)).

## Inside `libvips-42.dll`

The Windows file is the static "web" build of [build-win64-mxe](https://github.com/libvips/build-win64-mxe), repackaged
by [libvips-packaging](https://github.com/kleisauke/libvips-packaging) (`build/win.sh`) and published as
`NetVips.Native`. Its `versions.json` names the libraries; the compiler's runtime libraries are linked in as well.

| Component | Version | Licence | Text |
|---|---|---|---|
| libvips | 8.18.8 | LGPL-2.1-or-later | `licenses/libvips/libvips.txt` |
| libnsgif (in libvips) | with libvips | MIT | `licenses/libvips/libnsgif.txt` |
| aom | 3.15.3 | BSD-2-Clause and the AOM patent licence | `licenses/libvips/aom.txt`, `licenses/libvips/aom-patents.txt` |
| cairo | 1.18.6 | MPL-1.1 | `licenses/libvips/cairo.txt`, `licenses/libvips/cairo-mpl-1.1.txt` |
| cgif | 0.5.4 | MIT | `licenses/libvips/cgif.txt` |
| expat | 2.11.0 | MIT | `licenses/libvips/expat.txt` |
| fontconfig | 2.18.4 | fontconfig (MIT-like) | `licenses/libvips/fontconfig.txt` |
| FreeType | 2.15.0 | FreeType License | `licenses/libvips/freetype.txt`, `licenses/libvips/freetype-ftl.txt` |
| FriBidi | 1.0.18 | LGPL-2.1-or-later | `licenses/libvips/fribidi.txt` |
| GLib | 2.91.0 | LGPL-2.1-or-later | `licenses/libvips/glib.txt` |
| HarfBuzz | 15.2.0 | MIT ("Old MIT") | `licenses/libvips/harfbuzz.txt` |
| Highway | 1.4.0 | Apache-2.0 or BSD-3-Clause | `licenses/libvips/highway.txt` |
| Little CMS | 2.20 | MIT | `licenses/libvips/lcms.txt` |
| libarchive | 3.8.11 | BSD-2-Clause | `licenses/libvips/libarchive.txt` |
| libexif | 0.6.26 | LGPL-2.1-or-later | `licenses/libvips/libexif.txt` |
| libffi | 3.8.2 | MIT | `licenses/libvips/libffi.txt` |
| libheif | 1.23.7 | LGPL-3.0-or-later | `licenses/libvips/libheif.txt` |
| libimagequant | 2.4.1 | BSD-2-Clause | `licenses/libvips/libimagequant.txt` |
| libpng | 1.6.59 | libpng | `licenses/libvips/libpng.txt` |
| librsvg | 2.63.4 | LGPL-2.1-or-later | `licenses/libvips/librsvg.txt` |
| libtiff | 4.7.2 | libtiff (BSD-like) | `licenses/libvips/libtiff.txt` |
| libultrahdr | 2.0.2 | Apache-2.0 or MIT | `licenses/libvips/libultrahdr.txt` |
| libwebp | 1.6.0 | BSD-3-Clause and a patent grant | `licenses/libvips/libwebp.txt`, `licenses/libvips/libwebp-patents.txt` |
| libxml2 | 2.15.4 | MIT | `licenses/libvips/libxml2.txt` |
| mozjpeg | commit 0826579 | IJG, BSD-3-Clause, zlib | `licenses/libvips/mozjpeg.txt`, `licenses/libvips/mozjpeg-ijg.txt` |
| pango | 1.58.2 | LGPL-2.0-or-later | `licenses/libvips/pango.txt` |
| pixman | 0.46.4 | MIT | `licenses/libvips/pixman.txt` |
| proxy-libintl | 0.5 | LGPL-2.0-or-later | `licenses/libvips/proxy-libintl.txt` |
| zlib-ng | 2.3.3 | zlib | `licenses/libvips/zlib-ng.txt` |
| LLVM libc++, libc++abi, libunwind, compiler-rt | 23.1.5 | Apache-2.0 with LLVM exceptions | `licenses/libvips/llvm-libcxx.txt`, `licenses/libvips/llvm-libcxxabi.txt`, `licenses/libvips/llvm-libunwind.txt`, `licenses/libvips/llvm-compiler-rt.txt` |
| mingw-w64 runtime, winpthreads | 14.0.0 | ZPL-2.1, MIT, BSD and others | `licenses/libvips/mingw-w64.txt`, `licenses/libvips/mingw-w64-runtime.txt`, `licenses/libvips/winpthreads.txt` |
| Rust crates in librsvg, and Rust's standard library | librsvg's `Cargo.lock` | each crate's own, mostly MIT or Apache-2.0 | `licenses/librsvg-crates.txt`, `licenses/rust-mit.txt`, `licenses/rust-apache.txt`, `licenses/rust-copyright.txt`, `licenses/mpl-2.0.txt` |

The mozjpeg licence asks for this sentence: this software is based in part on the work of the Independent JPEG Group.

**Source of the LGPL parts and how they are built.** `libvips-42.dll` is built from each library's own release archive,
with the patches and build scripts of [build-win64-mxe v8.18.8](https://github.com/libvips/build-win64-mxe/tree/v8.18.8)
on [its MXE branch `llvm-mingw-20261105`](https://github.com/kleisauke/mxe/tree/llvm-mingw-20261105), where each
library's download address and checksum stand; then
[libvips-packaging v8.18.8](https://github.com/kleisauke/libvips-packaging/tree/v8.18.8). Curio loads the file as it is:
another build of the same interface can take its place. For ffmpeg, `ffmpeg-SOURCE.txt` next to the app names every
source archive, its checksum, the configure line and the build script.

## Velopack's programs

`Setup.exe`, `Update.exe` and the start stub are Rust programs from Velopack's repository. Velopack publishes no list of
their third-party parts, so `licenses/velopack-crates.txt` was made from its `Cargo.lock` at tag 1.2.161: every crate
linked into a Windows build of these programs, with the licence files the crate carries. The same was done for librsvg.
After a new version of either, run `scripts/rust-licences.py` again. They also hold Rust's standard library and
Microsoft's WebView2 loader.

## Where the texts come from

Every file is the project's own, unchanged but for line ends, except three collections made for Curio:
`licenses/velopack-crates.txt` and `licenses/librsvg-crates.txt` (by `scripts/rust-licences.py`) and
`licenses/rust-crates-missing.txt` (the licence files of crates that are published without one).

| File in `licenses/` | Version | Source |
|---|---|---|
| `licenses/avalonia.txt`, `licenses/avalonia-notice.txt` | 12.2.2 | https://github.com/AvaloniaUI/Avalonia/tree/12.2.2 (`licence.md`, `NOTICE.md`) |
| `licenses/netvips.txt` | 3.2.0 | https://raw.githubusercontent.com/kleisauke/net-vips/v3.2.0/LICENSE |
| `licenses/skiasharp-harfbuzzsharp.txt` | SkiaSharp 3.119.4 (HarfBuzzSharp 8.3.1.3 has the same) | https://www.nuget.org/packages/SkiaSharp/3.119.4 (`LICENSE.txt`) |
| `licenses/angle-abseil.txt` | commit c8713ec | https://raw.githubusercontent.com/abseil/abseil-cpp/c8713eceb8a95713b52c067c735ef4dd8cdba460/LICENSE |
| `licenses/angle-zlib.txt` | commit 3a4e515 | https://raw.githubusercontent.com/madler/zlib/3a4e51569cbdf19726935cd308e69d395d051935/LICENSE |
| `licenses/angle-xxhash.txt` | ANGLE commit 1c89805 | https://github.com/AvaloniaUI/angle/blob/1c89805903c1482166356d3b950d474973180e61/src/common/third_party/xxhash/LICENSE |
| `licenses/angle-chromium-base.txt` | commit 2286745 | https://raw.githubusercontent.com/chromium/chromium/22867458d32cd6f20134b015bea30df08c248849/LICENSE |
| `licenses/sqlite.txt` | 3.55.0 | https://raw.githubusercontent.com/sqlite/sqlite/version-3.55.0/LICENSE.md |
| `licenses/sqlitepclraw.txt` | 3.0.5 | https://raw.githubusercontent.com/ericsink/SQLitePCL.raw/v3.0.5/LICENSE.TXT |
| `licenses/sqlitepclraw-notice.txt` | 3.0.5 | https://raw.githubusercontent.com/ericsink/SQLitePCL.raw/v3.0.5/NOTICE.TXT |
| `licenses/microsoft-data-sqlite.txt` | 11.0.1 | https://raw.githubusercontent.com/dotnet/efcore/v11.0.1/LICENSE.txt |
| `licenses/microcom.txt` | 0.11.7 | https://raw.githubusercontent.com/kekekeks/MicroCom/cd2fa3c89525fbe7b46bd13f9ec8c77bd829e815/LICENSE |
| `licenses/tmds-dbus.txt` | 0.94.1 | https://raw.githubusercontent.com/tmds/Tmds.DBus/b4a7fed0b878f74cb54f7cca84d2889af4e596ba/COPYING |
| `licenses/golos-text-ofl.txt` | commit 4675bc9 (no tags) | https://raw.githubusercontent.com/googlefonts/golos-text/4675bc94a323a730ffe6d26748e84d4daccca7a0/OFL.txt |
| `licenses/inter-ofl.txt` | google/fonts commit d50d12f | https://raw.githubusercontent.com/google/fonts/d50d12f162efc7bde4ce60f64b03949c56c9f317/ofl/inter/OFL.txt |
| `licenses/eb-garamond-ofl.txt` | google/fonts commit d50d12f | https://raw.githubusercontent.com/google/fonts/d50d12f162efc7bde4ce60f64b03949c56c9f317/ofl/ebgaramond/OFL.txt |
| `licenses/google-sans-ofl.txt` | google/fonts commit d50d12f | https://raw.githubusercontent.com/google/fonts/d50d12f162efc7bde4ce60f64b03949c56c9f317/ofl/googlesans/OFL.txt |
| `licenses/velopack.txt` | 1.2.161 | https://raw.githubusercontent.com/velopack/velopack/1.2.161/LICENSE |
| `licenses/velopack-crates.txt` | Velopack 1.2.161 | https://crates.io, by `scripts/rust-licences.py`; crates without a licence file: [below](#crates-without-a-licence-file) |
| `licenses/webview2.txt`, `licenses/webview2-notice.txt` | 1.0.3650.58, the SDK of `webview2-com-sys` 0.39.1 | https://www.nuget.org/packages/Microsoft.Web.WebView2/1.0.3650.58 |
| `licenses/rust-mit.txt`, `licenses/rust-apache.txt`, `licenses/rust-copyright.txt` | 1.99.0 | https://github.com/rust-lang/rust/tree/1.99.0 |
| `licenses/mpl-2.0.txt` | 2.0 | https://www.mozilla.org/media/MPL/2.0/index.txt |
| `licenses/communitytoolkit.txt`, `licenses/communitytoolkit-notices.txt` | 8.4.2 | https://www.nuget.org/packages/CommunityToolkit.Mvvm/8.4.2 |
| `licenses/dotnet.txt`, `licenses/dotnet-notices.txt` | 10.0.16 | https://www.nuget.org/packages/Microsoft.NETCore.App.Runtime.win-x64/10.0.16 |
| `licenses/lgpl-3.0.txt`, `licenses/gpl-3.0.txt` | FFmpeg n9.1's copies | https://github.com/FFmpeg/FFmpeg/tree/n9.1 (`COPYING.LGPLv3`, `COPYING.GPLv3`) |
| `licenses/libvips/libvips.txt`, `licenses/libvips/libnsgif.txt` | 8.18.8 | https://github.com/libvips/libvips/releases/download/v8.18.8/vips-8.18.8.tar.xz |
| `licenses/libvips/aom.txt`, `licenses/libvips/aom-patents.txt` | 3.15.3 | https://storage.googleapis.com/aom-releases/libaom-3.15.3.tar.gz |
| `licenses/libvips/cairo.txt`, `licenses/libvips/cairo-mpl-1.1.txt` | 1.18.6 | https://cairographics.org/releases/cairo-1.18.6.tar.xz |
| `licenses/libvips/cgif.txt` | 0.5.4 | https://github.com/dloebl/cgif/archive/refs/tags/v0.5.4.tar.gz |
| `licenses/libvips/expat.txt` | 2.11.0 | https://github.com/libexpat/libexpat/releases/download/R_2_11_0/expat-2.11.0.tar.xz |
| `licenses/libvips/fontconfig.txt` | 2.18.4 | https://gitlab.freedesktop.org/api/v4/projects/890/packages/generic/fontconfig/2.18.4/fontconfig-2.18.4.tar.xz |
| `licenses/libvips/freetype.txt`, `licenses/libvips/freetype-ftl.txt` | 2.15.0 | https://downloads.sourceforge.net/project/freetype/freetype2/2.15.0/freetype-2.15.0.tar.xz |
| `licenses/libvips/fribidi.txt` | 1.0.18 | https://github.com/fribidi/fribidi/releases/download/v1.0.18/fribidi-1.0.18.tar.xz |
| `licenses/libvips/glib.txt` | 2.91.0 | https://download.gnome.org/sources/glib/2.91/glib-2.91.0.tar.xz (`LICENSES/LGPL-2.1-or-later.txt`) |
| `licenses/libvips/harfbuzz.txt` | 15.2.0 | https://github.com/harfbuzz/harfbuzz/releases/download/15.2.0/harfbuzz-15.2.0.tar.xz |
| `licenses/libvips/highway.txt` | 1.4.0 | https://github.com/google/highway/archive/refs/tags/1.4.0.tar.gz |
| `licenses/libvips/lcms.txt` | 2.20 | https://github.com/mm2/Little-CMS/releases/download/lcms2.20/lcms2-2.20.tar.gz |
| `licenses/libvips/libarchive.txt` | 3.8.11 | https://github.com/libarchive/libarchive/releases/download/v3.8.11/libarchive-3.8.11.tar.xz |
| `licenses/libvips/libexif.txt` | 0.6.26 | https://github.com/libexif/libexif/releases/download/v0.6.26/libexif-0.6.26.tar.xz |
| `licenses/libvips/libffi.txt` | 3.8.2 | https://github.com/libffi/libffi/releases/download/v3.8.2/libffi-3.8.2.tar.gz |
| `licenses/libvips/libheif.txt` | 1.23.7 | https://github.com/strukturag/libheif/releases/download/v1.23.7/libheif-1.23.7.tar.gz |
| `licenses/libvips/libimagequant.txt` | 2.4.1 | https://github.com/lovell/libimagequant/archive/refs/tags/v2.4.1.tar.gz |
| `licenses/libvips/libpng.txt` | 1.6.59 | https://downloads.sourceforge.net/project/libpng/libpng16/1.6.59/libpng-1.6.59.tar.xz |
| `licenses/libvips/librsvg.txt` | 2.63.4 | https://download.gnome.org/sources/librsvg/2.63/librsvg-2.63.4.tar.xz |
| `licenses/libvips/libtiff.txt` | 4.7.2 | https://download.osgeo.org/libtiff/tiff-4.7.2.tar.xz |
| `licenses/libvips/libultrahdr.txt` | 2.0.2 | https://github.com/google/libultrahdr/archive/refs/tags/v2.0.2.tar.gz |
| `licenses/libvips/libwebp.txt`, `licenses/libvips/libwebp-patents.txt` | 1.6.0 | https://storage.googleapis.com/downloads.webmproject.org/releases/webp/libwebp-1.6.0.tar.gz |
| `licenses/libvips/libxml2.txt` | 2.15.4 | https://download.gnome.org/sources/libxml2/2.15/libxml2-2.15.4.tar.xz |
| `licenses/libvips/mozjpeg.txt`, `licenses/libvips/mozjpeg-ijg.txt` | commit 0826579 | https://github.com/mozilla/mozjpeg/archive/0826579.tar.gz |
| `licenses/libvips/pango.txt` | 1.58.2 | https://download.gnome.org/sources/pango/1.58/pango-1.58.2.tar.xz |
| `licenses/libvips/pixman.txt` | 0.46.4 | https://cairographics.org/releases/pixman-0.46.4.tar.gz |
| `licenses/libvips/proxy-libintl.txt` | 0.5 | https://github.com/frida/proxy-libintl/archive/refs/tags/0.5.tar.gz |
| `licenses/libvips/zlib-ng.txt` | 2.3.3 | https://github.com/zlib-ng/zlib-ng/archive/refs/tags/2.3.3.tar.gz |
| `licenses/libvips/llvm-libcxx.txt`, `licenses/libvips/llvm-libcxxabi.txt`, `licenses/libvips/llvm-libunwind.txt`, `licenses/libvips/llvm-compiler-rt.txt` | 23.1.5 | https://github.com/llvm/llvm-project/releases/download/llvmorg-23.1.5/llvm-project-23.1.5.src.tar.xz |
| `licenses/libvips/mingw-w64.txt`, `licenses/libvips/mingw-w64-runtime.txt`, `licenses/libvips/winpthreads.txt` | 14.0.0 | https://downloads.sourceforge.net/project/mingw-w64/mingw-w64/mingw-w64-release/mingw-w64-v14.0.0.tar.bz2 |
| `licenses/rust-crates-missing.txt` | the published commit of each | each crate's repository; the addresses are in the file |
| `licenses/librsvg-crates.txt` | librsvg 2.63.4 | https://crates.io, by `scripts/rust-licences.py` |

### Crates without a licence file

Some crates are published without a licence file. Where their repository has one at the published commit, it is in
`licenses/rust-crates-missing.txt`. Two have none there either: `fs_at` (Apache-2.0, `licenses/rust-apache.txt` has the
licence's text) and `selectors` (MPL-2.0, `licenses/mpl-2.0.txt`). Their sources are on https://crates.io.

## Fonts

Static TTF files as Google Fonts serves them, not changed unless it says so.

**Golos Text 2.004.** Copyright 2019 The Golos Text Project Authors (https://github.com/googlefonts/golos-text)

| File | SHA-256 |
|---|---|
| `GolosText-400.ttf` | `7c255885e99e7df35f846074e6b780ee166a725e565e3a67f760dd12f4e5b77a` |
| `GolosText-500.ttf` | `6dd89b893d2534ebb655520f2a1ac9258007af1a0daf4b8a32763f13b47fad4a` |
| `GolosText-600.ttf` | `1d38fc3b3f03e9f22003bbf360e4cd58e8890f81e65f9a98b3773a0199ba4354` |
| `GolosText-700.ttf` | `8b9ab44deba060e3f7a1a60bd2d8b19c4bab581e85c2e1f150a1e73a4f6aa8b4` |

**Inter 4.001.** Copyright 2020 The Inter Project Authors (https://github.com/rsms/inter). Cut with fontTools' `pyftsubset` to
Latin, Greek, Cyrillic and punctuation, otherwise unchanged; the licence reserves no name.

| File | SHA-256 |
|---|---|
| `Inter-400.ttf` | `8a3d87a1c689c09f49a3c9514d78986e35ddb4e8bdeeec04042f5fc629f60e4f` |
| `Inter-500.ttf` | `84bb244163064644cb51b7fca7534af05818e8b0c3e9a2bc886b7d9d409dcda6` |
| `Inter-600.ttf` | `ce513c9040c968b7fd356591effb4b87987ad40b10561af1fdda6b538162801f` |
| `Inter-700.ttf` | `0b6448f5359453c612c93c617cd402d567d7d776ace154aa7eaed3435658a841` |

**EB Garamond 1.003.** Copyright 2017 The EB Garamond Project Authors (https://github.com/octaviopardo/EBGaramond12). Cut in the
same way; the licence reserves no name.

| File | SHA-256 |
|---|---|
| `EBGaramond-400.ttf` | `c0667a12f8e474f962164cfb4b990cb53c5a124d3147d86d0b3f87f8b84fe4ba` |
| `EBGaramond-500.ttf` | `b4139a9c1b635ba7ddc4c6042e17700a63ae5e3714b6d9b931603b6e3f5bcdf7` |

**Google Sans 14.000.** Copyright 2025 The Google Sans Project Authors (https://github.com/googlefonts/googlesans). Cut by
`docs/design/icon/cut-font.py` to Latin, Greek, Cyrillic, punctuation and signs, with the kerning tables packed
more closely (the same adjustments), otherwise unchanged; the licence reserves no name. The source files are those Google Fonts serves (their SHA-256 in the last column).

| File | SHA-256 | Source file's SHA-256 |
|---|---|---|
| `GoogleSans-400.ttf` | `38aca6ac14dc2d537c99375bd11304a148f39ff11c57e19735a9835afe35f362` | `76c68aca8b2191521031d36621b19380cd248b614aff5b75984c2158cd251b6a` |
| `GoogleSans-500.ttf` | `e6b0c20b8f356403faf4984ff3afad2728f9ce1162faceebd976e1e06d5626f9` | `4d6fb537efc4fd169ff6779cff64b3be9fe375dc8451a03bbcc171ad72f20029` |
| `GoogleSans-600.ttf` | `5a907ed7afa7ee4c6b505c991c896e34e4fe3645fbb521c789a0f88041f42084` | `421165bde8e945d07ef5b3ef4954f1bcc33e03a2bf7d07000b854554317cdf73` |
| `GoogleSans-700.ttf` | `dfb24f6cba93b7b6eccce2ed737b437629e55d0b919d4d3853218a372644d478` | `68092940b2cfa0ced959ee66fba3a24247f9b28f6c308b920e8744e4380ddd77` |

### HarmonyOS Sans, on request

Copyright Huawei Device Co., Ltd. It is under Huawei's own licence, the HarmonyOS Sans Fonts License Agreement, which is
not an open-source licence: it allows the font to be used and passed on unchanged, with a prominent notice where it is
used, and forbids changing it. Curio does not contain it and does not pass it on. On request it downloads three files of
the font and its licence from the OpenHarmony project's release 4.0:

| File | Bytes | SHA-256 |
|---|---|---|
| [`fonts/HarmonyOS_Sans_Regular.ttf`](https://raw.gitcode.com/openharmony/global_system_resources/raw/OpenHarmony-v4.0-Release/fonts/HarmonyOS_Sans_Regular.ttf) | 146,616 | `4f00c7e80329238d0b6fc58e5c829c4086432ba9fa1a8c5ca3da9a0442ce0452` |
| [`fonts/HarmonyOS_Sans_Medium.ttf`](https://raw.gitcode.com/openharmony/global_system_resources/raw/OpenHarmony-v4.0-Release/fonts/HarmonyOS_Sans_Medium.ttf) | 146,164 | `f6b009d07d8d894d55eadeb7080b4916c3a2c83ff3ee60bbe851e6698d73bafd` |
| [`fonts/HarmonyOS_Sans_Bold.ttf`](https://raw.gitcode.com/openharmony/global_system_resources/raw/OpenHarmony-v4.0-Release/fonts/HarmonyOS_Sans_Bold.ttf) | 145,860 | `7f973862c42353c9cc372dc2ae891d12c9ea5fe2a01b449adaf1eade9b469b47` |
| [`LICENSE_Fonts`](https://raw.gitcode.com/openharmony/global_system_resources/raw/OpenHarmony-v4.0-Release/LICENSE_Fonts) | 3,352 | `327e0147d4a3ca2d89e81abce45b210576b0f9fe2b29d900f64b58039f12a102` |

They are kept in `fonts/harmonyos-sans` beside the app's settings and drawn with exactly as they are: Curio changes no
byte of them, neither on disk nor in memory. The licence is in the same folder as long as a file of the font is (its
clause 4). Settings names the font while it is used.
