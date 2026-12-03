# ADR-0001 — Engine PDF: MuPDF lewat lapisan C sendiri (`salpdf_mupdf`)

- Status: **Diterima** (2026-12-03, disetujui pemilik project)
- Konteks: SPIKE-001 (`docs/spikes/SPIKE-001-pdf-engine.md`), log lengkap di `docs/spikes/SPIKE-001-log.md`

## Keputusan

SalPDF memakai **MuPDF** (AGPL-3.0, tag versi dikunci; saat ini 1.28.7) di balik `IPdfEngine`. Aksesnya **tidak** lewat
MuPDF.NET maupun binding SWIG resmi, melainkan lewat **lapisan C tipis milik sendiri** (`native/shim/salpdf_mupdf.c`,
AGPL-3.0-or-later):

- MuPDF dan lapisan C dibangun **statis menjadi satu library native per RID** (`libsalpdf_mupdf.so`,
  `libsalpdf_mupdf.dylib`, `salpdf_mupdf.dll`). Hanya simbol `salpdf_*` yang diekspor.
- **Setiap dokumen memiliki `fz_context` sendiri tanpa lock dan tanpa clone.** Dokumen berbeda tidak berbagi state
  MuPDF, sehingga render/ekstraksi paralel berskala. Satu dokumen hanya dipakai satu thread pada satu waktu; sisi .NET
  mengunci per dokumen.
- Antarmuka .NET memakai `LibraryImport` dengan string UTF-8 eksplisit (ramah AOT/trimming, aman untuk path non-ASCII di
  Windows). Data besar (piksel, teks terstruktur) dikirim sebagai satu buffer per halaman.
- Font pengganti bawaan MuPDF dikurangi saat build: `TOFU_CJK_EXT`, `TOFU_EMOJI`, `TOFU_HISTORIC`, `TOFU_SIL`
  (CJK dasar tetap ada).
- Antar dokumen (sisip/gabung halaman): karena konteks terpisah, halaman sumber diimpor lewat snapshot PDF sumber yang
  dibuka di konteks tujuan dan di-cache selama sumber tidak berubah (`pdf_graft_mapped_page`).

## Alternatif yang ditolak

| Opsi | Alasan ditolak |
|---|---|
| MuPDF.NET ≥ 3.2.6 | Gerbang 0 gagal: Artifex Community License (non-komersial). Tidak ada native macOS/win-arm64/mobile. |
| Binding SWIG resmi (`mupdfwrap --csharp`) | Semua fitur jalan (13/13), tetapi: satu konteks global yang di-clone per thread → lock bersama, paralel 4 thread **0,66×**; teks ~20 P/Invoke per karakter; ±68 MB native (3 library); generator butuh clang-python yang tidak jalan di macOS dan Windows arm64; marshalling string ANSI di Windows. |
| PDFium (bblanchon, Apache-2.0) | Tidak thread-safe (paralel 0,92×), tanpa enkripsi saat simpan, redaksi, tulis metadata, maupun buka gambar. Tetap menjadi cadangan di balik `IPdfEngine`. |

## Bukti (SPIKE-001, Linux x64 / WSL, 14 CPU)

| Gerbang | Hasil lapisan C | Batas |
|---|---|---|
| 0 Lisensi | AGPL-3.0, sama dengan SalPDF | ✅ |
| 3 Fitur F1–F13 | 13/13 test kontrak di keenam RID. Render dan teks sudah dibandingkan dengan adapter SWIG sebelum SWIG dihapus. | ✅ |
| 4 Buka 600 hlm | 0,5–1,3 ms (6 RID) | ≤ 200 ms ✅ |
| 4 Render pertama A4 150 DPI | 6,5–16 ms; satu pencilan 119 ms di runner osx-x64 (fixture sejenis 24 ms di run yang sama) | ≤ 100 ms ✅ (ukur ulang osx-x64) |
| 4 Teks terstruktur | 510–1370 hlm/dtk | ≥ 50 ✅ |
| 4 Paralel 4 thread | WSL: median 2,49× (shim dinamis) dan 2,62× (library statis, 2,01–3,22). Runner CI bersama: 1,46–2,81× (PDFium 0,73–1,29×) | ≥ 2,5× ⚠️ belum terbukti |
| 4 Pertumbuhan memori | 0–6,3 MB | ≤ 150 MB ✅ |
| 5 Fuzz 50 file | 0 crash, 0 timeout di keenam RID (26 ditolak dengan exception terkelola) | ✅ |
| 6 Ukuran / trimming | **18,5–20,1 MB** per RID di CI (20,6 MB build WSL), satu library statis, 25 ekspor; 0 peringatan trim/AOT analyzer | ≤ 40 MB ✅ |

Gerbang 1–2 (build dan test di 6 RID: win/linux/osx × x64/arm64) **lolos**: workflow `.github/workflows/spike-pdf-engine.yml`
pada commit `966be57`, 6/6 job hijau. Angka per RID ada di log spike, langkah 6.

## Konsekuensi

- (+) Satu file native per RID, tanpa rpath/install-name antar library, build C biasa (Makefile MuPDF / `mupdf.sln`).
- (+) API .NET dirancang sesuai kebutuhan SalPDF dan siap untuk Android/iOS (library statis yang sama, tanpa spawn proses).
- (−) Kode C sendiri harus dirawat saat MuPDF naik versi. Mitigasi: lapisan ditulis setipis mungkin, test kontrak per
  RID, dan versi MuPDF dikunci (aturan regression gate no. 8).
- (−) Satu dokumen tidak bisa dirender paralel dari beberapa thread. Untuk paralelisme halaman, buka dokumen yang sama
  sekali per worker (biaya buka ~1 ms).
- (−) Pengukuran paralel Gerbang 4 berderau di VM dan di runner CI bersama (1,46–2,81×). Ukur ulang di mesin fisik
  ≥ 4 core sebelum fase 2. Bila median
  turun di bawah 2,5×, langkah berikutnya: render ke buffer milik pemanggil (pool) untuk menghapus alokasi per halaman.
- Lisensi: seluruh distribusi tetap AGPL-3.0. Kode sumber lapisan C dan resep build MuPDF ada di repo ini.
