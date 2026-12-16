// Copyright (C) 2026 Leo R Widodo
// SPDX-License-Identifier: AGPL-3.0-or-later

using System.Globalization;
using System.Net;
using System.Text;

namespace SalPDF.Benchmark.WordReview;

/// <summary>One conversion of a document in a round.</summary>
internal sealed record ReviewEntry(string Document, string Layout)
{
    public string Docx { get; init; } = "";
    public string? Error { get; set; }

    /// <summary>Why Word did not draw the document; its text was still compared.</summary>
    public string? PrintError { get; set; }

    public double Seconds { get; set; }
    public WordReviewResult? Result { get; set; }
    public DocxFacts? Facts { get; set; }

    /// <summary>The Word file the PDF was made from, when it lies next to the PDF.</summary>
    public DocxFacts? Original { get; set; }

    /// <summary>Score in the round before.</summary>
    public double? Before { get; init; }

    /// <summary>Pages with renders in the report.</summary>
    public int Drawn { get; set; }

    public string Id => $"{Document}-{Layout}";
}

/// <summary>The report of a round for the owner (Indonesian): an overview and one page per conversion.</summary>
internal static class WordReviewReport
{
    private const string Style = """
        body{font:14px/1.5 system-ui,"Segoe UI",sans-serif;margin:24px;color:#212529;background:#fff}
        h1{font-size:22px;margin:0 0 4px}h2{font-size:18px;margin:28px 0 8px}h3{font-size:15px;margin:20px 0 2px}
        table{border-collapse:collapse;margin:6px 0 12px}th,td{border:1px solid #dee2e6;padding:3px 8px;text-align:left;vertical-align:top}
        th{background:#f1f3f5}td.n{text-align:right;font-variant-numeric:tabular-nums;white-space:nowrap}
        .good{color:#2b8a3e}.bad{color:#c92a2a;font-weight:600}.note{color:#495057;margin:2px 0 6px}
        .warn{background:#fff3bf;border:1px solid #fcc419;padding:8px 12px;margin:12px 0}
        .row{display:flex;gap:10px;margin-bottom:8px}figure{margin:0;flex:1 1 0;min-width:0}
        figure img{width:100%;border:1px solid #ced4da}figcaption{font-size:12px;color:#495057}
        """;

