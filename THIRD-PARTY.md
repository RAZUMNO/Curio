# Third-party software in Curio

What the published Windows app ships besides Curio itself. Versions are pinned in `Directory.Packages.props` (NuGet
packages) and `scripts/ffmpeg/versions.sh` (ffmpeg). Files named below lie next to the app.

| Component | Ships as | Version source | Licence | Project |
|---|---|---|---|---|
| libvips and the libraries built into it (librsvg, pango, GLib, cairo, libheif and others) | `libvips-42.dll` | NuGet `NetVips.Native`; each library's version in the package's `versions.json` | LGPL-3.0-or-later and others: `libvips-THIRD-PARTY-NOTICES.md` | https://github.com/libvips/libvips · https://github.com/kleisauke/libvips-packaging |
| NetVips | in `Curio.App.exe` | NuGet `NetVips` | MIT | https://github.com/kleisauke/net-vips |
| Skia, SkiaSharp | `libSkiaSharp.dll` | NuGet `SkiaSharp` (through `Avalonia.Desktop`) | BSD-3-Clause (Skia), MIT (SkiaSharp): `SkiaSharp-HarfBuzzSharp-THIRD-PARTY-NOTICES.txt` | https://skia.org · https://github.com/mono/SkiaSharp |
| HarfBuzz, HarfBuzzSharp | `libHarfBuzzSharp.dll` | NuGet `HarfBuzzSharp` (through `Avalonia.Desktop`) | MIT ("Old MIT", HarfBuzz; MIT, HarfBuzzSharp): `SkiaSharp-HarfBuzzSharp-THIRD-PARTY-NOTICES.txt` | https://harfbuzz.github.io · https://github.com/mono/SkiaSharp |
| ANGLE | `av_libglesv2.dll` | NuGet `Avalonia.Angle.Windows.Natives` | BSD-3-Clause: `ANGLE-LICENSE.txt` | https://chromium.googlesource.com/angle/angle |
| SQLite | `e_sqlite3.dll` | NuGet `SQLitePCLRaw.lib.e_sqlite3` (through `Microsoft.Data.Sqlite`) | public domain | https://sqlite.org |
| SQLitePCLRaw | in `Curio.App.exe` | NuGet (through `Microsoft.Data.Sqlite`) | Apache-2.0 | https://github.com/ericsink/SQLitePCL.raw |
| Microsoft.Data.Sqlite | in `Curio.App.exe` | NuGet `Microsoft.Data.Sqlite` | MIT | https://github.com/dotnet/efcore |
| Avalonia, with MicroCom and Tmds.DBus.Protocol | in `Curio.App.exe` | NuGet `Avalonia` | MIT | https://github.com/AvaloniaUI/Avalonia |
| Inter typeface | in `Curio.App.exe` | NuGet `Avalonia.Fonts.Inter` | SIL Open Font License 1.1 | https://github.com/rsms/inter |
| CommunityToolkit.Mvvm | in `Curio.App.exe` | NuGet `CommunityToolkit.Mvvm` | MIT | https://github.com/CommunityToolkit/dotnet |
| .NET runtime and libraries | in `Curio.App.exe` (NativeAOT) | `global.json` (SDK) | MIT | https://github.com/dotnet/runtime |
| FFmpeg, with dav1d, libjxl, Highway, Brotli, Little CMS, zlib and the mingw-w64 runtime | `ffmpeg.exe`, `ffprobe.exe` | `scripts/ffmpeg/versions.sh` | LGPL-2.1-or-later and others: `ffmpeg-LICENSES.txt`; sources in `ffmpeg-SOURCE.txt` | https://ffmpeg.org |
