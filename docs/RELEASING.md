# Rilis & installer

Installer dibangun oleh `.github/workflows/release.yml` dengan Velopack (`vpk`, versi dikunci di `dotnet-tools.json`).
Resep per RID ada di `packaging/pack.sh`.

| RID | Hasil | Auto-update |
|---|---|---|
| win-x64, win-arm64 | `SalPDF-<rid>-Setup.exe` (per pengguna, tanpa admin) + portable zip | Ya |
| linux-x64, linux-arm64 | `SalPDF-<rid>.AppImage` | Ya |
| osx-x64, osx-arm64 | `SalPDF-<rid>.dmg` (seret ke Applications) + `.pkg` + portable zip | Ya |

Setiap RID adalah satu *channel* Velopack, sehingga aplikasi yang terpasang hanya menerima pembaruan untuk OS dan
arsitekturnya sendiri.

## Alur

1. Setiap push yang menyentuh aplikasi membangun installer versi `<Version>-ci.<run>` sebagai artifact workflow
   (unduh dari halaman run di tab Actions). Engine native di-cache per RID dan hanya dibangun ulang jika tag MuPDF,
   lapisan C, atau script build berubah. Test UI dijalankan dengan engine asli sebelum dipaketkan.
2. Rilis resmi: naikkan `<Version>` di `Directory.Build.props`, merge ke `main`, lalu buat tag `v<versi>`
   (misalnya `v0.1.0`). Workflow mengunggah semua installer ke **draft** GitHub Release. Pemilik project memeriksa
   draft itu, lalu mempublikasikannya secara manual. Tag dengan tanda `-` (misalnya `v0.2.0-beta.1`) menjadi pre-release.
3. Aplikasi hanya memeriksa pembaruan saat pengguna menekan "Periksa pembaruan" (offline secara default). Sumbernya
   rilis GitHub yang sudah dipublikasikan, bukan draft dan bukan pre-release.

## Belum ada (menyusul)

- Tanda tangan kode: SignPath Foundation (Windows, gratis untuk OSS) sudah disiapkan di `release.yml`. Langkahnya aktif setelah
  pemilik mendaftar dan mengisi variabel `SIGNPATH_*`, lihat [SIGNING.md](SIGNING.md). Apple Developer ID + notarisasi (macOS) menyusul
  (Q7). Tanpa itu Windows SmartScreen menampilkan "unknown publisher" dan macOS Gatekeeper meminta izin manual (klik kanan → Open).
- Ikon dan gambar brand (Q13). Sementara memakai ikon bawaan Velopack.
- Paket `.deb` (nfpm) untuk Linux.
