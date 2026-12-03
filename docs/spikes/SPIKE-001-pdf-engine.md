# SPIKE-001 — Evaluasi engine PDF (Q1)

Status: **DISETUJUI untuk dijalankan** (keputusan pemilik project, 2026-12-03) · Batas waktu: **10 hari kerja**
Hasil akhir dicatat sebagai `docs/adr/0001-pdf-engine.md`.

## 1. Urutan evaluasi (sesuai keputusan Q1)

1. **MuPDF.NET resmi (Artifex, NuGet)** dipakai jika lolos semua kriteria di §3.
2. **Binding MuPDF resmi hasil SWIG** (`scripts/mupdfwrap.py --csharp` dari repo `mupdf`), atau shim C tipis milik kita,
   hanya jika MuPDF.NET tidak memadai.
3. **Fallback PDFium** (bblanchon/pdfium-binaries, BSD-3/Apache-2.0) + PdfPig + PDFsharp, jika jalur MuPDF gagal.

## 2. Temuan awal untuk langkah 1 (diverifikasi 2026-12-03)

| Versi MuPDF.NET | Lisensi di NuGet | Native assets | Catatan |
|---|---|---|---|
| 4.1.2 (terbaru, MuPDF 1.28.6) | **Artifex Community License v1** | `MuPDF.NativeAssets`: Windows x64/x86, Linux x64/arm64/arm | Tanpa macOS, win-arm64, Android, iOS |
| 3.28.x, 3.2.17, 3.2.6 | **Artifex Community License v1** | sama | — |
| 2.0.2 (Mei 2024) | AGPL-3.0 / komersial | **tidak ada**: pengguna harus membangun `mupdfcpp64.dll` + `mupdfcsharp.dll` sendiri | Usang (net7.0), berbasis MuPDF lama, panduan hanya Windows/Visual Studio |

Artifex Community License melarang **Commercial Use**, yang didefinisikan luas sebagai penggunaan yang "directly or indirectly
generates revenue". Lisensi itu juga melarang distribusi source yang dimodifikasi. Karena itu lisensi ini **tidak kompatibel dengan AGPL-3.0**
dan melanggar aturan "tanpa library berlisensi non-komersial". **Jadi semua versi MuPDF.NET ≥ 3.2.6 gagal di Gerbang 0 (lisensi).**
Versi 2.0.2 lolos lisensi, tetapi tidak membawa native, sehingga pada praktiknya sama dengan langkah 2 dengan kode yang lebih tua.

Kesimpulan: evaluasi langsung berlanjut ke **langkah 2**, yaitu binding C# resmi yang dihasilkan dari source MuPDF (AGPL-3.0)
pada tag rilis terkunci. Pustaka C MuPDF tetap berlisensi AGPL-3.0 (dual-license dengan komersial) menurut dokumentasi resmi.
API tingkat tinggi gaya MuPDF.NET tidak dipakai. Kita membuat adapter sendiri di balik `IPdfEngine`.

Sumber: nuget.org/packages/MuPDF.NET (2.0.2, 3.2.6, 3.2.17, 4.1.2 + halaman License), nuget.org/packages/MuPDF.NativeAssets,
github.com/ArtifexSoftware/MuPDF.NET/blob/main/LICENSE.md, mupdf.readthedocs.io/en/latest/license.html,
mupdf.readthedocs.io/en/latest/reference/cxx-and-derived-bindings.html.

## 3. Kriteria lulus

Kandidat **lulus** jika Gerbang 0–4 lolos semua. Gerbang 5–6 harus lolos, atau punya rencana perbaikan yang jelas dan berukuran ≤ M.

### Gerbang 0 — Lisensi
- Setiap artefak yang didistribusikan (managed + native + data) berlisensi AGPL-3.0 atau kompatibel. Bukti: file lisensi + versi/tag + hash.
- Tidak ada komponen non-komersial, trial, atau berbayar di rantai dependency (termasuk transitive).

### Gerbang 1 — Build (di GitHub Actions, dari tag terkunci)
- Native + binding dibangun dari source dengan tag/commit terkunci untuk **win-x64, win-arm64, linux-x64, linux-arm64, osx-x64, osx-arm64**.
- Build dapat diulang. SHA-256 artefak native tercatat di `native/mupdf.lock.json`.
- Mobile tidak menjadi syarat lulus, tetapi wajib ada **catatan kelayakan**: percobaan build `android-arm64` (NDK) dan `ios-arm64` (statis),
  plus kompatibilitas binding dengan trimming/AOT. Kandidat gagal jika mobile terbukti mustahil.

