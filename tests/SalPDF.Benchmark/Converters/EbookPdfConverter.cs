// Copyright (C) 2026 Leo R Widodo
// SPDX-License-Identifier: AGPL-3.0-or-later

using SalPDF.Benchmark.Scoring;
using SalPDF.Core.Reading;
using SalPDF.Engine;

namespace SalPDF.Benchmark.Converters;

/// <summary>
/// Format <c>pdf</c>: an e-book (EPUB) made into a PDF by SalPDF (<see cref="EbookToPdf"/>, default options). The
/// text of the PDF is scored against the golden (the book's paragraphs in reading order); a paragraph that a page break
/// cut in two is joined again first. Measured against the book itself, outside the composite:
/// <see cref="Metrics.Bookmarks"/> (its contents) and <see cref="Metrics.Links"/> (its links), each 1 when all are kept.
/// </summary>
public sealed class EbookPdfConverter(IPdfEngine engine) : IBenchConverter
{
    public const string OutputName = "output.pdf";

    /// <summary>The options of the benchmark: SalPDF's defaults.</summary>
    public static EbookPdfOptions Options { get; } = new();

    /// <summary>The layout the book is read with when measured, the same as the PDF's.</summary>
    public static ReflowLayout Layout { get; } = EbookToPdf.Layout(Options);

    public static bool Takes(string source) => string.Equals(Path.GetExtension(source), ".epub", StringComparison.OrdinalIgnoreCase);

    public string Format => "pdf";

    public bool Accepts(string source) => Takes(source);

    public BenchDocument Convert(string sourcePdf, string category, string outputDirectory, CancellationToken cancellationToken)
    {
        var output = Path.Combine(outputDirectory, OutputName);
        EbookToPdf.ConvertAsync(engine, sourcePdf, output, Options, cancellationToken: cancellationToken).GetAwaiter().GetResult();
        using var pdf = engine.Open(output, null);
        var paragraphs = new List<string>();
        var cut = false; // the last paragraph ran on past the end of its page
        for (var p = 0; p < pdf.PageCount; p++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var blocks = pdf.ExtractText(p).Blocks
                .Select(b => string.Join(' ', b.Lines.Select(l => l.Text.Trim())).Trim())
                .Where(t => t.Length > 0)
                .ToList();
            for (var i = 0; i < blocks.Count; i++)
            {
                if (i == 0 && cut && paragraphs.Count > 0) paragraphs[^1] += " " + blocks[i];
                else paragraphs.Add(blocks[i]);
            }
            cut = paragraphs.Count > 0 && !EndsSentence(paragraphs[^1]);
        }
        return new BenchDocument { Paragraphs = paragraphs };
    }

    /// <summary>A paragraph ends with . ! ? : or a closing quote or bracket after one; a heading or a cut paragraph does not.</summary>
    private static bool EndsSentence(string text)
    {
        var end = text.TrimEnd('"', '”', '’', ')', ']');
        return end.Length > 0 && end[^1] is '.' or '!' or '?' or ':';
    }

    public IReadOnlyDictionary<string, double> Measure(string sourcePdf, string outputDirectory, CancellationToken cancellationToken)
    {
        using var book = engine.Open(sourcePdf, null, Layout);
        using var pdf = engine.Open(Path.Combine(outputDirectory, OutputName), null);
        return new Dictionary<string, double>(StringComparer.Ordinal)
        {
            [Metrics.Bookmarks] = Share(book.GetOutline(), pdf.GetOutline(),
                (a, b) => a.Title == b.Title && a.Level == b.Level && a.PageIndex == b.PageIndex),
            [Metrics.Links] = LinkShare(book, pdf, cancellationToken),
        };
    }

    private static double LinkShare(IPdfDocument book, IPdfDocument pdf, CancellationToken cancellationToken)
    {
        int expected = 0, kept = 0;
        for (var p = 0; p < book.PageCount; p++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var want = book.GetLinks(p);
            if (want.Count == 0) continue;
            var have = p < pdf.PageCount ? pdf.GetLinks(p) : [];
            expected += want.Count;
            kept += want.Count(w => have.Any(h => Near(w.Bounds, h.Bounds)
                && (w.IsExternal ? h.IsExternal && h.Uri == w.Uri : h.PageIndex == w.PageIndex)));
        }
        return expected == 0 ? 1 : Math.Round((double)kept / expected, 6);
    }

    private static bool Near(PdfRect a, PdfRect b) =>
        Math.Abs(a.X - b.X) < 1 && Math.Abs(a.Y - b.Y) < 1 && Math.Abs(a.Width - b.Width) < 1 && Math.Abs(a.Height - b.Height) < 1;

    /// <summary>The share of <paramref name="expected"/> that has a match in <paramref name="actual"/>, each used once.</summary>
    private static double Share<T>(IReadOnlyList<T> expected, IReadOnlyList<T> actual, Func<T, T, bool> same)
    {
        if (expected.Count == 0) return 1;
        var left = actual.ToList();
        var found = 0;
        foreach (var item in expected)
        {
            var match = left.FindIndex(a => same(item, a));
            if (match < 0) continue;
            left.RemoveAt(match);
            found++;
        }
        return Math.Round((double)found / expected.Count, 6);
    }
}
