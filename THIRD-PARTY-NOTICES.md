# Third-party notices

SalPDF itself is Copyright (C) 2026 SalSoftware and licensed under AGPL-3.0-or-later (see `LICENSE`).
It uses the third-party components below. Each stays the property of its copyright holders and keeps its own license.
`tools/LicenseCheck` verifies in CI that every NuGet package (direct and transitive) is on the AGPL-compatible allowlist.

## Distributed with the application

These files are shipped with every installer (`LICENSE`, `THIRD-PARTY-NOTICES.md` next to the executable).
The Windows setup wizard (`SalPDF-<rid>-<version>-Installer.exe`, `src/SalPDF.Setup`) is one file made of the components listed
below (Avalonia, SkiaSharp, HarfBuzzSharp, ANGLE, Inter, CommunityToolkit.Mvvm, .NET) plus the Velopack Setup.exe it installs.

### Native PDF engine `salpdf_mupdf` (one library per RID, built from source in CI)

Built by `native/build-mupdf.sh` / `native/build-mupdf-windows.ps1`; `BUILDINFO.txt` next to each build records the
MuPDF tag and commit, the compiler, the font flags, the patches and SHA-256 sums. MuPDF is modified only by the patches in
`native/patches` (AGPL-3.0, like MuPDF; each file says what it changes and why).

