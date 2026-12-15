# Paritas fitur dengan SalPDF 0.28

Daftar fitur SalPDF 0.28 (README dan menu project lama) dan statusnya di versi baru. Versi baru dinyatakan setara jika
semua baris berstatus ✅. Kolom **Fase** merujuk ke roadmap di `docs/MIGRATION_PLAN.md` §14.

Status: ✅ selesai · 🟡 sebagian · ⬜ belum

## Dokumen & tampilan

| Fitur 0.28 | Fase | Status | Catatan |
|---|---|---|---|
| Buka PDF dari dialog, argumen baris perintah, daftar terakhir, drag-and-drop | 4 | ✅ | drag-and-drop di mana saja di jendela (juga di atas kontrol yang menangani seret sendiri), dengan petunjuk "Lepaskan file PDF di sini" |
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
| Pengaturan lokal, log harian, pintasan keyboard | 4 | ✅ | impor satu arah settings 0.28 (Q12); log sendiri, bukan Serilog. Home/End = halaman pertama/terakhir; setiap fungsi ribbon punya pintasan (tampil di petunjuk ikon) |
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
| Versi tampil sebagai "SalPDF 0.29" (build uji: "SalPDF 0.29 (build 26)") | 7 | ✅ | `SalPDF.Core.ProductVersion`, juga di wizard; versi dasar 0.29.0 di `Directory.Build.props` |
| Watermark teks (flatten), hapus watermark | 2/4 | ✅ | |

## Konversi

| Fitur 0.28 | Fase | Status | Catatan |
|---|---|---|---|
| PDF → Word | 5 | ✅ | port mode "Exact" 0.28 (ADR-0002); corpus publik ≥ skor 0.28. Halaman scan (OCR, aturan `WordScanText`): baris menurut garis dasar, bullet/ikon/tanda tangan tetap di latar, latar hanya kehilangan tinta teks |
| PDF → PowerPoint | 5 | ✅ | idem |
| PDF → Excel (satu sheet per halaman / gabungan) | 5 | ✅ | idem. Sejak 0.29 opsi "semua halaman dalam satu lembar kerja" memakai mode Tabel (baris di bawah) |
| PDF → Excel mode **Tabel** (baru: satu nilai per sel, angka sebagai angka) | 7 | ✅ | Pilihan bawaan di dialog Konversi. Baris = baris teks, kolom = awal nilai + garis tabel; garis → border, warna → fill, logo/cap dicari dari render halaman. Benchmark format `xlsx-table` (rata-rata corpus publik 0,92 vs 0,83 mode persis). Varian **semua halaman dalam satu lembar kerja**: tabel tiap halaman bertumpuk, kolom yang sejajar antarhalaman digabung, page break per halaman; benchmark `xlsx-single` (sama dengan `xlsx-table`) |
| PDF → Word mode **Paragraf mengalir** (baru: urutan baca, mudah diedit) | 7 | ✅ | Pilihan bawaan di dialog Konversi; mode persis tetap ada. XY-cut rekursif → kolom (kolom section Word), baris → paragraf bila baris sebelumnya penuh, perataan/indentasi/spasi dari halaman, judul → Heading 1–3, tabel bergaris → tabel Word dengan sel gabung, gambar inline. Berbasis aturan (belum model AI). Benchmark format `docx-flow` (rata-rata corpus publik 0,976 vs 0,780 mode persis) |
| PDF → gambar PNG | 5 | ✅ | 3000 px lebar, seperti 0.28 |
| Gambar (PNG, JPEG, BMP, TIFF, GIF) → PDF, beberapa gambar jadi satu | 6 | ✅ | satu halaman per gambar; ukuran dari DPI file (tanpa DPI: 72, 0.28 memakai 96) |
| Word/PowerPoint/Excel → PDF (Office COM; baru: LibreOffice, Q5) | 6 | 🟡 | DOCX/PPTX/XLSX tanpa makro; Office COM di Windows, LibreOffice headless di semua OS. Diuji dengan konverter palsu; belum diuji dengan Office/LibreOffice sungguhan dan belum masuk benchmark (butuh LibreOffice terkunci, sama seperti SSIM) |

## Edit & OCR

