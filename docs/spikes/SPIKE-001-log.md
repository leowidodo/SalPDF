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

### Langkah 3 — adapter MuPDF (`spike/SalPDF.Engine.MuPdf`) di Linux x64 (WSL Ubuntu 24.04, 14 CPU)
- Binding: `mupdf.cs` hasil SWIG (8,9 MB) dikompilasi di proyek terpisah `SalPDF.Engine.MuPdf.Bindings` (analyzer mati
  hanya di situ). File ini dan library native **tidak di-commit**; lokasinya `native/build/<rid>/` (lihat `spike/MuPdf.props`).
  Tanpa build MuPDF, proyek tetap terkompilasi sebagai stub dan test MuPDF berstatus *Skipped*.
- **Test kontrak: 13/13 lulus** (F1 AES-256 + password, F2 xref rusak, F3 render + anotasi, F4 teks/font/gaya/warna,
  F5 gambar + garis, F6 operasi halaman + merge/split, F7 kompresi, F9 tambah teks, F10 redaksi, F11 metadata + kunci
  `/SalPDFTextEdits`, F12 render paralel deterministik, F13 PNG/TIFF sebagai dokumen).
  - Toleransi F4/F9 dibuat relatif terhadap ukuran font: MuPDF memakai ascender/descender font (Nimbus: 1,075/0,3 em),
    PDFium memakai kotak glyph. Keduanya sah. Posisi X dan baseline tetap diuji ketat.
- Temuan binding:
  - Konstruktor `FzBuffer(string, size)` ternyata memanggil `fz_new_buffer_from_base64`. Pakai `fz_append_string`.
  - Union `fz_stext_block.u` tidak diekspos SWIG, jadi `ExtractLines` memakai heuristik bbox tipis pada blok vektor.
  - String P/Invoke memakai marshalling default (`LPStr`): UTF-8 di Linux/macOS, **ANSI di Windows**. Path dan metadata
    non-ASCII di Windows perlu dicek di CI (F11 memakai "é"). Mitigasi bila gagal: patch typemap SWIG ke `LPUTF8Str`.
- Gerbang 4 (sama-sama di WSL, MuPDF | PDFium):
  - Buka 600 hlm: 0,77 ms | 0,73 ms → lulus.
  - Render pertama A4 150 DPI: 18,1 ms | 25,0 ms → lulus.
  - Teks terstruktur: 72 hlm/dtk | 234 hlm/dtk → lulus (≥ 50). MuPDF lebih lambat karena ~20 panggilan P/Invoke per
    karakter lewat SWIG. Bisa dioptimalkan nanti (shim native yang mengembalikan satu buffer per halaman).
  - Pertumbuhan memori: 0 MB | 0 MB → lulus.
  - **Paralel 4 thread: 0,52× | 1,00× → keduanya GAGAL** (≥ 2,5×). Analisis MuPDF:
    - Halaman gambar berskala baik: image-heavy 150 DPI **2,88×**. Halaman teks tidak: text-60 72 DPI 0,51×, 150 DPI 1,09×.
    - Bukan GC: dengan LOH threshold/gen0 besar (0 GC gen2) hasilnya tetap 0,47–0,57×.
    - **4 proses terpisah berskala sempurna** (4× pekerjaan dalam waktu dinding yang sama: 3,45 s vs 3,44 s).
    - Penyebab: binding C++ meng-clone satu `fz_context` global per thread. Semua thread berbagi lock global MuPDF
      (`FZ_LOCK_ALLOC` untuk setiap keep/drop refcount, `FZ_LOCK_GLYPHCACHE` untuk setiap glyph), sehingga render teks
      berebut `std::mutex`.
- Gerbang 5: 50 PDF rusak → **0 crash**, 0 timeout (24 terbuka/diperbaiki, 26 ditolak dengan error terkelola).
  MuPDF memperbaiki lebih banyak file daripada PDFium (4 terbuka).
