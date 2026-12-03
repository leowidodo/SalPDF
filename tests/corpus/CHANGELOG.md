# Corpus & baseline changelog

Setiap **penurunan skor yang disengaja** di `baseline.json`, dan setiap perubahan golden output, wajib dicatat di sini.
Perubahan itu hanya boleh masuk lewat PR berlabel `approved-score-decrease` yang disetujui pemilik project.
Regression gate menolak penurunan baseline yang tidak punya entri yang cocok di file ini.

Format entri:

```text
## YYYY-MM-DD — PR #<nomor>
- doc: <kategori>/<doc-id> · format: docx|xlsx|pptx|png · metrik: text|layout|table|font|composite
- skor: <lama> → <baru>
- alasan: <mengapa golden/baseline lama salah atau mengapa penurunan diterima>
- disetujui oleh: <nama>
```

_Belum ada entri._
