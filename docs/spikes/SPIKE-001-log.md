# SPIKE-001 — Log kerja

Catatan kronologis selama spike berjalan. Hasil akhirnya dirangkum di `docs/adr/0001-pdf-engine.md`.

## 2026-12-03

### Langkah 1 — MuPDF.NET resmi
- Gagal di **Gerbang 0 (lisensi)**: semua versi ≥ 3.2.6 memakai Artifex Community License (non-komersial). Detail ada di SPIKE-001 §2.
- Tidak ada native macOS/win-arm64/mobile di `MuPDF.NativeAssets` 1.28.6.

### Langkah 2 — binding C# resmi (SWIG, `scripts/mupdfwrap.py --csharp`) dari MuPDF 1.28.7 (AGPL-3.0)
- Source di-clone dari tag `1.28.7` (dengan submodule `thirdparty/`) ke `native/build/` (di-gitignore).
- **Windows lokal: tidak bisa dibangun di mesin pengembang ini.** Visual Studio Community 2026 terpasang **tanpa** workload
  "Desktop development with C++" dan tanpa Windows SDK, sehingga libclang gagal menemukan `stddef.h` (fatal) dan parse header MuPDF
  berhenti. Error yang muncul kemudian di mupdfwrap: `class_add_iterator` → `fz_stext_block` tidak ditemukan. Ini **bukan** bug MuPDF.
  Menjalankan file `.bat` dari `%TEMP%` juga diblokir group policy.
  → Windows dibangun di GitHub Actions (`windows-latest` punya VS + SDK), atau setelah workload C++ dipasang (perlu izin/admin).
- **Catatan dari CI resmi MuPDF** (`.github/workflows/test_csharp.yml`): CI upstream untuk C# hanya berjalan di `ubuntu-latest` dan
  `windows-latest`. Komentar di file itu menyebut *"Clang-python appears to not find any functions on macos"* (2023-02-10).
  → **Risiko Gerbang 1 untuk macOS.** Mitigasi yang akan diuji: hasilkan source C++/SWIG sekali di Linux, lalu kompilasi native
  di runner macOS (x64 & arm64) dengan clang biasa (tanpa clang-python).
- Linux (WSL Ubuntu 24.04, x86_64): build berjalan dengan `libclang` + `swig` dari PyPI di venv, tanpa sudo.

### Pembanding PDFium (bblanchon 152.0.7961, Windows x64, 14 CPU)
- Test kontrak: **9 lulus, 4 dilewati** (tidak didukung PDFium: enkripsi AES saat simpan, redaksi, tulis metadata/kunci halaman, buka gambar).
- Gerbang 4: buka 600 hlm 0,97 ms · render pertama 150 DPI 19,5 ms · teks 377 hlm/detik · **paralel 4 thread 0,90×**
  (PDFium tidak thread-safe, jadi harus di-lock global) · pertumbuhan memori 0 MB.
- Gerbang 5: 50 PDF rusak → 0 crash, 0 timeout (46 ditolak dengan error terkelola, 4 terbuka).
