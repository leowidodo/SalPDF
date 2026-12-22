# Corpus & baseline changelog

Setiap **penurunan skor yang disengaja** di `baseline.json`, dan setiap perubahan golden output, wajib dicatat di sini.
Perubahan itu hanya boleh masuk lewat PR berlabel `approved-score-decrease` yang disetujui pemilik project.
Regression gate menolak penurunan baseline yang tidak punya entri yang cocok di file ini.

Format entri: satu baris tabel per dokumen × format × metrik yang turun (metrik `*` = semua metrik dokumen × format itu,
misalnya saat dokumen dihapus). Regression gate membaca tabel ini (`BaselineAudit`); kolom **alasan wajib diisi**.

| Tanggal | Dokumen | Format | Metrik | Skor lama → baru | Alasan | PR |
|---|---|---|---|---|---|---|

Contoh (bukan entri):

```text
| 2026-12-20 | invoice/invoice-02 | ir | layout | 0.91 → 0.88 | golden layout.json lama salah: kotak tabel terlalu lebar | #12 |
```

## Catatan golden & corpus

- 2026-12-05 — corpus sintetis awal (`generate-corpus`, 4 dokumen × 5 kategori) dan baseline pertama, dibuat dengan
  perintah `ratchet` dari hasil run pertama (belum ada skor lama, jadi tidak ada penurunan).
- 2026-12-05 — acuan SalPDF 0.28 (`tools/SalPDF.LegacyBaseline`) untuk semua dokumen: `legacy/output.docx|xlsx|pptx`.
  Baseline mendapat entri `legacy` per dokumen × format (tidak di-gate); tidak ada skor yang diubah atau diturunkan.
- 2026-12-05 — corpus diperluas ke 12 dokumen × 5 kategori = 60 (`generate-corpus`, bawaan sekarang `--per-category 12`).
  Dokumen 01–04 identik byte; dokumen 05–12 masuk baseline lewat `ratchet` dengan skor pertamanya, plus keluaran 0.28.
  Pembaca xlsx sekarang mengenali tabel (baris berurutan dengan ≥ 2 sel) dan bobot xlsx menjadi teks 0,5 · tabel 0,3 ·
  font 0,2, sehingga hanya nilai `legacy` xlsx yang berubah (tidak di-gate). Tidak ada skor `ir` yang turun; rata-rata
  kategori dihitung ulang atas 60 dokumen dan semuanya naik.
- 2026-12-05 — fase 5: format `docx`, `pptx`, `xlsx` sekarang diukur dari konversi produk (`src/SalPDF.Conversion`, port mode
  "Exact" 0.28; render lewat MuPDF). Toolchain mencatat entri baru `conversion` (versi OpenXml, PdfPig, PDFsharp); hanya
  entri toolchain itu yang ditambahkan ke `baseline.json`, tanpa skor. Skor docx/pptx/xlsx pertama masuk lewat `ratchet`
  setelah merge. Di corpus publik setiap dokumen × format ≥ skor 0.28 (sama persis, 12 laporan pptx sedikit naik).
- 2026-12-05 — fase 6: lapisan C (`native/shim/salpdf_mupdf.c`) mendapat OCR, teks bergaya, isi persegi dan redaksi khusus
  teks; MuPDF sekarang dibangun dengan `tesseract=yes`. Hanya entri toolchain `shim` di `baseline.json` yang diganti
  (hash baru), tanpa skor. Gate lokal: 60 dokumen × `ir` tetap sama persis, tidak ada yang turun.
- 2026-12-05 — fase 6 (perbaikan tinjauan pengguna): hanya entri toolchain di `baseline.json` yang diganti, tanpa skor.
  `shim` = hash baru (teks baru memakai font asli halaman, pembatalan render di dalam MuPDF); `scoring` = 2 (metrik baru
  `rules` dan `objects`, di luar komposit, masuk baseline lewat `ratchet`); `conversion` mencatat `rules 2`
  (`src/SalPDF.Conversion/Rules/rules.json`: `WordKeepRuleLines` dan `WordSeparateGraphics` aktif di profil `default`).
  Bukti benchmark docx (aturan mati → hidup, 60 dokumen): tidak ada dokumen × metrik yang turun; `multicolumn` `rules`
  0,330 → 1,000; `report` `objects` 0,000 → 0,995, `layout` 0,358 → 0,386, komposit 0,747 → 0,756; kategori lain sama.
