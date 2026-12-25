# CLAUDE.md — Aturan kerja project SalPDF (lintas platform)

Baca file ini di awal setiap sesi. Rencana lengkap ada di `docs/MIGRATION_PLAN.md`.

## 1. Aturan folder (WAJIB)

- **Project lama `D:\Project\Codex\PDFSoftware` bersifat READ-ONLY, selamanya.** Jangan membuat, mengubah, memindahkan,
  atau menghapus file apa pun di sana, termasuk `bin/`, `obj/`, `.vs/`, file git, atau konfigurasi.
  **Jangan menjalankan `dotnet build`/`restore`/`test` di folder itu**, karena perintah tersebut menulis file. Folder itu hanya untuk dibaca.
- Semua pekerjaan baru (kode, docs, tests, corpus, CI) dibuat di `D:\Project\ClaudeCode\SalPDF`.
- Jika memakai kode lama: **salin** bagian yang relevan ke project baru, lalu refactor di sana. Jangan pernah mereferensikan
  file atau project lama secara langsung (tidak ada `ProjectReference`, `Link`, atau path ke folder lama).
- Versi lama tetap utuh di foldernya. Versi baru dikembangkan di sini sampai fiturnya setara atau lebih baik.
- **Jangan menyalin dokumen (PDF/DOCX/XLSX/PPTX/gambar) dari project lama ke repo ini** tanpa izin eksplisit per dokumen
  dari pemilik project. Repo ini publik, dan dokumen tersebut mungkin berisi data bisnis atau pribadi.

## 2. Keputusan yang sudah diambil

- Produk gratis untuk umum, open source, lisensi **AGPL-3.0** (`LICENSE`). Nama pada info hak cipta: **SalSoftware, 2026** (keputusan pemilik
  2026-12-22, sebelumnya Leo R Widodo).
  Pemegang hak cipta sudah setuju kode lama dirilis ulang sebagai AGPL-3.0 (Q2).
- Header wajib untuk setiap file sumber baru (Q14: `AGPL-3.0-or-later`):
  ```csharp
  // Copyright (C) 2026 SalSoftware
  // SPDX-License-Identifier: AGPL-3.0-or-later
  ```
- **Jangan menyalin dari project lama:** `LICENSE`/`installer/License.rtf` (EULA proprietary) dan WiX `WixToolset.UI.wixext` (MS-RL,
  tidak kompatibel dengan GPL). Gambar brand baru boleh dipakai setelah asal-usulnya dikonfirmasi (Q13). Audit lengkap ada di §2.4 rencana.
- Hanya library/tool gratis dengan lisensi yang kompatibel dengan AGPL-3.0: MIT, Apache-2.0, BSD, MPL-2.0, LGPL, GPL-3.0, AGPL-3.0
  (OFL untuk font). **Tidak boleh ada library berbayar, trial, atau berlisensi non-komersial.**
- Engine PDF utama: **MuPDF**, di balik interface `IPdfEngine`. Keputusan Q1: uji coba terbatas waktu sesuai
  `docs/spikes/SPIKE-001-pdf-engine.md`. Urutannya: MuPDF.NET resmi → binding sendiri (SWIG resmi dari MuPDF C, AGPL) → fallback PDFium.
  ⚠️ **MuPDF.NET ≥ 3.2.6 (s.d. 4.1.2) berlisensi Artifex Community License (non-komersial), sehingga DILARANG dipakai.**
  Engine final ditetapkan di `docs/adr/0001-pdf-engine.md` setelah spike. Sebelum itu, jangan menambah engine ke project produksi.
- UI lintas platform: **Avalonia UI**. Bahasa UI (`.resx`, tanpa teks hard-coded): 9 bahasa (Inggris, Indonesia, Mandarin, Jepang, Spanyol, Rusia, Arab, Hindi,
  Thai) lewat pilihan bendera di kanan atas, **bawaan Inggris** (keputusan pemilik 2026-12-09, menggantikan "mengikuti OS" Q11).
- Office → PDF lewat `IOfficeToPdfConverter`: Office COM jika ada (hanya modul Windows), LibreOffice headless jika ada. Tidak dibundel (Q5).
- Installer: Windows Setup.exe Velopack (MSI ditunda, tanpa WixUI), Linux AppImage + .deb (nfpm), macOS dua .dmg terpisah
  arm64 & x64 (Q6, Q10). Tanda tangan: Apple Developer ID, SignPath untuk Windows, organisasi GitHub (Q7).
