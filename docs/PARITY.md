# Paritas fitur dengan SalPDF 0.28

Daftar fitur SalPDF 0.28 (README dan menu project lama) dan statusnya di versi baru. Versi baru dinyatakan setara jika
semua baris berstatus ✅. Kolom **Fase** merujuk ke roadmap di `docs/MIGRATION_PLAN.md` §14.

Status: ✅ selesai · 🟡 sebagian · ⬜ belum

## Dokumen & tampilan

| Fitur 0.28 | Fase | Status | Catatan |
|---|---|---|---|
| Buka PDF dari dialog, argumen baris perintah, daftar terakhir, drag-and-drop | 4 | ✅ | |
| Satu jendela per pengguna; file yang sama memilih tab-nya (single instance) | 4 | ✅ | mutex + named pipe per pengguna |
| Tab per dokumen, jendela baru | 4 | ✅ | |
| Kata sandi saat membuka | 2/4 | ✅ | |
| Scroll kontinu, thumbnail, halaman berikut/sebelumnya | 4 | ✅ | virtualisasi, ukuran thumbnail bisa diubah |
| Zoom, fit page, fit width, Ctrl+scroll | 4 | ✅ | |
| Alat tangan (pan) | 4 | ✅ | |
| Pilih teks, salin (Ctrl+C, menu klik kanan) | 4 | ✅ | klik = kata, seret = rentang, Ctrl+A = halaman |
| Cari teks | 4 | ✅ | tanpa beda huruf besar/aksen, sorotan semua hasil |
| Presentasi (slideshow) | 4 | ✅ | |
| Layar sambutan: dokumen terakhir, cari, urut nama | 4 | ✅ | |
| Prompt simpan saat dokumen berubah | 4 | ✅ | |
| Pengaturan lokal, log harian, pintasan keyboard | 4 | ✅ | impor satu arah settings 0.28 (Q12); log sendiri, bukan Serilog |
| Cetak (dialog sendiri, Q9) | 4 | 🟡 | Windows spooler + CUPS; belum diuji di printer fisik |

## Operasi halaman & file

| Fitur 0.28 | Fase | Status | Catatan |
|---|---|---|---|
| Putar kiri/kanan, hapus, pindah naik/turun, duplikat | 2/4 | ✅ | |
| Ekstrak halaman terpilih | 2/4 | ✅ | |
| Sisipkan PDF (sebelum/sesudah/akhir) | 2/4 | ✅ | |
| Gabung beberapa PDF | 2/4 | ✅ | |
| Pisah per halaman / rentang `1-3, 4-7` | 2/4 | ✅ | |
| Simpan / Simpan sebagai (aman, file sementara) | 2/4 | ✅ | |
| Kata sandi AES-256, hapus kata sandi | 2/4 | ✅ | |
| Watermark teks (flatten), hapus watermark | 2/4 | ✅ | |

## Konversi

| Fitur 0.28 | Fase | Status | Catatan |
|---|---|---|---|
| PDF → Word | 5 | ✅ | port mode "Exact" 0.28 (ADR-0002); corpus publik ≥ skor 0.28 |
| PDF → PowerPoint | 5 | ✅ | idem |
| PDF → Excel (satu sheet per halaman / gabungan) | 5 | ✅ | idem |
| PDF → gambar PNG | 5 | ✅ | 3000 px lebar, seperti 0.28 |
| Gambar (PNG, JPEG, BMP, TIFF, GIF) → PDF, beberapa gambar jadi satu | 6 | ⬜ | |
| Word/PowerPoint/Excel → PDF (Office COM; baru: LibreOffice, Q5) | 6 | ⬜ | |

## Edit & OCR

| Fitur 0.28 | Fase | Status | Catatan |
|---|---|---|---|
| Edit teks native (font, ukuran, tebal, miring), undo/redo edit | 6 | ⬜ | |
| Edit teks pada scan dengan OCR otomatis | 6 | ⬜ | |
| OCR lokal Indonesia + Inggris (Tesseract) | 6 | ⬜ | |
| Baca metadata edit lama `/SalPDFTextEdits` (Q12) | 6 | ⬜ | |
