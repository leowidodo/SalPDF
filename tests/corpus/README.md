# Corpus publik

Isi folder ini ikut di-commit ke repo **publik** dan dijalankan oleh regression gate di GitHub Actions.

**Yang boleh masuk:**
- dokumen buatan sendiri (sintetis),
- dokumen domain publik,
- dokumen dari dataset publik yang lisensinya mengizinkan redistribusi.

**Dilarang:** dokumen berisi data pribadi, dokumen bisnis nyata, dan dokumen pengguna yang tidak mengizinkan publikasi.
Dokumen seperti itu masuk ke `tests/corpus-private/` (di-gitignore, hanya dijalankan lokal).

Struktur per dokumen: `<kategori>/<doc-id>/{source.pdf, meta.json, golden/, legacy/}`. Kategori `ebook` memakai
`source.epub` sebagai pengganti `source.pdf` dan hanya diukur dengan format `pdf` (EPUB → PDF), tanpa `legacy/`. Kategori `scan` memakai `source.scan.pdf`
(halaman hanya gambar) dan hanya diukur dengan format `scan-pdf` (susun ulang scan, butuh `SALPDF_TESSDATA`), tanpa `legacy/`.
Kategori `book` memakai `source.book.pdf` (buku utuh: novel, buku pelajaran, jurnal dua kolom, manual; header, nomor halaman, kata
terpotong, catatan kaki, tautan, daftar, tabel, gambar; sebagian tanpa bookmark) dan hanya diukur dengan format `epub`, tanpa `legacy/`.

`meta.json` wajib berisi minimal:

```json
{
  "id": "invoice/inv-0001",
  "category": "invoice",
  "language": "id",
  "source": "Dibuat sendiri oleh <nama> dengan <alat>  |  URL asal",
  "license": "CC0-1.0",
  "containsPersonalData": false,
  "notes": ""
}
```

Golden output (`golden/`): `text.txt` (paragraf dalam urutan baca, dipisah satu baris kosong), `layout.json` (blok per
halaman, koordinat pt dari kiri atas), `tables.json` (sel per baris, `colSpan`/`rowSpan`), `fonts.json` (gaya per span).

Isi saat ini: dokumen **sintetis** (`invoice`, `letter`, `multicolumn`, `report`, `table`) yang dibuat oleh
`dotnet run --project tests/SalPDF.Benchmark -c Release -- generate-corpus` dari kosakata tetap dan seed deterministik,
lisensi CC0-1.0, tanpa data pribadi. Golden-nya tepat karena dibuat dari keputusan tata letak yang sama dengan PDF-nya.
Menjalankan ulang generator setelah kodenya berubah akan mengubah golden, sehingga perlu label `approved-score-decrease`
dan entri `CHANGELOG.md`.

`weights.json` berisi bobot metrik per format output. Format `ir` adalah tahap ekstraksi yang menjadi dasar semua konversi;
format lain (`docx`, `xlsx`, …) ditambahkan bersama konverternya di fase 5.
Format `xlsx-table` adalah Excel dengan tata letak "Tabel" (`ExcelLayout.DataTables`: satu nilai per sel, satu lembar kerja
per halaman), ditulis sebagai `output-table.xlsx`; tanpa pembanding 0.28 karena 0.28 tidak punya mode ini.
Format `xlsx-single` adalah tabel yang sama dengan semua halaman dalam satu lembar kerja (`ExcelLayout.SingleWorksheet`),
ditulis sebagai `output-single.xlsx`.
Format `docx-flow` adalah Word dengan tata letak "Paragraf mengalir" (`WordLayout.Flowing`: paragraf sesuai urutan baca,
kolom sebagai kolom section Word, tabel bergaris sebagai tabel Word), ditulis sebagai `output-flow.docx`; tanpa metrik layout
(teks sengaja tidak di posisi absolut) dan tanpa pembanding 0.28.
Format `epub` adalah PDF → EPUB (`PdfConverter.ConvertToEpubAsync`, opsi bawaan), ditulis sebagai `output.epub` dan dibaca
kembali dengan `EpubReader`, yang menolak file yang bukan EPUB yang benar. Komposit = teks dalam urutan baca 0,7 · tabel 0,3.
Untuk kategori `book`, `golden/book.json` (daftar isi, tautan, jumlah gambar dan catatan kaki) memberi metrik `bookmarks`,
`links`, `notes` dan `objects`: di luar komposit, tetapi ikut gate. Di kategori lain, header dan nomor halaman yang ada di
golden sedikit menurunkan skor teks, karena buku memang tidak memuatnya.

Aturan regression gate ada di `CLAUDE.md` §4 dan `docs/MIGRATION_PLAN.md` §10.
Penurunan skor yang disengaja dicatat di `CHANGELOG.md`.