- Cetak: dialog Avalonia sendiri + `IPrintService` (Windows `PrintDocument`, Linux/macOS CUPS) (Q9).
- Data lama: impor satu arah settings/recent dan baca metadata `/SalPDFTextEdits`. Jangan ditulis lagi (Q12).
- Nama & logo "SalPDF" diperlakukan sebagai merek. Gambar brand lama belum boleh disalin sampai asalnya dikonfirmasi (Q13).
- Kontribusi eksternal memakai **DCO** (`Signed-off-by`), tanpa CLA (Q15).
- Target sekarang: installer 3 OS dengan auto-update (Velopack), dibangun otomatis lewat GitHub Actions.
- Target nanti: Android dan iOS. Arsitektur harus siap: Core tanpa API OS, kompatibel trimming/AOT, tanpa spawn proses di jalur wajib.
- Arsitektur: `Core` | `Engine.*` | `Conversion` | `UI` (Avalonia, shared) | `Desktop`/`Android`/`iOS` (entry point) |
  `Api` (opsional) | `tests`. Detail ada di §7 rencana.
- Runtime: .NET 10 (SDK dikunci di `global.json`).

## 3. Aturan kerja

- Selalu kerja di **branch git** (bukan langsung di `main`). Commit kecil, jelas, satu langkah per commit.
- Bahasa pesan commit & docs: boleh Indonesia atau Inggris, tetapi konsisten dalam satu dokumen.
- **Cek ulang lisensi setiap kali menambah dependency.** Catat di `THIRD-PARTY-NOTICES.md`. Versi dikunci di
  `Directory.Packages.props` dan lock file. License-check CI harus lolos.
