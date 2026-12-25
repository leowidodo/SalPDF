# Microsoft Store

SalPDF masuk Microsoft Store sebagai paket **MSIX**: Microsoft yang menandatangani, meng-host, dan memperbaruinya, tanpa biaya. Versi dari
GitHub (Velopack) tetap ada dan bisa dipasang berdampingan. Syarat di bawah dicek di Microsoft Learn pada 2026-12-23.

## 1. Yang dilakukan pemilik project

1. Buat akun developer di <https://storedeveloper.microsoft.com> (gratis; hanya alamat ini yang membuka alur gratis). **Individual**
   memakai akun Microsoft pribadi + identitas + selfie. **Company** memakai DUNS atau dokumen resmi perusahaan. Individual tidak bisa diubah menjadi Company.
2. Di Partner Center, buat produk baru jenis MSIX dan pesan nama **SalPDF**.
3. Buka *Product management → Product identity*, lalu isi di GitHub → Settings → Secrets and variables → Actions → **Variables**:

   | Variabel | Nilai di Partner Center |
   |---|---|
   | `MSIX_IDENTITY_NAME` | Package/Identity/Name |
   | `MSIX_PUBLISHER` | Package/Identity/Publisher (`CN=…`) |
   | `MSIX_PUBLISHER_DISPLAY_NAME` | Package/Properties/PublisherDisplayName |

   Nilainya tidak rahasia, tetapi harus sama persis. Tanpa variabel ini paket hanya untuk uji dan ditolak Partner Center.
4. Ambil paketnya: artifact `Store-<versi>-win-x64` dan `Store-<versi>-win-arm64` dari workflow sebuah tag, atau file `.msix` di draft build uji.
5. Buat submission, unggah **kedua** file `.msix` (bukan zip artifact-nya), isi bagian lain (§3), lalu kirim.
6. Setelah paket diunggah, Partner Center menambah listing kosong untuk setiap bahasa di paket dan menandai *Store listings* belum lengkap. Hapus selain
   en-US dan id-ID lewat *Add/remove languages*, atau isi teksnya. Bahasa aplikasinya tidak berubah.

Setiap versi berikutnya: submission baru dengan paket dari tag yang baru.

**Status:** 0.29.3 (`1.29.3.0`, x64 dan arm64) lolos sertifikasi dan **terbit** sejak 2026-12-25 (WIB), gratis, dengan listing en-US dan id-ID. Halaman publiknya
<https://apps.microsoft.com/detail/9P0ZZR8ZTCX1>.

Store adalah unduhan utama untuk Windows (keputusan pemilik 2026-12-25): README, web Panduan (`guide/web/build.py`), dan catatan di halaman Release
(`packaging/release-notes.py`) mengarah ke sana; installer di GitHub untuk komputer tanpa Store.

## 2. Paketnya

`packaging/msix.sh <rid> <versi>` membuat `artifacts/store/SalPDF-<rid>-<versi>.msix` dari hasil publish yang sama dengan installer. Butuh Windows SDK
(`makeappx`, `makepri`) dan Python.

- **Versi:** Store menolak angka pertama 0 dan meminta angka keempat 0. Angka pertama dinaikkan satu: `0.29.3` → `1.29.3.0`, dan
  `1.0.0` kelak → `2.0.0.0`. Di dalam aplikasi tetap "SalPDF 0.29.3". Nomor `-ci.` tidak ikut, jadi dua build uji dari versi yang sama bernomor sama.
- **Manifest:** `packaging/msix/AppxManifest.xml`: `.pdf` dan `.epub`, perintah `SalPDF` di terminal, 9 bahasa, Windows 10 1809 ke atas.
- **Logo:** `packaging/msix/Assets`, dibuat `tools/SalPDF.IconGen` dari logo vektor.
- **Perbedaan di aplikasi** (`StorePackage`): tanpa Velopack, tanpa registrasi Windows sendiri, dan tanpa menu cek versi baru (`AppServices.UpdatesFromStore`).
  Settings, log, dan file sementara ada di `%LOCALAPPDATA%\Packages\<paket>\LocalState` dan `TempState`, karena tulisan aplikasi MSIX ke AppData biasa
  dialihkan Windows sehingga Word atau Explorer tidak menemukannya. Settings dan API key versi installer diambil alih sekali saat pertama dibuka (`SettingsStore.TakeOver`).
