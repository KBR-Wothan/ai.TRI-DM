# Third-party notices

ai.TRI DATAmanager ships the following third-party libraries in its program folder (`ai.TRI`). The license of each package was
taken from its NuGet package metadata (`license` element of the `.nuspec`, or the license file in the package). The .NET runtime
itself is not shipped (the program is framework-dependent).

Every file in the program folder is either part of ai.TRI itself (`ai.TRI.exe`, `ai.TRI.dll`, `Aitri.Core.dll`, `Aitri.Ki.dll`,
`Aitri.Documents.dll`, `Aitri.Index.dll`, `Aitri.Mcp.dll` (the MCP server, an own implementation without a third-party MCP library),
`Aitri.Pdf.dll`, `Aitri.Platform.Windows.dll`, `Aitri.Resilienz.dll`, `ai.TRI.deps.json`, `ai.TRI.runtimeconfig.json`, the document
reading process `aitri-docreader.exe` with `aitri-docreader.dll`, `aitri-docreader.deps.json` and `aitri-docreader.runtimeconfig.json`,
the PDF checking process `aitri-pdftool.exe` with `aitri-pdftool.dll`, `aitri-pdftool.deps.json` and `aitri-pdftool.runtimeconfig.json`,
`LICENSE`, `README.md`, this file) or named in this document; the release build (`build.cmd release`) fails otherwise. Used only while
building and not shipped: `Avalonia.BuildServices`, the Linux, macOS and WebAssembly native assets of SkiaSharp and HarfBuzzSharp
(including `SkiaSharp.NativeAssets.Linux.NoDependencies`), the Linux and macOS native assets of PDFium (`bblanchon.PDFium.Linux`,
`bblanchon.PDFium.macOS`), and the parts `PdfSharp.WPFonts`, `PdfSharp.Quality` and `PdfSharp.Snippets` of the package `PDFsharp`
(see below).