| Fitur 0.28 | Fase | Status | Catatan |
|---|---|---|---|
| Edit teks native (font, ukuran, tebal, miring), undo/redo edit | 6 | ✅ | editor di atas halaman: jenis font (sans/serif/mono standar PDF), ukuran 4–144, tebal, miring, perataan, geser 1 pt; Ctrl+Enter/Esc. Blok teks dengan menyeret mouse untuk mengedit hanya teks itu (klik = satu baris); hanya huruf yang dipilih yang dihapus, sisa baris ikut bergeser. Tulisan yang berupa gambar di atas teks asli dibaca dengan OCR dan diganti di gambarnya (`PageRenderService.IsHiddenAsync`, shim mode 3), tanpa flatten. Halaman yang diputar ditolak seperti 0.28 |
| Edit teks pada scan dengan OCR otomatis | 6 | ✅ | warna kertas & tinta diambil dari scan; halaman di-flatten ±300 DPI saat disimpan |
| OCR lokal Indonesia + Inggris (Tesseract) | 6 | ✅ | Tesseract di dalam MuPDF; tessdata_fast 4.1.0 (hash SHA-256 sama dengan 0.28) dikemas di installer. Corpus benchmark belum punya kategori scan: OCR baru diuji lewat tes |
| Baca metadata edit lama `/SalPDFTextEdits` (Q12) | 5/6 | ✅ | dibaca oleh konversi; di viewer edit 0.28 sudah ada di isi halaman dan bisa diedit lagi; metadata tidak ditulis ulang saat simpan (diuji) |

## Baru (tidak ada di 0.28)

