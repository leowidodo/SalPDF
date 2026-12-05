# Corpus & baseline changelog

Setiap **penurunan skor yang disengaja** di `baseline.json`, dan setiap perubahan golden output, wajib dicatat di sini.
Perubahan itu hanya boleh masuk lewat PR berlabel `approved-score-decrease` yang disetujui pemilik project.
Regression gate menolak penurunan baseline yang tidak punya entri yang cocok di file ini.

Format entri: satu baris tabel per dokumen × format × metrik yang turun (metrik `*` = semua metrik dokumen × format itu,
misalnya saat dokumen dihapus). Regression gate membaca tabel ini (`BaselineAudit`); kolom **alasan wajib diisi**.

| Tanggal | Dokumen | Format | Metrik | Skor lama → baru | Alasan | PR |
|---|---|---|---|---|---|---|

Contoh (bukan entri):

```text
| 2026-12-20 | invoice/invoice-02 | ir | layout | 0.91 → 0.88 | golden layout.json lama salah: kotak tabel terlalu lebar | #12 |
```

## Catatan golden & corpus

- 2026-12-05 — corpus sintetis awal (`generate-corpus`, 4 dokumen × 5 kategori) dan baseline pertama, dibuat dengan
  perintah `ratchet` dari hasil run pertama (belum ada skor lama, jadi tidak ada penurunan).
- 2026-12-05 — acuan SalPDF 0.28 (`tools/SalPDF.LegacyBaseline`) untuk semua dokumen: `legacy/output.docx|xlsx|pptx`.
  Baseline mendapat entri `legacy` per dokumen × format (tidak di-gate); tidak ada skor yang diubah atau diturunkan.
