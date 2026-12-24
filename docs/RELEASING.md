# Rilis & installer

Installer dibangun oleh `.github/workflows/release.yml` dengan Velopack (`vpk`, versi dikunci di `dotnet-tools.json`).
Resep per RID ada di `packaging/pack.sh`.

| RID | Hasil | Auto-update |
|---|---|---|
| win-x64, win-arm64 | `SalPDF-<rid>-<versi>-Installer.exe` (wizard) dan `SalPDF-<rid>-<versi>-Setup.exe` (per pengguna, tanpa admin) + portable zip | Ya |
| win-x64, win-arm64 (Microsoft Store) | `SalPDF-<rid>-<versi>.msix`, tidak ikut rilis publik; lihat [MICROSOFT-STORE.md](MICROSOFT-STORE.md) | Lewat Store |
| linux-x64, linux-arm64 | `SalPDF-<rid>-<versi>.AppImage` | Ya |
| osx-x64, osx-arm64 | `SalPDF-<rid>-<versi>.dmg` (seret ke Applications) + `.pkg` + portable zip | Ya |

Nama unduhan memuat versi sejak 0.29.3 (keputusan pemilik 2026-12-22). `pack.sh` menggantinya setelah `vpk pack`, juga di `assets.<rid>.json` yang
dibaca `vpk upload`. Website (ProfileWebLeo) mencari file menurut nama, jadi harus mengenali nama berversi ini.

Setiap RID adalah satu *channel* Velopack, sehingga aplikasi yang terpasang hanya menerima pembaruan untuk OS dan
arsitekturnya sendiri.

## Alur

Hanya **tag** yang dipublikasikan sebagai GitHub Release dan ditemukan aplikasi yang terpasang lewat "Periksa pembaruan".
Build uji tetap **draft** dan tidak bisa diunduh umum (keputusan pemilik 2026-12-15; sebelumnya pre-release publik).

1. **Build uji:** setiap push yang menyentuh aplikasi membangun installer versi `<Version>-ci.<run>` dan menyimpannya
   sebagai **draft** `v<Version>-ci.<run>` di halaman Releases, yang hanya terlihat oleh akun dengan akses tulis ke repo. Untuk
   `main` dan run manual, isinya 6 RID; untuk branch lain hanya x64 Windows, Linux, dan macOS. Artifact workflow dihapus setelah
   draft lengkap, karena artifact repo publik bisa diunduh setiap akun GitHub (selama build berjalan artifact itu masih ada).
   Hanya 10 build `-ci.` terbaru yang disimpan; yang lebih lama dihapus otomatis. Engine native di-cache per RID dan hanya dibangun ulang jika tag MuPDF,
   lapisan C, atau script build berubah. Test UI dijalankan dengan engine asli sebelum dipaketkan.
2. **Rilis resmi:** naikkan `<Version>` di `Directory.Build.props`, merge ke `main`, lalu buat tag `v<versi>`
   (misalnya `v0.29.0`). Push dulu branch yang berisi commit itu, baru tag-nya: GitHub menolak membuat rilis (403) jika file workflow di commit
   bertag belum ada di branch mana pun. Workflow menandatangani installer Windows (jika SignPath aktif) dan langsung menerbitkan rilisnya.
   Tag dengan tanda `-` (misalnya `v0.30.0-beta.1`) menjadi pre-release. Rilis yang perlu ditarik bisa dihapus atau dijadikan
   draft lagi di halaman Releases.
3. Aplikasi memeriksa versi baru sekali saat dibuka (keputusan pemilik 2026-12-22; bisa dimatikan) dan saat pengguna menekan "Periksa pembaruan".
   Jika ada versi baru, muncul jendela dengan pilihan memperbarui atau tidak:
   - instalasi rilis resmi hanya menerima rilis resmi (bukan pre-release);
   - instalasi build uji (`-ci.`, `-beta.`) juga menerima pre-release, tetapi tidak menemukan draft: build uji berikutnya
     dipasang manual dari draft.
4. Versi yang dilihat orang (`ProductVersion.Display`, keputusan pemilik 2026-12-08) hanya nomor rilisnya: "SalPDF 0.29"
   untuk `0.29.0` maupun build uji `0.29.0-ci.28`. Ini berlaku di judul jendela, jendela Tentang, pesan update, wizard
   instalasi, Settings › Apps, dan nama Release di GitHub. Jika versi yang tersedia terbaca sama dengan versi terpasang,
   pesan update tidak menyebut nomor ("Versi baru SalPDF tersedia"). Nomor lengkap tetap dipakai di tag, laporan error,
   log, field `generator` pada JSON hasil ekstrak teks, dan baris kecil "Build …" di jendela Tentang (hanya pada build uji).
5. **Catatan rilis:** sebelum membuat tag, tambahkan entri versi itu di atas `packaging/changelog.json` (ringkasan dan
   daftar perubahan `added`/`improved`/`fixed`, masing-masing dalam bahasa Inggris dan Indonesia). Workflow melampirkan file
   itu ke rilis dan memakai teks Inggrisnya sebagai catatan di halaman Release (`packaging/release-notes.py`). Website
   (ProfileWebLeo) membaca rilis resmi terbaru dan `changelog.json` ini langsung dari GitHub, jadi versi, link unduhan,
   dan catatan perubahan di website ikut berganti tanpa langkah manual. Versi tanpa entri tetap terbit, tanpa catatan
   (dengan peringatan di workflow). Tulis juga `highlights`: 3–8 poin pendek
   per bahasa (`en` wajib, bahasa lain jatuh ke Inggris). `pack.sh` memasukkannya ke paket update dan jendela versi baru menampilkannya;
   tanpa `highlights` yang tampil adalah ringkasannya. Entri boleh ditulis sambil fitur masuk dengan `"date": "unreleased"`; ganti
   dengan tanggal rilis (`YYYY-MM-DD`) sebelum tag.
6. Setelah rilis resmi `X.Y.Z`, langsung naikkan `<Version>`. Jika tidak, build uji berikutnya (`X.Y.Z-ci.N`) lebih rendah
   daripada `X.Y.Z` dalam semver, sehingga tidak ditawarkan ke instalasi yang sudah memakai `X.Y.Z`.

## Belum ada (menyusul)

- Tanda tangan kode: SignPath Foundation (Windows, gratis untuk OSS) sudah disiapkan di `release.yml`. Langkahnya aktif setelah
  pemilik mendaftar dan mengisi variabel `SIGNPATH_*`, lihat [SIGNING.md](SIGNING.md). Apple Developer ID + notarisasi (macOS) menyusul
  (Q7). Tanpa itu Windows SmartScreen menampilkan "unknown publisher" dan macOS Gatekeeper meminta izin manual (klik kanan → Open).
- Ikon dan gambar brand (Q13). Sementara memakai ikon bawaan Velopack.
- Paket `.deb` (nfpm) untuk Linux.