| Fitur | Fase | Status | Catatan |
|---|---|---|---|
| Kompres PDF: tingkat Tanpa kehilangan / Kualitas tinggi / Seimbang / Terkecil / Kustom | 6 | ✅ | resolusi gambar maksimum (turun hanya di atas 1,5× target), kualitas JPEG, gambar jenis PNG → JPEG, pangkas font, hapus metadata; gambar hanya diganti bila lebih kecil; kata sandi dokumen tetap. `pdf_rewrite_images` MuPDF dengan perbaikan `native/patches/0001` (pola gradasi hilang) |
| Wizard instalasi Windows (`SalPDF-<rid>-Installer.exe`): deteksi & hapus otomatis 0.28 (MSI) dan salinan lama di folder lain, pilih folder, slide fitur bergambar selama instalasi, opsi "aplikasi PDF bawaan" (tercentang), daftar program yang menghalangi instalasi (file terbuka lewat Restart Manager + folder kerja di folder SalPDF) dengan Coba lagi / Tutup paksa | 6 | 🟡 | `src/SalPDF.Setup` (Avalonia, di-trim ±22 MB) membungkus Setup.exe Velopack, jadi update otomatis tetap jalan. Windows 10/11 tidak mengizinkan aplikasi menjadikan dirinya bawaan: SalPDF didaftarkan (hook Velopack) lalu halaman Default apps dibuka. Hapus 0.28 butuh UAC sekali. Diuji dengan sistem palsu; belum diuji instalasi nyata |
| Petunjuk shortcut saat kursor di atas setiap ikon (mis. Presentasi → F5) | 7 | ✅ | `Hint.Keys` pada semua tombol ikon, ikut bahasa UI |
| Mode presentasi: geser halaman yang di-zoom (seperti alat Hand) | 7 | ✅ | seret dengan mouse/sentuh saat halaman lebih besar dari layar |
| Tingkatkan hasil scan: luruskan (deskew), bersihkan latar/noise warna, hilangkan bintik, pertajam, kontras; mode Hitam-putih / Abu-abu / Warna; pratinjau sebelum/sesudah | 7 | ✅ | `SalPDF.Core.Imaging.ScanFilter`/`ScanEnhancer`: Sauvola/Otsu, median, unsharp, deskew proyeksi ±5°; hasil PDF baru (dokumen asli tidak diubah), siap OCR. Ukuran halaman tetap (±1 px) |
| Ekstrak teks untuk AI & automasi: JSON (skema terdokumentasi), Markdown, teks; per halaman dengan posisi, pasangan label–nilai (`keyValues`, angka & tanggal ternormalisasi); CLI `SalPDF.exe extract-text` | 7 | ✅ | `docs/TEXT-EXTRACTION.md`, skema di `docs/schemas`; OCR otomatis untuk halaman scan |
| Asisten AI di dalam dokumen: tombol mengambang (kanan atas, bisa digeser, posisi diingat), panel tanya-jawab dengan nomor halaman, saran pertanyaan, jawaban terformat (judul, poin, tabel, kode; renderer Markdown sendiri) dan disalin sebagai teks polos | 7 | ✅ | `src/SalPDF.Assistant` (portabel, HTTP langsung tanpa SDK): OpenAI, Anthropic, Google Gemini, server lokal kompatibel OpenAI (Ollama/LM Studio). Persetujuan eksplisit per penyedia sebelum teks dokumen dikirim (UU PDP); dokumen dibatasi 400.000 karakter per halaman utuh |
| Pengaturan API key AI: penyedia, key, Verifikasi (ambil daftar model), pilih model, aktif/nonaktif, key tersamar ••••••••1234; tombol AI tanpa konfigurasi membuka pengaturan | 7 | ✅ | key disimpan terenkripsi oleh OS: Windows DPAPI (diuji), macOS Keychain, Linux Secret Service/libsecret (belum diuji: WSL tanpa libsecret → hanya untuk sesi ini); tidak pernah di file settings atau log |
| Tanda tangan kode Windows (SignPath Foundation, gratis untuk OSS) | 7 | 🟡 | langkah CI disiapkan dan dilewati sampai pemilik mendaftar; lihat `docs/SIGNING.md` |
| Proteksi Salin & Cetak (menu Protect): larang menyalin teks dan/atau mencetak, dibuka dengan kata sandi izin; bisa digabung dengan kata sandi buka | 7 | ✅ | AES-256 + bit /P; SalPDF sendiri menghormati batasan file lain (salin, ekstrak, konversi, AI, cetak) sampai kata sandi izin dimasukkan. Shim MuPDF `salpdf_permissions` |
| Penunjuk laser di mode presentasi: klik kanan → Penunjuk laser (Ctrl+L), titik merah bercahaya menggantikan kursor; Panah (Ctrl+A) atau Esc mengembalikan | 7 | ✅ | klik kanan kini membuka menu (halaman berikut/sebelumnya, laser, panah, akhiri) |
| Laporan error lewat email (aplikasi: Bantuan → Laporkan masalah, dan tawaran otomatis setelah tertutup karena error; wizard: halaman gagal) | 7 | ✅ | hanya dengan persetujuan eksplisit; pengguna melihat & bisa mengedit seluruh isi; nama file/folder/pengguna/komputer disaring, tanpa isi dokumen; zip disimpan lalu program email pengguna dibuka ke alamat pengembang. SalPDF tidak mengirim apa pun sendiri |
| Registrasi Windows memperbaiki diri: asosiasi PDF ("Open with", Default apps), App Paths, pintasan Start menu (pencarian Windows) | 7 | ✅ | dicek beberapa detik setelah start untuk salinan terpasang; wizard menjalankan `SalPDF.exe register` setelah instalasi |
| Wizard: pasang **Hanya untuk saya** (bawaan) atau **Untuk semua pengguna** (Program Files) | 7 | 🟡 | Semua pengguna: wizard menjalankan dirinya sebagai administrator (satu UAC) → Setup.exe Velopack ke Program Files → `SalPDF register --all-users` (asosiasi PDF, App Paths, Default apps di HKLM; pintasan Start menu & desktop bersama; entri Settings › Apps sendiri yang menjalankan `SalPDF uninstall` → Update.exe sebagai administrator). Tanpa MSI: MSI Velopack memuat dialog WiX berlisensi MS-RL (keputusan pemilik 2026-12-08). Setiap update meminta izin administrator. Uji instalasi & uninstall nyata di CI (`release.yml`); belum diuji di PC pengguna standar dengan akun admin lain |
| Startup lebih cepat: ReadyToRun saat publish, waktu startup & buka file dicatat di log | 7 | 🟡 | belum diukur di instalasi nyata |
| Installer lebih kecil: kode library yang tidak dipakai dibuang (`PublishTrimmed`, partial), kompilasi di muka hanya untuk library yang dipakai saat startup, berkas khusus debugger dan OpenGL wizard tidak disertakan | 0.29.2 | 🟡 | isi aplikasi win-x64 terkompresi 83,8 → 48,5 MB; skor benchmark versi trimming identik; CI menjalankan tes UI dan konversi pada versi trimming (`packaging/test-trimmed.sh`) dan membuka aplikasi jadi (`packaging/smoke.sh`). Belum: ukuran installer dari CI, uji wizard di Windows |
| Pilihan bahasa menu (kanan atas, sejajar File): bendera + nama bahasa, dropdown 9 bahasa (Inggris, Indonesia, Mandarin, Jepang, Spanyol, Rusia, Arab, Hindi, Thai); bawaan Inggris; berganti langsung tanpa restart | 7 | ✅ | keputusan pemilik 2026-12-09 (menggantikan "mengikuti OS" Q11). Bendera digambar sebagai vektor (`Flag.cs`). Arab tetap tata letak kiri-ke-kanan; font CJK/Thai/Hindi memakai font OS. Wizard instalasi tetap Inggris/Indonesia |
| Tombol Tampilkan/Sembunyikan ribbon dengan ikon + teks "Show/Hide" | 7 | ✅ | di kanan atas, sebelah pilihan bahasa |
| Alat **Pilih area** seperti editor foto (Ctrl+Shift+M): blok area → salin (Ctrl+C), potong (Ctrl+X), hapus dengan warna sekitarnya (Delete), tempel (Ctrl+V, ke area terpilih atau posisi asal); objek sisipan yang minimal separuhnya di dalam area ikut terhapus; seret isi area untuk memindahkan, ubah ukuran lewat sudut, panah untuk menggeser; Enter terapkan, Esc batal; satu langkah undo | 7 | ✅ | `SalPDF.Core.Editing.AreaEdit`/`AreaEditor`: konten di bawah area (dan glyph yang tersentuh) dihapus lewat redaksi MuPDF (shim `salpdf_redact_mode` mode 2, `salpdf_add_image`), lalu potongan render diletakkan sebagai gambar; teks di luar area tetap teks. Pratinjau 200 DPI, simpan sesuai DPI scan. Halaman yang diputar ditolak |
| Lihat tanda tangan digital (e-signature): bilah di atas halaman (hijau sah / kuning peringatan / merah tidak sah), panel Tanda tangan (rel kiri, menu Protect → Tanda tangan, Ctrl+Shift+G): penanda tangan, waktu, alasan, lokasi, kolom, sertifikasi/timestamp, isi utuh atau berubah, diubah setelah ditandatangani, kepercayaan sertifikat (self-signed/tidak tepercaya), kedaluwarsa, algoritme lemah (SHA-1), detail sertifikat (penerbit, masa berlaku, nomor seri, sidik jari SHA-256); konfirmasi sebelum menyimpan menimpa file bertanda tangan | 7 | ✅ | `SalPDF.Core.Signatures.PdfSignatureReader`: membaca `/ByteRange` + `/Contents` langsung dari byte file (juga revisi bertambah), cek CMS (`adbe.pkcs7.detached`, `ETSI.CAdES.detached`, `adbe.pkcs7.sha1`, `adbe.x509.rsa_sha1`) dan timestamp dokumen `ETSI.RFC3161` dengan System.Security.Cryptography.Pkcs. Rantai sertifikat dibangun offline (penyimpanan sertifikat OS, tanpa unduhan); status pencabutan (OCSP/CRL) tidak dicek dan ini ditulis di panel. Belum: membuat tanda tangan |
| **Pembaca e-book (EPUB)**: buka `.epub` dari dialog Buka, drag-and-drop, daftar terakhir dan asosiasi file Windows; mode baca (halaman tidak bisa diedit sampai disimpan sebagai PDF, Ctrl+S = simpan sebagai PDF baru); ukuran teks (Ctrl+[ / Ctrl+], 8–32 pt) dan tema Terang/Sepia/Gelap (Ctrl+Shift+Y) menata ulang halaman di posisi yang sama; panel Daftar isi (Ctrl+Shift+O, juga untuk bookmark PDF); buku dibuka lagi di posisi terakhir; buku ber-DRM ditolak dengan pesan jelas | 0.29.2 | ✅ | MuPDF (EPUB 2/3, navigasi EPUB 3 atau NCX) lewat shim `salpdf_layout`/`salpdf_outline`/`salpdf_page_location`. Penanda posisi = bab + jumlah huruf sejak awal bab (bukan bookmark MuPDF, yang hanya berlaku untuk satu layout di satu file terbuka), jadi tetap berlaku setelah layout, tema, dan file dibuka ulang. Halaman 6 × 9 inci. `SalPDF.Core.Reading` (`EpubFile`, `ReadingLayout`). Linux/macOS: asosiasi file belum didaftarkan |
| **E-book → PDF** (tab Konversi → Dari EPUB, juga menu Buat PDF; Ctrl+Shift+0): kertas A5/A4/Letter/6 × 9 inci, margin sempit/normal/lebar, ukuran teks; daftar isi → bookmark PDF bertingkat, link internal (ke bab/sub-bab) dan eksternal (web) tetap berfungsi, judul dan penulis; progres dan batal; buku ber-DRM ditolak. Simpan e-book yang terbuka (Ctrl+S) juga membawa bookmark dan link | 0.29.2 | ✅ | `SalPDF.Core.Reading.EbookToPdf` → shim `salpdf_save_as_pdf` (konversi per halaman MuPDF + outline/link/metadata ditulis ulang ke PDF baru) dan `salpdf_links`. Simpan aman (file sementara + pindah). Benchmark: kategori `ebook` (12 EPUB sintetis), format `pdf`, metrik `text` + `bookmarks` + `links` |
| **Sisip objek** (tab Sisip): teks (Ctrl+T; klik di halaman lalu ketik, bilah format tetap tampil saat mengetik, kotak mengikuti teks; alat Edit teks juga membukanya; font standar/terpasang, ukuran, tebal/miring/garis bawah/coret, perataan termasuk rata kiri-kanan, warna teks/isi/garis tepi), gambar dari PC (Ctrl+G, muncul di bagian halaman yang terlihat), 12 bentuk seperti Word (Ctrl+Shift+F: persegi, persegi bulat, elips, segitiga, segitiga siku, belah ketupat, segi lima/enam/delapan, bintang, garis, panah); alat Objek (Ctrl+Shift+J): pilih, pindah (panah = geser), ubah ukuran lewat pegangan (gambar proporsional, Shift untuk bentuk; garis: kedua ujung, Shift = 45°), ketik langsung di kotak (Enter/klik lagi, Esc/Ctrl+Enter selesai), bilah format di atas objek, depan/belakang (Ctrl+Shift+] / [), gandakan (Ctrl+D), hapus (Delete), undo/redo; **hapus latar gambar** sederhana (Ctrl+Shift+C: warna latar dari tepi, toleransi 0–50 %, opsi di seluruh gambar, pratinjau) | 0.29.2 | ✅ | Objek = anotasi PDF dengan appearance stream sendiri (`/NM` + `/SalPDFObject` JSON), jadi tetap bisa diedit setelah simpan/buka ulang dan tampil benar di aplikasi PDF lain. Teks lewat story API MuPDF (HarfBuzz; font disematkan sebagian, semua aksara). `SalPDF.Core.Editing` (`PageObject`, `PageObjectWriter`), `SalPDF.Core.Imaging.BackgroundRemover`, `SalPDF.Core.Fonts.FontCatalog`. Simpan kini mempertahankan anotasi halaman (kecuali isian formulir dan tautan internal); salinan untuk konversi hanya membawa objek SalPDF, seperti sebelumnya. Lock FreeType/HarfBuzz dibagi semua context MuPDF (global HarfBuzz bersama). Halaman yang diputar menolak objek baru |
| **Susun ulang scan** menjadi PDF native (Ctrl+R): halaman sekarang, rentang, atau semua; pratinjau asli dan hasil berdampingan per halaman; opsi pertahankan gambar dan simpan hanya halaman terpilih; hasil ke file baru | 0.29.2 | ✅ | `SalPDF.Core.Restructuring.ScanRestructurer`: render 300 dpi → luruskan → area warna/foto → garis → OCR → font standar terdekat per kata (`FontAtlas`: Helvetica/Times/Courier, tebal, miring, ukuran) → sisa tinta jadi gambar. Gambar scan asli tidak disimpan (keputusan pemilik). Angka yang diragukan tetap gambar. Batas: huruf beraksen (é, ö, ç) sering salah baca karena data OCR hanya Indonesia + Inggris; angka salah baca masih mungkin. Benchmark: kategori `scan`, format `scan-pdf` |