| Package (version) | Files in the program folder | License | Copyright | Source |
|---|---|---|---|---|
| Avalonia (12.2.1) | Avalonia.dll, Avalonia.Base.dll, Avalonia.Controls.dll, Avalonia.DesignerSupport.dll, Avalonia.Dialogs.dll, Avalonia.Markup.dll, Avalonia.Markup.Xaml.dll, Avalonia.Metal.dll, Avalonia.MicroCom.dll, Avalonia.OpenGL.dll, Avalonia.Vulkan.dll | MIT | Copyright 2013-2026 © The AvaloniaUI Project | https://github.com/AvaloniaUI/Avalonia |
| Avalonia.Desktop (12.2.1) | Avalonia.Desktop.dll | MIT | Copyright 2013-2026 © The AvaloniaUI Project | https://github.com/AvaloniaUI/Avalonia |
| Avalonia.Win32 (12.2.1) | Avalonia.Win32.dll, Avalonia.Win32.Automation.dll | MIT | Copyright 2013-2026 © The AvaloniaUI Project | https://github.com/AvaloniaUI/Avalonia |
| Avalonia.Skia (12.2.1) | Avalonia.Skia.dll | MIT | Copyright 2013-2026 © The AvaloniaUI Project | https://github.com/AvaloniaUI/Avalonia |
| Avalonia.HarfBuzz (12.2.1) | Avalonia.HarfBuzz.dll | MIT | Copyright 2013-2026 © The AvaloniaUI Project | https://github.com/AvaloniaUI/Avalonia |
| Avalonia.Themes.Fluent (12.2.1) | Avalonia.Themes.Fluent.dll | MIT | Copyright 2013-2026 © The AvaloniaUI Project | https://github.com/AvaloniaUI/Avalonia |
| Avalonia.Native (12.2.1) | Avalonia.Native.dll | MIT | Copyright 2013-2026 © The AvaloniaUI Project | https://github.com/AvaloniaUI/Avalonia |
| Avalonia.X11 (12.2.1) | Avalonia.X11.dll | MIT | Copyright 2013-2026 © The AvaloniaUI Project | https://github.com/AvaloniaUI/Avalonia |
| Avalonia.FreeDesktop (12.2.1) | Avalonia.FreeDesktop.dll | MIT | Copyright 2013-2026 © The AvaloniaUI Project | https://github.com/AvaloniaUI/Avalonia |
| Avalonia.FreeDesktop.AtSpi (12.2.1) | Avalonia.FreeDesktop.AtSpi.dll | MIT | Copyright 2013-2026 © The AvaloniaUI Project | https://github.com/AvaloniaUI/Avalonia |
| Avalonia.Remote.Protocol (12.2.1) | Avalonia.Remote.Protocol.dll | MIT | Copyright 2013-2026 © The AvaloniaUI Project | https://github.com/AvaloniaUI/Avalonia |
| Avalonia.Angle.Windows.Natives (2.1.27548.20260419) | av_libglesv2.dll (ANGLE) | BSD-3-Clause (ANGLE license, see below) | Copyright 2018 The ANGLE Project Authors | https://github.com/AvaloniaUI/angle |
| SkiaSharp (3.119.4) | SkiaSharp.dll | MIT | Copyright (c) 2015-2016 Xamarin, Inc.; Copyright (c) 2017-2018 Microsoft Corporation | https://github.com/mono/SkiaSharp |
| SkiaSharp.NativeAssets.Win32 (3.119.4) | libSkiaSharp.dll | MIT; contains Skia (BSD-3-Clause) and further components, see `licenses/SkiaSharp-HarfBuzzSharp-THIRD-PARTY-NOTICES.txt` | Copyright (c) 2015-2016 Xamarin, Inc.; Copyright (c) 2017-2018 Microsoft Corporation | https://github.com/mono/SkiaSharp |
| HarfBuzzSharp (8.3.1.3) | HarfBuzzSharp.dll | MIT | Copyright (c) 2015-2016 Xamarin, Inc.; Copyright (c) 2017-2018 Microsoft Corporation | https://github.com/mono/SkiaSharp |
| HarfBuzzSharp.NativeAssets.Win32 (8.3.1.3) | libHarfBuzzSharp.dll | MIT; contains HarfBuzz ("Old MIT"), see `licenses/SkiaSharp-HarfBuzzSharp-THIRD-PARTY-NOTICES.txt` | Copyright (c) 2015-2016 Xamarin, Inc.; Copyright (c) 2017-2018 Microsoft Corporation | https://github.com/mono/SkiaSharp |
| MicroCom.Runtime (0.11.7) | MicroCom.Runtime.dll | MIT | Copyright 2021 © Nikita Tsukanov | https://github.com/kekekeks/MicroCom |
| Tmds.DBus.Protocol (0.94.1) | Tmds.DBus.Protocol.dll | MIT | Copyright Tom Deseyn | https://github.com/tmds/Tmds.DBus |
| System.Security.Cryptography.ProtectedData (10.0.0) | System.Security.Cryptography.ProtectedData.dll | MIT | © Microsoft Corporation. All rights reserved. | https://github.com/dotnet/dotnet |
| Anthropic (13.19.0) | Anthropic.dll | Apache-2.0; parts from before the license change MIT (see below) | Copyright 2023 Anthropic, PBC. | https://github.com/anthropics/anthropic-sdk-csharp |
| Microsoft.Extensions.AI.Abstractions (10.5.1) | Microsoft.Extensions.AI.Abstractions.dll | MIT | © Microsoft Corporation. All rights reserved. | https://github.com/dotnet/extensions |
| PdfPig (0.1.16) | UglyToad.PdfPig.dll, UglyToad.PdfPig.Core.dll, UglyToad.PdfPig.DocumentLayoutAnalysis.dll, UglyToad.PdfPig.Fonts.dll, UglyToad.PdfPig.Package.dll, UglyToad.PdfPig.Tokenization.dll, UglyToad.PdfPig.Tokens.dll | Apache-2.0, with notices for PDFBox and Adobe material (see below) | Copyright (c) 2002-2007, www.pdfbox.org; Adobe Systems Incorporated (glyph lists, font metrics, CMaps); UglyToad and contributors | https://github.com/UglyToad/PdfPig |
| PDFtoImage (5.2.1) | PDFtoImage.dll | MIT | Copyright (c) 2021-2025 David Sungaila | https://github.com/sungaila/PDFtoImage |
| bblanchon.PDFium.Win32 (147.0.7690) | pdfium.dll (PDFium 147.0.7690.0) | Apache-2.0 (package); PDFium itself BSD-3-Clause and Apache-2.0, with further components, see `licenses/PDFium-LICENSES.txt` | Copyright © Benoît Blanchon 2017-2025 (package); Copyright 2014 The PDFium Authors | https://github.com/bblanchon/pdfium-binaries |
| DocumentFormat.OpenXml (3.5.1) | DocumentFormat.OpenXml.dll | MIT | © Microsoft Corporation. All rights reserved. | https://github.com/dotnet/Open-XML-SDK |
| DocumentFormat.OpenXml.Framework (3.5.1) | DocumentFormat.OpenXml.Framework.dll | MIT | © Microsoft Corporation. All rights reserved. | https://github.com/dotnet/Open-XML-SDK |
| System.IO.Packaging (10.0.2) | System.IO.Packaging.dll | MIT | © Microsoft Corporation. All rights reserved. | https://github.com/dotnet/dotnet |
| PDFsharp (6.2.4) | PdfSharp.dll, PdfSharp.System.dll, PdfSharp.Shared.dll, PdfSharp.BarCodes.dll, PdfSharp.Charting.dll, PdfSharp.Cryptography.dll | MIT (6.2.4 is the last version under MIT, see below) | Copyright (c) 2001-2026 empira Software GmbH, Troisdorf (Cologne Area), Germany | https://github.com/empira/PDFsharp |
| Microsoft.Extensions.Logging.Abstractions (8.0.3) | Microsoft.Extensions.Logging.Abstractions.dll | MIT | © Microsoft Corporation. All rights reserved. | https://github.com/dotnet/runtime |
| Microsoft.Extensions.DependencyInjection.Abstractions (8.0.2) | Microsoft.Extensions.DependencyInjection.Abstractions.dll | MIT | © Microsoft Corporation. All rights reserved. | https://github.com/dotnet/runtime |
| System.Security.Cryptography.Pkcs (10.0.16) | System.Security.Cryptography.Pkcs.dll | MIT | © Microsoft Corporation. All rights reserved. | https://github.com/dotnet/dotnet |
| Microsoft.Data.Sqlite.Core (10.0.16), via Microsoft.Data.Sqlite (10.0.16) | Microsoft.Data.Sqlite.dll | MIT | © Microsoft Corporation. All rights reserved. | https://github.com/dotnet/efcore |
| SQLitePCLRaw.core (2.1.14) | SQLitePCLRaw.core.dll | Apache-2.0 | Copyright 2014-2024 SourceGear, LLC | https://github.com/ericsink/SQLitePCL.raw |
| SQLitePCLRaw.bundle_e_sqlite3 (2.1.14) | SQLitePCLRaw.batteries_v2.dll | Apache-2.0 | Copyright 2014-2024 SourceGear, LLC | https://github.com/ericsink/SQLitePCL.raw |
| SQLitePCLRaw.provider.e_sqlite3 (2.1.14) | SQLitePCLRaw.provider.e_sqlite3.dll | Apache-2.0 | Copyright 2014-2024 SourceGear, LLC | https://github.com/ericsink/SQLitePCL.raw |
| SQLitePCLRaw.lib.e_sqlite3 (2.1.14) | e_sqlite3.dll (SQLite with FTS5, built by SQLitePCLRaw; the native builds for other platforms are not shipped) | Apache-2.0 (build); SQLite itself is in the public domain | Copyright 2014-2024 SourceGear, LLC; SQLite: public domain, https://sqlite.org/copyright.html | https://github.com/ericsink/SQLitePCL.raw |