- **Versi lama di samping versi Store:** Store tidak menghapus SalPDF dari installer (GitHub) atau 0.28, jadi pengguna bisa punya dua. Saat dibuka, versi Store
  mencari yang lama (`OlderCopy`: entri *Uninstall* HKCU/HKLM dan MSI 0.28) lalu menawarkan menghapusnya dengan satu tombol. Uninstaller harus berjalan **di luar** paket
  (`OutsidePackage`): di dalam paket, registry yang dihapus hanya salinan privat paket. Jika gagal, daftar aplikasi Windows dibuka. Perintah yang sama: `SalPDF remove-older`.
  Bisa dimatikan lewat centang di jendela itu (`AppSettings.OlderCopyNotice`). Versi Store punya nama `SingleInstance` sendiri, jadi tidak menyerahkan file ke versi lama yang sedang terbuka.
- **Dari versi installer ke Store** (`StoreMove`, keputusan pemilik 2026-12-25): saat dibuka dan saat "Periksa pembaruan", versi installer bertanya ke katalog publik Store. Jika Store ada, tidak
  diblokir organisasi, dan versinya tidak lebih lama, SalPDF menawarkan pindah: simpan dokumen → hapus dirinya → buka halaman Store. Selain itu update tetap dari GitHub.
  Jadi **urutan rilis: Store tayang dulu, baru GitHub**. Rilis dari sebuah tag karena itu menunggu sebagai draft di halaman Releases; tekan *Publish release* setelah versi Store tayang. Mencoba jendelanya di build uji: jalankan SalPDF dengan `SALPDF_STORE_VERSION=0.29.4`.
- **Menu Explorer:** `native/explorer` (`IExplorerCommand`, dibangun `native/build-explorer.ps1`) hanya ada di paket ini dan berjalan di proses sendiri. Isinya sama dengan `ExplorerMenu` milik
  versi installer; teksnya dibaca dari `LocalState\explorer-menu.txt` yang ditulis SalPDF sesuai bahasanya.
- **Uji:** `packaging/test-msix.ps1` memasang, memakai, dan menghapus paket, termasuk menu Explorer dan penghapusan versi lama sungguhan. Dijalankan CI di kedua arsitektur. Butuh administrator karena sertifikat uji harus dipercaya sebentar.

## 3. Isi submission

- **Harga:** Free. **Kategori:** Productivity.
- **Privacy policy URL:** `https://github.com/leowidodo/SalPDF/blob/main/docs/PRIVACY.md`.
- **Website:** `https://github.com/leowidodo/SalPDF`. **Support:** `https://github.com/leowidodo/SalPDF/issues`.
- **Age ratings:** jawab kuesioner apa adanya: aplikasi utilitas, tanpa konten dewasa, tanpa pembelian; ada fitur AI generatif opsional dan akses internet.
- **runFullTrust** (Submission options):
  > SalPDF is a Win32 desktop application (.NET, Avalonia UI and a native PDF engine) packaged as MSIX. It needs runFullTrust to run as a desktop
  > process, to open and save files the user chooses, to print, and to use an installed Microsoft Office or LibreOffice for converting documents to PDF.
- **AI generatif** (kebijakan 11.16) wajib disebut di deskripsi **dan** di Notes for certification:
  > The optional AI assistant shows live generative AI content. It is off until the user enters their own API key for a provider they choose and gives
  > consent. Users can report inappropriate content to the developer with Help > Report a problem. All other features work without it.
- **Logo** (`packaging/msix/listing/`): `poster-1440x2160.png` (9:16 Poster art), `box-1080x1080.png` (1:1 Box art), `logo-300.png` (1:1 App tile icon). Dibuat `tools/SalPDF.IconGen`.
- **Screenshot** (PNG, minimal 1366 × 768): `packaging/msix/listing/en-US/` dan `id-ID/`, enam buah per bahasa, direkam dari aplikasi dengan dokumen latihan Panduan
  (`SalPDF.UI.Tests.exe -explicit only -method "SalPDF.UI.Tests.GuideRecorder.StorePage"`). Rekam ulang bila tampilannya berubah. Jangan pakai dokumen nyata.
