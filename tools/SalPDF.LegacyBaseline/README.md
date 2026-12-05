# SalPDF.LegacyBaseline

Salinan **beku** kode konversi SalPDF 0.28.0 (`Legacy/Core`, `Legacy/Conversion`, `Legacy/Excel`), disalin dari project
lama (read-only) dengan namespace `SalPDF.Legacy.*` dan header AGPL (relisensi Q2). Perilakunya **tidak boleh diubah**:
tujuannya hanya menghasilkan keluaran 0.28 sebagai acuan (`docs/MIGRATION_PLAN.md` §9.4). Tool ini tidak pernah
direferensikan produk dan tidak didistribusikan.

```powershell
dotnet run --project tools/SalPDF.LegacyBaseline -c Release -- tests/corpus              # docx, xlsx, pptx
dotnet run --project tools/SalPDF.LegacyBaseline -c Release -- tests/corpus-private docx # corpus privat, satu format
```

Untuk setiap dokumen ditulis `legacy/output.docx|xlsx|pptx` dan `legacy/legacy.json` (kegagalan konversi 0.28 dicatat di
sana dan dinilai 0). Benchmark membaca berkas itu dengan `tests/SalPDF.Benchmark/Readers` dan menyimpan komposit-nya
sebagai metrik `legacy` di `baseline.json`. Skor legacy **tidak di-gate**; targetnya: setiap dokumen × format SalPDF
baru ≥ skor legacy sebelum format itu dinyatakan setara dengan 0.28.

Catatan:
- Kode 0.28 murni `net10.0`, jadi tool ini jalan di Windows, Linux, dan macOS x64 (Docnet membawa PDFium untuk RID itu).
  Corpus publik dibuat di Linux.
- OCR (Tesseract) tidak disertakan: corpus sintetis berisi teks asli. Dokumen pindaian butuh OCR dan ditambahkan nanti.
- ID relationship di dalam berkas Office dibuat acak oleh 0.28, jadi menjalankan ulang tool mengubah byte berkas
  tetapi tidak mengubah skor.
