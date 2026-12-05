// Copyright (C) 2026 Leo R Widodo
// SPDX-License-Identifier: AGPL-3.0-or-later

using System.Globalization;
using System.Net;
using System.Text;
using SalPDF.Benchmark.Gate;

namespace SalPDF.Benchmark.Report;

/// <summary>What the HTML report shows next to the gate result.</summary>
public sealed record HtmlReportOptions(string CorpusName, bool PrivateCorpus, IReadOnlyList<RenderSet> Renders, string? RenderNote);

/// <summary>
/// <c>report.html</c> (plan §10.6): the content of report.md plus the side-by-side renders of every changed document.
/// It is one self-contained file next to its <c>renders/</c> folder (no scripts, no external resources), so the CI
/// artifact opens offline. Renders of the private corpus show document content: that report stays on the machine.
/// </summary>
public static class HtmlReportWriter
{
    private const string Style = """
        body{font:14px/1.45 system-ui,-apple-system,"Segoe UI",sans-serif;margin:24px;color:#212529;background:#fff}
        h1{font-size:22px;margin:0 0 4px}h2{font-size:18px;margin:28px 0 8px}h3{font-size:15px;margin:20px 0 6px}
        table{border-collapse:collapse;margin:6px 0 12px}th,td{border:1px solid #dee2e6;padding:3px 8px;text-align:left;vertical-align:top}
        th{background:#f1f3f5}td.n{text-align:right;font-variant-numeric:tabular-nums}
        .pass{color:#2b8a3e}.fail{color:#c92a2a}.Regressed{color:#c92a2a;font-weight:600}.Improved{color:#2b8a3e;font-weight:600}
        .warn{background:#fff3bf;border:1px solid #fcc419;padding:8px 12px;margin:12px 0}
        .note{color:#495057;font-style:italic}.row{display:flex;gap:10px;overflow-x:auto;padding-bottom:6px}
        figure{margin:0;flex:0 0 auto;width:300px}figure img{width:100%;border:1px solid #ced4da}figcaption{font-size:12px;color:#495057}
        .key span{display:inline-block;width:12px;height:12px;margin:0 4px 0 12px;vertical-align:-1px;border:1px solid #868e96}
        code{background:#f1f3f5;padding:0 3px}
        """;

