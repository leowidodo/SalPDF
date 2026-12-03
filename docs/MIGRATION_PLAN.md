# SalPDF — Rencana Migrasi ke Lintas Platform (Fase 1: Analisis & Perencanaan)

Tanggal: 2026-12-03 · Status: **DRAF, menunggu persetujuan pemilik project**
Project lama (READ-ONLY): `D:\Project\Codex\PDFSoftware` · Project baru: `D:\Project\ClaudeCode\SalPDF`

> Dokumen ini hanya berisi analisis dan rencana. Belum ada kode aplikasi yang ditulis.
> Beberapa keputusan penting **tidak bisa saya ambil sendiri**; lihat [§13 Pertanyaan](#13-pertanyaan-yang-butuh-keputusan-anda).
> Yang paling penting adalah **Q1 (lisensi MuPDF.NET)**, karena temuannya bertentangan dengan keputusan awal.

---

## Daftar isi

1. [Ringkasan eksekutif](#1-ringkasan-eksekutif)
2. [Kondisi project lama](#2-kondisi-project-lama)
3. [Bagian yang hanya jalan di Windows dan penggantinya](#3-bagian-yang-hanya-jalan-di-windows-dan-penggantinya)
4. [Pemetaan fitur ke library baru](#4-pemetaan-fitur-ke-library-baru)
5. [Temuan performa](#5-temuan-performa)
6. [Temuan akurasi konversi](#6-temuan-akurasi-konversi)
7. [Arsitektur target](#7-arsitektur-target)
8. [Tabel library dan lisensi](#8-tabel-library-dan-lisensi)
9. [Engine konversi yang bisa terus diperbaiki](#9-engine-konversi-yang-bisa-terus-diperbaiki)
10. [Benchmark dan regression gate](#10-benchmark-dan-regression-gate)
11. [Usulan fitur baru dan prioritas](#11-usulan-fitur-baru-dan-prioritas)
12. [Risiko](#12-risiko)
13. [Pertanyaan yang butuh keputusan Anda](#13-pertanyaan-yang-butuh-keputusan-anda)
14. [Roadmap bertahap](#14-roadmap-bertahap)

---

## 1. Ringkasan eksekutif

- Project lama adalah **SalPDF 0.28.0**: C# / **.NET 10**, UI **WPF**, sekitar 15.800 baris kode (termasuk XAML dan tests), 6 project.
  Logika PDF sudah sebagian terpisah dari UI (`SalPDF.Core`, `SalPDF.Conversion`, `SalPDF.Excel` menargetkan `net10.0` biasa).
  Ini memudahkan porting.
- Bagian Windows-only terkonsentrasi di `SalPDF.App`: WPF, COM **Office Interop** (Create PDF dari DOCX/PPTX/XLSX),
  `kernel32`/`user32` P/Invoke, Mutex + named pipe untuk single instance, `PrintDialog`, `ms-settings:`, `BitmapSource`/WIC untuk decode gambar.
- **Temuan kritis — lisensi MuPDF.NET.** MuPDF.NET versi terbaru (3.28.x s.d. 4.1.2) di NuGet memakai
  **Artifex Community License v1**, yang **melarang penggunaan komersial**. Lisensi itu **tidak kompatibel dengan AGPL-3.0**,
  karena menambah larangan. Paket native-nya juga hanya untuk Windows x64/x86 dan Linux x64/arm64/arm.
  **Tidak ada macOS, Android, atau iOS.** Jadi keputusan "MuPDF.NET sebagai engine utama" tidak bisa dijalankan apa adanya.
  Pustaka C **MuPDF** sendiri tetap **AGPL-3.0** (dual-license dengan komersial) dan bisa dipakai dengan binding kita sendiri.
  Rekomendasi dan alternatifnya ada di Q1.
- Konversi PDF→Word/PPT di aplikasi lama bersifat **fixed-layout**: gambar latar satu halaman penuh ditambah text box
  yang diposisikan absolut. Hasilnya mirip secara visual, tetapi teks tidak mengalir sebagai paragraf dan sulit diedit.
  Seluruh logikanya ada di satu file 3.171 baris dengan ratusan ambang "angka ajaib". Tidak ada corpus, golden output,
  atau skor akurasi. Hanya ada 51 unit test.
- Masalah performa utama:
  - dokumen dibuka ulang oleh PDFium **di setiap render halaman**;
  - semua render diserialkan oleh satu semaphore global;
  - konversi menyimpan PNG semua halaman di memori sampai akhir;
  - tidak ada pembatalan (cancellation) dan progress;
  - engine OCR dan hash model Tesseract dibuat ulang di setiap panggilan;
  - pengecekan password memindai file byte demi byte.
- Arsitektur yang diusulkan: `Core` (tanpa API OS) → `Engine` (abstraksi PDF dengan adapter native) → `Conversion`
  (pipeline modular, flag per kategori) → `UI` (Avalonia) → entry point `Desktop`/`Android`/`iOS`,
  ditambah `Api` opsional dan `Benchmark` dengan regression gate yang wajib lolos di setiap PR.

---

## 2. Kondisi project lama

### 2.1 Teknologi

| Aspek | Nilai |
|---|---|
| Bahasa | C# (LangVersion latest, Nullable enable, TreatWarningsAsErrors) |
| Framework | .NET 10 (SDK 10.0.401 terpasang di mesin ini) |
| UI | WPF (`net10.0-windows10.0.19041.0`, `win-x64`, self-contained, bukan single-file) |
| Installer | WiX 6 (MSI), ZIP portable, script tanda tangan kode (`sign-release.ps1`) |
| Lisensi lama | **"SalPDF Free Use License — All rights reserved"** (proprietary freeware), bukan open source |
| Versi | 0.28.0 (`Directory.Build.props`), riwayat di `CHANGELOG.md` dan `docs/changelog.json` |
| Git | **Tidak ada repository git** (audit lama menyebut tidak ada SHA/riwayat) |

### 2.2 Struktur

```text
PDFSoftware/
  SalPDF.sln, LeoPDF.sln (lama, nama produk sebelumnya)
  src/
    SalPDF.App/            WPF: MainWindow (1.174 baris code-behind), MainWindowViewModel (1.287 baris),
                           dialog, kontrol overlay teks, layanan (render worker terisolasi, Office COM, settings, crash diag)
    SalPDF.Core/           Sesi dokumen, PdfFileService (PDFsharp), PdfRenderService (Docnet/PDFium),
                           pencarian teks (PdfPig), editor teks native (regex atas content stream), PngEncoder
    SalPDF.Conversion/     PdfConversionService.cs (3.171 baris): Word & PowerPoint, NativeWordPage, NativePresentationPage
    SalPDF.Excel/          Pipeline Excel terpisah: layout analyzer, 2 writer (per halaman & terstruktur)
    SalPDF.Ocr.Tesseract/  Tesseract OCR + tessdata_fast eng/ind (dicek SHA-256)
  tests/
    SalPDF.Tests/          xUnit v3, 51 test (sesi dokumen, edit teks native, geometri Excel, range parser)
    SalPDF.DesktopChecks/  Pemeriksaan UI WPF (exe)
    LeoPDF.Tests/          Salinan lama test (nama produk sebelumnya)
  scripts/                 package-portable/installer/sign, benchmark (timing open/render), IconGenerator (WinForms)
  installer/               WiX Package.wxs
  artifacts/, output/, tmp/  ±332 file DOCX/XLSX/PPTX/PDF hasil QA dan dokumen sumber (lihat §12, risiko privasi)
```

### 2.3 Dependency lama dan lisensinya

| Paket | Versi | Fungsi | Lisensi | Lintas platform? |
|---|---|---|---|---|
| Docnet.Core (PDFium) | 2.6.0 | Render halaman | MIT / PDFium BSD-3 | Ada native win/linux/mac x64. **Tidak ada arm64 dan mobile.** |
| PDFsharp | 6.2.4 | Import/merge/split/rotate/enkripsi AES-256 | MIT | Ya (managed) |
| PdfPig | 0.1.12 | Ekstraksi teks, posisi, font, path | Apache-2.0 | Ya (managed) |
| DocumentFormat.OpenXml | 3.5.1 | Tulis DOCX/XLSX/PPTX | MIT | Ya |
| TesseractOCR (Sicos1977) | 5.5.2 | OCR | Apache-2.0 | **Native yang dibundel hanya Windows** (perlu diverifikasi di spike) |
| tessdata_fast eng/ind | 4.1.0 | Model OCR | Apache-2.0 | Ya (data) |
| System.Security.Cryptography.Pkcs | 10.0.14 | Override advisory transitive | MIT | Ya |
| Serilog + Sinks.File | 4.4.0 / 7.0.0 | Log | Apache-2.0 | Ya |
| xUnit v3, Test.Sdk | 3.2.1 / 17.14.1 | Test | Apache-2.0 / MIT | Ya |
| WiX Toolset | 6.0.2 | MSI | MS-RL | Windows saja (alat build) |

Semua dependency lama berlisensi permisif. Semuanya kompatibel dengan AGPL-3.0, dan tidak ada library berbayar atau trial.

---

## 3. Bagian yang hanya jalan di Windows dan penggantinya

| # | Lokasi (project lama) | Ketergantungan Windows | Pengganti lintas platform |
|---|---|---|---|
| W1 | `SalPDF.App` seluruhnya | WPF (XAML, `BitmapSource`, `Dispatcher`, `TransformedBitmap`) | **Avalonia UI 11** (`WriteableBitmap`, `Dispatcher.UIThread`), MVVM via CommunityToolkit.Mvvm |
| W2 | `ConvertToPdfService.ExportOffice` | COM Office Interop (`GetTypeFromProgID`, `Marshal.FinalReleaseComObject`, thread STA), butuh Microsoft Office terpasang | **LibreOffice headless** (`soffice --convert-to pdf`, MPL-2.0) sebagai alat eksternal opsional yang dideteksi. Alternatif: Office Interop tetap ada sebagai plugin khusus Windows. Lihat **Q5** |
| W3 | `ConvertToPdfService.WriteImages` | WIC `BitmapDecoder`/`PngBitmapEncoder`, multi-frame TIFF | **SkiaSharp** (MIT, sudah dipakai Avalonia) untuk PNG/JPEG/BMP/GIF/WebP. TIFF multi-halaman lewat engine PDF (MuPDF bisa membuka TIFF) atau LibTiff.NET (BSD) |
| W4 | `DocumentInstance` | `Mutex(@"Local\…")`, `NamedPipe`, P/Invoke `kernel32!GetNamedPipeServerProcessId`, `user32` (memunculkan jendela) | Lock file di direktori data aplikasi, ditambah `NamedPipe` .NET (di Unix otomatis memakai Unix domain socket). Aktivasi jendela lewat Avalonia `Window.Activate()`. Di macOS, membuka file lewat Apple Event (`IActivatableLifetime`/`UrlsOpened`) |
| W5 | `MainWindow` print | WPF `PrintDialog`, rasterisasi halaman | Avalonia tidak punya API cetak. Ekspor PDF sementara lalu serahkan ke OS: Windows (`ShellExecute "print"` atau dialog cetak Win32 lewat interop terisolasi), Linux/macOS (`lp`/CUPS, atau buka di viewer sistem). Lihat **Q9** |
| W6 | `App.xaml.cs` default app | `ms-settings:defaultapps` | Windows: tetap (di modul platform). Linux: file `.desktop` + MIME `application/pdf`. macOS: `CFBundleDocumentTypes` di `Info.plist` |
| W7 | `MainWindow` clipboard | `System.Windows.Clipboard` | `TopLevel.Clipboard` (Avalonia) |
| W8 | Ikon glyph `\uE8BB`, `\uE7C3` | Font Segoe MDL2 Assets (hanya Windows) | Ikon vektor (Path/SVG) di dalam aplikasi, misalnya Fluent System Icons (MIT) |
| W9 | `TextEditBitmapFactory`, `WatermarkBitmapFactory`, `NativeEditPreview` | Menggambar dengan WPF `DrawingVisual`/`RenderTargetBitmap` | SkiaSharp (`SKCanvas`), dijalankan di Core tanpa UI |
| W10 | `IsolatedPdfPreviewRenderer` | `Process.Start(Environment.ProcessPath)` dengan worker | Tetap bisa dipakai di desktop (Win/Linux/macOS). **Tidak bisa di iOS** (tidak boleh spawn proses) dan terbatas di Android. Buat abstraksi `IRenderHost` dengan implementasi in-process untuk mobile |
| W11 | Path & data aplikasi | `%LocalAppData%\SalPDF` | `Environment.SpecialFolder.LocalApplicationData` sudah lintas platform. Tambah konvensi macOS `~/Library/Application Support/SalPDF` dan Linux `$XDG_DATA_HOME`. Semua path dibangun dengan `Path.Combine`, tidak ada `\` literal |
| W12 | Tesseract native | DLL Windows dari paket TesseractOCR (dan VC++ Redistributable) | Build Tesseract/Leptonica sendiri per RID di CI, atau OCR via **ONNX Runtime** (model PaddleOCR, Apache-2.0) yang juga jalan di Android/iOS. Lihat §9.5 |
| W13 | Docnet.Core / PDFium | Native hanya x64 | Diganti engine baru (lihat Q1) dengan native untuk 6 RID desktop + Android + iOS |
| W14 | Installer | WiX MSI, `signtool`, Program Files, registrasi asosiasi `.pdf` | **Velopack** (Setup.exe + auto-update). MSI hanya jika diwajibkan. Linux: AppImage (Velopack) + .deb (nfpm). macOS: .app → .dmg (lihat Q6/Q7) |
| W15 | `scripts/*.ps1`, `IconGenerator` (WinForms) | PowerShell, WinForms | Script lintas platform (`dotnet` tool / PowerShell 7 di CI). Ikon dibuat dengan SkiaSharp |
| W16 | `SalPDF.DesktopChecks` | WPF | `Avalonia.Headless.XUnit` |
| W17 | `Process.Start(outputLocation){UseShellExecute=true}` (buka folder/hasil) | Shell Windows | `TopLevel.Launcher.LaunchFileAsync`/`LaunchUriAsync` (Avalonia 11.1+) |

---

## 4. Pemetaan fitur ke library baru

Keterangan engine: **"Engine PDF"** berarti adapter di balik interface `IPdfEngine`. Implementasinya MuPDF (C, AGPL) atau
PDFium, tergantung jawaban Q1. Rencana ini memakai **MuPDF C** sebagai engine utama yang direkomendasikan.

| Fitur lama | Implementasi lama | Implementasi baru | Lisensi |
|---|---|---|---|
| Buka PDF, password | PDFsharp + Docnet | Engine PDF (`fz_open_document`, `fz_authenticate_password`) | AGPL-3.0 |
| Render halaman, thumbnail | Docnet/PDFium (buka ulang per halaman) | Engine PDF dengan dokumen yang di-cache per sesi, display list per halaman | AGPL-3.0 |
| Rotate/delete/move/duplicate/insert | Model `PageReference` + PDFsharp saat simpan | Model halaman di Core (dipertahankan), lalu engine (`pdf_graft_page`, `/Rotate`) | AGPL-3.0 |
| Merge, extract, split | PDFsharp | Engine PDF (graft page) | AGPL-3.0 |
| Simpan aman (file sementara) | PDFsharp + `File.Move` | Dipertahankan (Core) + engine `pdf_save_document` (garbage collect, compress) | — |
| Enkripsi AES-256 (PDF 2.0) | PDFsharp `SetEncryptionToV5` | Engine (`PDF_ENCRYPT_AES_256`), plus opsi kompatibilitas AES-128 dan izin cetak/salin | AGPL-3.0 |
| Watermark (raster 300 DPI) | PDFsharp + bitmap WPF | **Dua mode**: vektor (teks/gambar sebagai content stream, ringan) dan "flatten" raster (perilaku lama) | AGPL-3.0 + SkiaSharp MIT |
| Pencarian & seleksi teks, salin | PdfPig | Engine structured text (`fz_stext_page`, dengan posisi per karakter) | AGPL-3.0 |
| Edit teks native | Regex atas content stream, hanya ASCII & Type1 standar | Fase awal: port logika lama + validasi. Lanjutan: redaksi area teks lama (`pdf_redact_page`) lalu sisipkan teks baru dengan font tersemat (subset). Ini mendukung Unicode/Indonesia | AGPL-3.0 |
| Edit teks pada scan (OCR) | Tesseract + bitmap pengganti | Dipertahankan; OCR lewat `IOcrEngine` | Apache-2.0 |
| PDF → Word | PdfPig + render + heuristik → OpenXML | Pipeline baru (§9) di atas structured text engine → model dokumen antara (IR) → `DocxWriter` (OpenXML). Mode **flow** (paragraf mengalir) dan mode **exact** (posisi persis, perilaku lama) | MIT/Apache + AGPL |
| PDF → PowerPoint | Sama, text cluster | IR → `PptxWriter` (OpenXML) | MIT |
| PDF → Excel | Pipeline terpisah | IR (tabel) → `XlsxWriter` (OpenXML). Logika geometri lama dipindah dan dites | MIT |
| PDF → Gambar | Docnet 3000 px → PNG | Engine render → PNG/JPEG/WebP (SkiaSharp), DPI bisa dipilih | AGPL/MIT |
| Gambar → PDF | WIC + PDFsharp | SkiaSharp decode + engine (atau MuPDF langsung membuka gambar) | MIT/AGPL |
| Office → PDF | COM Office | LibreOffice headless (opsional, eksternal) | MPL-2.0 (proses terpisah) |
| OCR | Tesseract (Windows) | `IOcrEngine`: Tesseract (desktop) dan PaddleOCR via ONNX Runtime (desktop + mobile) | Apache-2.0 / MIT |
| Slideshow, zoom, fit, tab dokumen | WPF | Avalonia | MIT |
| Log & diagnosa crash | Serilog | Serilog (dipertahankan) | Apache-2.0 |
| Settings & file terakhir | JSON lokal | JSON lokal (System.Text.Json source-gen, kompatibel AOT) | MIT |
| Cetak | WPF PrintDialog | Lihat W5 / Q9 | — |

---

## 5. Temuan performa

| ID | Temuan (bukti di project lama) | Dampak | Perbaikan di versi baru |
|---|---|---|---|
| P1 | `PdfRenderService.Render` memanggil `DocLib.Instance.GetDocReader(page.SourcePath, …)` **di setiap render halaman**: file dibuka, di-parse, dan password didekripsi ulang | Scroll dan thumbnail lambat, terutama untuk dokumen besar atau terenkripsi | Cache `IPdfDocumentHandle` per sesi, display list per halaman, LRU bitmap |
| P2 | Satu `SemaphoreSlim RenderGate` global, jadi semua render (preview, konversi, thumbnail) antre satu per satu | Konversi memblokir thumbnail, dan sebaliknya | MuPDF mendukung multi-thread dengan `fz_context` per thread (kloning konteks + lock). Antrean prioritas: halaman terlihat > thumbnail > batch |
| P3 | Worker preview menulis **PNG ke file temp**, lalu UI membaca dan men-decode ulang | Encode+IO+decode per halaman. Halaman dokumen terenkripsi tertulis ke temp tanpa enkripsi (risiko privasi) | Kirim piksel lewat shared memory/pipe (desktop). Tanpa file temp. Isolasi proses tetap ada untuk dokumen yang tidak dipercaya |
| P4 | `IsPasswordProtected` membaca file **byte per byte** (`ReadByte`) sampai EOF untuk mencari `/Encrypt` | O(n) syscall-ish untuk file ratusan MB (tercatat juga di audit lama) | Cek trailer lewat engine (`pdf_needs_password`) |
| P5 | Buka dokumen mem-parse file beberapa kali (PDFsharp untuk jumlah halaman + metadata edit, lalu Docnet untuk render) | Waktu buka 600 halaman sekitar 185 ms (baseline audit lama), didominasi parse | Satu parse lewat engine. Metadata edit dibaca malas (lazy) |
| P6 | Konversi: `SavePages` ke snapshot temp penuh, PdfPig membuka ulang, render setiap halaman 1800 px **dan** 3600 px untuk scan, lalu semua `ConversionPage` (PNG latar + gambar) disimpan dalam `List` sampai writer selesai | Memori bertambah linier per halaman. Dokumen 300 halaman bisa memakan GB. Ada `GC.Collect(Forced)` di ViewModel sebagai gejala | Pipeline **streaming per halaman**: analisis → tulis bagian halaman → lepas buffer. Gambar ditulis langsung ke `ImagePart` |
| P7 | API konversi **tanpa `CancellationToken` dan `IProgress`** (`ConvertToWord`, `ConvertToPowerPoint`, `Convert` Excel) | Pengguna tidak bisa membatalkan. Progress hanya kira-kira | Semua operasi berat: `async`, `CancellationToken`, `IProgress<ConversionProgress>` per halaman |
| P8 | `TesseractPdfOcrService.RecognizeAsync` membuat `Engine` baru **dan** menghitung SHA-256 seluruh traineddata **di setiap panggilan**. "Async" tapi sinkron | Setiap halaman OCR menambah ratusan ms untuk memuat model dan hash | Pool engine OCR (per thread), verifikasi hash sekali saat start, async sungguhan via `Task.Run` di pool terbatas |
| P9 | Konversi berjalan **in-process** dengan PDFium, sedangkan isolasi hanya untuk preview | PDF rusak atau berbahaya bisa menjatuhkan aplikasi saat konversi | Pekerjaan konversi berjalan di proses worker (desktop). Di mobile: in-process dengan batas sumber daya |
| P10 | Watermark dan edit scan merasterisasi halaman ke 300 DPI lalu disematkan sebagai PNG | File membengkak dan teks hilang | Watermark vektor sebagai default. Raster hanya sebagai opsi "flatten" |
| P11 | Cetak merasterisasi semua halaman di UI pipeline | Lambat untuk dokumen besar | Serahkan PDF ke spooler OS (W5) |
| P12 | `MainWindowViewModel` (1.287 baris) dan `MainWindow.xaml.cs` (1.174 baris) mencampur logika UI, I/O, dan state | Sulit dites dan rawan race condition | ViewModel tipis per fitur, layanan di Core, test headless |
| P13 | Pencarian teks memakai `Regex.Replace` per kata dan per pencocokan (`PdfTextSearchService`) | Pencarian dokumen besar lambat | Indeks teks per halaman (dibangun di latar belakang), pencarian `Span`-based |

---

## 6. Temuan akurasi konversi

| ID | Temuan | Dampak pada hasil |
|---|---|---|
| A1 | Word/PPT dibangun sebagai **gambar latar satu halaman + text box absolut per baris** (`CreateWordBackground`, `CreateWordTextBox`). Teks dihapus dari gambar latar dengan heuristik piksel (`RemoveTextFromBackground`, ±150 baris) | Visual mirip, tetapi dokumen tidak bisa di-reflow. Mengedit satu kalimat tidak menggeser baris berikutnya. Sisa teks bisa muncul sebagai "bayangan" (bug ini tercatat di CHANGELOG 0.28.0) |
| A2 | Tidak ada analisis **urutan baca dan kolom**. Kata dari `PdfPig.GetWords()` dikelompokkan per baris berdasarkan Y | Dokumen multi-kolom tercampur antar-kolom saat dibaca atau disalin |
| A3 | Tabel hanya terdeteksi dari **garis** (vektor atau raster: `DetectGridTable`, `DetectRasterTables`) | Tabel tanpa garis (umum di laporan dan faktur) menjadi teks lepas |
| A4 | OCR hanya aktif untuk scan halaman penuh **≥ 8 MP dan ≥ 80% cakupan** (`IsHighResolutionPageScan`) | Scan resolusi rendah atau sebagian tidak di-OCR, sehingga Word berisi gambar saja |
| A5 | Halaman yang pernah diedit di SalPDF dikonversi ke Word sebagai **gambar penuh** (mode "fidelity-first") | Halaman itu tidak bisa diedit sama sekali di Word |
| A6 | Pemetaan font memakai heuristik nama (`NormalizeFontFamily`). Font tidak disematkan, dan tidak ada pemetaan metrik pengganti | Lebar teks berbeda di mesin lain, sehingga baris pecah atau text box meluap |
| A7 | Ratusan ambang numerik tersebar (mis. `>= 80` kata & path = "dense", 1800/3600 px, 0.80 coverage) tanpa nama dan tanpa test per aturan | Memperbaiki satu jenis dokumen gampang merusak jenis lain. Ini alasan utama perlunya regression gate dan flag per kategori |
| A8 | Pemetaan karakter simbol ad-hoc (`\uF0B7` → ▪ dst.) | Bullet dan simbol Wingdings/Symbol lain hilang atau salah |
| A9 | Excel: konversi lebar kolom dengan rumus heuristik (audit lama sudah memperbaiki sebagian), dua writer berbeda logika | Lebar kolom dan pemisahan sel tidak konsisten antar mode |
| A10 | Edit teks native hanya untuk ASCII dan font Type1 standar. Teks yang diganti tidak benar-benar dihapus pada mode overlay lama | Karakter Indonesia beraksen dan font tersemat tidak bisa diedit. Teks lama masih bisa diekstrak (bukan redaksi) |
| A11 | Tidak ada pengukuran akurasi sama sekali: tidak ada corpus, golden output, atau skor. Verifikasi dilakukan visual manual (`artifacts/`, `tmp/Perbaikan30_render*.png`) | Tidak ada bukti objektif bahwa perubahan memperbaiki, bukan memperburuk |

---

## 7. Arsitektur target

### 7.1 Prinsip

1. **Core tanpa API OS.** `SalPDF.Core`, `Engine.Abstractions`, dan `Conversion` menargetkan `net10.0` murni, tanpa `System.Windows`, `Microsoft.Win32`, atau P/Invoke langsung. Kompatibel dengan trimming/AOT (untuk iOS).
2. **Engine di balik interface.** `IPdfEngine`, `IPdfDocument`, `IPdfPage`, `IStructuredText`, `IRasterizer`. Adapter native ditaruh di project terpisah. Ini memungkinkan perbandingan engine dalam benchmark dan penggantian engine jika ada masalah lisensi.
3. **Native per RID.** win-x64, win-arm64, linux-x64, linux-arm64, osx-x64, osx-arm64, android-arm64/x64, ios-arm64 (+ simulator), dibangun dan dikunci versinya di CI.
4. **Platform service lewat interface** (`IFilePicker`, `IPrintService`, `ISingleInstance`, `IShellIntegration`, `IUpdateService`), diimplementasikan di masing-masing entry point.
5. **Pekerjaan berat**: async, cancellable, ada progress, tidak pernah di UI thread, dan di desktop dijalankan di proses worker terisolasi.
6. **Offline secara default.** Jaringan hanya untuk cek update (bisa dimatikan) dan pengiriman contoh dokumen (opt-in eksplisit).

### 7.2 Struktur folder

```text
SalPDF/
├─ CLAUDE.md                     Aturan kerja project (wajib dibaca setiap sesi)
├─ LICENSE                       AGPL-3.0
├─ README.md
├─ THIRD-PARTY-NOTICES.md        (fase 2)
├─ Directory.Build.props         Versi, Nullable, TreatWarningsAsErrors, Deterministic
├─ Directory.Packages.props      Central Package Management (semua versi dikunci)
├─ global.json                   SDK .NET dikunci
├─ SalPDF.sln
├─ docs/
│  ├─ MIGRATION_PLAN.md          (dokumen ini)
│  ├─ adr/                       Architecture Decision Records (0001-engine-pdf.md, …)
│  └─ privacy/                   Kebijakan data & alur "kirim contoh dokumen"
├─ src/
│  ├─ SalPDF.Core/               Model dokumen/halaman, operasi halaman, sesi, undo/redo, settings model
│  ├─ SalPDF.Engine.Abstractions/ IPdfEngine, IStructuredText, IRasterizer, IOcrEngine, ILayoutModel
│  ├─ SalPDF.Engine.MuPdf/       Adapter + binding C# ke MuPDF (AGPL) — atau Engine.Pdfium (lihat Q1)
│  ├─ SalPDF.Conversion/         Pipeline konversi: Extract → Analyze (rules/ML) → IR → Writers
│  │   ├─ Analysis/              Reading order, kolom, paragraf, tabel, list, header/footer, klasifikasi kategori
│  │   ├─ Ir/                    Model dokumen antara (Document → Page → Block → Line → Span; Table; Image)
│  │   ├─ Writers/               DocxWriter, PptxWriter, XlsxWriter, ImageWriter
│  │   └─ Rules/                 Aturan modular + feature flag per kategori (rules.json)
│  ├─ SalPDF.Ocr/                IOcrEngine: Tesseract (desktop) + PaddleOCR/ONNX
│  ├─ SalPDF.Ml/                 ONNX Runtime: layout analysis, table structure (opsional, flag)
│  ├─ SalPDF.Worker/             Host proses terisolasi untuk render/konversi (desktop)
│  ├─ SalPDF.UI/                 Avalonia shared: Views, ViewModels, kontrol viewer PDF
│  ├─ SalPDF.Desktop/            Entry point Win/Linux/macOS, Velopack, single instance, integrasi shell
│  ├─ SalPDF.Android/            (nanti) entry point Avalonia.Android
│  ├─ SalPDF.iOS/                (nanti) entry point Avalonia.iOS
│  └─ SalPDF.Api/                (opsional) ASP.NET Core untuk konversi berat/batch; AGPL §13 berlaku
├─ native/                       Script build MuPDF/Tesseract per RID + versi terkunci (hash)
├─ tests/
│  ├─ SalPDF.Core.Tests/
│  ├─ SalPDF.Conversion.Tests/   Unit test per aturan analisis
│  ├─ SalPDF.UI.Tests/           Avalonia.Headless
│  ├─ SalPDF.Benchmark/          Runner benchmark + scorer + regression gate + laporan HTML
│  ├─ fonts/                     Font uji yang dikunci (lisensi OFL/Apache), dipakai renderer referensi
│  └─ corpus/
│     ├─ baseline.json           Skor per dokumen × format (ratchet)
│     ├─ CHANGELOG.md            Catatan wajib untuk setiap penurunan skor yang disetujui
│     ├─ manifest.json           Daftar dokumen, kategori, sumber, lisensi/izin, hash
│     ├─ letter/ invoice/ report/ table/ scan/ slide/ multicolumn/ form/ mixed/
│     │   └─ <doc-id>/
│     │       ├─ source.pdf
│     │       ├─ meta.json       kategori, bahasa, asal, izin, catatan
│     │       ├─ golden/         Hasil acuan: text.txt, layout.json, tables.json, fonts.json (+ .docx/.xlsx/.pptx opsional)
│     │       └─ legacy/         Hasil konversi SalPDF 0.28.0 (pembanding awal)
│     └─ _quarantine/            Dokumen baru dari laporan pengguna yang belum punya golden
├─ tools/
│  ├─ LegacyBaseline/            Salinan beku kode konversi lama (khusus Windows) untuk membuat legacy/
│  └─ license-check/             Pemeriksa lisensi dependency (allowlist)
└─ .github/workflows/
   ├─ ci.yml                     Build + test di windows/ubuntu/macos
   ├─ regression-gate.yml        Benchmark corpus, wajib lolos (required check)
   ├─ baseline-ratchet.yml       Perbarui baseline otomatis setelah merge jika ada skor naik
   └─ release.yml                Velopack + installer + tanda tangan + rilis GitHub
```

### 7.3 Ketergantungan antar-project

```text
Desktop / Android / iOS  ──►  UI  ──►  Core ◄── Conversion ◄── Ml, Ocr
          │                   │          ▲            ▲
          ▼                   ▼          │            │
        Worker ────────────────────► Engine.Abstractions ◄── Engine.MuPdf (native)
Api (opsional) ──► Conversion, Core, Engine.*
Benchmark ──► Conversion, Core, Engine.*  (tidak pernah ke UI)
```

---

## 8. Tabel library dan lisensi

Status: **✅ boleh** · **⚠️ boleh dengan syarat/cek** · **❌ tidak boleh**

| Library / Tool | Fungsi | Lisensi | Status | Catatan |
|---|---|---|---|---|
| **MuPDF (C library)** | Engine PDF utama (render, teks, edit, redaksi, enkripsi) | AGPL-3.0 (atau komersial) | ✅ | Kompatibel karena SalPDF juga AGPL. Binding C# dibangun dari repo resmi (SWIG `mupdfwrap`) atau shim C kecil + `LibraryImport`. Spike wajib (Q1) |
| **MuPDF.NET (NuGet) ≥ 3.28** | Binding .NET Artifex | **Artifex Community License v1** (non-komersial) | ❌ | Menambah larangan penggunaan komersial, jadi tidak kompatibel dengan AGPL-3.0. Native hanya Win/Linux, tanpa macOS/mobile |
| PDFium (bblanchon/pdfium-binaries) | Alternatif/pembanding render | BSD-3 / Apache-2.0 | ✅ | Prebuilt untuk semua RID desktop + Android + iOS |
| PdfPig | Ekstraksi teks (pembanding/fallback) | Apache-2.0 | ✅ | |
| PDFsharp | Penulisan PDF (fallback) | MIT | ✅ | |
| Avalonia UI 11 | UI lintas platform | MIT | ✅ | Desktop + Android + iOS + browser |
| CommunityToolkit.Mvvm | MVVM | MIT | ✅ | |
| SkiaSharp | Gambar/encode | MIT | ✅ | |
| DocumentFormat.OpenXml | DOCX/XLSX/PPTX | MIT | ✅ | |
| Tesseract + Leptonica | OCR | Apache-2.0 / BSD-2 | ✅ | Native dibangun per RID |
| tessdata_fast / tessdata_best | Model OCR | Apache-2.0 | ✅ | Hash dikunci |
| ONNX Runtime | Inferensi ML lokal | MIT | ✅ | Ada paket Android & iOS |
| PaddleOCR (model ONNX) | OCR/deteksi teks | Apache-2.0 | ✅ | Cek lisensi tiap model yang dipakai |
| Table Transformer (Microsoft) | Struktur tabel | MIT | ✅ | Bobot model juga MIT (dicek ulang saat dipakai) |
| DocLayout-YOLO / YOLO (Ultralytics) | Layout analysis | AGPL-3.0 | ⚠️ | Kompatibel dengan AGPL. Dataset pelatihan perlu dicek |
| Velopack | Installer + auto-update | MIT | ✅ | Windows, macOS, Linux (AppImage) |
| nfpm | Paket .deb | MIT | ✅ | Alat build saja |
| create-dmg / `hdiutil` | .dmg macOS | MIT / bawaan OS | ✅ | Alat build saja |
| LibreOffice (headless) | Office → PDF, dan renderer referensi DOCX/PPTX/XLSX untuk benchmark | MPL-2.0 | ✅ | Dipanggil sebagai proses eksternal, tidak dibundel di installer (Q5) |
| Serilog | Log | Apache-2.0 | ✅ | |
| xUnit v3, Verify, Avalonia.Headless | Test | Apache-2.0 / MIT | ✅ | |
| ImageSharp (SixLabors) | — | Six Labors Split License | ❌ | Tidak dipakai (ada syarat komersial) |
| iText 7/8 | — | AGPL-3.0 / komersial | ⚠️ | Secara lisensi boleh, tetapi tidak diperlukan. Hindari agar dependency tetap ramping |
| Aspose, Syncfusion, PDFTron/Apryse, IronPDF, dll. | — | Berbayar/trial | ❌ | Dilarang |

**Aturan:** setiap dependency baru harus masuk allowlist `tools/license-check` (MIT, Apache-2.0, BSD-2/3, MPL-2.0, LGPL-2.1/3.0,
GPL-3.0, AGPL-3.0, OFL untuk font). CI gagal jika ada lisensi di luar allowlist atau lisensi yang tidak dikenal.

---

## 9. Engine konversi yang bisa terus diperbaiki

### 9.1 Pipeline

```text
PDF ─► [1 Extract] ─► [2 Classify] ─► [3 Analyze] ─► [4 IR] ─► [5 Write] ─► DOCX/XLSX/PPTX/PNG
         engine        kategori        rules + ML      model      writer per
         stext,        dokumen         (flag per       antara     format
         gambar,       (rule-based,    kategori)       (JSON-
         path, font    lalu ML)                        serializable)
              └─► OCR jika halaman tanpa teks / teks rusak
```

1. **Extract**: karakter dengan bbox, font, ukuran, warna, flag bold/italic; gambar; path vektor (garis tabel); anotasi/form.
   Sumbernya structured text engine. Jika teks kosong atau rusak (encoding tanpa ToUnicode), halaman dirender lalu di-OCR.
2. **Classify**: menentukan kategori dokumen/halaman (surat, faktur, laporan, tabel, scan, slide, multi-kolom, formulir).
   Hasil klasifikasi menentukan **flag aturan mana yang aktif**. Jika keyakinan rendah, dipakai profil `default` (paling konservatif).
3. **Analyze**: urutan aturan kecil yang masing-masing punya ID, versi, test, dan flag:
   `ReadingOrder`, `ColumnDetection`, `LineMerge`, `ParagraphBuild`, `ListDetection`, `HeaderFooter`,
   `TableRuled`, `TableBorderless`, `FontMapping`, `ImagePlacement`, `FormFields`.
   Setiap aturan mengubah IR secara murni (input IR → output IR), sehingga bisa dites satu per satu.
4. **IR (Intermediate Representation)**: `Document → Page → Block(Paragraph|Table|Image|Shape) → Line → Span`,
   dengan koordinat asli dan atribut gaya. IR diserialisasi ke JSON, dan ini sekaligus menjadi format golden `layout.json`.
5. **Write**: writer per format, dua mode:
   - `Flow`: paragraf mengalir, tabel asli, gambar inline/anchored. Mode ini default untuk Word.
   - `Exact`: posisi absolut seperti versi lama. Berguna untuk formulir dan desain rumit, dan tersedia sebagai pilihan.

### 9.2 Konfigurasi aturan dan feature flag

`src/SalPDF.Conversion/Rules/rules.json` (contoh):

```json
{
  "version": 7,
  "profiles": {
    "default":     { "TableBorderless": false, "ColumnDetection": "v1", "MlLayout": false },
    "invoice":     { "TableBorderless": true,  "ColumnDetection": "v1", "MlLayout": false },
    "multicolumn": { "TableBorderless": false, "ColumnDetection": "v2", "MlLayout": false },
    "scan":        { "OcrEngine": "tesseract", "MlLayout": false }
  }
}
```

- Aturan baru selalu dimulai **nonaktif**. Aturan baru diaktifkan per kategori hanya setelah regression gate membuktikan skor kategori itu naik dan kategori lain tidak turun.
- Versi aturan (`v1`, `v2`) disimpan berdampingan sampai versi lama tidak dipakai di profil mana pun.
- Profil aktif dan versi `rules.json` dicatat di metadata hasil konversi dan di laporan benchmark.

### 9.3 Titik integrasi ML (ONNX Runtime)

| Interface | Implementasi awal (rule-based) | Implementasi ML (opsional, flag) |
|---|---|---|
| `ILayoutDetector` | Geometri + whitespace (XY-cut) | DocLayout-YOLO / LayoutParser yang diekspor ke ONNX |
| `ITableStructureRecognizer` | Garis + perataan kolom | Table Transformer (ONNX) |
| `IOcrEngine` | Tesseract 5 (LSTM) | PaddleOCR det+rec (ONNX), cocok untuk mobile |
| `IDocumentClassifier` | Heuristik (rasio gambar, kepadatan tabel, jumlah kolom) | Klasifier kecil (ONNX) |

- Model disimpan di luar repo (unduh saat build atau rilis), dikunci dengan **SHA-256** di `models.lock.json`, dan dimuat sekali per proses.
- Inferensi deterministik: `SessionOptions` single-thread di benchmark, CPU execution provider, tanpa optimasi non-deterministik.

### 9.4 Corpus dan golden output

- Lokasi: `tests/corpus/<kategori>/<doc-id>/`. Kategori awal: `letter` (surat), `invoice` (faktur), `report` (laporan),
  `table` (tabel), `scan`, `slide`, `multicolumn` (multi-kolom), `form` (formulir), `mixed`.
- Target awal: 10–20 dokumen per kategori (±120 dokumen), lalu bertambah dari laporan pengguna.
- **Sumber dokumen yang boleh**: dokumen yang dibuat sendiri (sintetis), dokumen domain publik/berlisensi terbuka,
  dan dokumen pengguna yang **sudah diizinkan dan dianonimkan**. Dokumen bisnis di `artifacts/` project lama **tidak** otomatis
  dimasukkan (lihat Q3), karena repo ini publik.
- **Golden output** per dokumen: format netral yang bisa dibandingkan secara deterministik:
  `text.txt` (urutan baca benar), `layout.json` (blok + bbox + tipe), `tables.json` (struktur sel), `fonts.json` (gaya per span).
  File `.docx/.xlsx/.pptx` acuan bersifat opsional, sebagai referensi visual.
- Golden dibuat semi-otomatis: draf dari pipeline, lalu dikoreksi manusia dengan alat bantu `tools/golden-editor` (fase berikutnya),
  lalu ditinjau di PR. Untuk dokumen sintetis, golden dihasilkan dari sumbernya (kita tahu teks dan tabel aslinya).
- **Legacy baseline**: hasil SalPDF 0.28.0 untuk setiap dokumen disimpan di `legacy/`. Hasil ini dibuat oleh
  `tools/LegacyBaseline`, yaitu salinan beku kode konversi lama yang dibangun di dalam repo baru di runner Windows.
  Project lama tidak pernah disentuh. Skor legacy dicatat di `baseline.json` sebagai `legacy`, dan target minimalnya adalah
  **skor baru ≥ skor legacy** untuk setiap dokumen dan format sebelum fitur dinyatakan setara.

### 9.5 Mekanisme opsional "kirim contoh dokumen"

Prinsip: sesuai **UU No. 27/2022 tentang Pelindungan Data Pribadi** (dan GDPR untuk pengguna UE): persetujuan eksplisit,
tujuan terbatas, minimisasi data, hak menarik persetujuan, dan transparansi.

1. **Mati secara default.** Tidak ada telemetri dan tidak ada pengiriman otomatis.
2. Setelah konversi, ada tombol "Hasil kurang bagus? Laporkan" yang membuka dialog berisi:
   pratinjau file yang akan dikirim, pilihan halaman, opsi **anonimkan** (ganti teks dengan teks acak yang mempertahankan bentuk,
   blur gambar), kolom deskripsi masalah, dan checkbox persetujuan yang **tidak dicentang secara default** dengan teks yang jelas
   (tujuan: perbaikan engine; data **akan menjadi bagian dari corpus publik** atau privat, sesuai Q4).
3. Opsi v1 tanpa server: buat **paket laporan ZIP lokal** (dokumen + hasil + versi + profil aturan) yang dilampirkan
   pengguna secara manual ke GitHub Issue. Ini tidak butuh infrastruktur atau kebijakan penyimpanan.
4. Opsi v2 (jika disetujui): unggah HTTPS ke endpoint milik project, dengan ID laporan untuk permintaan penghapusan
   dan retensi terbatas.
5. Dokumen masuk ke `tests/corpus/_quarantine/` → dibuat golden → dipindah ke kategori → masuk regression gate.

### 9.6 Siklus perbaikan

```text
Dokumen gagal (laporan pengguna yang diizinkan / temuan internal)
   → masuk corpus (_quarantine) + golden dibuat & ditinjau
   → skor awal tercatat (biasanya rendah)
   → perbaiki aturan/model di balik flag kategori
   → regression gate: dokumen target naik, tidak ada yang turun
   → merge → ratchet memperbarui baseline → rilis (catatan di CHANGELOG produk)
```

---

## 10. Benchmark dan regression gate

### 10.1 Metrik (semua 0–1, makin tinggi makin baik)

| Metrik | Cara hitung |
|---|---|
| **Teks** | `1 − CER`: jarak Levenshtein ternormalisasi antara teks hasil (diekstrak dari DOCX/PPTX/XLSX dengan urutan baca) dan `golden/text.txt`, setelah normalisasi Unicode NFC dan whitespace. Ditambah skor urutan baca (LCS antar-paragraf) |
| **Layout** | Rata-rata IoU blok yang dipasangkan (Hungarian matching) antara IR hasil, yang diproyeksikan dari output, dan `layout.json`. Ditambah skor visual SSIM antara render output (LibreOffice headless versi terkunci → PDF → PNG 100 DPI) dan render sumber |
| **Tabel** | **TEDS** (Tree-Edit-Distance Similarity) antara struktur tabel hasil dan `tables.json`. Ditambah akurasi isi sel |
| **Font** | Persentase span yang cocok untuk keluarga font (setelah pemetaan), ukuran (±0,5 pt), bold, italic, dan warna |
| **Komposit** | Rata-rata berbobot per format (bobot di `tests/corpus/weights.json`, misalnya Word: teks 0,4 · layout 0,25 · tabel 0,2 · font 0,15) |

Skor disimpan **per dokumen × per format output × per metrik**, bukan hanya rata-rata.

### 10.2 `tests/corpus/baseline.json`

```json
{
  "schema": 1,
  "toolchain": { "sdk": "10.0.401", "engine": "mupdf-1.27.x", "libreoffice": "25.8.x", "rules": 7, "models": "sha256:…", "fonts": "sha256:…" },
  "documents": {
    "invoice/inv-0001": {
      "docx": { "text": 0.9821, "layout": 0.9012, "table": 0.8750, "font": 0.9400, "composite": 0.9310, "legacy": 0.8122 },
      "xlsx": { "text": 0.9950, "table": 0.9600, "composite": 0.9720, "legacy": 0.9100 }
    }
  },
  "categories": { "invoice": { "docx": 0.9310, "xlsx": 0.9720 } }
}
```

### 10.3 Aturan GAGAL (salah satu cukup)

1. Ada **satu** dokumen × format × metrik (termasuk komposit) yang turun **lebih dari 0,5%** dibanding baseline
   (definisi persis "0,5%" ada di Q8. Usulan: relatif, `baru < lama × 0,995`).
2. Dokumen × format yang sebelumnya **sempurna (1,0)** tidak lagi 1,0, sekecil apa pun penurunannya.
3. **Rata-rata kategori** × format mana pun turun (toleransi hanya untuk noise floating point, `1e-9`).
4. Dokumen di baseline gagal dikonversi (exception/timeout), atau dokumen hilang dari hasil.
5. Toolchain (SDK, engine, LibreOffice, rules, model, font) berbeda dari yang tercatat **tanpa** PR yang sekaligus
   memperbarui `toolchain` dan lolos gate.

### 10.4 Ratchet

- Gate di PR **tidak pernah menulis** `baseline.json`.
- Setelah merge ke `main`, workflow `baseline-ratchet.yml` menjalankan corpus lagi dan membuat commit/PR bot yang
  mengambil `max(lama, baru)` untuk setiap entri. Skor terbaik menjadi batas bawah baru. Entri yang turun tidak pernah ditulis oleh bot.
- Dokumen baru di corpus masuk ke baseline dengan skor pertamanya.

### 10.5 Penurunan yang disengaja (misalnya golden lama ternyata salah)

- Hanya lewat PR yang:
  (a) mengubah `baseline.json` dan/atau golden,
  (b) menambah entri di `tests/corpus/CHANGELOG.md` (tanggal, doc-id, format, metrik, skor lama → baru, **alasan**, tautan PR),
  (c) diberi label `approved-score-decrease`, dan
  (d) di-**approve oleh pemilik project** (CODEOWNERS untuk `tests/corpus/baseline.json`, `tests/corpus/**/golden/**`, `tests/corpus/CHANGELOG.md`).
- Gate memverifikasi bahwa setiap penurunan di `baseline.json` punya entri CHANGELOG yang cocok. Jika tidak cocok, gate gagal.
- **Dilarang** memperbarui baseline secara manual hanya untuk meloloskan penurunan skor.

### 10.6 Laporan

- Artefak CI `benchmark-report/` berisi `report.html` + `report.md` (diringkas sebagai komentar PR):
  tabel dokumen **naik / turun / tetap**, delta per metrik, rata-rata per kategori × format, dan perbandingan dengan legacy.
- Untuk setiap dokumen yang berubah: **render berdampingan** per halaman (sumber | baseline | sesudah | diff-heatmap) sebagai PNG.

### 10.7 GitHub Actions

- `regression-gate.yml` berjalan di **setiap PR** (dan push ke `main`) di container Linux dengan image dikunci per digest
  (berisi LibreOffice dan font terkunci). Hasil konversi juga diuji di Windows/macOS untuk memastikan output **identik byte**
  antar-OS untuk IR/JSON. Ini mendeteksi nondeterminisme.
- Branch protection `main`: wajib lolos `ci` + `regression-gate`, wajib review, dan tidak ada push langsung.
- Determinisme: `global.json`, `Directory.Packages.props` + `packages.lock.json` (`RestoreLockedMode`), native dibangun dari tag
  + hash, model dan font dengan SHA-256, `InvariantCulture`, timestamp/ID OpenXML tetap (seed), urutan iterasi stabil,
  dan ONNX single-thread.

---

## 11. Usulan fitur baru dan prioritas

| Prioritas | Fitur | Alasan | Kompleksitas |
|---|---|---|---|
| P0 (setara versi lama) | Semua fitur lama di §4 | Syarat rilis 1.0 | — |
| P1 | **OCR membuat PDF bisa dicari** (lapisan teks tak terlihat) | Kebutuhan sangat umum. Versi lama hanya memakai OCR untuk edit | M |
| P1 | **Kompres PDF** (downsample gambar, subset font, garbage collect) | Diminta luas, dan mudah dengan MuPDF | S–M |
| P1 | **Redaksi sungguhan** (hapus konten, bukan menimpa) | Versi lama memperingatkan bahwa edit bukan redaksi. Penting untuk privasi | M |
| P1 | **Batch** (konversi/kompres/watermark banyak file) | Produktivitas | M |
| P1 | **Undo/redo penuh** untuk operasi halaman | Tertunda sejak versi lama | M |
| P1 | Drag-and-drop thumbnail untuk mengurutkan halaman | Tertunda sejak versi lama | S |
| P2 | **Isi & simpan formulir** (AcroForm), flatten | Umum di dokumen pemerintah/HR | M |
| P2 | **Anotasi**: highlight, catatan, gambar tangan, stempel | Fitur viewer standar | M |
| P2 | **Tanda tangan**: visual (gambar/ketik) | Mudah dan sering diminta | S |
| P2 | **Tanda tangan digital** (PAdES, sertifikat X.509 pengguna) | Butuh kehati-hatian kriptografi dan validasi | L |
| P2 | **Bandingkan dua PDF** (teks + visual diff) | Memakai ulang scorer benchmark | M |
| P2 | Header/footer & penomoran halaman, Bates numbering | Umum di kantor/hukum | S |
| P3 | PDF/A (arsip) konversi & validasi | Kebutuhan instansi | L |
| P3 | Crop, resize halaman, N-up | Utilitas | S |
| P3 | Ekstrak gambar, ekspor teks/Markdown/HTML | Memakai ulang IR | S |
| P3 | Mode aksesibilitas (tagged PDF dari IR) | Nilai sosial, kompleks | XL |
| P3 | Android & iOS | Target berikutnya (arsitektur sudah siap) | XL |

---

## 12. Risiko

| # | Risiko | Kemungkinan | Dampak | Mitigasi |
|---|---|---|---|---|
| R1 | **MuPDF.NET tidak kompatibel dengan AGPL** (Artifex Community License) | Pasti | Tinggi | Jangan pakai paket NuGet itu. Pakai MuPDF C (AGPL) + binding sendiri, atau PDFium (Q1) |
| R2 | Membangun binding MuPDF untuk 8+ RID (termasuk iOS statis) lebih sulit dari perkiraan | Sedang | Tinggi | Spike 1–2 minggu di awal. `IPdfEngine` memungkinkan fallback ke PDFium + PdfPig + PDFsharp |
| R3 | **Relisensi kode lama ke AGPL**: kode lama berlisensi proprietary "All rights reserved" dan dihasilkan dengan bantuan AI (Codex) | Sedang | Tinggi | Pemilik hak cipta harus mengonfirmasi bahwa dia berhak merelisensi (Q2) |
| R4 | **Dokumen bisnis nyata di project lama** (`artifacts/`, `tmp/`: mis. dokumen disposal, stok gudang) bocor ke repo publik | Sedang | Tinggi (UU PDP, rahasia dagang) | Tidak menyalin dokumen apa pun tanpa izin eksplisit per dokumen. Corpus publik hanya sintetis/terbuka (Q3) |
| R5 | Konversi baru lebih rendah dari versi lama untuk beberapa dokumen (konversi exact-layout lama visualnya sangat mirip) | Tinggi | Sedang | Skor legacy dijadikan lantai. Mode `Exact` tersedia. Rilis hanya jika semua kategori ≥ legacy |
| R6 | Metrik tidak mencerminkan penilaian manusia | Sedang | Sedang | Kalibrasi bobot dengan penilaian manual 30 dokumen. Laporan render berdampingan wajib ditinjau |
| R7 | Nondeterminisme render (font sistem, versi LibreOffice, antialiasing) membuat gate "flaky" | Tinggi tanpa mitigasi | Tinggi | Container terkunci, font dibundel, skor teks/tabel/IR bersifat struktural (tidak bergantung piksel), SSIM hanya dari renderer terkunci |
| R8 | macOS universal binary & notarisasi butuh Apple Developer ID (berbayar $99/tahun). Tanpa itu, Gatekeeper memblokir | Pasti | Sedang | Q7. Alternatifnya rilis tanpa notarisasi dengan instruksi buka manual (pengalaman pengguna buruk) |
| R9 | Code signing Windows (SmartScreen) | Pasti | Sedang | SignPath.io (gratis untuk OSS) atau sertifikat sendiri (Q7) |
| R10 | Velopack tidak menghasilkan .deb dan MSI tidak menjadi jalur utamanya. Auto-update hanya untuk Setup.exe/AppImage/.app | Pasti | Rendah | .deb via nfpm tanpa auto-update (update lewat paket). MSI hanya jika diwajibkan (Q6) |
| R11 | Office → PDF tanpa Microsoft Office: hasil LibreOffice berbeda dari Office | Pasti | Sedang | Jelaskan ke pengguna. Plugin Office COM opsional di Windows (Q5) |
| R12 | Cetak lintas platform di Avalonia belum matang | Tinggi | Sedang | Serahkan ke spooler/viewer OS (Q9) |
| R13 | Ukuran installer membengkak (MuPDF + ONNX + model + Tesseract) | Sedang | Rendah | Model ML diunduh opsional saat dibutuhkan (dengan persetujuan), trimming |
| R14 | AGPL §13: jika `SalPDF.Api` dijalankan sebagai layanan publik, source harus ditawarkan ke pengguna jaringan | Pasti (jika Api dipakai) | Rendah | Endpoint `/source` + tautan repo di respons/UI |
| R15 | Edit teks lama berbasis regex content stream rapuh di engine baru | Sedang | Sedang | Port dengan test lama (15 test edit native) sebagai spesifikasi, lalu ganti ke pendekatan redaksi+sisip |

---

## 13. Pertanyaan yang butuh keputusan Anda

**Q1 — Engine PDF (BLOKER).** MuPDF.NET terbaru berlisensi Artifex Community License (non-komersial) dan tidak ada native macOS/mobile. Pilihan:
- **(A) Rekomendasi**: MuPDF **C library (AGPL-3.0)** dengan binding C# yang kita bangun sendiri dari repo resmi untuk semua RID. Fitur dan kualitasnya sesuai keinginan awal (render, structured text, redaksi), tetapi butuh spike build 1–2 minggu. Jika spike gagal, kita kembali ke (B).
- (B) PDFium (BSD/Apache, prebuilt untuk semua platform termasuk mobile) + PdfPig + PDFsharp. Risiko paling rendah dan lebih dekat dengan kode lama, tetapi ekstraksi teks dan redaksi lebih lemah.
- (C) Mencari versi lama MuPDF.NET yang masih AGPL. **Tidak disarankan**: versi lama, tidak ada macOS/mobile, dan tidak mendapat perbaikan keamanan.

**Q2 — Hak relisensi.** Kode lama berlisensi "SalPDF Free Use License — All rights reserved". Apakah Anda pemegang hak cipta penuh dan setuju kode yang disalin dari project lama dirilis ulang di bawah AGPL-3.0? Nama pemegang hak cipta apa yang ditulis di header (`Copyright (C) 2026 <nama>`)?

**Q3 — Dokumen di project lama.** Ada ±332 dokumen di `artifacts/` dan `tmp/` (sebagian tampak dokumen bisnis nyata). Boleh dipakai? Usulan: **tidak dimasukkan ke repo publik**. Dokumen itu hanya dipakai lokal sebagai corpus privat (`tests/corpus-private/`, di-gitignore) untuk perbandingan legacy, sedangkan corpus publik dibuat sintetis.

**Q4 — Corpus publik atau privat?** Dokumen dari laporan pengguna: masuk repo publik (setelah anonimisasi dan izin), atau disimpan di repo/penyimpanan privat terpisah yang dijalankan CI (butuh secret)? Untuk v1, apakah cukup "paket laporan ZIP manual ke GitHub Issue" tanpa server?

**Q5 — Office → PDF.** Pakai LibreOffice headless (harus diinstal pengguna terpisah, hasil bisa berbeda dari Office), tetap pakai Office COM sebagai plugin khusus Windows, atau keduanya?

**Q6 — Format installer.** Apakah Windows cukup Setup.exe Velopack (dengan auto-update), atau MSI tetap wajib (misalnya untuk deployment kantor)? Apakah .deb wajib di rilis pertama?

**Q7 — Tanda tangan kode.** Apakah Anda punya atau mau membeli Apple Developer ID ($99/tahun) untuk notarisasi macOS? Untuk Windows: SignPath (gratis OSS, butuh pendaftaran) atau sertifikat sendiri? Siapa pemegang akun GitHub/organisasi untuk repo publik?

**Q8 — Definisi "turun > 0,5%".** Relatif (`baru < lama × 0,995`, usulan saya) atau absolut 0,5 poin persentase (`baru < lama − 0,005`)? Berlaku untuk tiap metrik atau hanya komposit? Usulan saya: tiap metrik dan komposit.

**Q9 — Cetak.** Cukup "kirim ke dialog cetak/viewer sistem" di Linux/macOS (dan dialog cetak Windows), atau perlu dialog cetak sendiri dengan pratinjau?

**Q10 — macOS universal.** .NET tidak menghasilkan app universal secara langsung (perlu menggabungkan dua publish dengan `lipo`). Universal tetap wajib, atau cukup dua .dmg terpisah (Apple Silicon & Intel) yang lebih sederhana dan andal?

**Q11 — Bahasa UI.** Versi lama berbahasa Inggris. Versi baru: Indonesia + Inggris (lokalisasi sejak awal)?

**Q12 — Kompatibilitas data lama.** Perlu migrasi settings/recent files dari `%LocalAppData%\SalPDF` dan membaca metadata edit lama (`/SalPDFTextEdits`) di PDF yang pernah diedit versi lama? (Usulan: ya, baca saja.)

---

## 14. Roadmap bertahap

Kompleksitas: S (≤ 3 hari) · M (≤ 2 minggu) · L (≤ 1 bulan) · XL (> 1 bulan). Perkiraan ini untuk satu pengembang dengan bantuan AI.

| Fase | Isi | Keluaran / kriteria selesai | Kompleksitas |
|---|---|---|---|
| **0 — Analisis** (fase ini) | Audit, rencana, CLAUDE.md, LICENSE, repo | Dokumen ini disetujui, Q1–Q12 dijawab | — |
| **1 — Fondasi & spike engine** | Solution skeleton (project §7.2), `Directory.Packages.props`, lock file, CI build+test di 3 OS, license-check. **Spike Q1**: binding MuPDF untuk win/linux/mac x64+arm64 (render 1 halaman + ekstrak teks), ADR-0001 | CI hijau di 3 OS. ADR engine diputuskan dengan data | L |
| **2 — Core PDF** | `IPdfEngine` + adapter. Port model sesi/halaman, buka/password, render dengan cache, rotate/delete/move/insert/merge/split/extract, simpan aman, enkripsi, watermark (vektor + flatten). Port 51 test lama + test baru | Semua operasi halaman lama lulus test di 3 OS | L |
| **3 — Benchmark & gate (sebelum konversi!)** | `SalPDF.Benchmark`, scorer (teks/layout/tabel/font), corpus awal sintetis ±60 dokumen + golden, `tools/LegacyBaseline` (salinan beku konversi lama, runner Windows) → `legacy/`, `baseline.json`, laporan HTML + render berdampingan, workflow gate + ratchet + CODEOWNERS + branch protection | PR uji yang sengaja menurunkan skor **ditolak**. PR yang menaikkan skor membuat bot ratchet | L |
| **4 — UI desktop Avalonia** | Viewer (scroll kontinu, zoom, thumbnail virtualized), tab, operasi halaman, dialog, single instance, settings, log, drag-and-drop, slideshow (termasuk zoom Ctrl+scroll dari daftar 0.29) | Paritas fitur viewer dengan versi lama di Win/Linux/macOS | L |
| **5 — Konversi** | IR + aturan modular + writer. Urutan: Gambar → Excel → Word (flow + exact) → PowerPoint. Setiap format masuk gate | Setiap kategori × format ≥ skor legacy | XL |
| **6 — OCR & edit teks** | `IOcrEngine` (Tesseract per RID), OCR untuk konversi, edit teks native (port + perbaikan Unicode), edit scan, Office → PDF (Q5), gambar → PDF | Paritas penuh dengan 0.28.0 | L |
| **7 — Paket & rilis 1.0** | Velopack (Win/macOS/Linux AppImage), .deb (nfpm), .dmg, tanda tangan, auto-update dari GitHub Releases, THIRD-PARTY-NOTICES otomatis | Installer 3 OS dari tag git. Update 1.0.0 → 1.0.1 teruji | M–L |
| **8 — Fitur baru P1** | OCR searchable PDF, kompres, redaksi, batch, undo/redo penuh, drag-drop thumbnail | Masing-masing dengan test (+ benchmark jika menyentuh konversi) | L |
| **9 — ML lokal** | ONNX Runtime: layout, tabel, PaddleOCR, di balik flag per kategori. Model diunduh opsional | Kategori target naik tanpa regresi | XL |
| **10 — Fitur P2/P3** | Formulir, anotasi, tanda tangan, compare, PDF/A, dll. | Sesuai prioritas | XL |
| **11 — Mobile** | Android lalu iOS (Avalonia), engine in-process, OCR ONNX | Viewer + operasi dasar + konversi | XL |

**Urutan kritis:** Fase 1 (spike engine) → Fase 2 → **Fase 3 (gate) wajib selesai sebelum Fase 5**, supaya setiap baris
kode konversi sejak awal sudah diukur dan dilindungi dari regresi. Fase 4 bisa berjalan paralel dengan Fase 3.
