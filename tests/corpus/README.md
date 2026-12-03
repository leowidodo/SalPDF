# Corpus publik

Isi folder ini ikut di-commit ke repo **publik** dan dijalankan oleh regression gate di GitHub Actions.

**Yang boleh masuk:**
- dokumen buatan sendiri (sintetis),
- dokumen domain publik,
- dokumen dari dataset publik yang lisensinya mengizinkan redistribusi.

**Dilarang:** dokumen berisi data pribadi, dokumen bisnis nyata, dan dokumen pengguna yang tidak mengizinkan publikasi.
Dokumen seperti itu masuk ke `tests/corpus-private/` (di-gitignore, hanya dijalankan lokal).

Struktur per dokumen: `<kategori>/<doc-id>/{source.pdf, meta.json, golden/, legacy/}`.

`meta.json` wajib berisi minimal:

```json
{
  "id": "invoice/inv-0001",
  "category": "invoice",
  "language": "id",
  "source": "Dibuat sendiri oleh <nama> dengan <alat>  |  URL asal",
  "license": "CC0-1.0",
  "containsPersonalData": false,
  "notes": ""
}
```

Aturan regression gate ada di `CLAUDE.md` §4 dan `docs/MIGRATION_PLAN.md` §10.
Penurunan skor yang disengaja dicatat di `CHANGELOG.md`.