- 2026-12-05 — `conversion` mencatat `rules 3`: aturan Word `WordSolidHairlines`, `WordFormCleanText`,
  `WordFormSeparateGraphics`, `WordSplitPictures` aktif di profil `default`. Hanya entri toolchain itu yang diganti, tanpa
  skor. Bukti: corpus publik docx sama persis (60 dokumen, tidak ada yang naik atau turun); corpus privat (dokumen nyata
  pengguna, formulir) naik di `rules`, `objects`, `layout` dan komposit, tidak ada yang turun. Pembanding font sekarang
  menilai teks lebih dari 3.000 karakter per blok (sebelumnya gagal); skor dokumen yang lebih pendek tidak berubah.
- 2026-12-06 — `conversion` mencatat `rules 4`: aturan Word baru `WordTextFits` (baris teks tidak lebih tinggi dari kotaknya;
  Word menyembunyikan baris yang tidak muat, dan nama font tanpa huruf seperti "5" menjadi Arial), `WordPageBackdrop`
  (foto selebar halaman tidak lagi menelan logo/ikon di atasnya), `WordInkErase` (teks dan gambar dihapus dari latar per
  piksel dan diisi dari sekitarnya, tanpa blok putih), `WordBottomText` (teks di 5,5 % bawah halaman tidak dibuang) dan
  `WordReadingOrder` (kotak teks dan tabel mengikuti urutan teks di PDF), semua aktif di profil `default`. Hanya entri
  toolchain itu yang diganti, tanpa skor. Bukti benchmark docx (aturan mati → hidup): corpus publik tidak ada dokumen ×
  metrik yang turun; komposit `invoice` 0,626 → 0,846, `table` 0,787 → 0,856, kategori lain sama. Corpus privat juga
  tidak ada yang turun (laporan pengguna: teks hilang, gambar tidak bisa dipilih, blok putih).
- 2026-12-06 — `conversion` mencatat `rules 5`: aturan Excel baru `ExcelPageBackground` (tampilan halaman tanpa teks menjadi
  gambar di bawah teks yang bisa diedit, dipotong di sekitar tabel agar sel tetap bisa diklik; tabel tanpa teks tetap di
  latar) dan `ExcelStackedPages` (mode satu worksheet menyusun tata letak tiap halaman bertumpuk, bukan daftar teks), aktif
  di profil `default`. Hanya entri toolchain itu yang diganti, tanpa skor. Bukti benchmark xlsx (aturan mati → hidup):
  corpus publik dan privat sama persis (metrik xlsx hanya teks dan font), tidak ada yang turun.
- 2026-12-06 — fitur Kompres PDF: lapisan C mendapat `salpdf_compress` (`pdf_rewrite_images`, `pdf_subset_fonts`, hapus
  metadata) dan MuPDF 1.28.7 sekarang dibangun dengan perbaikan `native/patches/0001-color-filter-keeps-shading-patterns.patch`
  (filter warna menghilangkan pola gradasi saat gambar ditulis ulang). Hanya entri toolchain yang diganti, tanpa skor:
  `shim` = hash baru, entri baru `patches` (nama + awal hash tiap patch). Gate lokal: 60 dokumen × `ir` tetap sama persis,
  tidak ada yang turun (konversi tidak memakai filter warna).
- 2026-12-07 — proteksi salin & cetak: lapisan C mendapat `salpdf_permissions` (izin pemilik, AES-256). Hanya entri
  toolchain `shim` yang diganti (hash baru), tanpa skor. Gate lokal: 60 dokumen × `ir` tetap sama persis, tidak ada yang turun.