- **Additional license terms:** wajib diisi di **setiap** bahasa listing dengan teks di bawah. App Developer Agreement 8.11 (berlaku 17 April 2026) bagian 4(c) dan 4(i) mengizinkan
  aplikasi open source dan syarat lisensi sendiri; jika kolomnya kosong, yang berlaku Standard Application License Terms, padahal SalPDF dan MuPDF (hak cipta Artifex) berlisensi
  AGPL-3.0. Ini hasil bacaan, bukan nasihat hukum. Baca lagi jika versi perjanjiannya berubah.
  > SalPDF is free software under the GNU Affero General Public License, version 3 or later. That license, and not the Standard Application License
  > Terms, governs your use, copying, modification and redistribution of SalPDF. License: https://github.com/leowidodo/SalPDF/blob/main/LICENSE
  > Source code: https://github.com/leowidodo/SalPDF

### Listing (en-US)

**Short description**

> Free, open-source PDF editor. View, edit, organize, convert, scan-clean and protect PDF files on your own computer, without uploads or accounts.

**Description**

> SalPDF is a free and open-source PDF application. Your documents are processed on your own computer and are never uploaded to SalSoftware.
>
> VIEW: Tabs and several windows, search, bookmarks, presentation mode, and an EPUB reader with light, sepia and dark themes.
>
> EDIT: Change text in PDF pages, add text boxes, images and shapes, and move, copy or erase parts of a page.
>
> ORGANIZE: Drag, copy, rotate, delete and insert pages. Insert many PDFs at once, and merge, split, extract and compress documents. Or right-click files in File Explorer and choose SalPDF.
>
> CONVERT: PDF to Word, Excel, PowerPoint and PNG images, and images to PDF. Word, Excel and PowerPoint files to PDF with Microsoft Office or LibreOffice installed.
>
> SCANS: Straighten and clean scanned pages, and recognize text (OCR) in English and Indonesian.
>
> PROTECT: Passwords with AES-256 encryption, copy and print restrictions, watermarks, and a view of digital signatures.
>
> AI ASSISTANT (OPTIONAL): Ask questions about a document. This feature uses live generative AI: it needs your own API key for a provider you choose, and sends the document's text to
> that provider only after you agree. Answers can be wrong. Report inappropriate content with Help > Report a problem.
>
> YOUR STYLE: Eight themes, and a built-in guide with pictures and practice documents (press F1).
>
> Nine languages: English, Indonesian, Chinese (Simplified), Japanese, Spanish, Russian, Arabic, Hindi and Thai.
>
> SalPDF is licensed under AGPL-3.0. Source code: https://github.com/leowidodo/SalPDF

**Product features** (satu per baris)

> View PDF files in tabs or several windows
> Edit text directly in PDF pages
> Add text boxes, images and shapes
> Reorder, rotate, merge, split and compress pages
> Convert PDF to Word, Excel, PowerPoint and PNG
> Combine, split, convert and compress from the right-click menu of File Explorer
> Recognize text in scans (OCR, English and Indonesian)
> Password protection with AES-256 encryption
> Read EPUB books with light, sepia and dark themes
> Optional AI assistant with your own API key
> Free and open source, no account needed

**Search terms** (maksimal 7): `pdf editor`, `pdf reader`, `pdf to word`, `merge pdf`, `split pdf`, `ocr`, `open source`

### Listing (id-ID)

**Deskripsi singkat**

> Editor PDF gratis dan open source. Lihat, edit, atur, konversi, dan lindungi file PDF di komputer Anda sendiri, tanpa unggah dan tanpa akun.

**Deskripsi**

