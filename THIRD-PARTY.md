# Third-party software in Curio

What the published Windows app ships besides Curio itself. Versions are pinned in `Directory.Packages.props` (NuGet
packages) and `scripts/ffmpeg/versions.sh` (ffmpeg). Files named below lie next to the app.

| Component | Ships as | Version source | Licence | Project |
|---|---|---|---|---|
| libvips and the libraries built into it (librsvg, pango, GLib, cairo, libheif and others) | `libvips-42.dll` | NuGet `NetVips.Native`; each library's version in the package's `versions.json` | LGPL-3.0-or-later and others: `libvips-THIRD-PARTY-NOTICES.md` | https://github.com/libvips/libvips · https://github.com/kleisauke/libvips-packaging |
| NetVips | in `Curio.exe` | NuGet `NetVips` | MIT | https://github.com/kleisauke/net-vips |
| Skia, SkiaSharp | `libSkiaSharp.dll` | NuGet `SkiaSharp` (through `Avalonia.Desktop`) | BSD-3-Clause (Skia), MIT (SkiaSharp): `SkiaSharp-HarfBuzzSharp-THIRD-PARTY-NOTICES.txt` | https://skia.org · https://github.com/mono/SkiaSharp |
| HarfBuzz, HarfBuzzSharp | `libHarfBuzzSharp.dll` | NuGet `HarfBuzzSharp` (through `Avalonia.Desktop`) | MIT ("Old MIT", HarfBuzz; MIT, HarfBuzzSharp): `SkiaSharp-HarfBuzzSharp-THIRD-PARTY-NOTICES.txt` | https://harfbuzz.github.io · https://github.com/mono/SkiaSharp |
| ANGLE | `av_libglesv2.dll` | NuGet `Avalonia.Angle.Windows.Natives` | BSD-3-Clause: `ANGLE-LICENSE.txt` | https://chromium.googlesource.com/angle/angle |
| SQLite | `e_sqlite3.dll` | NuGet `SQLitePCLRaw.lib.e_sqlite3` (through `Microsoft.Data.Sqlite`) | public domain | https://sqlite.org |
| SQLitePCLRaw | in `Curio.exe` | NuGet (through `Microsoft.Data.Sqlite`) | Apache-2.0 | https://github.com/ericsink/SQLitePCL.raw |
| Microsoft.Data.Sqlite | in `Curio.exe` | NuGet `Microsoft.Data.Sqlite` | MIT | https://github.com/dotnet/efcore |
| Avalonia, with MicroCom and Tmds.DBus.Protocol | in `Curio.exe` | NuGet `Avalonia` | MIT | https://github.com/AvaloniaUI/Avalonia |
| Golos Text typeface | in `Curio.exe` | `src/Curio.App/Assets/Fonts` ([Fonts](#fonts)) | SIL Open Font License 1.1, [below](#sil-open-font-license-11) | https://github.com/googlefonts/golos-text |
| Velopack | in `Curio.exe` | NuGet `Velopack` | MIT, [below](#velopacks-mit-licence) | https://github.com/velopack/velopack |
| CommunityToolkit.Mvvm | in `Curio.exe` | NuGet `CommunityToolkit.Mvvm` | MIT | https://github.com/CommunityToolkit/dotnet |
| .NET runtime and libraries | in `Curio.exe` (NativeAOT) | `global.json` (SDK) | MIT | https://github.com/dotnet/runtime |
| FFmpeg, with dav1d, libjxl, Highway, Brotli, Little CMS, zlib and the mingw-w64 runtime | `ffmpeg.exe`, `ffprobe.exe` | `scripts/ffmpeg/versions.sh` | LGPL-2.1-or-later and others: `ffmpeg-LICENSES.txt`; sources in `ffmpeg-SOURCE.txt` | https://ffmpeg.org |

The app icon (`Assets/curio.ico`), the icons, the logo, the folder icon and the empty pages' drawings were made for
Curio. The artworks in the README's pictures are public domain (Cleveland Museum of Art, CC0); they are not shipped.

## Velopack's MIT licence

As in the repository of version 1.2.161; the NuGet package carries no licence file.

```text
Copyright © 2021 Caelan Sayler
Copyright © 2024 Velopack Ltd.

Permission is hereby granted,  free of charge,  to any person obtaining a
copy of this software and associated documentation files (the "Software"),
to deal in the Software without restriction, including without limitation
the rights to  use, copy, modify, merge, publish, distribute, sublicense,
and/or sell copies of the Software, and to permit persons to whom the
Software is furnished to do so, subject to the following conditions:

The above copyright notice and this permission notice shall be included in
all copies or substantial portions of the Software.

THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND, EXPRESS OR
IMPLIED, INCLUDING BUT NOT LIMITED TO THE WARRANTIES OF MERCHANTABILITY,
FITNESS FOR A PARTICULAR PURPOSE AND NONINFRINGEMENT. IN NO EVENT SHALL THE
AUTHORS OR COPYRIGHT HOLDERS BE LIABLE FOR ANY CLAIM, DAMAGES OR OTHER
LIABILITY, WHETHER IN AN ACTION OF CONTRACT, TORT OR OTHERWISE, ARISING
FROM, OUT OF OR IN CONNECTION WITH THE SOFTWARE OR THE USE OR OTHER
DEALINGS IN THE SOFTWARE.
```

## Fonts

Static TTF files as Google Fonts serves them, not subset and not changed.

**Golos Text 2.004.** Copyright 2019 The Golos Text Project Authors (https://github.com/googlefonts/golos-text)

| File | SHA-256 |
|---|---|
| `GolosText-400.ttf` | `7c255885e99e7df35f846074e6b780ee166a725e565e3a67f760dd12f4e5b77a` |
| `GolosText-500.ttf` | `6dd89b893d2534ebb655520f2a1ac9258007af1a0daf4b8a32763f13b47fad4a` |
| `GolosText-600.ttf` | `1d38fc3b3f03e9f22003bbf360e4cd58e8890f81e65f9a98b3773a0199ba4354` |
| `GolosText-700.ttf` | `8b9ab44deba060e3f7a1a60bd2d8b19c4bab581e85c2e1f150a1e73a4f6aa8b4` |

## SIL Open Font License 1.1

```text
-----------------------------------------------------------
SIL OPEN FONT LICENSE Version 1.1 - 26 February 2007
-----------------------------------------------------------

PREAMBLE
The goals of the Open Font License (OFL) are to stimulate worldwide
development of collaborative font projects, to support the font creation
efforts of academic and linguistic communities, and to provide a free and
open framework in which fonts may be shared and improved in partnership
with others.

The OFL allows the licensed fonts to be used, studied, modified and
redistributed freely as long as they are not sold by themselves. The
fonts, including any derivative works, can be bundled, embedded, 
redistributed and/or sold with any software provided that any reserved
names are not used by derivative works. The fonts and derivatives,
however, cannot be released under any other type of license. The
requirement for fonts to remain under this license does not apply
to any document created using the fonts or their derivatives.

DEFINITIONS
"Font Software" refers to the set of files released by the Copyright
Holder(s) under this license and clearly marked as such. This may
include source files, build scripts and documentation.

"Reserved Font Name" refers to any names specified as such after the
copyright statement(s).

"Original Version" refers to the collection of Font Software components as
distributed by the Copyright Holder(s).

"Modified Version" refers to any derivative made by adding to, deleting,
or substituting -- in part or in whole -- any of the components of the
Original Version, by changing formats or by porting the Font Software to a
new environment.

"Author" refers to any designer, engineer, programmer, technical
writer or other person who contributed to the Font Software.

PERMISSION & CONDITIONS
Permission is hereby granted, free of charge, to any person obtaining
a copy of the Font Software, to use, study, copy, merge, embed, modify,
redistribute, and sell modified and unmodified copies of the Font
Software, subject to the following conditions:

1) Neither the Font Software nor any of its individual components,
in Original or Modified Versions, may be sold by itself.

2) Original or Modified Versions of the Font Software may be bundled,
redistributed and/or sold with any software, provided that each copy
contains the above copyright notice and this license. These can be
included either as stand-alone text files, human-readable headers or
in the appropriate machine-readable metadata fields within text or
binary files as long as those fields can be easily viewed by the user.

3) No Modified Version of the Font Software may use the Reserved Font
Name(s) unless explicit written permission is granted by the corresponding
Copyright Holder. This restriction only applies to the primary font name as
presented to the users.

4) The name(s) of the Copyright Holder(s) or the Author(s) of the Font
Software shall not be used to promote, endorse or advertise any
Modified Version, except to acknowledge the contribution(s) of the
Copyright Holder(s) and the Author(s) or with their explicit written
permission.

5) The Font Software, modified or unmodified, in part or in whole,
must be distributed entirely under this license, and must not be
distributed under any other license. The requirement for fonts to
remain under this license does not apply to any document created
using the Font Software.

TERMINATION
This license becomes null and void if any of the above conditions are
not met.

DISCLAIMER
THE FONT SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND,
EXPRESS OR IMPLIED, INCLUDING BUT NOT LIMITED TO ANY WARRANTIES OF
MERCHANTABILITY, FITNESS FOR A PARTICULAR PURPOSE AND NONINFRINGEMENT
OF COPYRIGHT, PATENT, TRADEMARK, OR OTHER RIGHT. IN NO EVENT SHALL THE
COPYRIGHT HOLDER BE LIABLE FOR ANY CLAIM, DAMAGES OR OTHER LIABILITY,
INCLUDING ANY GENERAL, SPECIAL, INDIRECT, INCIDENTAL, OR CONSEQUENTIAL
DAMAGES, WHETHER IN AN ACTION OF CONTRACT, TORT OR OTHERWISE, ARISING
FROM, OUT OF THE USE OR INABILITY TO USE THE FONT SOFTWARE OR FROM
OTHER DEALINGS IN THE FONT SOFTWARE.
```
