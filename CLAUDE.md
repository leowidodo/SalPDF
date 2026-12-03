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

- Produk gratis untuk umum, open source, lisensi **AGPL-3.0** (`LICENSE`).
- Hanya library/tool gratis dengan lisensi yang kompatibel dengan AGPL-3.0: MIT, Apache-2.0, BSD, MPL-2.0, LGPL, GPL-3.0, AGPL-3.0
  (OFL untuk font). **Tidak boleh ada library berbayar, trial, atau berlisensi non-komersial.**
- Engine PDF utama: **MuPDF**. ⚠️ Paket NuGet **MuPDF.NET ≥ 3.28 berlisensi Artifex Community License (non-komersial),
  sehingga DILARANG dipakai.** Status: menunggu keputusan Q1 di `docs/MIGRATION_PLAN.md` (rekomendasi: MuPDF C library
  AGPL + binding sendiri di balik `IPdfEngine`; fallback PDFium). Jangan menambah paket engine sebelum Q1 diputuskan.
- UI lintas platform: **Avalonia UI**.
- Target sekarang: installer Windows (.exe/.msi), Linux (AppImage/.deb), macOS (.dmg), auto-update (Velopack),
  dibangun otomatis lewat GitHub Actions.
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
- **Setiap fitur konversi wajib punya test dan masuk benchmark** (`tests/corpus` + `tests/SalPDF.Benchmark`).
- Setiap laporan hasil konversi jelek dari pengguna (yang sudah diizinkan) ditambahkan ke corpus (`tests/corpus/_quarantine/` → kategori).
- Jika ada keputusan penting yang tidak jelas, **tanya pemilik project**. Jangan menebak.

## 4. Regression gate (ATURAN WAJIB)

Prinsip: **tidak boleh ada yang memburuk.**

1. Skor disimpan **per dokumen × per format output × per metrik** (teks, layout, tabel, font, komposit) di
   `tests/corpus/baseline.json`, bukan hanya rata-rata.
2. Perubahan dinyatakan **GAGAL** jika salah satu terjadi:
   - ada satu dokumen yang skornya turun **> 0,5%** (definisi persis: lihat Q8; sementara relatif, `baru < lama × 0,995`);
   - dokumen yang sebelumnya skor **sempurna** tidak lagi sempurna;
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

## 5. Perintah (diisi saat fase 2 dimulai)

```powershell
dotnet build SalPDF.sln -c Release
dotnet test SalPDF.sln -c Release
dotnet run --project tests/SalPDF.Benchmark -- --gate
```

## 6. Status

- Fase 1 (analisis & perencanaan) selesai: `docs/MIGRATION_PLAN.md`.
- **Fase 2 belum dimulai.** Tunggu persetujuan pemilik project dan jawaban pertanyaan Q1–Q12.