> SalPDF adalah aplikasi PDF gratis dan open source. Dokumen Anda diproses di komputer sendiri dan tidak pernah diunggah ke SalSoftware.
>
> LIHAT: Tab dan beberapa jendela, pencarian, bookmark, mode presentasi, serta pembaca EPUB dengan tema terang, sepia, dan gelap.
>
> EDIT: Ubah teks di halaman PDF, tambahkan kotak teks, gambar, dan bentuk, serta pindahkan, salin, atau hapus bagian halaman.
>
> ATUR: Seret, salin, putar, hapus, dan sisipkan halaman. Sisipkan banyak PDF sekaligus, serta gabung, pisah, ekstrak, dan kompres dokumen. Atau klik kanan file di File Explorer, lalu pilih SalPDF.
>
> KONVERSI: PDF ke Word, Excel, PowerPoint, dan gambar PNG, serta gambar ke PDF. File Word, Excel, dan PowerPoint ke PDF jika Microsoft Office atau LibreOffice terpasang.
>
> SCAN: Luruskan dan bersihkan halaman hasil scan, serta kenali teks (OCR) dalam bahasa Indonesia dan Inggris.
>
> LINDUNGI: Kata sandi dengan enkripsi AES-256, batasan salin dan cetak, watermark, serta tampilan tanda tangan digital.
>
> ASISTEN AI (OPSIONAL): Ajukan pertanyaan tentang dokumen. Fitur ini memakai AI generatif: perlu API key milik Anda untuk penyedia yang Anda pilih, dan teks dokumen
> dikirim ke penyedia itu hanya setelah Anda setuju. Jawaban bisa salah. Laporkan konten yang tidak pantas lewat Bantuan > Laporkan masalah.
>
> SESUAI SELERA: Delapan tema, serta panduan bergambar dengan dokumen latihan di dalam aplikasi (tekan F1).
>
> SalPDF berlisensi AGPL-3.0. Kode sumber: https://github.com/leowidodo/SalPDF

**Fitur produk** (satu per baris)

> Buka file PDF dalam tab atau beberapa jendela
> Edit teks langsung di halaman PDF
> Tambahkan kotak teks, gambar, dan bentuk
> Urutkan, putar, gabung, pisah, dan kompres halaman
> Konversi PDF ke Word, Excel, PowerPoint, dan PNG
> Gabung, pisah, konversi, dan kompres dari menu klik kanan File Explorer
> Kenali teks di hasil scan (OCR, Indonesia dan Inggris)
> Kata sandi dengan enkripsi AES-256
> Baca buku EPUB dengan tema terang, sepia, dan gelap
> Asisten AI opsional dengan API key milik Anda
> Gratis dan open source, tanpa akun

**Kata kunci:** `editor pdf`, `baca pdf`, `pdf ke word`, `gabung pdf`, `pisah pdf`, `ocr`, `open source`

### What's new in this version (0.29.4)

**en-US**

> - A clearer ribbon: what you use most is on Home, in colour and grouped by task
> - Eight themes for the whole of SalPDF
> - Right-click files in File Explorer and choose SalPDF to combine, split, convert or compress them
> - Insert many PDFs at once, or drop them between the pages
> - Guide with 17 how-tos, pictures and practice documents: press F1
> - More accurate PDF from Excel, Word, PowerPoint and pictures
> - If you used SalPDF from the installer before, your settings and recent documents come along, and SalPDF can uninstall the old version for you

**id-ID**

> - Ribbon lebih jelas: yang paling sering dipakai ada di Beranda, berwarna dan dikelompokkan
> - Delapan tema untuk seluruh SalPDF
> - Klik kanan file di File Explorer, lalu pilih SalPDF untuk menggabungkan, memisahkan, mengonversi, atau mengompres
> - Sisipkan banyak PDF sekaligus, atau seret ke sela-sela halaman
> - Panduan berisi 17 cara pakai dengan gambar dan dokumen latihan: tekan F1
> - Hasil PDF dari Excel, Word, PowerPoint, dan gambar lebih akurat
> - Jika sebelumnya memakai SalPDF dari installer, pengaturan dan dokumen terakhir ikut pindah, dan SalPDF bisa menghapus versi lama untuk Anda