The native libraries `libSkiaSharp.dll` and `libHarfBuzzSharp.dll` incorporate third-party material (Skia, HarfBuzz, FreeType,
libpng, zlib, ICU and others). Their notices, as published by Microsoft in the packages `SkiaSharp.NativeAssets.Win32` and
`HarfBuzzSharp.NativeAssets.Win32` (both packages carry the same file), are reproduced unchanged in
[`licenses/SkiaSharp-HarfBuzzSharp-THIRD-PARTY-NOTICES.txt`](licenses/SkiaSharp-HarfBuzzSharp-THIRD-PARTY-NOTICES.txt), which is
also part of the program folder.

`Anthropic.dll` is the official Anthropic SDK for C#. The package `Anthropic` 13.19.0 is licensed under the Apache License,
Version 2.0; code released before its change from the MIT License (version 13.0.0), and third-party contributions merged before
it, remain under the MIT License. Both license files of the package are reproduced unchanged in
[`licenses/Anthropic-LICENSE.txt`](licenses/Anthropic-LICENSE.txt) (Apache License 2.0) and
[`licenses/Anthropic-LICENSE-MIT.txt`](licenses/Anthropic-LICENSE-MIT.txt) (MIT), which are also part of the program folder. The
package contains no NOTICE file.

The PdfPig libraries (`UglyToad.PdfPig*.dll`) are licensed under the Apache License, Version 2.0. The package contains no license
file; the license file and the notice file of the PdfPig repository at the commit the package was built from (`a7bb356`) are
reproduced unchanged in [`licenses/PdfPig-LICENSE.txt`](licenses/PdfPig-LICENSE.txt) (Apache License 2.0, followed by the licenses
of the PDFBox and Adobe material it includes) and [`licenses/PdfPig-NOTICES.txt`](licenses/PdfPig-NOTICES.txt), which are also part
of the program folder.