    public static readonly IReadOnlyDictionary<string, string> LayoutNames = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        ["flow"] = "Paragraf mengalir",
        ["exact"] = "Persis seperti PDF",
    };

    /// <summary>What still keeps a conversion from being accurate, most important first.</summary>
    public static IReadOnlyList<string> Findings(ReviewEntry entry)
    {
        var findings = new List<string>();
        if (entry.Error is not null) findings.Add($"Konversi gagal: {entry.Error}");
        if (entry.PrintError is not null) findings.Add($"Word tidak bisa menampilkan hasilnya: {entry.PrintError}");
        if (entry.Result is not { } result) return findings;
        var silent = result.Pages.Where(page => page.Words == 0).ToList();
        if (silent.Count > 0) findings.Add($"Tidak ada teks yang terbaca di PDF, jadi kata dan urutannya tidak diperiksa (hal. {Pages(silent)})");
        var missing = result.Pages.Sum(page => page.Missing.Count);
        if (missing > 0) findings.Add($"{missing} kata tidak ada di Word (hal. {Pages(result.Pages.Where(page => page.Missing.Count > 0))})");
        if (result.Extra.Count > 0) findings.Add($"{result.Extra.Count} kata berlebih di Word: {Some(result.Extra, 8)}");
        if (result.WordPages is { } pages && pages != result.PdfPages) findings.Add($"Jumlah halaman berbeda: PDF {result.PdfPages}, Word {pages}");
        if (result.Order < 0.98) findings.Add($"Urutan baca berbeda dari PDF ({Percent(result.Order)} tetap urut)");
        if (result.Together < 0.97) findings.Add($"Baris atau kalimat terpecah ({Percent(result.Together)} kata masih berdampingan)");
        if (result.Look < 0.9) findings.Add($"Tampilan belum sama ({Percent(result.Look)}; hal. {Pages(result.Pages.Where(page => page.Look < 0.9))})");
        if (result.Placed < 0.95) findings.Add($"Teks bergeser ({Percent(result.Placed)} di tempatnya; hal. {Pages(result.Pages.Where(page => page.Placed < 0.95))})");
        if (result.Styled < 0.95) findings.Add($"Ukuran atau ketebalan huruf berbeda ({Percent(result.Styled)} sama)");
        if (result.Lines < 0.95) findings.Add($"Garis hilang atau bergeser ({Percent(result.Lines)} terlihat; hal. {Pages(result.Pages.Where(page => page.Lines < 0.95))})");
        if (result.Pictures < 1) findings.Add($"Gambar hilang atau bergeser (hal. {Pages(result.Pages.Where(page => page.Pictures < 1))})");
        if (entry.Facts is { } facts)
        {
            if (facts.BoxedLetters > 0.05 * facts.Letters)
                findings.Add($"{Percent(facts.BoxedLetters / (double)facts.Letters)} teks ada di kotak teks, jadi tidak mengalir saat diedit");
            if (facts.BrokenParagraphs > 0) findings.Add($"{facts.BrokenParagraphs} paragraf terputus di tengah kalimat");
            if (facts.TabbedRows > 0) findings.Add($"{facts.TabbedRows} baris disusun dengan tab, bukan tabel");
        }
        return findings;
    }

    public static void Write(string folder, int round, IReadOnlyList<ReviewEntry> entries, string toolchain)
    {
        var h = Head($"Review PDF → Word, ronde {round}");
        h.AppendLine("<p class=\"warn\">Laporan ini memuat isi dokumen. Simpan hanya di komputer ini.</p>");
        h.AppendLine("<p class=\"note\">Setiap PDF dikonversi oleh engine, dibuka dengan Microsoft Word tanpa jendela, lalu dibandingkan dengan PDF-nya. " +
            "100% berarti sama. Klik nama dokumen untuk melihat halaman berdampingan. Tulis catatan Anda di <code>catatan.md</code>.</p>");
        h.AppendLine("<table><tr><th>Dokumen</th><th>Cara</th><th>Nilai</th><th>Ronde lalu</th><th>Kata</th><th>Urutan</th><th>Kalimat utuh</th><th>Posisi</th>" +
            "<th>Huruf</th><th>Tampilan</th><th>Garis</th><th>Gambar</th><th>Halaman</th><th>Yang masih kurang</th></tr>");
        foreach (var entry in entries)
        {
            var r = entry.Result;
            h.Append(CultureInfo.InvariantCulture, $"<tr><td><a href=\"{Uri.EscapeDataString(entry.Id)}.html\">{E(entry.Document)}</a></td><td>{E(LayoutNames[entry.Layout])}</td>");
            h.Append(Number(r?.Score, 0.97)).Append(Number(entry.Before, 0)).Append(Number(r?.Words, 1)).Append(Number(r?.Order, 0.98)).Append(Number(r?.Together, 0.97))
                .Append(Number(r?.Placed, 0.95)).Append(Number(r?.Styled, 0.95)).Append(Number(r?.Look, 0.9)).Append(Number(r?.Lines, 0.95)).Append(Number(r?.Pictures, 1));
            h.Append(CultureInfo.InvariantCulture, $"<td class=\"n\">{r?.PdfPages} → {(r?.WordPages is { } pages ? N(pages) : "–")}</td>");
            h.AppendLine(CultureInfo.InvariantCulture, $"<td>{string.Join("<br>", Findings(entry).Select(E))}</td></tr>");
        }
        h.AppendLine("</table>");
        h.AppendLine(CultureInfo.InvariantCulture, $"<p class=\"note\">Engine: {E(toolchain)}</p></body></html>");
        File.WriteAllText(Path.Combine(folder, "report.html"), h.ToString());
        foreach (var entry in entries) WriteEntry(folder, entry);
    }

    private static void WriteEntry(string folder, ReviewEntry entry)
    {
        var h = Head($"{entry.Document} · {LayoutNames[entry.Layout]}");
        h.AppendLine(CultureInfo.InvariantCulture,
            $"<p><a href=\"report.html\">← Semua dokumen</a> · <a href=\"{Uri.EscapeDataString(entry.Docx)}\">Buka hasil Word</a> · konversi {entry.Seconds:0.0} detik</p>");
        var findings = Findings(entry);
        h.AppendLine(findings.Count == 0 ? "<p class=\"good\">Tidak ada kekurangan yang terukur.</p>" : $"<ul>{string.Concat(findings.Select(f => $"<li>{E(f)}</li>"))}</ul>");
        if (entry.Facts is { } facts)
        {
            h.AppendLine(CultureInfo.InvariantCulture, $"<h2>Susunan dokumen Word</h2><table><tr><th></th><th>Hasil</th>{(entry.Original is null ? "" : "<th>File Word asli</th>")}</tr>");
            foreach (var (name, value) in Rows)
                h.AppendLine(CultureInfo.InvariantCulture,
                    $"<tr><td>{name}</td><td class=\"n\">{value(facts)}</td>{(entry.Original is { } original ? $"<td class=\"n\">{value(original)}</td>" : "")}</tr>");
            h.AppendLine("</table>");
        }
        h.AppendLine("<h2>Halaman berdampingan</h2><p class=\"note\">Selisih: abu-abu = sama, merah = hanya di PDF, biru = hanya di Word.</p>");
        foreach (var page in entry.Result?.Pages ?? [])
        {
            h.AppendLine(CultureInfo.InvariantCulture, $"<h3>Halaman {page.Page}</h3><p class=\"note\">Posisi {Percent(page.Placed)} · huruf {Percent(page.Styled)} · " +
                $"tampilan {Percent(page.Look)} · garis {Percent(page.Lines)} · gambar {Percent(page.Pictures)}" +
                $"{(page.Missing.Count == 0 ? "" : $"<br><span class=\"bad\">Tidak ada di Word:</span> {E(Some(page.Missing, 60))}")}</p>");
            if (page.Page > entry.Drawn) continue;
            h.AppendLine("<div class=\"row\">");
            foreach (var (kind, caption) in new[] { ("pdf", "PDF"), ("word", "Word"), ("selisih", "Selisih") })
            {
                if (!File.Exists(Path.Combine(folder, Render(entry, kind, page.Page)))) continue;
                var link = string.Join('/', Render(entry, kind, page.Page).Split(Path.DirectorySeparatorChar).Select(Uri.EscapeDataString));
                h.AppendLine(CultureInfo.InvariantCulture,
                    $"<figure><a href=\"{link}\"><img loading=\"lazy\" alt=\"{caption}, halaman {page.Page}\" src=\"{link}\"></a><figcaption>{caption}</figcaption></figure>");
            }
            h.AppendLine("</div>");
        }
        h.AppendLine("</body></html>");
        File.WriteAllText(Path.Combine(folder, entry.Id + ".html"), h.ToString());
    }

    private static readonly (string Name, Func<DocxFacts, string> Value)[] Rows =
    [
        ("Teks di kotak teks", f => Percent(f.Letters == 0 ? null : f.BoxedLetters / (double)f.Letters)),
        ("Kotak teks", f => N(f.TextBoxes)),
        ("Paragraf", f => N(f.Paragraphs.Count)),
        ("Paragraf terputus", f => N(f.BrokenParagraphs)),
        ("Judul", f => N(f.Headings)),
        ("Tabel Word", f => N(f.Tables)),
        ("Baris dengan tab", f => N(f.TabbedRows)),
        ("Butir daftar Word", f => N(f.ListItems)),
        ("Catatan kaki Word", f => N(f.Notes)),
        ("Link", f => N(f.Links)),
        ("Header/footer Word", f => N(f.RunningParts)),
        ("Gambar", f => N(f.Pictures)),
    ];

    /// <summary>The overview as text, for whoever works on the engine.</summary>
    public static string Summary(int round, IReadOnlyList<ReviewEntry> entries)
    {
        var s = new StringBuilder();
        s.AppendLine(CultureInfo.InvariantCulture, $"# Ronde {round}").AppendLine();
        foreach (var entry in entries)
        {
            var change = entry.Before is { } before && entry.Result is { } now
                ? string.Create(CultureInfo.InvariantCulture, $" (ronde lalu {Percent(before)}, {(now.Score - before) * 100:+0.0;-0.0;0.0})") : "";
            s.AppendLine(CultureInfo.InvariantCulture, $"## {entry.Document} · {LayoutNames[entry.Layout]}: {Percent(entry.Result?.Score)}{change}").AppendLine();
            foreach (var finding in Findings(entry)) s.AppendLine(CultureInfo.InvariantCulture, $"- {finding}");
            s.AppendLine();
        }
        return s.ToString();
    }

    /// <summary>The picture of a page, in the folder of the round.</summary>
    public static string Render(ReviewEntry entry, string kind, int page) =>
        Path.Combine("halaman", entry.Id, string.Create(CultureInfo.InvariantCulture, $"{page:000}-{kind}.png"));

    private static StringBuilder Head(string title) => new StringBuilder()
        .AppendLine("<!DOCTYPE html>").AppendLine("<html lang=\"id\"><head><meta charset=\"utf-8\"><meta name=\"viewport\" content=\"width=device-width,initial-scale=1\">")
        .AppendLine(CultureInfo.InvariantCulture, $"<title>{E(title)}</title><style>{Style}</style></head><body><h1>{E(title)}</h1>");

    private static string Number(double? value, double good) =>
        value is null ? "<td class=\"n\">–</td>" : $"<td class=\"n {(good == 0 ? "" : value >= good ? "good" : "bad")}\">{Percent(value)}</td>";

    /// <summary>Rounded down, so that 100% means all of it.</summary>
    internal static string Percent(double? value) =>
        value is { } v ? (Math.Floor(v * 1000 + 1e-6) / 10).ToString("0.0", CultureInfo.InvariantCulture) + "%" : "–";

    private static string N(int value) => value.ToString(CultureInfo.InvariantCulture);

    private static string Pages(IEnumerable<PageReview> pages) => Some([.. pages.Select(page => N(page.Page))], 12);

    private static string Some(IReadOnlyList<string> items, int limit) =>
        string.Join(", ", items.Take(limit)) + (items.Count > limit ? $", … ({items.Count})" : "");

    private static string E(string text) => WebUtility.HtmlEncode(text);
}