    public static string Write(GateReport report, ScoreSheet baseline, ScoreSheet results, IReadOnlyList<GateViolation> auditViolations, HtmlReportOptions options)
    {
        ArgumentNullException.ThrowIfNull(report);
        ArgumentNullException.ThrowIfNull(baseline);
        ArgumentNullException.ThrowIfNull(results);
        ArgumentNullException.ThrowIfNull(auditViolations);
        ArgumentNullException.ThrowIfNull(options);
        var violations = report.Violations.Concat(auditViolations).ToList();
        var h = new StringBuilder();
        h.AppendLine("<!DOCTYPE html>");
        h.AppendLine("<html lang=\"en\"><head><meta charset=\"utf-8\"><meta name=\"viewport\" content=\"width=device-width,initial-scale=1\">");
        h.AppendLine(CultureInfo.InvariantCulture, $"<title>SalPDF benchmark — {E(options.CorpusName)}</title><style>{Style}</style></head><body>");
        h.AppendLine(CultureInfo.InvariantCulture, $"<h1>SalPDF benchmark — {E(options.CorpusName)}</h1>");
        if (options.PrivateCorpus)
            h.AppendLine("<p class=\"warn\">Private corpus: the renders below show document content. Keep this report on this machine; " +
                "a PR may only quote report.md (scores and document IDs).</p>");
        h.AppendLine(violations.Count == 0
            ? "<p class=\"pass\"><strong>✅ Regression gate passed</strong></p>"
            : $"<p class=\"fail\"><strong>❌ Regression gate failed ({violations.Count} violation(s))</strong></p>");
        h.AppendLine(CultureInfo.InvariantCulture, $"<p>{E(GateReportWriter.Summary(report))}</p>");

        if (violations.Count > 0)
        {
            h.AppendLine("<h2>Violations</h2>");
            Table(h, ["Rule", "Subject", "Format", "Metric", "Detail"], violations.Select(v => Row(Td(v.Rule), Td(v.Subject), Td(v.Format), Td(v.Metric), Td(v.Detail))));
        }

        var changed = GateReportWriter.Changed(report, baseline, results);
        if (changed.Count > 0)
        {
            h.AppendLine("<h2>Changed documents</h2>");
            Table(h, ["Document", "Format", "Change", "Baseline", "Now", "Δ", "Metrics that moved"], changed.Select(r => Row(
                Td(r.Change.DocumentId, link: Anchor(r.Change.DocumentId, r.Change.Format)), Td(r.Change.Format),
                $"<td class=\"{r.Change.Kind}\">{r.Change.Kind}</td>", Num(GateReportWriter.Score(r.Change.Old)), Num(GateReportWriter.Score(r.Change.New)),
                Num(GateReportWriter.Delta(r.Change.Old, r.Change.New)), Td(string.Join("; ", r.Metrics.Select(GateReportWriter.MetricText))))));
        }

        h.AppendLine("<h2>Category means (composite)</h2>");
        Table(h, ["Category", "Format", "Baseline", "Now"], GateReportWriter.CategoryRows(baseline, results)
            .Select(r => Row(Td(r.Category), Td(r.Format), Num(GateReportWriter.Score(r.Baseline)), Num(GateReportWriter.Score(r.Now)))));

        var legacy = GateReportWriter.Legacy(results);
        if (legacy.Count > 0)
        {
            h.AppendLine("<h2>SalPDF 0.28 reference (legacy, not gated)</h2>");
            h.AppendLine(CultureInfo.InvariantCulture, $"<p>{E(GateReportWriter.LegacyExplanation)}</p>");
            Table(h, ["Category", "Format", "Legacy mean", "Now mean", "Documents below legacy"], legacy.Select(r => Row(Td(r.Category), Td(r.Format),
                Num(GateReportWriter.Score(r.LegacyMean)), Num(GateReportWriter.Score(r.NowMean)), Num(r.BelowLegacy?.ToString(CultureInfo.InvariantCulture) ?? "–"))));
        }

        h.AppendLine("<h2>Side-by-side renders</h2>");
        h.AppendLine("<p class=\"key\">Blocks:<span style=\"background:#1c7ed6\"></span>paragraph<span style=\"background:#2f9e44\"></span>table" +
            "<span style=\"background:#f08c00\"></span>image. Diff:<span style=\"background:#d6336c\"></span>only in the reference" +
            "<span style=\"background:#1c7ed6\"></span>only now<span style=\"background:#ced4da\"></span>both.</p>");
        if (options.RenderNote is not null) h.AppendLine(CultureInfo.InvariantCulture, $"<p class=\"note\">{E(options.RenderNote)}</p>");
        if (options.Renders.Count == 0 && options.RenderNote is null) h.AppendLine("<p class=\"note\">No document changed, so nothing is drawn.</p>");
        foreach (var set in options.Renders)
        {
            h.AppendLine(CultureInfo.InvariantCulture,
                $"<h3 id=\"{Anchor(set.DocumentId, set.Format)}\">{E(set.DocumentId)} · {E(set.Format)} · <span class=\"{E(set.Kind)}\">{E(set.Kind)}</span></h3>");
            if (set.Note is not null) h.AppendLine(CultureInfo.InvariantCulture, $"<p class=\"note\">{E(set.Note)}</p>");
            foreach (var page in set.Pages)
            {
                h.AppendLine("<div class=\"row\">");
                foreach (var panel in page.Panels)
                    h.AppendLine(CultureInfo.InvariantCulture,
                        $"<figure><a href=\"{E(panel.Path)}\"><img loading=\"lazy\" src=\"{E(panel.Path)}\" alt=\"{E($"{panel.Caption}, page {page.Page}")}\"></a>" +
                        $"<figcaption>{E(panel.Caption)} · page {page.Page}</figcaption></figure>");
                h.AppendLine("</div>");
            }
        }

        h.AppendLine("<h2>Toolchain</h2>");
        Table(h, ["Key", "Value"], results.Toolchain.Select(t => Row(Td(t.Key), $"<td><code>{E(t.Value)}</code></td>")));
        h.AppendLine("</body></html>");
        return h.ToString().ReplaceLineEndings("\n");
    }

    private static void Table(StringBuilder h, IEnumerable<string> headers, IEnumerable<string> rows)
    {
        h.Append("<table><tr>");
        foreach (var header in headers) h.Append(CultureInfo.InvariantCulture, $"<th>{E(header)}</th>");
        h.AppendLine("</tr>");
        foreach (var row in rows) h.AppendLine(row);
        h.AppendLine("</table>");
    }

    private static string Row(params string[] cells) => "<tr>" + string.Concat(cells) + "</tr>";

    private static string Td(string text, string? link = null) =>
        link is null ? $"<td>{E(text)}</td>" : $"<td><a href=\"#{link}\">{E(text)}</a></td>";

    private static string Num(string text) => $"<td class=\"n\">{E(text)}</td>";

    /// <summary>A fragment id from characters that need no escaping.</summary>
    internal static string Anchor(string documentId, string format) =>
        "r-" + new string([.. $"{documentId}-{format}".Select(c => char.IsAsciiLetterOrDigit(c) ? char.ToLowerInvariant(c) : '-')]);

    private static string E(string text) => WebUtility.HtmlEncode(text);
}
