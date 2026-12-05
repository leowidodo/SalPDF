# ADR-0002 — Konversi fase 5: port mode "Exact" 0.28 dengan PdfPig/PDFsharp

- Status: **Diusulkan** (2026-12-05) — menunggu konfirmasi pemilik project
- Konteks: `docs/MIGRATION_PLAN.md` §14 fase 5 (kriteria: setiap kategori × format ≥ skor legacy), ADR-0001

## Keputusan

`src/SalPDF.Conversion` memakai **port konversi SalPDF 0.28** (`Exact/`, asal: salinan beku di
`tools/SalPDF.LegacyBaseline`) untuk PDF → Word, PowerPoint, Excel, dan PNG:

- Analisis halaman tetap memakai **PdfPig** (Apache-2.0) dan **PDFsharp** (MIT) seperti 0.28, karena aturan konversi 0.28
  (±5.000 baris) bergantung langsung pada model kata/huruf/path PdfPig dan operasi content stream (halaman "native" Word
  dan PowerPoint). Penulisan Office memakai **DocumentFormat.OpenXml** (MIT).
- **Render** (latar halaman, deteksi tabel raster, PNG) lewat `IPdfEngine` (MuPDF), bukan Docnet/PDFium.
- Halaman yang dikonversi lebih dulu ditulis ke **snapshot PDF** oleh `PdfComposer` (rotasi, urutan, watermark sesuai
  edit), lalu dibaca oleh kode 0.28. Metadata `/SalPDFTextEdits` 0.28 tetap dibaca (Q12), tidak ditulis.
- API publik: `PdfConverter.ConvertAsync` / `ConvertToImagesAsync` (async, `IProgress`, `CancellationToken`, tulis ke
  file sementara lalu pindah). Toolchain benchmark mencatat entri `conversion` (versi ketiga library).

Hasil di corpus publik (60 dokumen): setiap dokumen × format **≥ skor 0.28** — identik, kecuali 12 laporan pptx yang
sedikit naik (render MuPDF).

## Konsekuensi

- Dua parser PDF di produk (MuPDF untuk viewer/edit, PdfPig untuk konversi). Diterima sementara demi paritas cepat
  dan tanpa regresi; semua lisensinya kompatibel AGPL dan versinya dikunci.
- Kode `Exact/` dibangun dengan `AnalysisLevel=latest` (bukan `latest-recommended`) sampai di-refactor.
- PdfPig/OpenXml belum diuji untuk trimming/AOT (penting untuk mobile, fase 11).

## Langkah berikutnya

Pipeline IR (plan §9.1) menggantikan `Exact/` per format, di balik flag per kategori (`rules.json`), dan baru aktif bila
gate menunjukkan tidak ada dokumen yang turun. Setelah semua format pindah, ketergantungan PdfPig/PDFsharp dihapus.

## Alternatif yang ditolak (untuk sekarang)

| Opsi | Alasan |
|---|---|
| Tulis ulang langsung di atas teks terstruktur MuPDF | Fase XL; risiko besar skor turun di bawah 0.28 sebelum paritas tercapai. |
| Adapter "mirip PdfPig" di atas MuPDF | Halaman native Word/PowerPoint membaca operasi content stream mentah, yang tidak diekspos `IPdfEngine`. |