- 2026-12-07 — format baru `docx-flow`: Word dengan tata letak "Paragraf mengalir" (`WordLayout.Flowing`, `output-flow.docx`),
  bobot teks 0,5 · tabel 0,3 · font 0,2 (tanpa layout, karena teks sengaja tidak di posisi absolut). Entri baru, tidak ada
  skor lama yang berubah. Rata-rata corpus publik 0,976 (mode persis `docx` 0,780); tidak ada dokumen di bawah skor `docx`-nya.
  Pembaca docx benchmark sekarang menganggap section `continuous` tetap di halaman yang sama (sebelumnya selalu halaman baru);
  skor `docx` dan `legacy` tidak berubah karena keduanya tidak memakai section continuous.
- 2026-12-09 — alat Pilih area: lapisan C mendapat `salpdf_add_image` (gambar di atas area halaman) dan redaksi mode 2
  (hapus isi di bawah area, termasuk gambar). Hanya entri toolchain `shim` yang diganti (hash baru), tanpa skor.
  Gate lokal: 60 dokumen × `ir` tetap sama persis, tidak ada yang turun.
- 2026-12-09 — format baru `xlsx-single`: Excel "semua halaman dalam satu lembar kerja" (`ExcelLayout.SingleWorksheet`,
  `output-single.xlsx`) sekarang memakai tabel mode `xlsx-table` (satu nilai per sel) dengan halaman bertumpuk di satu
  lembar kerja, bukan lagi tata letak persis 0.28. Bobot sama dengan `xlsx-table`. Entri baru, tidak ada skor lama yang berubah
  (format `xlsx` tetap satu lembar kerja per halaman). Corpus publik: rata-rata 0,924 (sama dengan `xlsx-table`, mode persis
  0,831), tidak ada dokumen di bawah skor `xlsx-table`-nya; corpus privat: sama dengan `xlsx-table` di semua dokumen.
- 2026-12-10 — `conversion` mencatat `rules 6`: aturan Word baru `WordScanText` untuk halaman scan (OCR), aktif di profil
  `default`: kata dikelompokkan per baris menurut perkiraan garis dasar (huruf berekor seperti g/p/y tidak lagi memecah
  satu baris menjadi dua kotak teks), tanda yang bukan teks (bullet, ikon, tanda tangan) tetap di gambar latar dan tidak
  diketik sebagai huruf, dan latar hanya kehilangan tinta teksnya sendiri (bukan persegi lebar yang ikut menghapus bullet,
  ikon, dan tanda tangan). Hanya entri toolchain itu yang diganti, tanpa skor. Corpus publik dan privat belum punya
  kategori scan: semua skor sama, tidak ada yang turun. Diuji dengan scan sintetis di `WordScanTextTests`.
- 2026-12-14 — pembaca EPUB: lapisan C mendapat `salpdf_is_reflowable`, `salpdf_layout`, `salpdf_page_location`,
  `salpdf_chapter_pages`, `salpdf_page_number` dan `salpdf_outline` (tidak dipakai jalur konversi PDF). Hanya entri
  toolchain `shim` yang diganti (hash baru), tanpa skor. Gate lokal: corpus publik 60 dokumen × format tetap sama, corpus
  privat 21 dokumen × format tetap sama, tidak ada yang turun.
- 2026-12-14 — sisip objek: lapisan C mendapat fungsi objek halaman (kotak teks, gambar, bentuk sebagai anotasi),
  `salpdf_import_page` memilih anotasi yang ikut (konversi tetap membaca halaman tanpa anotasi file, hanya objek SalPDF),
  dan semua context berbagi lock FreeType (global HarfBuzz MuPDF). Hanya entri toolchain `shim` yang diganti (hash
  baru), tanpa skor. Gate lokal: tidak ada dokumen × format × metrik yang turun di corpus publik maupun privat.