- Core, Engine.Abstractions, dan Conversion **tidak boleh** memakai API khusus OS (`System.Windows.*`, `Microsoft.Win32`,
  P/Invoke langsung, path dengan `\`). Kebutuhan platform lewat interface yang diimplementasikan di entry point.
- Operasi berat: async, `CancellationToken`, `IProgress`, tidak pernah di UI thread, dan streaming per halaman (jangan menahan semua halaman di memori).
- Offline secara default. Tidak ada telemetri. Jaringan hanya untuk cek update (bisa dimatikan) dan "kirim contoh dokumen"
  yang **hanya aktif dengan persetujuan eksplisit pengguna** (UU PDP No. 27/2022). Tidak boleh ada pengumpulan dokumen diam-diam.
- Asisten AI (`src/SalPDF.Assistant`): hanya dengan penyedia & API key milik pengguna, langsung ke penyedia (tanpa server SalPDF),
  dan **persetujuan eksplisit per penyedia** sebelum teks dokumen pertama kali dikirim. Key hanya di penyimpanan rahasia OS
  (`SalPDF.Desktop/SecretStores.cs`: DPAPI/Keychain/libsecret; tanpa itu hanya di memori), ditampilkan tersamar, tidak pernah di
  settings/log (log hanya ukuran, bukan isi). Tes tidak boleh memanggil API sungguhan: pakai `HttpMessageHandler` palsu.
- **Setiap fitur konversi wajib punya test dan masuk benchmark** (`tests/corpus` + `tests/SalPDF.Benchmark`).
- **Corpus dua tingkat (Q3/Q4):**
  - `tests/corpus/` (**publik**, di repo, dijalankan CI): hanya dokumen buatan sendiri, domain publik, atau dataset publik dengan lisensi
    yang mengizinkan. **Setiap dokumen wajib mencatat sumber & lisensi** (`meta.json`). **Tanpa data pribadi.**
  - `tests/corpus-private/` (**privat**, di-gitignore, **tidak pernah di-commit/push**): dokumen nyata dan contoh pengguna yang sudah
    memberi izin. Dijalankan lokal dengan aturan regression gate yang sama, dengan baseline & CHANGELOG sendiri.
  - Ragu apakah sebuah dokumen boleh masuk corpus publik? Masukkan ke privat dan tanyakan ke pemilik project.
- Setiap laporan hasil konversi jelek dari pengguna (yang sudah diizinkan) ditambahkan ke corpus **privat** (`_quarantine/` → kategori).
  Laporan itu baru boleh masuk corpus publik jika pengguna mengizinkan publikasi dan dokumennya bebas data pribadi.
- Jika ada keputusan penting yang tidak jelas, **tanya pemilik project**. Jangan menebak.

## 4. Regression gate (ATURAN WAJIB)

Prinsip: **tidak boleh ada yang memburuk.**

1. Skor disimpan **per dokumen × per format output × per metrik** (teks, layout, tabel, font, komposit) di
   `tests/corpus/baseline.json`, bukan hanya rata-rata.
2. Perubahan dinyatakan **GAGAL** jika salah satu terjadi:
   - ada satu dokumen × format × metrik (termasuk komposit) dengan **`skor_baru < skor_lama × 0,995`** (relatif, keputusan Q8);
   - dokumen yang sebelumnya skor **sempurna (1,0)** tidak lagi tepat 1,0;
   - **rata-rata salah satu kategori** dokumen turun;
   - dokumen di baseline gagal dikonversi atau hilang dari hasil;
   - toolchain (SDK, engine, LibreOffice, rules, model, font) berubah tanpa tercatat.
3. **Ratchet:** baseline hanya diperbarui **otomatis** oleh workflow setelah merge, dan hanya jika skor naik (`max(lama, baru)`).
   Skor terbaik menjadi batas bawah baru.
4. **Setiap perubahan engine konversi wajib lolos regression gate sebelum dianggap selesai.** Jalankan benchmark lokal
   sebelum membuka PR. PR dengan regresi tidak boleh di-merge (required check di GitHub Actions).
5. **Jangan pernah memperbarui `baseline.json` secara manual untuk "meloloskan" penurunan skor.**
6. Penurunan yang disengaja (misalnya golden output lama ternyata salah) **hanya** lewat persetujuan manual pemilik project:
   PR dengan label `approved-score-decrease`, entri alasan di `tests/corpus/CHANGELOG.md`, dan approval CODEOWNERS.
7. Aturan/model baru harus bisa diaktifkan **per kategori dokumen** (feature flag di `rules.json`), dimulai dalam keadaan nonaktif.
   Perbaikan untuk satu kategori tidak boleh merusak kategori lain.
8. **Kunci versi library, model, dan font** agar skor deterministik (SDK, paket, native, LibreOffice, model ONNX/Tesseract
   dengan SHA-256, font di `tests/fonts`).
9. Laporan gate: dokumen naik/turun/tetap, dan render halaman berdampingan untuk dokumen yang berubah.
10. Aturan ini berlaku identik untuk corpus publik (CI) **dan** corpus privat (lokal). Laporan corpus privat yang dicantumkan
    di PR hanya berisi skor dan ID dokumen, tanpa isi dokumen atau render halaman.

## 5. Perintah

```powershell
# Engine native (sekali per RID, hasil di native/build/<rid>; butuh workload C++ di Windows)
bash native/build-mupdf.sh                                    # Linux/macOS
powershell -File native/build-mupdf-windows.ps1 -Arch x64     # Windows (x64|arm64)

dotnet build SalPDF.sln -c Release
dotnet test SalPDF.sln -c Release                             # SALPDF_REQUIRE_MUPDF=1 → gagal bila engine native tidak ada
dotnet run --project src/SalPDF.Desktop                       # jalankan aplikasi
bash packaging/pack.sh <rid> <versi>                          # installer Velopack → artifacts/releases/<rid>

# Regression gate (butuh engine native). Laporan: artifacts/benchmark/<corpus>/report.md + report.html (render berdampingan)
dotnet run --project tests/SalPDF.Benchmark -c Release -- --gate                      # corpus publik, seperti CI
dotnet run --project tests/SalPDF.Benchmark -c Release -- --gate --corpus private     # corpus privat (lokal)
dotnet run --project tests/SalPDF.Benchmark -c Release -- generate-corpus             # tulis ulang corpus sintetis

# Memperbaiki PDF → Word di luar aplikasi (docs/WORD-REVIEW.md): Word tersembunyi, laporan di artifacts/review/ronde-N
dotnet run --project tests/SalPDF.Benchmark -c Release -- word-review --input tests/corpus-private/_quarantine
```

`baseline.json` hanya ditulis oleh `ratchet` di workflow `baseline-ratchet.yml` (dan sekali saat baseline pertama dibuat).

## 6. Status

- Fase 0/1 (analisis & perencanaan) selesai: `docs/MIGRATION_PLAN.md` (revisi 2).
- Diputuskan: Q1 (spike engine), Q2 (relisensi AGPL, © SalSoftware), Q3/Q4 (corpus dua tingkat), Q8 (regresi relatif 0,995 + 1,0 tetap 1,0).
- Rekomendasi Q5–Q7 dan Q9–Q15 disetujui (2026-12-03). Satu hal masih terbuka: konfirmasi asal gambar brand (Q13).
- SPIKE-001 selesai, **ADR-0001 diterima**: MuPDF 1.28.7 lewat lapisan C sendiri (`native/shim`), satu library statis per RID,
  lolos gerbang 1–3, 5, 6 di 6 RID. Gerbang 4 paralel (≥ 2,5×) belum terbukti di runner CI; ukur di mesin fisik.
- Kerangka aplikasi desktop (Avalonia: buka/navigasi/zoom/kata sandi, Tentang, cek update Velopack) dan installer 6 RID
  lewat `.github/workflows/release.yml` sudah jalan. Logo baru digambar ulang sebagai vektor (`src/SalPDF.UI/Assets/Brand.axaml`,
  konsep sama, tanpa menyalin gambar lama); ikon .ico/.png/.icns dibuat `tools/SalPDF.IconGen`. Belum: tanda tangan kode (Q7), paket .deb.
- **Fase 2 (Core PDF) sedang berjalan** di branch `feat/core-pdf`: `SalPDF.Core.Editing` (`EditSession`, `PdfComposer`) untuk
  putar/hapus/pindah/duplikat/sisip, simpan aman (file sementara + pindah atomik), AES-256, gabung/ekstrak/pisah,
  watermark teks (vektor atau flatten ±300 DPI, perilaku 0.28); viewer: cache render LRU (anggaran byte) + prefetch ±1 halaman.
- **Fase 3 (benchmark & gate) sedang berjalan** di branch `feat/benchmark-gate`: `tests/SalPDF.Benchmark` (metrik teks/layout/
  tabel/font + komposit, gate, ratchet, audit CHANGELOG), corpus sintetis 60 dokumen (12 × 5 kategori) × format `ir` (tahap ekstraksi) + baseline,
  workflow `regression-gate.yml` dan `baseline-ratchet.yml`, CODEOWNERS; `tools/SalPDF.LegacyBaseline` (salinan beku konversi
  0.28) + pembaca docx/pptx/xlsx → skor `legacy` per dokumen × format; laporan HTML + render berdampingan per halaman
  (sumber | golden | 0.28 | baseline | sesudah | diff blok; baseline dari run branch dasar di CI). Belum: SSIM (butuh
  LibreOffice terkunci, bersama konversi Office). Pembaca xlsx mengenali tabel. Fase 3 selesai kecuali SSIM.
- **Fase 4 (UI desktop) di branch `feat/desktop-ui`**: tab per dokumen, layar sambutan + dokumen terakhir, scroll kontinu
  tervirtualisasi, thumbnail, zoom/fit, pilih & salin teks, cari, presentasi, semua operasi halaman (+ undo/redo), gabung/pisah/
  ekstrak/sisip, kata sandi, watermark, cetak (`IPrintService`: Windows `PrintDocument`, CUPS), single instance, settings di
  ApplicationData/SalPDF (impor 0.28 sekali), log harian lokal. Status per fitur: `docs/PARITY.md`.
- **Fase 5 (konversi) di branch yang sama**: `src/SalPDF.Conversion` = port mode "Exact" 0.28 (PdfPig/PDFsharp untuk
  analisis, render lewat MuPDF, snapshot lewat `PdfComposer`; ADR-0002 **diusulkan**, menunggu konfirmasi pemilik).
  Benchmark docx/pptx/xlsx dari konversi produk: setiap dokumen × format ≥ skor 0.28. Toolchain mencatat `conversion`.
  Tab Konversi di UI.
- **Fase 6 (paritas) di branch `feat/phase6-parity`**: edit teks (native + scan dengan OCR) lewat `TextEdit`/`TextEditor`
  di `SalPDF.Core.Editing` (undo/redo, diterapkan saat simpan), OCR Tesseract di dalam MuPDF (`tesseract=yes`), tessdata_fast
  4.1.0 ind+eng diunduh `packaging/fetch-tessdata.sh` (SHA-256 dikunci, juga di `OcrData`), gambar → PDF, Office → PDF
  (`IOfficeToPdfConverter`: Office COM/LibreOffice). Tes OCR butuh `SALPDF_TESSDATA`. Aturan konversi per kategori di
  `src/SalPDF.Conversion/Rules/rules.json` (v7, semua aktif: garis tabel utuh & tegas, teks formulir bersih, logo/gambar
  jadi objek terpisah dan dipisah per bagian; v6 `WordScanText`: scan OCR ke Word tanpa baris terpecah, bullet/ikon/tanda tangan tetap); metrik benchmark `rules` (garis tetap terlihat di Word) dan `objects`
  (gambar = objek terpisah), di luar komposit. Corpus privat lokal: `lab/lab-01` (dokumen nyata pengguna, berizin). Kompres PDF (preset + patch MuPDF
  `native/patches/0001`). Wizard instalasi Windows `src/SalPDF.Setup` (Avalonia, keputusan pemilik: wizard sendiri) membungkus
  Setup.exe Velopack: hapus 0.28/versi lama, pilih folder, slide fitur, opsi aplikasi PDF bawaan (asosiasi .pdf didaftarkan hook
  Velopack di `SalPDF.Desktop`); `pack.sh` membuat `SalPDF-<rid>-<versi>-Installer.exe`. Belum: uji Office/LibreOffice sungguhan,
  kategori scan di benchmark, uji instalasi nyata wizard.
- **Fase 7 (alat) di branch `feat/phase7-tools`**: petunjuk shortcut di semua ikon, geser halaman di mode presentasi,
  **Perbaiki scan** (`SalPDF.Core.Imaging`: deskew, latar, bintik, pertajam, kontras, B/W/abu/warna → PDF baru siap OCR),
  **ekstrak teks** JSON/Markdown/teks + CLI `extract-text` (`docs/TEXT-EXTRACTION.md`), **asisten AI** (tombol mengambang yang bisa
  digeser, panel tanya-jawab; OpenAI/Anthropic/Gemini/kompatibel OpenAI lewat HTTP langsung; pengaturan key + verifikasi model).
  Tanda tangan Windows lewat SignPath Foundation disiapkan di `release.yml`, aktif setelah pemilik mendaftar (`docs/SIGNING.md`).
  Versi 0.29 (lanjutan 0.28, tampil "SalPDF 0.29"), proteksi salin & cetak (menu Protect), penunjuk laser presentasi,
  pintasan semua fungsi + Home/End, registrasi Windows yang memperbaiki diri (`SalPDF register`), ReadyToRun, **laporan error
  lewat email** (`ErrorReport`: hanya dengan persetujuan, isi bisa ditinjau/diedit, disaring, dikirim dari program email pengguna
  ke alamat yang disetujui pemilik). **Excel mode Tabel** (`ExcelLayout.DataTables`, `ExcelTableGrid`): satu
  nilai per sel di grid yang disesuaikan dengan halaman, bawaan di UI; benchmark format `xlsx-table`; opsi satu lembar kerja = tabel semua halaman bertumpuk (`ExcelTableGrid.Stack`), benchmark `xlsx-single`. **Word mode Paragraf mengalir** (`WordLayout.Flowing`,
  `Exact/Flow`: XY-cut → urutan baca, paragraf, kolom section, heading, tabel bergaris), bawaan di UI; benchmark `docx-flow`.
  Build engine Windows lokal terblokir group policy (MSBuild menjalankan `.cmd` dari %TEMP%): installer lewat CI. Wizard punya pilihan **Hanya untuk saya** (bawaan) / **Untuk semua pengguna** (Program Files, tanpa MSI karena MSI
  Velopack memuat dialog WiX MS-RL; wizard jalan ulang sebagai admin, registrasi HKLM lewat `SalPDF register --all-users`,
  uninstall lewat `SalPDF uninstall`), diuji pasang/hapus di CI.
  Pilihan bahasa (9 bahasa, bendera, ganti langsung) dan alat **Pilih area** seperti editor foto (`AreaEdit`/`AreaEditor`:
  salin/potong/hapus/tempel/pindah bagian halaman; shim `salpdf_add_image` + redaksi mode 2). **Lihat tanda tangan digital**
  (`SalPDF.Core.Signatures`: ByteRange + CMS/RFC 3161 lewat System.Security.Cryptography.Pkcs, rantai offline tanpa cek
  pencabutan): bilah status di atas halaman, panel Tanda tangan (Ctrl+Shift+G), konfirmasi sebelum menimpa file bertanda tangan.
  Belum: uji libsecret di Linux desktop sungguhan, uji Keychain di macOS.
- **0.29.2 (di branch yang sama)**: **pembaca EPUB** (`SalPDF.Core.Reading`: `EpubFile` deteksi DRM, `ReadingLayout` ukuran
  teks + tema Terang/Sepia/Gelap lewat CSS pengguna MuPDF; shim `salpdf_layout`/`salpdf_outline`/`salpdf_page_location`).
  `PdfSource.Layout` ikut setiap kali sumber dibuka (render, simpan, konversi). EPUB dibuka mode baca (edit halaman nonaktif,
  simpan = PDF baru); penanda posisi = bab + jumlah huruf (bertahan setelah layout/tema/buka ulang); panel Daftar isi juga
  untuk bookmark PDF. **Sisip objek** (tab Sisip): kotak teks, gambar, 12 bentuk sebagai anotasi yang tetap bisa diedit
  (`PageObject`/`PageObjectWriter`, `/SalPDFObject`), hapus latar sederhana (`BackgroundRemover`, tanpa model AI); simpan
  mempertahankan anotasi; konversi membaca salinan dengan objek SalPDF saja (`PdfComposer.WriteForReadingAsync`). Shim berbagi
  lock FreeType antar-context (global HarfBuzz MuPDF). **EPUB → PDF** (`EbookToPdf`, tab Konversi → Dari EPUB, Ctrl+Shift+0): kertas, margin, ukuran teks; daftar isi →
  bookmark, link tetap, metadata (shim `salpdf_save_as_pdf`/`salpdf_links`); benchmark kategori `ebook` format `pdf`
  (metrik `text`, `bookmarks`, `links`). **Susun ulang scan** (`SalPDF.Core.Restructuring.ScanRestructurer`, Ctrl+R): halaman scan → teks font
  standar terdekat, garis, area warna, gambar terpisah; angka yang diragukan OCR tetap gambar; benchmark kategori `scan` format
  `scan-pdf` (benchmark butuh `SALPDF_TESSDATA`). **Edit teks** 0.29.2: blok teks lalu edit hanya teks
  itu (`DocumentViewModel.EditText`, `PageText.Run`), hapus tepat per huruf lewat titik awalnya (shim `salpdf_remove_glyphs`, bukan redaksi),
  latar editor kontras (`TextEditorViewModel.Backdrop`). Tulisan di gambar yang menutupi teks asli: `TextEdit.InPicture` (OCR dari
  tampilan, piksel gambar dihapus lewat shim `salpdf_redact_mode` mode 3); baris seperti terlihat (`SeenText`), font/ukuran/lebar huruf dicocokkan dengan tinta
  (`TextFit`, `FontMatcher`), hanya kata yang berubah ditulis ulang (`PictureTextEditor`, `TextEdit.KeepsLook`); huruf yang tak ada di font halaman dari font terpasang. **Ukuran installer**: `PublishTrimmed` (partial) + ReadyToRun terpilih di
  `SalPDF.Desktop.csproj`; jangan pakai JSON refleksi, `dynamic`, `[ComImport]` (metodenya dipangkas diam-diam; pakai `[GeneratedComInterface]`),
  atau binding refleksi. Tes versi trimming: `packaging/test-trimmed.sh`, cek aplikasi jadi: `packaging/smoke.sh`. Build uji CI
  hanya draft (tidak publik); hanya tag yang terbit.
- **PDF → EPUB** di branch `feat/pdf-to-epub` (`SalPDF.Conversion/Epub`, `PdfConverter.ConvertToEpubAsync`, tab Konversi → Ke EPUB, Ctrl+Shift+V):
  EPUB 3 teks mengalir di atas `FlowLayout`: `BookReader` (satu halaman) → `PageFurniture` (buang header/footer/nomor halaman) → `BookNotes`/
  `BookLists`/`BookTables`/`BookFigures`/`ContentsRows` → `BookBuilder` (gabung paragraf & kata terpotong, bab dari bookmark atau heading) →
  `EpubWriter`. Rumus rumit dan scan tanpa OCR menjadi gambar. Benchmark format `epub`, kategori `book`. Belum: cek W3C EPUBCheck
  (butuh izin unduh/CI), fixed layout, rumus sebagai teks, deteksi layout dengan model AI (opsional, nanti).
- **Cetak & jendela** di branch `feat/print-and-windows`: tombol Properties di dialog cetak (`IPrintService.ShowPropertiesAsync`, Windows `PrinterProperties` lewat
  `DocumentPropertiesW`; DEVMODE hanya untuk dokumen itu, bawaan Windows tidak diubah; CUPS belum punya), dan dokumen dari tab ke jendela sendiri
  (`MoveToNewWindowCommand`: klik ganda/klik kanan tab, Ctrl+M; `DocumentViewModel` yang sama berpindah pemilik lewat `MoveTo`).
  **Rotasi**: daftar halaman memakai `PageListPanel` (tinggi tiap halaman pasti dari view model, bukan perkiraan `VirtualizingStackPanel`, sehingga posisi =
  `DocumentViewModel.PageTop`); halaman yang diklik/dituju tetap halaman aktif sampai layar digulir (`_chosenAt`); halaman yang hanya diputar memakai `PageViewModel` yang
  sama (`Turn`); **Putar halaman…** (Ctrl+K, `RotatePagesDialogViewModel`): semua/aktif/rentang, satu langkah undo.
  **Versi baru**: jendela pertama mengecek versi baru saat dibuka (`OfferUpdateAtStart` → `UpdateDialogViewModel`; `AppSettings.UpdateCheckAtStart`, bawaan aktif, dimatikan lewat centang
  di jendela itu atau menu Bantuan; offline = diam). Ringkasan isi rilis: `highlights` per bahasa di `packaging/changelog.json` → `release-notes.py --short` →
  `vpk --releaseNotes` → `ReleaseNotes.Points`; perbarui `highlights` setiap kali isi rilis berubah. Urutan pasang: unduh → tanya simpan di semua jendela → mulai ulang dengan dokumen yang sama.
- **Engine PDF → Word** di branch `feat/word-engine`: alat `word-review` (`tests/SalPDF.Benchmark/WordReview`) membandingkan hasil Word seperti yang
  digambar Word sungguhan dengan PDF-nya. Ronde 2 (rules v7): mode persis menaruh teks tepat di garis dasarnya; mode mengalir memakai fitur asli Word
  (`FlowDocument`/`FlowParts`: header/footer dengan nomor hidup, paragraf antarhalaman, tabel tanpa garis, daftar, catatan kaki, link,
  tanda hubung lunak). Anotasi yang terlihat (stempel, tanda tangan, isian) ikut semua konversi (`IPdfDocument.FlattenAnnotations`). Rencana: perbaiki engine per ronde sampai akurat, satukan dua mode Word menjadi pilihan otomatis, ronde 2 ikut rilis 0.29.2 (pemilik setuju 2026-12-22).
- **Rilis 0.29.2** di branch `release/0.29.2` (keputusan pemilik 2026-12-22): semua perbaikan termasuk engine PDF → Word, tetapi konversi PDF ↔ EPUB
  disembunyikan lewat `AppServices.EbookConversion` (bawaan mati: tombol, menu, pintasan, serta simpan/ekstrak/pisah/gabung e-book menjadi PDF; membaca EPUB
  tetap ada). Menyalakannya lagi: ubah bawaannya, kembalikan entri catatan rilisnya, dan sesuaikan tes `ConvertingBetweenPdfAndEpub_IsHidden`.
- **0.29.3** di branch `feat/pages-tabs-vertical-text`: watermark bawaan Sekali; edit teks vertikal (`TextEdit.Direction`: posisi edit di halaman yang diputar balik
  oleh arah teks, `/Rotate` diubah hanya selama edit diterapkan); gabung dua jendela (`MainWindow.Join`, `IWindowDrags`: hanya Windows yang memberi tahu jendela
  digeser, OS lain lewat File → Gabungkan semua jendela); seret urutan halaman (`DocumentView.PageDrag`) dan salin/potong/tempel halaman (`PageClipboard`:
  panggil `BeforeOverwriteAsync` sebelum menimpa file sumber).
  Thumbnail bergerak lewat `Motion`/`DocumentView.PageMotion` (hanya gambar yang bergerak; data langsung final), garis merah = `DocumentViewModel.PasteLine`.
  **Ketik langsung di halaman** (`TextParagraph` → `ParagraphText` → `TextEdit.Placed`; UI `TypingViewModel`/`ParagraphEditor`): panggil `FinishTyping()` sebelum apa pun yang membaca atau
  mengubah dokumen. Menimpa file yang terbuka: `PageRenderService.HoldAsync` (bukan hanya `ReleaseAsync`), agar render tidak membukanya lagi.
- **Rilis 0.29.3** di branch `release/0.29.3` (keputusan pemilik 2026-12-24): gabungan `feat/pages-tabs-vertical-text`, `feat/print-options`, dan `feat/msix-store`; paketnya juga untuk Microsoft Store.
- **Opsi cetak** di branch `feat/print-options` (permintaan pengguna: cetak skripsi): letak halaman di kertas dihitung satu kali di `SalPDF.Core.Printing.PrintLayout`, dipakai pratinjau
  (`PrintPreview`) dan cetak Windows. `PrintRequest.PdfPath` berisi tepat halaman yang dicetak, sesuai urutannya (tanpa daftar halaman terpisah). Ukuran kertas & area cetak dari
  `GetDeviceCaps`, bukan `PageSettings.PrintableArea` (selalu tegak, salah untuk landscape). Dialog sistem = `PrintDlgEx` (`SystemPrintDialog`), hanya bertanya; yang mencetak tetap
  `WindowsPrintService`. CUPS tidak punya skala % untuk PDF: `PageScaler`. Tes: `tests/SalPDF.Desktop.Tests` (hanya memakai "Microsoft Print to PDF"; `SALPDF_TEST_DIALOGS=1` membuka
  dialog Windows sebentar).
- **Microsoft Store** di branch `feat/msix-store`: paket MSIX (`packaging/msix.sh`, manifest & logo di `packaging/msix`) dari hasil `packaging/publish.sh` yang juga dipakai `pack.sh`.
  Versi Store = angka pertama + 1 (`0.29.3` → `1.29.3.0`). Salinan dari Store (`StorePackage`): tanpa Velopack/registrasi sendiri/menu cek versi (`AppServices.UpdatesFromStore`), data di
  `LocalState`/`TempState` paket; versi lama yang masih terpasang dihapus dari sana setelah pengguna setuju (`OlderCopy` + `OutsidePackage`, 0.29.4), settings & API key-nya diambil alih sekali.
  Versi installer di Windows mengarah ke Store (`StoreMove`, 0.29.4; keputusan pemilik 2026-12-25): **terbitkan di Store dulu, baru di GitHub**
  (rilis dari tag menunggu sebagai draft sampai diterbitkan dari halaman Releases). CI memasang dan menghapusnya sungguhan (`packaging/test-msix.ps1`). Identitas dari variabel repo `MSIX_*`; langkah pemilik, teks listing, dan
  hal terbuka (AGPL vs syarat lisensi Store) di `docs/MICROSOFT-STORE.md`; kebijakan privasi `docs/PRIVACY.md`.
- **0.29.4** di branch `feat/many-files-and-explorer` (usul pengguna): sisipkan banyak PDF sekaligus, seret file ke sela thumbnail, dan menu klik kanan Explorer
  (`ExplorerMenu` di `SalPDF.Desktop`, ikut `WindowsRegistration`; `SalPDF quick …` → `SingleInstance` → `App.RunFromOtherInstance` → `QuickTasksViewModel`). Hasil di folder yang sama
  dengan nama baru (`FileNames.Free`), file asli tidak pernah ditimpa. SalPDF bisa berjalan tanpa jendela utama selama tugas ini (`App.StartTask`). Windows mengabaikan `MultiSelectModel`
  pada entri submenu: "Pisahkan" juga muncul untuk banyak file, jadi ditanya sekali untuk semuanya. Tes menu sungguhan: `ExplorerMenuTests`. Versi Store punya menu yang sama dari kode native
  (`native/explorer`); mengubah menu = ubah `ExplorerMenu`, `salpdf_explorer.c`, dan manifest (`StoreMenuTests` membandingkan).
- **Panduan** di branch `feat/guides` (konsep disetujui pemilik 2026-12-25; ikut 0.29.4): 17 panduan (ID + EN, bahasa lain memakai EN) dari satu sumber `guide/` untuk aplikasi
  (`SalPDF.UI/Guide`: `GuideWindow`, `GuideButton` "?"; `F1` membuka panduan sesuai yang sedang dikerjakan, `GuideBook.For`) dan web (`guide/web/build.py` → GitHub Pages lewat
  `guide.yml`, hanya jika variabel repo `GUIDE_PAGES` = `true`). Nama tombol di teks = kunci `Strings.resx`. Gambar direkam dari aplikasi oleh `GuideRecorder` (tes Explicit):
  rekam ulang bila tampilan atau langkahnya berubah, lihat `guide/README.md`. Fitur baru yang menonjol: tambahkan panduannya.
- **Ribbon & tema** (permintaan pemilik 2026-12-25; ikut 0.29.4): perintah penting = kelas `rb key` + `IconLabel Plate="True"` dengan kuas warnanya (`WordBrush`, `CombineBrush`, …); setiap
  kelompok punya nama (`GroupXxx`). Jendela sempit: baris atas mengalah bertahap (`compact` → `small` → `tight`), Beranda lewat kelas `first`/`second`. Tema: `SalPDF.UI/Themes/AppTheme.cs`
  menimpa kuas, sudut, dan warna Fluent di `Application.Resources`, jadi **jangan menulis warna langsung di view**: pakai `DynamicResource` (`BrandBrush` untuk bidang berisi teks putih,
  `AccentTextBrush` untuk teks/ikon). Office → PDF: `OfficeComConverter` memanggil Excel dengan budaya en-US dan selalu menutup proses miliknya; gambar → PDF lewat `PicturesToPdf`.
