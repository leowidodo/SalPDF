// Copyright (C) 2026 Leo R Widodo
// SPDX-License-Identifier: AGPL-3.0-or-later

using System.Text.Json;
using SalPDF.Benchmark.Corpus;
using SalPDF.Benchmark.Readers;
using SalPDF.Benchmark.Scoring;
using SalPDF.Conversion;
using SalPDF.Conversion.Epub;
using SalPDF.Core.Editing;
using SalPDF.Engine;

namespace SalPDF.Benchmark.Converters;

/// <summary>
/// Format <c>epub</c>: a PDF made into an e-book (<see cref="PdfConverter.ConvertToEpubAsync"/>, default options). Its
/// paragraphs in reading order and its tables are scored; opening it with <see cref="EpubReader"/> fails for a file that
/// is no proper EPUB. Documents of the category <c>book</c> say what else the book holds, measured outside the composite:
/// <see cref="Metrics.Bookmarks"/> (the table of contents), <see cref="Metrics.Links"/>, <see cref="Metrics.Notes"/> and
/// <see cref="Metrics.Objects"/> (pictures). For the other documents the page headers, footers and numbers in their
/// golden text cost a little, because a book leaves them out.
/// </summary>
public sealed class EpubConverter(IPdfEngine engine) : IBenchConverter
{
    public const string OutputName = "output.epub";

    public string Format => "epub";

    public bool Accepts(string source) => string.Equals(Path.GetExtension(source), ".pdf", StringComparison.OrdinalIgnoreCase) &&
                                          !source.EndsWith(CorpusDocument.ScanName, StringComparison.OrdinalIgnoreCase);

    public BenchDocument Convert(string sourcePdf, string category, string outputDirectory, CancellationToken cancellationToken)
    {
        var output = Path.Combine(outputDirectory, OutputName);
        var pages = PdfComposer.ReadPagesAsync(engine, new PdfSource(sourcePdf), cancellationToken).GetAwaiter().GetResult();
        PdfConverter.ConvertToEpubAsync(engine, pages, output, new EpubOptions { Title = "Benchmark" }, cancellationToken: cancellationToken).GetAwaiter().GetResult();
        var book = EpubReader.Open(output);
        return new BenchDocument { Paragraphs = book.Paragraphs, Tables = book.Tables };
    }

    public IReadOnlyDictionary<string, double> Measure(string sourcePdf, string outputDirectory, CancellationToken cancellationToken)
    {
        var path = Path.Combine(Path.GetDirectoryName(sourcePdf)!, "golden", CorpusDocument.BookGoldenName);
        if (!File.Exists(path)) return new Dictionary<string, double>();
        var golden = JsonSerializer.Deserialize<BookGolden>(File.ReadAllText(path), CorpusStore.Json)!;
        var book = EpubReader.Open(Path.Combine(outputDirectory, OutputName));
        var entries = book.Contents.Zip(book.ContentsTargets).ToList();
        return new Dictionary<string, double>(StringComparer.Ordinal)
        {
            // An entry counts when it has its level and leads to its heading.
            [Metrics.Bookmarks] = Share(golden.Contents, [.. entries.Where(entry => entry.First.Title == entry.Second).Select(entry => entry.First)]),
            [Metrics.Links] = Share(golden.Links, book.Links),
            [Metrics.Notes] = Ratio(golden.Notes, book.Notes),
            [Metrics.Objects] = Ratio(golden.Pictures, book.Pictures),
        };
    }

    /// <summary>What both lists hold as a part of the longer one: something invented costs as much as something lost.</summary>
    private static double Share<T>(IReadOnlyList<T> expected, IReadOnlyList<T> actual)
    {
        if (expected.Count == 0 && actual.Count == 0) return 1;
        var left = actual.ToList();
        return Math.Round((double)expected.Count(left.Remove) / Math.Max(expected.Count, actual.Count), 6);
    }

    private static double Ratio(int expected, int actual) =>
        expected == actual ? 1 : Math.Round((double)Math.Min(expected, actual) / Math.Max(expected, actual), 6);
}