- Gerbang 6: trimming (`PublishTrimmed`, self-contained linux-x64) → **0 peringatan IL**, aplikasi hasil trim berjalan.
  Ukuran native: `libmupdf.so` 61,1 MB (strip tidak mengurangi; isinya hampir seluruhnya font bawaan),
  `libmupdfcpp` 2,4 MB, `mupdfcsharp` 5,1 MB (setelah strip) → **melebihi 40 MB dengan set font default**.
  MuPDF mendukung build tanpa sebagian font (`XCFLAGS` dengan `TOFU_*`). Hasil ukur `libmupdf.so` setelah strip:
  - `-DTOFU_CJK_EXT -DTOFU_EMOJI -DTOFU_HISTORIC -DTOFU_SIL` (CJK dasar tetap ada): **28,9 MB** → total runtime
    ≈ 36,4 MB → **lulus** (≤ 40 MB).
  - Ditambah `-DTOFU_CJK` (tanpa CJK sama sekali): 25,4 MB → total ≈ 32,9 MB.
  - Usulan: varian pertama. Font hanya dipakai sebagai pengganti untuk PDF yang tidak menyematkan fontnya; CJK dasar
    tetap tersedia. Keputusan final dicatat di ADR.

### Langkah 4 — eksperimen: lapisan C tipis `salpdf_mupdf` (konteks independen per dokumen)
- Tujuan: menguji apakah kegagalan paralel (Gerbang 4) berasal dari konteks bersama binding C++.
- Implementasi:
  - `native/shim/salpdf_mupdf.c` (~250 baris, AGPL) di atas API C MuPDF, dibangun oleh `native/build-shim.sh`, 26 KB.
  - Setiap dokumen memiliki `fz_context` sendiri **tanpa lock dan tanpa clone**, jadi antar-dokumen tidak berbagi state
    MuPDF apa pun.
  - Teks dikirim sebagai satu buffer rekaman biner per halaman, bukan ~20 P/Invoke per karakter.
  - Sisi .NET: `MuPdfMtEngine` (`mupdf-mt`, hanya Render + StructuredText) memakai `LibraryImport` dengan string UTF-8.
- Kesetaraan (`MuPdfMtEquivalenceTests`) terhadap adapter SWIG: piksel sama (selisih kanal ≤ 2) dan rekaman teks identik
  (teks, kotak, font, ukuran, gaya, warna).
  - Catatan: render ke pixmap **dengan** alpha memberi selisih sampai 17 pada tepi anti-aliasing. Karena itu shim
    meniru `fz_new_pixmap_from_page` (tanpa alpha, latar putih).
- Hasil (WSL, 14 CPU):

  | Metrik | mupdf-mt | mupdf (SWIG) | pdfium |
  |---|---:|---:|---:|
  | Paralel 4 thread, bench Gerbang 4, 5× ulang | 2,58 / 2,49 / 2,05 / 2,54 / 2,39 → **median 2,49×** | median 0,66× | median 0,92× |
  | Render pertama A4 150 DPI | 9,0 ms | 14–18 ms | 25 ms |
  | Teks terstruktur | **510–550 hlm/dtk** | 72–159 hlm/dtk | 234 hlm/dtk |
  | Memori | 0 MB | 0 MB | 0 MB |
  | Fuzz 50 file | 0 crash (24 terbuka) | 0 crash | 0 crash |

  - Beban lebih panjang (dbg harness, median 3): teks 72 DPI ×10 putaran **2,33×**, teks 150 DPI **3,09×**,
    image-heavy 150 DPI 2,6–2,9×. Pada beban yang sama SWIG hanya 0,5–1,7×.
  - Sisa batas pada halaman kecil 72 DPI adalah biaya tetap per render (alokasi pixmap + salin ke `byte[]`), bukan lock
    MuPDF. GC dan ambang `mmap` glibc diuji dan tidak berpengaruh jelas.
  - Pengukuran paralel Gerbang 4 (sekali lintas 60 halaman @72 DPI, ±100 ms) sangat berderau di WSL (2,05–3,44×
    untuk konfigurasi yang sama). Usulan: ukur dengan beban lebih panjang dan di mesin non-VM.
