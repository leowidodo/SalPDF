# Ekstrak teks (untuk AI dan otomasi)

SalPDF dapat menyimpan semua teks PDF dalam format yang mudah dibaca program dan alat AI.

- **UI:** tab *Konversi* → **Ekstrak teks**. Pilih halaman, format, dan cara membaca halaman hasil scan.
- **Baris perintah:** untuk skrip, Power Automate, Task Scheduler, dan sejenisnya.

```powershell
SalPDF.exe extract-text faktur.pdf --format json --output faktur.json
SalPDF.exe extract-text faktur.pdf --format md > faktur.md
SalPDF.exe extract-text scan.pdf --ocr always --pages 1-3 --output scan.json
```

Kode keluar: `0` selesai, `1` gagal, `2` argumen salah. SalPDF adalah aplikasi jendela, jadi dari PowerShell
gunakan `--output` (atau arahkan keluaran ke file/pipa) agar PowerShell menunggu sampai selesai, mis.
`Start-Process SalPDF.exe -ArgumentList 'extract-text','a.pdf','-o','a.json' -Wait`.

## Format

| Format | Isi | Kegunaan |
|---|---|---|
| `json` | halaman, paragraf, baris, kata beserta posisi, tabel (sel), gambar, `keyValues` | program, otomasi, pencocokan data |
| `md` | teks sesuai urutan baca, tabel Markdown (GFM), penanda `<!-- page N -->` | input alat chat AI / LLM, RAG |
| `txt` | teks biasa, halaman dipisah *form feed* (U+000C) seperti `pdftotext` | pencarian sederhana |

Semua keluaran UTF-8 tanpa BOM dan deterministik (masukan sama → keluaran sama, tanpa tanggal). Skema JSON:
[`docs/schemas/salpdf-text-v1.schema.json`](schemas/salpdf-text-v1.schema.json) (JSON Schema 2020-12, `"schema": "salpdf-text/1"`).
Posisi dalam point (1/72 inci), titik asal kiri atas halaman sebagaimana ditampilkan, kotak `[kiri, atas, kanan, bawah]`.

## Akurasi untuk pencocokan data

- Teks diambil **persis** dari lapisan teks PDF (bukan ditebak). Hanya ligatur (ﬁ → fi), spasi tak terputus, *soft hyphen*,
  dan karakter tak terlihat yang dirapikan; huruf, angka, dan tanda baca lainnya tidak diubah.
- `keyValues` berisi label dan nilai yang tercetak: `Label: nilai`, label dan nilai yang berjauhan pada satu baris
  (`Total      Rp 16.749.900`), dan baris tabel dua sel. `value` = persis seperti tercetak; `normalized` =
  - angka: desimal invarian (`Rp 1.234.567,50` → `1234567.50`, `(250.000)` → `-250000`, mata uang di `currency`);
  - tanggal: ISO 8601 (`6 Oktober 2026`, `06/10/2026` → `2026-10-06`; tanggal angka dibaca hari dulu);
  - identitas tetap teks: nilai berawalan nol (`000123`), berhuruf (`INV-2026-001`), atau lebih dari 15 digit (rekening, NPWP).
- Halaman hasil scan dibaca dengan OCR (Tesseract, bahasa Indonesia + Inggris). Halaman itu bertanda `"source": "ocr"`:
  periksa nilai penting, karena OCR bisa salah membaca karakter. Kualitas OCR naik setelah **Perbaiki scan**.

Contoh: membandingkan nomor faktur di Excel dengan hasil ekstraksi (PowerShell):

```powershell
$hasil = Get-Content faktur.json -Raw | ConvertFrom-Json
$nomor = ($hasil.keyValues | Where-Object key -match '^(No\.?|Nomor)' | Select-Object -First 1).value
$total = ($hasil.keyValues | Where-Object key -eq 'Total' | Select-Object -First 1).normalized
```