`pdfium.dll` is PDFium, used through PDFtoImage to render PDF pages without a text layer as images. It incorporates third-party
material (Abseil, Anti-Grain Geometry, fast_float, FreeType, ICU, libjpeg-turbo, Little CMS, OpenJPEG, zlib). The package
`bblanchon.PDFium.Win32` carries no license file; the license texts of PDFium and of these components are reproduced in
[`licenses/PDFium-LICENSES.txt`](licenses/PDFium-LICENSES.txt) (which also states where they were taken from), which is also part
of the program folder. This software is based in part on the work of the Independent JPEG Group.

FreeType: `libSkiaSharp.dll` and `pdfium.dll` both contain the FreeType font engine (FreeType License, see the two license files
named above). This software is based in part on the work of the FreeType Team (https://freetype.org). Portions of this software are
copyright © 1996-2025 The FreeType Project (https://freetype.org). All rights reserved.

PDFsharp is used only by the PDF checking process `aitri-pdftool.exe` (inbox function). Version 6.2.4 is licensed under the MIT
License (`license` element of the `.nuspec`; the package contains no license file, the license file of the PDFsharp repository at the
tag `v6.2.4` carries the copyright line given in the table); from version 6.5.0 on, PDFsharp is offered under the AGPL-3.0 or a
commercial license, which is why ai.TRI pins exactly version 6.2.4 (`[6.2.4]` in `src/Aitri.Pdf/Aitri.Pdf.csproj`) and does not
update it. `PdfSharp.dll` contains the ICC profile `sRGB2014.icc` (Copyright
International Color Consortium, 2015), which under the ICC's license terms for its profiles "may be copied, distributed, embedded,
made, used, and sold without restriction" (https://registry.color.org/profile-library/#license). The package also contains `PdfSharp.WPFonts`
(six Segoe WP fonts from an early Windows Phone SDK, whose license is not stated in the package) and the development aids
`PdfSharp.Quality` and `PdfSharp.Snippets`, which depend on it; ai.TRI does not use them and they are not part of the program folder.
PDFsharp requires `System.Security.Cryptography.Pkcs` 8.0.1, which has known vulnerabilities (CVE-2026-70162, CVE-2026-84008);
ai.TRI ships the fixed version 10.0.16 instead.

## Tesseract OCR (tools/tesseract)

The tool folder `tools/tesseract` of the program folder is used by the inbox function to recognize the text of scanned PDF pages. It
is not built from this repository: it is the package `tesseract-5.5.5-win-x64.zip` (SHA-256
`25c82373563cc03c94b91b9e2434c786dbe9ab730fb2559c28c835514f0f6603`) of the tools release `tools-tesseract-5.5.5-r2`
(https://github.com/KBR-Wothan/ai.TRI-DM/releases/tag/tools-tesseract-5.5.5-r2), built by the workflow
`.github/workflows/build-tesseract.yml` with vcpkg as one static `tesseract.exe` (Visual C++ runtime linked statically, no
further DLLs) from the ports listed below, plus the language data. `tools/tesseract/VERSION.txt` states the exact versions, the
vcpkg commit and the commits of the language data. The license text of every part is part of the program folder; each file of
the folder is named here with its full path.

| Part (version) | Files in the program folder | License | License file | Source |
|---|---|---|---|---|
| Tesseract OCR (5.5.5) | tools/tesseract/tesseract.exe | Apache-2.0 | tools/tesseract/licenses/tesseract-copyright.txt | https://github.com/tesseract-ocr/tesseract |
| Leptonica (1.87.0) | statically contained in tools/tesseract/tesseract.exe | BSD-2-Clause | tools/tesseract/licenses/leptonica-copyright.txt | https://github.com/DanBloomberg/leptonica |
| libtiff (4.7.2) | statically contained in tools/tesseract/tesseract.exe | libtiff license (BSD-style) | tools/tesseract/licenses/tiff-copyright.txt | https://libtiff.gitlab.io/libtiff/ |
| libpng (1.6.59) | statically contained in tools/tesseract/tesseract.exe | libpng-2.0 (PNG Reference Library License version 2) | tools/tesseract/licenses/libpng-copyright.txt | https://www.libpng.org/pub/png/libpng.html |
| zlib (1.4) | statically contained in tools/tesseract/tesseract.exe | Zlib | tools/tesseract/licenses/zlib-copyright.txt | https://zlib.net |
| libjpeg-turbo (3.2.1) | statically contained in tools/tesseract/tesseract.exe | BSD-3-Clause AND IJG | tools/tesseract/licenses/libjpeg-turbo-copyright.txt | https://libjpeg-turbo.org |
| giflib (6.1.3) | statically contained in tools/tesseract/tesseract.exe | MIT | tools/tesseract/licenses/giflib-copyright.txt | https://giflib.sourceforge.net |
| libwebp (1.6.0) | statically contained in tools/tesseract/tesseract.exe | BSD-3-Clause (the file also contains Google's patent grant) | tools/tesseract/licenses/libwebp-copyright.txt | https://chromium.googlesource.com/webm/libwebp |
| OpenJPEG (2.5.4) | statically contained in tools/tesseract/tesseract.exe | BSD-2-Clause | tools/tesseract/licenses/openjpeg-copyright.txt | https://www.openjpeg.org |
| Tesseract language data `deu`, `eng` (tessdata_best) | tools/tesseract/tessdata/deu.traineddata, tools/tesseract/tessdata/eng.traineddata | Apache-2.0 | tools/tesseract/licenses/tessdata_best-LICENSE.txt | https://github.com/tesseract-ocr/tessdata_best |
| Tesseract orientation data `osd` (tessdata) | tools/tesseract/tessdata/osd.traineddata | Apache-2.0 | tools/tesseract/licenses/tessdata-LICENSE.txt | https://github.com/tesseract-ocr/tessdata |

The version file of the package is `tools/tesseract/VERSION.txt`. Its folder `tools/tesseract/licenses` holds the license files named
in the table, the Apache License 2.0 of Tesseract and of the language data among them. The copyright notices are those of the
license files. The Tesseract package built for ai.TRI contains no code licensed under the GPL or LGPL.

## rclone (tools/rclone.exe)

The tool `tools/rclone.exe` of the program folder is used by the functions "Daten verteilen" (mirror jobs) and, later, "Sichern" to
copy files to local, network and cloud targets. It is the unmodified `rclone.exe` of the official package
`rclone-v1.76.0-windows-amd64.zip` (https://downloads.rclone.org/v1.76.0/), checked against the SHA-256 in `tools/get-rclone.ps1`.

| Part (version) | Files in the program folder | License | Copyright | Source |
|---|---|---|---|---|
| rclone (1.76.0) | tools/rclone.exe | MIT, see `licenses/rclone-COPYING.txt` | Copyright (C) 2019 by Nick Craig-Wood https://www.craig-wood.com/nick/ | https://github.com/rclone/rclone |

`rclone.exe` is a Go program and statically contains the Go modules it depends on, each under its own license (listed in `go.mod` of
the rclone repository at the tag `v1.76.0`); among them are modules under BSD-2-Clause, BSD-3-Clause, MIT, Apache-2.0, ISC and
MPL-2.0. The source of every module is available from the address given there.

## restic (tools/restic.exe)

The tool `tools/restic.exe` of the program folder is used by the function "Sichern" for encrypted backup targets (restic
repositories). It is the unmodified `restic.exe` of the official package `restic_0.20.0_windows_amd64.zip`
(https://github.com/restic/restic/releases/tag/v0.20.0), checked against the SHA-256 in `tools/get-restic.ps1`.

| Part (version) | Files in the program folder | License | Copyright | Source |
|---|---|---|---|---|
| restic (0.20.0) | tools/restic.exe | BSD-2-Clause, see `licenses/restic-LICENSE.txt` | Copyright (c) 2014, Alexander Neumann | https://github.com/restic/restic |

`restic.exe` is a Go program and statically contains the Go modules it depends on, each under its own license (listed in `go.mod`
of the restic repository at the tag `v0.20.0`). The source of every module is available from the address given there.

## MIT License

Applies to the packages marked "MIT" above, each with its own copyright line from the table.

```
Permission is hereby granted, free of charge, to any person obtaining a copy
of this software and associated documentation files (the "Software"), to deal
in the Software without restriction, including without limitation the rights
to use, copy, modify, merge, publish, distribute, sublicense, and/or sell
copies of the Software, and to permit persons to whom the Software is
furnished to do so, subject to the following conditions:

The above copyright notice and this permission notice shall be included in all
copies or substantial portions of the Software.

THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND, EXPRESS OR
IMPLIED, INCLUDING BUT NOT LIMITED TO THE WARRANTIES OF MERCHANTABILITY,
FITNESS FOR A PARTICULAR PURPOSE AND NONINFRINGEMENT. IN NO EVENT SHALL THE
AUTHORS OR COPYRIGHT HOLDERS BE LIABLE FOR ANY CLAIM, DAMAGES OR OTHER
LIABILITY, WHETHER IN AN ACTION OF CONTRACT, TORT OR OTHERWISE, ARISING FROM,
OUT OF OR IN CONNECTION WITH THE SOFTWARE OR THE USE OR OTHER DEALINGS IN THE
SOFTWARE.
```

## ANGLE (av_libglesv2.dll)

License file of the package `Avalonia.Angle.Windows.Natives` 2.1.27548.20260419:

```
// Copyright 2018 The ANGLE Project Authors.
// All rights reserved.
//
// Redistribution and use in source and binary forms, with or without
// modification, are permitted provided that the following conditions
// are met:
//
//     Redistributions of source code must retain the above copyright
//     notice, this list of conditions and the following disclaimer.
//
//     Redistributions in binary form must reproduce the above
//     copyright notice, this list of conditions and the following
//     disclaimer in the documentation and/or other materials provided
//     with the distribution.
//
//     Neither the name of TransGaming Inc., Google Inc., 3DLabs Inc.
//     Ltd., nor the names of their contributors may be used to endorse
//     or promote products derived from this software without specific
//     prior written permission.
//
// THIS SOFTWARE IS PROVIDED BY THE COPYRIGHT HOLDERS AND CONTRIBUTORS
// "AS IS" AND ANY EXPRESS OR IMPLIED WARRANTIES, INCLUDING, BUT NOT
// LIMITED TO, THE IMPLIED WARRANTIES OF MERCHANTABILITY AND FITNESS
// FOR A PARTICULAR PURPOSE ARE DISCLAIMED. IN NO EVENT SHALL THE
// COPYRIGHT OWNER OR CONTRIBUTORS BE LIABLE FOR ANY DIRECT, INDIRECT,
// INCIDENTAL, SPECIAL, EXEMPLARY, OR CONSEQUENTIAL DAMAGES (INCLUDING,
// BUT NOT LIMITED TO, PROCUREMENT OF SUBSTITUTE GOODS OR SERVICES;
// LOSS OF USE, DATA, OR PROFITS; OR BUSINESS INTERRUPTION) HOWEVER
// CAUSED AND ON ANY THEORY OF LIABILITY, WHETHER IN CONTRACT, STRICT
// LIABILITY, OR TORT (INCLUDING NEGLIGENCE OR OTHERWISE) ARISING IN
// ANY WAY OUT OF THE USE OF THIS SOFTWARE, EVEN IF ADVISED OF THE
// POSSIBILITY OF SUCH DAMAGE.
```
