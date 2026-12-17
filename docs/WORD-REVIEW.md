# Memperbaiki engine PDF → Word di luar aplikasi (`word-review`)

Alat pengembangan untuk memperbaiki konversi PDF → Word tanpa lewat SalPDF. Alat ini tidak ikut ke installer.

```
PDF → engine konversi → .docx → Microsoft Word (tanpa jendela) → PDF → dibandingkan dengan PDF asal → laporan
```

## Menjalankan satu ronde

```powershell
dotnet build tests/SalPDF.Benchmark -c Release
dotnet tests/SalPDF.Benchmark/bin/Release/net10.0/SalPDF.Benchmark.dll word-review
```

- Masukan bawaan: `tests/corpus-private/_quarantine` (privat, tidak pernah di-commit). Lainnya: `--input <PDF atau folder>`.
- Keluaran: `artifacts/review/ronde-N/` (juga tidak di-commit). Setiap ronde mendapat folder baru dan dibandingkan dengan ronde sebelumnya.
- `--filter teks`, `--layout flow` atau `exact`, `--draw 30` (halaman yang digambar per dokumen), `--word no` (hanya teks).
- Engine native di Windows tanpa build lokal: `-p:SalPdfMuPdfDir=<folder instalasi SalPDF>\current` saat `dotnet build`.
  Pastikan `shim sha256` di `salpdf_mupdf.BUILDINFO.txt` sama dengan hash `native/shim/salpdf_mupdf.c` (baris LF).
- Halaman scan dibaca dengan OCR bila `SALPDF_TESSDATA` diisi. Tanpa itu laporan menyebut halaman yang teksnya tidak diperiksa.

| File | Isi |
|---|---|
| `report.html` | Semua dokumen dengan nilai dan yang masih kurang |
| `<dokumen>-<cara>.html` | Halaman berdampingan: PDF, Word, selisih |
| `<dokumen>-<cara>.docx` | Hasil Word untuk dibuka sendiri |
| `ringkasan.md`, `nilai.json` | Ringkasan teks dan nilai untuk ronde berikutnya |
| `catatan.md` | Tempat pemilik menulis catatan |

## Riwayat ronde

Nilai rata-rata contoh yang ada (3 dokumen privat + 7 contoh sintetis). Rincian per dokumen ada di `ringkasan.md` tiap ronde.

| Ronde | Mengalir | Persis | Yang diperbaiki |
|---|---|---|---|
| 1 | 79,7% | 91,7% | – (engine seperti 0.29.2) |
| 2 | 93,0% | 94,4% | Teks terpotong dan halaman membengkak, letak garis dasar, warna dan garis tabel, simbol, header/footer, paragraf antarhalaman, tabel tanpa garis, daftar, catatan kaki, link, tanda tangan dan stempel |

Yang belum: scan miring (perlu diluruskan sebelum OCR) dan slide di mode mengalir (cocoknya mode persis).

## Yang diukur

| Nilai | Arti |
|---|---|
| Kata | Kata di PDF yang terlihat di Word (dari PDF buatan Word, jadi teks yang terpotong terhitung hilang) |
| Urutan | Kelompok tiga kata yang urutannya di Word sama dengan di PDF |
| Kalimat utuh | Kata sebaris di PDF yang masih berdampingan di Word |
| Posisi | Kata yang ada di halaman yang sama, paling jauh 12 pt dari tempatnya |
| Huruf | Ukuran dan ketebalan sama, untuk kata yang ada di tempatnya |
| Tampilan | Tinta kedua halaman saling menutupi (toleransi 3 pt) |
| Garis, Gambar | Masih terlihat di tempatnya |

Susunan dokumen juga dihitung: teks di kotak teks, paragraf terputus, tabel Word, baris dengan tab, daftar, catatan kaki, link, dan
header/footer. Bila file Word asli ada di sebelah PDF dengan nama yang sama, susunannya ditampilkan sebagai pembanding.

"Urutan" memakai urutan teks di dalam PDF. Pada tabel dan slide, urutan itu sendiri kadang acak, jadi nilai rendah perlu dilihat di laporan.
Nilai ini untuk membandingkan ronde. **Regression gate (CLAUDE.md §4) tetap syarat selesai untuk setiap perubahan engine.**

## Word

Alat ini selalu menjalankan Word sendiri tanpa jendela, tanpa dialog, tanpa makro, dan dengan prioritas rendah. Word yang sedang dipakai tidak
disentuh. Bila satu dokumen melewati 3 menit, hanya Word milik alat ini yang dihentikan, lalu dokumen berikutnya dilanjutkan.
Tes dengan Word sungguhan hanya berjalan bila diminta: `SALPDF_TEST_WORD=1`.