- 2026-12-14 — EPUB → PDF: kategori baru `ebook` (12 e-book sintetis buatan sendiri dari `generate-corpus`, EPUB 3 dengan
  nav dan EPUB 2 dengan NCX, sub-bab bertingkat, link internal dan eksternal; tanpa data pribadi) dengan format baru `pdf`
  (konversi `EbookToPdf`): metrik `text` di komposit, `bookmarks` dan `links` diukur di luar komposit dan tetap di-gate.
  Dokumen lama identik byte. Lapisan C mendapat `salpdf_save_as_pdf` (daftar isi, link, metadata, progres/batal) dan
  `salpdf_links`, jadi entri toolchain `shim` diganti (hash baru), tanpa skor. Dokumen `ebook` masuk baseline lewat
  `ratchet` (gate lokal: semuanya 1). Gate lokal: tidak ada dokumen × format × metrik yang turun.
- 2026-12-15 — susun ulang scan: kategori baru `scan` (12 scan sintetis dari `generate-corpus`: halaman invoice, tabel, surat,
  laporan dan multi-kolom dirender 200 dpi, dimiringkan, kertas berwarna, derau, JPEG; tanpa data pribadi) dengan format baru
  `scan-pdf` (`ScanRestructurer`): teks 0,5 · layout 0,15 · tabel 0,15 · font 0,2. Toolchain mencatat entri baru `tessdata`
  (file bahasa Tesseract beserta hash; benchmark sekarang butuh `SALPDF_TESSDATA`), hanya entri itu yang ditambahkan, tanpa
  skor. Dokumen lama identik byte. Dokumen `scan` masuk baseline lewat `ratchet` (lokal: rata-rata komposit 0,905).
- 2026-12-15 — toolchain `shim` → hash baru (`salpdf_remove_glyphs` untuk edit teks, posisi awal huruf miring/diputar di aliran
  teks; tidak dipakai konversi). Skor sama, tidak ada dokumen × metrik yang turun.
- 2026-12-15 — toolchain `shim` → hash baru (`salpdf_redact_mode` mode 3: hanya piksel gambar, untuk edit tulisan di dalam
  gambar; tidak dipakai konversi). Hanya entri itu yang diganti, tanpa skor. Tidak ada dokumen × metrik yang turun.
- 2026-12-15 — toolchain `shim` → hash baru (edit tulisan di dalam gambar: kotak tinta huruf, lebar huruf, font terpasang lewat
  `salpdf_fontset_add_file`; huruf di luar ASCII pada font standar tidak lagi tertulis "%o"). Hanya entri itu yang diganti,
  tanpa skor. Tidak ada dokumen × metrik yang turun.
- 2026-12-16 — PDF → EPUB: format baru `epub` (teks 0,7 · tabel 0,3) untuk semua PDF dan kategori baru `book` (12 buku sintetis
  dari `generate-corpus`, 4 jenis × bahasa Indonesia/Inggris × dengan/tanpa bookmark; tanpa data pribadi) dengan metrik baru
  `notes` serta `bookmarks`, `links`, `objects`. Dokumen lama identik byte. Entri baru masuk baseline lewat `ratchet`. Toolchain
  `shim` → hash baru (`salpdf_encode_jpeg` untuk gambar buku); hanya entri itu yang diganti, tanpa skor.
- 2026-12-17 — engine PDF → Word: hanya entri toolchain yang diganti, tanpa skor. `conversion` → `rules 7` (aturan Word baru, lihat
  `rules.json`), `shim` → hash baru (`salpdf_bake`: stempel, tanda tangan, kotak teks dan isian formulir ikut dikonversi), `scoring`
  → 3 (pembaca docx membaca yang terlihat di Word: header/footer, nomor halaman, penanda daftar, catatan kaki, tabel di dalam
  sel; tabel satu baris tanpa garis dibaca sebagai susunan halaman). Tidak ada dokumen × format × metrik yang turun.
- 2026-12-22 — toolchain `shim` → hash baru: hanya baris hak cipta `native/shim/salpdf_mupdf.c` yang berganti (SalSoftware), kodenya sama; tanpa skor.
