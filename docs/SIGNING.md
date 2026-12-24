# Tanda tangan kode (code signing)

Status: **belum aktif.** Langkah CI sudah disiapkan di `.github/workflows/release.yml` dan baru berjalan setelah pemilik project
mendaftar ke SignPath Foundation dan mengisi variabel repo (lihat §3). Keputusan Q7: SignPath untuk Windows, Apple Developer ID untuk macOS.

## 1. Kenapa perlu, dan opsi yang ada

Installer yang tidak ditandatangani memunculkan peringatan SmartScreen "Windows protected your PC" dengan penerbit "Unknown publisher".
Tanda tangan Authenticode membuat penerbit terbaca dan memastikan file tidak diubah sejak dibangun. Reputasi SmartScreen tetap dibangun
bertahap dari jumlah unduhan. Sejak 2024 sertifikat EV pun tidak lagi otomatis menghilangkan peringatan.

| Opsi | Biaya | Catatan |
|---|---|---|
| **SignPath Foundation** (dipilih, Q7) | **Gratis** untuk open source | Sertifikat atas nama **"SignPath Foundation"** (bukan nama Anda). Wajib daftar dan disetujui, build dari CI publik, dan setiap rilis disetujui manual |
| Azure Artifact Signing (dulu Trusted Signing) | ± USD 10/bulan | Atas nama sendiri. Akun perorangan terbatas pada negara tertentu. Velopack mendukung langsung (`--azureTrustedSignFile`) |
| Sertifikat OV/EV dari CA (Certum, Sectigo, dll.) | Puluhan s.d. ratusan USD/tahun | Kunci wajib di token/HSM, sehingga sulit dipakai di runner CI |
| Self-signed | Gratis | **Tidak dipercaya** Windows/SmartScreen, sehingga tidak berguna untuk pengguna umum |

Jadi tanda tangan gratis **bisa**, lewat SignPath Foundation. Hanya pemilik project yang bisa mendaftar, karena pendaftar harus pemilik
repo dan setiap anggota tim wajib memakai MFA.

## 2. Syarat SignPath Foundation dan posisi SalPDF

Ringkasan dari <https://signpath.org/terms> (dicek 2026-12-06):

- Lisensi OSI untuk seluruh komponen, tanpa dual-license komersial. ✅ AGPL-3.0, dan semua dependency kompatibel (`THIRD-PARTY-NOTICES.md`).
- Tidak ada kode proprietary di paket. ✅ Office COM hanya dipanggil jika Office sudah terpasang, tidak dibundel.
- Project aktif, sudah pernah dirilis dalam bentuk yang akan ditandatangani, dan fungsinya terdokumentasi di halaman unduhan.
  ⏳ Perlu minimal satu rilis publik (tag `v*`, terbit otomatis) dan deskripsi fitur di halaman rilis/README.
- Build otomatis dan terverifikasi dari kode sendiri di runner GitHub-hosted. ✅ `release.yml` berjalan di runner GitHub.
- Setiap rilis disetujui manual oleh Approver. ✅ Langkah tanda tangan hanya berjalan untuk tag `v*` dan menunggu persetujuan.
- Metadata biner: nama produk = nama project, versi seragam. ✅ `Product` = SalPDF dan `Version` dari tag (`Directory.Build.props`,
  `pack.sh`). ⚠️ `Setup.exe` adalah biner Velopack. Jika SignPath menolak metadatanya, tandatangani `Installer.exe` saja (unduhan utama).
- Halaman **"Code signing policy"** di halaman utama/unduhan, berisi atribusi SignPath, peran tim, dan pernyataan privasi. ⏳ Templat ada di §4.
- Privasi: data yang dikirim ke sistem yang tidak dipilih pengguna harus dijelaskan dan bisa dimatikan. ✅ Cek update bisa dimatikan.
  Asisten AI hanya mengirim ke penyedia yang dipilih pengguna, dengan kunci miliknya sendiri, setelah persetujuan eksplisit. Lihat README §Privasi.
