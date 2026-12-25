# Panduan SalPDF

Satu sumber untuk panduan di dalam aplikasi (Bantuan → Panduan, `F1`, tombol "?") dan di web
(<https://leowidodo.github.io/SalPDF/>).

| Folder | Isi |
| --- | --- |
| `content/id.json`, `content/en.json` | Teks. Nama tombol ditulis sebagai kunci `Strings.resx`, misalnya `{Save}`, sehingga selalu sama dengan aplikasinya. Tombol keyboard ditulis di antara tanda `` ` ``. |
| `images/` | Gambar dan film, direkam dari aplikasi sungguhan. Jangan diedit dengan tangan. |
| `samples/` | Dokumen latihan. Semuanya buatan sendiri: nama, angka, dan tanda tangannya fiktif. |
| `web/` | Pembuat situs (`build.py`, hanya pustaka standar Python). |

Bahasa lain memakai teks Inggris. Tes `GuideTests` memeriksa bahwa kedua bahasa punya langkah yang sama, semua kunci ada, dan setiap langkah punya gambar.

## Mengubah panduan

1. Ubah teks di kedua file `content/`. Setiap langkah butuh satu gambar.
2. Kalau tampilan aplikasi atau langkahnya berubah, sesuaikan adegannya di `tests/SalPDF.UI.Tests/GuideRecorder.cs` lalu rekam ulang:

   ```powershell
   dotnet build tests/SalPDF.UI.Tests -c Release
   $env:SALPDF_REQUIRE_MUPDF = "1"; $env:SALPDF_TESSDATA = "<folder tessdata>"
   tests/SalPDF.UI.Tests/bin/Release/net10.0/SalPDF.UI.Tests.exe -explicit only -method SalPDF.UI.Tests.GuideRecorder.Print
   ```

   Adegan `ToWord` juga butuh `SALPDF_GUIDE_WORD`: folder berisi `id.pdf` dan `en.pdf`, yaitu hasil Word yang digambar oleh Word sungguhan
   (`word-review` di `tests/SalPDF.Benchmark`, file `*-flow.word.pdf`).
3. Dokumen latihan dibuat ulang dengan `python guide/samples/source/build-samples.py <chrome.exe> <folder font Inter>` (butuh Pillow, numpy, cryptography).
   Font di dalamnya Inter (SIL Open Font License 1.1). Kunci tanda tangan contoh dibuat baru setiap kali dan tidak disimpan.

## Situs web

```powershell
python guide/web/build.py
python -m http.server 8765 --bind 127.0.0.1 --directory artifacts/guide-site
```

Hasilnya di `artifacts/guide-site`; lihat di <http://127.0.0.1:8765/>.

Terbit otomatis dari `main` (`.github/workflows/guide.yml`) setelah pemilik repo melakukan dua hal, sekali saja:

1. Settings → Pages → Source: **GitHub Actions**.
2. Settings → Secrets and variables → Actions → Variables: `GUIDE_PAGES` = `true`.
