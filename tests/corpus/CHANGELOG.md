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