- Kesimpulan eksperimen:
  - Lock bersama binding C++ adalah penyebab utama. Dengan konteks per dokumen, skala paralel naik ~3,8× (0,66 → 2,49
    median), tepat di batas gerbang.
  - Bonus: teks ~3–7× lebih cepat, render pertama ~1,5–2× lebih cepat.
- Implikasi arsitektur, untuk ADR:
  - Jalur shim C sendiri bisa menggantikan binding SWIG sepenuhnya.
  - Ukuran turun: tanpa `libmupdfcpp` (2,4 MB) dan `mupdfcsharp` (5,1 MB) → ≈ 29 MB dengan font `TOFU_CJK_EXT`.
  - Tidak perlu clang-python, yang justru menjadi kendala build di macOS dan Windows arm64. Cukup build C biasa MuPDF.
  - `LibraryImport` ramah AOT/trimming, dan string UTF-8 terkontrol di semua OS (menyelesaikan risiko ANSI di Windows).
  - Biaya: kode C sendiri yang harus dirawat saat MuPDF naik versi. API C MuPDF relatif stabil.

### Langkah 5 — adopsi lapisan C (ADR-0001) dan build statis satu library
- Keputusan pemilik project (2026-12-03): pakai lapisan C sendiri; binding SWIG dihapus. Lihat `docs/adr/0001-pdf-engine.md`.
- Semua fitur F1–F13 dipindah ke `native/shim/salpdf_mupdf.c`: buka/buat, render, teks terstruktur + gambar + garis,
  rotasi/hapus/pindah halaman, impor halaman antar dokumen (snapshot terdekripsi + `pdf_graft_mapped_page`, di-cache per
  versi sumber), teks/watermark (Helvetica WinAnsi + ExtGState untuk opasitas), redaksi, metadata termasuk kunci halaman
  lama `/SalPDFTextEdits`, simpan dengan AES-256 dan izin.
- Sisi .NET: satu `MuPdfEngine` di atas `LibraryImport` (UTF-8), kunci per dokumen, `IsAotCompatible` → 0 peringatan
  trim/AOT analyzer.
- Build:
  - Linux/macOS: `native/build-mupdf.sh` → `make libs` (statis, `-ffunction-sections -fdata-sections -fvisibility=hidden`
    + flag TOFU) lalu satu `cc -shared` dengan `--gc-sections` dan version script (hanya `salpdf_*`; macOS
    `-dead_strip` + `exported_symbols_list`).
  - Windows: `native/build-mupdf-windows.ps1` → `mupdf.sln /t:libmupdf` (flag lewat `CL`, CRT statis lewat `_CL_=/MT`)
    lalu `link /DLL /LTCG /OPT:REF /OPT:ICF`.
  - Keluaran per RID: library + `BUILDINFO.txt` (tag/commit MuPDF, compiler, flag font, SHA-256 shim) + `SHA256SUMS`.
- Hasil Linux x64 (WSL, 14 CPU):
  - `libsalpdf_mupdf.so` **20,6 MB** (dulu 3 library ±68 MB, lalu ±29 MB), 25 simbol ekspor, `NEEDED` hanya libc/libm.
  - Test kontrak MuPDF **13/13** (dengan `SALPDF_REQUIRE_MUPDF=1`).
  - Gerbang 4: buka 600 hlm 1,26 ms; render pertama 15,7 ms; teks 672 hlm/dtk; memori +6,3 MB.
  - Paralel 4 thread, 6 kali ukur: 3,22 / 2,01 / 2,94 / 2,33 / 2,91 / 2,31 → **median 2,62×** (PDFium median 0,88×).
    Tetap berderau di WSL.
  - Gerbang 5 fuzz 50 file: 0 crash, 0 timeout (24 terbuka, 26 ditolak dengan `PdfEngineException`).