| Component | Version | License | Source | Purpose |
|---|---|---|---|---|
| SalPDF C layer `native/shim/salpdf_mupdf.c` | this repository | AGPL-3.0-or-later | this repository | Bridge between .NET and MuPDF |
| MuPDF | 1.28.7 (`7f219ad862f17bb33eb1f4f716a8c03c1b588d9e`) | AGPL-3.0 | https://github.com/ArtifexSoftware/mupdf | Rendering, text, editing, encryption, redaction, compression (patched: `native/patches`) |
| FreeType (in MuPDF) | as pinned by MuPDF | FTL (chosen option of FTL / GPL-2.0) | `thirdparty/freetype` | Font rasterising. Portions of this software are copyright © The FreeType Project (https://freetype.org). All rights reserved. |
| HarfBuzz (in MuPDF) | as pinned by MuPDF | MIT ("Old MIT") | `thirdparty/harfbuzz` | Text shaping |
| jbig2dec (in MuPDF) | as pinned by MuPDF | AGPL-3.0 | `thirdparty/jbig2dec` | JBIG2 images |
| extract (in MuPDF) | as pinned by MuPDF | AGPL-3.0 | `thirdparty/extract` | Document extraction helpers |
| Little CMS (lcms2mt, in MuPDF) | as pinned by MuPDF | MIT | `thirdparty/lcms2` | Colour management |
| OpenJPEG (in MuPDF) | as pinned by MuPDF | BSD-2-Clause | `thirdparty/openjpeg` | JPEG 2000 images |
| libjpeg (IJG, in MuPDF) | as pinned by MuPDF | IJG | `thirdparty/libjpeg` | JPEG images. This software is based in part on the work of the Independent JPEG Group. |
| zlib (in MuPDF) | as pinned by MuPDF | Zlib | `thirdparty/zlib` | Compression |
| Brotli (in MuPDF) | as pinned by MuPDF | MIT | `thirdparty/brotli` | Compression |
| MuJS (in MuPDF) | as pinned by MuPDF | ISC | `thirdparty/mujs` | PDF JavaScript |
| Gumbo (in MuPDF) | as pinned by MuPDF | Apache-2.0 | `thirdparty/gumbo-parser` | HTML parsing |
| cmark-gfm (in MuPDF) | as pinned by MuPDF | BSD-2-Clause | `thirdparty/cmark-gfm` | Markdown parsing |
| Tesseract (in MuPDF) | as pinned by MuPDF | Apache-2.0 | `thirdparty/tesseract` | OCR of scanned pages (edit text on scans, conversion of scans) |
| Leptonica (in MuPDF) | as pinned by MuPDF | BSD-2-Clause | `thirdparty/leptonica` | Image handling for Tesseract |
| zxing-cpp, Zint (Windows build of MuPDF only) | as pinned by MuPDF | Apache-2.0, BSD-3-Clause | `thirdparty/*` | Linked by MuPDF's Windows project (barcodes); unused code is removed by the linker |
| Built-in fonts (URW base 35, Noto, Source Han, Droid Sans Fallback) | as pinned by MuPDF | OFL-1.1 (URW, Noto, Source Han), Apache-2.0 (Droid) | `resources/fonts` | Substitutes for fonts a PDF does not embed. Trimmed with `TOFU_CJK_EXT TOFU_EMOJI TOFU_HISTORIC TOFU_SIL` |

### OCR language data (`tessdata/` next to the executable)

Downloaded by `packaging/fetch-tessdata.sh` and checked against pinned SHA-256 sums (the application also refuses any
other file). The same files as SalPDF 0.28.

| Component | Version | License | Source | Purpose |
|---|---|---|---|---|
| tessdata_fast `ind.traineddata`, `eng.traineddata` | 4.1.0 | Apache-2.0 | https://github.com/tesseract-ocr/tessdata_fast | Indonesian and English OCR models |
| Inter (font, subsets embedded in the practice documents in `guide/samples`) | 3.019 | OFL-1.1 | https://github.com/rsms/inter | Practice documents of the guide |

### .NET packages (all verified by `tools/LicenseCheck`; versions in `Directory.Packages.props`)

| Component | Version | License | Purpose |
|---|---|---|---|
| Avalonia (`Avalonia`, `.Desktop`, `.Themes.Fluent`, `.Win32`, `.X11`, `.Native`, `.FreeDesktop`, `.Skia`, `.HarfBuzz`, `.Remote.Protocol`) | 12.2.1 | MIT | Cross-platform UI |
| Avalonia.Fonts.Inter (Inter font) | 12.2.1 | MIT (package), OFL-1.1 (font) | UI font |
| Avalonia.Angle.Windows.Natives (ANGLE) | 2.1.27548.20260419 | BSD-3-Clause | GPU rendering on Windows |
| SkiaSharp, HarfBuzzSharp (+ native assets) | 3.119.4, 8.3.1.3 | MIT | 2D graphics and shaping |
| MicroCom.Runtime, Tmds.DBus.Protocol | 0.11.7, 0.94.1 | MIT | Avalonia platform interop |
| CommunityToolkit.Mvvm | 8.4.2 | MIT | MVVM source generators |
| Velopack (+ Newtonsoft.Json, Microsoft.Win32.Registry) | 1.2.161 | MIT | Installer hooks and updates |
| System.Drawing.Common (+ Microsoft.Win32.SystemEvents) | 10.0.14 | MIT | Windows printing (`PrintDocument`); not used on Linux/macOS |
| DocumentFormat.OpenXml (+ `.Framework`) | 3.5.1 | MIT | Writing Word, PowerPoint and Excel files (`SalPDF.Conversion`; also the benchmark readers and `tools/SalPDF.LegacyBaseline`) |
| PdfPig | 0.1.12 | Apache-2.0 | Text, image and path extraction of the "Exact" conversion (ADR-0002) |
| PDFsharp (+ System.Security.Cryptography.Pkcs 10.0.14, MIT) | 6.2.4 | MIT | Reading 0.28 text-edit metadata and page artwork in the "Exact" conversion (ADR-0002); Pkcs is also referenced by Core to check digital signatures (CMS, RFC 3161) |

## Development and build only (not distributed)

| Component | Version | License | Purpose |
|---|---|---|---|
| xUnit.net v3 (`xunit.v3`, `xunit.runner.visualstudio`) | 3.2.2 / 3.1.5 | Apache-2.0 | Unit tests |
| Avalonia.Headless.XUnit | 12.2.1 | MIT | Headless UI tests |
| Docnet.Core (bundles PDFium, BSD-3-Clause) | 2.6.0 | MIT | `tools/SalPDF.LegacyBaseline`: 0.28 page rendering |
| Avalonia.BuildServices | 12.0.0 | MIT | Pulled in by Avalonia at build time; sends anonymous build statistics unless `AVALONIA_TELEMETRY_OPTOUT=1` (set in CI). Nothing of it ships in the app |
| vpk (Velopack CLI, dotnet tool) | 1.2.161 | MIT | Builds the installers in CI |
| Microsoft.NET.ILLink.Tasks (.NET trimmer) | 10.0.12 | MIT | Trims the Windows setup wizard when it is published |
| Microsoft.NET.Test.Sdk and Microsoft.Testing.* | 17.14.1 / 1.9.1 | MIT | Test host |