- Installer mengumumkan perubahan sistem dan bisa di-uninstall. ✅ Wizard menampilkan opsi asosiasi .pdf, dan uninstall lewat Apps & features.

## 3. Langkah untuk pemilik project

1. Rilis publik pertama: dorong tag `v0.x.y`; rilisnya terbit otomatis (lihat `docs/RELEASING.md`).
2. Tambahkan bagian "Code signing policy" (§4) ke README dan ke catatan rilis.
3. Daftar di <https://signpath.org/apply> dengan URL repo GitHub. Aktifkan MFA di GitHub dan SignPath untuk semua anggota tim.
4. Setelah disetujui, di SignPath:
   - pasang **SignPath GitHub App** pada repo dan buat *Trusted Build System* GitHub.com untuk project;
   - buat artifact configuration dari `packaging/signpath/artifact-configuration.xml` (slug `windows-installers`);
   - pakai signing policy `release-signing` (sertifikat release dari Foundation) dengan diri Anda sebagai Approver;
   - buat CI user dan salin API token-nya.
5. Di GitHub → Settings → Secrets and variables → Actions:
   - secret `SIGNPATH_API_TOKEN` = token CI user;
   - variable `SIGNPATH_ORGANIZATION_ID` = ID organisasi SignPath;
   - variable `SIGNPATH_PROJECT_SLUG` = slug project (misalnya `SalPDF`);
   - opsional: `SIGNPATH_SIGNING_POLICY_SLUG` (default `release-signing`) dan `SIGNPATH_ARTIFACT_CONFIGURATION_SLUG` (default `windows-installers`).
6. Dorong tag baru. Job Windows mengunggah `Installer.exe` + `Setup.exe` ke SignPath, menunggu persetujuan Anda (maksimal 1 jam),
   lalu mengganti file dengan versi bertanda tangan sebelum rilisnya diterbitkan.
7. Verifikasi: klik kanan file → Properties → Digital Signatures, atau `signtool verify /pa /v SalPDF-win-x64-<versi>-Installer.exe`.

Tanpa variabel `SIGNPATH_ORGANIZATION_ID`, langkah tanda tangan dilewati dan installer dibangun tanpa tanda tangan seperti sekarang.

## 4. Templat "Code signing policy" (untuk README)

```markdown
## Code signing policy

Free code signing provided by [SignPath.io](https://about.signpath.io/), certificate by [SignPath Foundation](https://signpath.org/).

- Committers and reviewers: [members](https://github.com/<org>/SalPDF/graphs/contributors) (external changes are reviewed by the owner)
- Approvers: [owner](https://github.com/<owner>)

Privacy policy: SalPDF processes documents locally and has no telemetry. It contacts GitHub only to check for updates (can be
switched off in Settings), and sends a document's text to an AI provider only when the user has set up the AI assistant with their
own key and agreed for that provider. See [Privacy](#privasi).
```

## 5. Yang ditandatangani, dan batasannya

- **Ditandatangani:** `SalPDF-win-<arch>-<versi>-Installer.exe` (wizard) dan `SalPDF-win-<arch>-<versi>-Setup.exe`. Dua file inilah yang dijalankan
  pengguna dari browser, sehingga diperiksa SmartScreen karena membawa Mark-of-the-Web.
- **Belum ditandatangani (tahap 2):** `SalPDF.exe`, DLL, dan `Update.exe` di dalam paket Velopack (`.nupkg`) serta zip portable.
  File itu dibongkar oleh installer tanpa Mark-of-the-Web sehingga tidak memicu SmartScreen. Antivirus heuristik tetap lebih tenang jika
  ikut ditandatangani. Tahap 2: unggah folder publish ke SignPath **sebelum** `vpk pack` (satu permintaan tambahan per rilis), lalu
  pack dari folder bertanda tangan. Jangan menandatangani `.nupkg` setelah pack, karena SHA-256-nya tercatat di `releases.<rid>.json`.
- macOS: butuh Apple Developer ID (berbayar, Q7). Linux: tidak memakai Authenticode. Checksum SHA-256 dicantumkan di rilis.