- Workflow `spike-pdf-engine.yml` ditulis ulang: satu job per RID (linux/osx/win × x64/arm64) yang membangun library native,
  lalu menjalankan Gerbang 6, test kontrak, dan bench. Hasil per RID dicatat di langkah berikut.

### Langkah 6 — hasil CI per RID (gerbang 1–6)
- Run `spike-pdf-engine` pada commit `966be57` (2026-12-03): **6/6 job hijau** (GitHub-hosted runner, 3–4 vCPU bersama).
- Gerbang 1–2 (build + test): library native terbangun di keenam RID; test kontrak MuPDF **13/13** di semua RID
  (`SALPDF_REQUIRE_MUPDF=1`, jadi tidak ada yang dilewati).
- Gerbang 6 (ukuran library native, satu file per RID):

  | RID | MB |
  |---|---:|
  | linux-x64 | 19,7 |
  | linux-arm64 | 19,4 |
  | osx-x64 | 18,9 |
  | osx-arm64 | 18,5 |
  | win-x64 | 20,1 |
  | win-arm64 | 19,7 |

- Gerbang 4 (MuPDF; median per fixture):

  | RID | CPU | Buka 600 hlm (ms) | Render pertama (ms) | Teks (hlm/dtk) | Paralel 4 thread | Memori (MB) | PDFium paralel |
  |---|---:|---:|---:|---:|---:|---:|---:|
  | linux-x64 | 4 | 0,47 | 6,52 | 1369 | 1,76× | 4,8 | 1,29× |
  | linux-arm64 | 4 | 0,66 | 7,72 | 890 | 2,61× | 0,0 | 1,07× |
  | osx-x64 | 4 | 1,17 | 118,99 ⚠️ | 621 | 1,46× | 0,0 | 0,91× |
  | osx-arm64 | 3 | 0,68 | 10,12 | 810 | 1,53× | 0,0 | 0,73× |
  | win-x64 | 4 | 1,18 | 9,87 | 901 | 2,46× | 0,0 | 0,98× |
  | win-arm64 | 4 | 0,91 | 7,39 | 1015 | 2,81× | 0,0 | 0,95× |

  - osx-x64 render pertama 119 ms adalah pencilan pada satu fixture (`text-60`). Fixture `text-600` dengan jenis halaman
    yang sama hanya 24 ms di run yang sama. Run osx-x64 sebelumnya lolos batas 100 ms. Runner Intel macOS dikenal
    lambat dan berbagi CPU; perlu diukur ulang, bukan dianggap regresi engine.
  - Paralel 4 thread pada runner bersama tersebar 1,46–2,81× (osx-arm64 hanya 3 vCPU). PDFium tidak berskala di
    mana pun (0,73–1,29×). Gerbang 4 paralel **tetap belum terbukti** di runner CI; ukur di mesin fisik ≥ 4 core.
- Gerbang 5 (fuzz 50 file): **0 crash, 0 timeout** di semua RID (24 terbuka, 26 ditolak dengan `PdfEngineException`).
- Perbaikan selama langkah ini (bukan masalah engine):
  - Job Windows sempat menggantung di bench. Penyebabnya harness fuzz: stdout proses anak dibaca sampai habis
    sementara stderr penuh (buffer pipe Windows jauh lebih kecil dari Linux) → deadlock. Kini kedua pipe dibaca async,
    proses anak di-kill setelah 30 detik, dan tiap perintah bench dibatasi `timeout 600` + `timeout-minutes: 45`.
  - Penerbitan laporan gagal di Windows karena Python memakai cp1252 untuk `≤`, `×`, `—`. Diatasi dengan
    `PYTHONUTF8=1` di workflow.
- Installer: workflow `release.yml` membangun installer Velopack `0.1.0-ci.3` untuk keenam RID dengan engine di atas
  (Setup.exe win-x64 ±71,8 MB, AppImage linux-x64 ±62,5 MB), setelah test UI dengan render MuPDF nyata lolos di tiap RID.
