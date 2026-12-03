# Berkontribusi ke SalPDF

Terima kasih! Sebelum mengirim pull request, baca aturan berikut. Aturan lengkapnya ada di `CLAUDE.md` dan `docs/MIGRATION_PLAN.md`.

## Lisensi & Developer Certificate of Origin (DCO)

SalPDF berlisensi **AGPL-3.0-or-later**. Dengan berkontribusi, Anda menyatakan bahwa kontribusi itu milik Anda (atau Anda berhak
mengirimnya) dan boleh dirilis di bawah lisensi tersebut, sesuai [Developer Certificate of Origin 1.1](https://developercertificate.org/).
Tandai setiap commit dengan `Signed-off-by`:

```powershell
git commit -s -m "pesan commit"
```

Tidak ada CLA.

## Aturan singkat

- Kerjakan di branch, dengan commit kecil dan jelas. PR ke `main` wajib lolos CI dan **regression gate**: tidak ada dokumen yang skornya memburuk.
- Setiap file sumber baru memakai header:
  `// Copyright (C) 2026 Leo R Widodo` dan `// SPDX-License-Identifier: AGPL-3.0-or-later`
  (atau nama Anda sebagai pemegang hak cipta kontribusi Anda).
- Dependency baru: hanya lisensi pada allowlist (`tools/LicenseCheck/allowlist.json`). Versi dikunci di
  `Directory.Packages.props`, dan dicatat di `THIRD-PARTY-NOTICES.md`.
- Dokumen uji di `tests/corpus/` hanya boleh dokumen buatan sendiri, domain publik, atau dataset dengan lisensi terbuka.
  `meta.json` wajib mencantumkan `source` dan `license`. **Jangan pernah** mengirim dokumen berisi data pribadi.
- Avalonia mengirim statistik build anonim saat **build** (bukan di aplikasi). Untuk mematikannya di mesin Anda, set
  environment variable `AVALONIA_TELEMETRY_OPTOUT=1` (CI sudah memakainya).
- Menjalankan aplikasi dari source: bangun dulu library native (`native/build-mupdf.sh` di Linux/macOS atau
  `native/build-mupdf-windows.ps1` di Windows, butuh Visual Studio C++), lalu `dotnet run --project src/SalPDF.Desktop`.
