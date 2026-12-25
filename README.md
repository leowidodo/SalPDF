# SalPDF

SalPDF adalah aplikasi PDF desktop yang gratis dan open source untuk **Windows, Linux, dan macOS**. Android dan iOS menyusul.
Semua dokumen diproses secara lokal dan tidak pernah diunggah.

## Unduh

| Sistem | Cara memasang |
|---|---|
| **Windows** | **[Microsoft Store](https://apps.microsoft.com/detail/9P0ZZR8ZTCX1)** (disarankan): tanpa peringatan SmartScreen, diperbarui otomatis |
| Windows tanpa Microsoft Store | `SalPDF-win-…-Installer.exe` dari [GitHub Releases](https://github.com/leowidodo/SalPDF/releases/latest) |
| macOS, Linux | [GitHub Releases](https://github.com/leowidodo/SalPDF/releases/latest) |

Pakai salah satu saja di Windows: versi Store dan versi installer adalah dua aplikasi terpisah. Mulai 0.29.4, versi installer menawarkan pindah ke Store dan versi Store
menawarkan menghapus versi lama; pengaturan ikut pindah.

## Fitur yang direncanakan

- Membuka, melihat, mencari, dan menyalin teks PDF
- Mengatur halaman: putar, hapus, pindah, sisip, gabung (merge), pisah (split), ekstrak
- Konversi PDF ↔ Word, Excel, PowerPoint, dan gambar, dengan akurasi yang diukur oleh benchmark otomatis
- Password/enkripsi AES-256, watermark, edit teks, OCR lokal (Indonesia & Inggris)
- Kemudian: kompres, redaksi, isi formulir, anotasi, tanda tangan, bandingkan PDF, batch

## Panduan

Cara memakai fitur-fitur unggulannya, langkah demi langkah dengan gambar, ada di dalam aplikasi: tekan `F1` atau pilih Bantuan → Panduan.
Sumbernya di [`guide/`](guide/README.md).

## Teknologi

.NET 10 · Avalonia UI · engine PDF MuPDF (AGPL-3.0, menunggu keputusan arsitektur) · Open XML SDK · Tesseract / ONNX Runtime · Velopack

## Kualitas konversi

Setiap perubahan engine konversi diuji dengan corpus dokumen di `tests/corpus` dan harus lolos *regression gate*:
tidak boleh ada dokumen yang skornya memburuk. Lihat [§10 rencana](docs/MIGRATION_PLAN.md#10-benchmark-dan-regression-gate).

## Privasi

Tidak ada telemetri. Dokumen diproses di komputer Anda. Koneksi jaringan hanya untuk:

- **cek versi baru** ke katalog Microsoft Store (Windows) atau GitHub, sekali saat SalPDF dibuka (bisa dimatikan di menu Bantuan atau di jendela pemberitahuannya) dan saat Anda memilih
  "Periksa pembaruan". Tidak ada data lain yang dikirim;
- **asisten AI**, hanya jika Anda mengaturnya sendiri: penyedia (OpenAI, Anthropic, Google Gemini, atau server lokal yang
  kompatibel OpenAI) dan API key milik Anda. Teks dokumen dan pertanyaan dikirim langsung ke penyedia itu, tanpa server SalPDF di
  tengah, setelah Anda menyetujuinya untuk penyedia tersebut. API key disimpan terenkripsi oleh sistem operasi (Windows DPAPI,
  macOS Keychain, Linux Secret Service) dan hanya ditampilkan tersamar;
- pengiriman contoh dokumen untuk perbaikan engine (direncanakan), hanya atas persetujuan eksplisit pengguna (UU PDP No. 27/2022).

## Lisensi

Copyright (C) 2026 SalSoftware.

Program ini adalah perangkat lunak bebas di bawah [GNU Affero General Public License v3.0](LICENSE).
Hanya dependency dengan lisensi yang kompatibel dengan AGPL-3.0 yang dipakai. Program ini didistribusikan dengan harapan bermanfaat,
tetapi **TANPA JAMINAN APA PUN**. Lihat LICENSE untuk detailnya.