### Gerbang 2 — Test di 3 OS
- Satu suite xUnit (`tests/SalPDF.Engine.Spike.Tests`) lulus 100% di runner: `windows-latest` (x64), `windows-11-arm`,
  `ubuntu-latest` (x64), `ubuntu-24.04-arm`, `macos-latest` (arm64), `macos-13` (x64).

### Gerbang 3 — Fitur inti (masing-masing punya test)
| # | Fitur | Bukti |
|---|---|---|
| F1 | Buka PDF; password user/owner; AES-128/256 (R4/R5/R6) | Fixture terenkripsi terbuka dengan password benar dan ditolak dengan password salah |
| F2 | Perbaikan file rusak ringan (xref rusak) | Fixture rusak tetap bisa dibuka |
| F3 | Render halaman → RGBA pada DPI tertentu, termasuk anotasi | Render cocok dengan referensi (SSIM ≥ 0,99 pada renderer yang sama) |
| F4 | Structured text: karakter + bbox + font + ukuran + flag bold/italic + warna; blok/baris | Teks fixture sintetis 100% cocok, bbox ±0,5 pt |
| F5 | Ekstraksi gambar (dengan posisi) dan path vektor (garis tabel) | Jumlah dan posisi sesuai fixture |
| F6 | Operasi halaman: rotate, delete, reorder, insert dari dokumen lain, merge, split, extract | Hasil dibuka ulang dengan jumlah, urutan, dan rotasi benar |
| F7 | Simpan: garbage collect + compress, simpan aman ke file sementara | Ukuran ≤ sumber untuk fixture yang tidak berubah |
| F8 | Enkripsi AES-256 dengan izin (cetak/salin) | Dibuka ulang dengan password, izin terbaca |
| F9 | Tambah teks/gambar ke halaman (watermark vektor) | Teks watermark terekstrak di posisi yang benar |
| F10 | Redaksi (apply): teks di area hilang dari ekstraksi | Teks yang diredaksi tidak bisa diekstrak lagi |
| F11 | Metadata dokumen baca/tulis, termasuk membaca `/SalPDFTextEdits` versi lama | Nilai sesuai |
| F12 | Render paralel aman (≥ 4 thread, konteks per thread) | 1.000 render paralel tanpa crash dan hasilnya identik |
| F13 | Buka gambar (PNG/JPEG/TIFF multi-halaman) sebagai dokumen | Jumlah halaman sesuai |

### Gerbang 4 — Performa
Diukur dengan fixture sintetis yang sama seperti audit lama (kecil, 60 hlm, 600 hlm, banyak gambar, hanya gambar),
median 5 percobaan warm, di runner yang sama dengan pembanding PDFium/Docnet:
- Buka dokumen 600 halaman: **≤ 200 ms**, dan tidak lebih lambat dari 1,25× pembanding.
- Render pertama halaman teks A4 pada 150 DPI: **≤ 100 ms**, dan tidak lebih lambat dari 1,25× pembanding.
- Ekstraksi structured text halaman teks: **≥ 50 halaman/detik** (single thread).
- Render paralel 4 thread: percepatan **≥ 2,5×** dibanding 1 thread.
- Memori: render berurutan 600 halaman tidak menaikkan working set lebih dari **150 MB** di atas kondisi stabil, dan tidak ada kebocoran
  (handle native dilepas, diverifikasi dengan 10× ulang).

### Gerbang 5 — Stabilitas
- 50 PDF cacat (fuzz/sintetis) diproses dalam proses worker: tidak ada crash proses host, dan semua kegagalan menjadi exception terkelola.

### Gerbang 6 — Distribusi
- Tambahan ukuran publish self-contained ≤ **40 MB per RID**.
- Tidak ada peringatan trimming dari assembly engine, atau peringatan itu terdokumentasi dengan rencana.

## 4. Keluaran spike

- `docs/adr/0001-pdf-engine.md`: keputusan, tabel hasil per gerbang, angka benchmark, dan risiko.
- Kode spike di branch `spike/pdf-engine`. Yang berguna dipindahkan ke `SalPDF.Engine.*` di Fase 2. Sisanya dibuang.
- Adapter PDFium minimal (render + teks) tetap dibuat sebagai **pembanding benchmark**, dan dipertahankan sebagai fallback.
