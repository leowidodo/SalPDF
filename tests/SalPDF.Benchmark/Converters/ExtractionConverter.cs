// Copyright (C) 2026 Leo R Widodo
// SPDX-License-Identifier: AGPL-3.0-or-later

using SalPDF.Benchmark.Scoring;
using SalPDF.Engine;

namespace SalPDF.Benchmark.Converters;

/// <summary>A conversion measured by the benchmark: one output format of SalPDF.</summary>
public interface IBenchConverter
{
    /// <summary>Format key used in weights.json and baseline.json (for example <c>ir</c>, <c>docx</c>).</summary>
    string Format { get; }

    /// <summary>Converts <paramref name="sourcePdf"/> with the rules of its <paramref name="category"/>, keeps any output
    /// files in <paramref name="outputDirectory"/>, and returns the output reduced to the neutral form.</summary>
    BenchDocument Convert(string sourcePdf, string category, string outputDirectory, CancellationToken cancellationToken);

    /// <summary>Metrics measured on the output files against the source itself (outside the composite), after
    /// <see cref="Convert"/>; none by default.</summary>
    IReadOnlyDictionary<string, double> Measure(string sourcePdf, string outputDirectory, CancellationToken cancellationToken) =>
        new Dictionary<string, double>();

    /// <summary>Whether this conversion starts from <paramref name="source"/>: a PDF by default (an e-book converter takes
    /// EPUB, a scan or a book instead). A converter is not run, and not scored, on a source it does not take.</summary>
    bool Accepts(string source) => string.Equals(Path.GetExtension(source), ".pdf", StringComparison.OrdinalIgnoreCase)
                                   && !source.EndsWith(Corpus.CorpusDocument.ScanName, StringComparison.OrdinalIgnoreCase)
                                   && !source.EndsWith(Corpus.CorpusDocument.BookName, StringComparison.OrdinalIgnoreCase);
}

/// <summary>
/// Format <c>ir</c>: the extraction stage that every conversion starts from (docs/MIGRATION_PLAN.md §9.1 step 1). Text
/// blocks of the engine become paragraphs (lines joined by a space) and layout blocks, images become image blocks, and
/// runs of characters with the same style become spans. Tables are not detected at this stage, so <c>ir</c> is not
/// weighted on tables. Gating it protects the base of all later formats from engine or extraction regressions.
/// </summary>
public sealed class ExtractionConverter(IPdfEngine engine) : IBenchConverter
{
    public string Format => "ir";

    public BenchDocument Convert(string sourcePdf, string category, string outputDirectory, CancellationToken cancellationToken)
    {
        using var document = engine.Open(sourcePdf);
        var paragraphs = new List<string>();
        var pages = new List<LayoutPage>();
        var spans = new List<TextSpan>();
        for (var p = 0; p < document.PageCount; p++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var size = document.GetPageSize(p);
            var blocks = new List<LayoutBlock>();
            foreach (var block in document.ExtractText(p).Blocks)
            {
                var text = string.Join(' ', block.Lines.Select(l => l.Text.Trim())).Trim();
                if (text.Length == 0) continue;
                paragraphs.Add(text);
                blocks.Add(new LayoutBlock(BlockType.Paragraph, block.Bounds.X, block.Bounds.Y, block.Bounds.Width, block.Bounds.Height));
                foreach (var line in block.Lines) AddSpans(line, spans);
            }
            blocks.AddRange(document.ExtractImages(p).Select(i => new LayoutBlock(BlockType.Image, i.Bounds.X, i.Bounds.Y, i.Bounds.Width, i.Bounds.Height)));
            pages.Add(new LayoutPage(size.Width, size.Height, blocks));
        }
        return new BenchDocument { Paragraphs = paragraphs, Layout = pages, Tables = [], Spans = spans };
    }

    private static void AddSpans(TextLine line, List<TextSpan> spans)
    {
        TextSpan? current = null;
        foreach (var ch in line.Chars)
        {
            var style = new TextSpan("", ch.FontName, Math.Round(ch.FontSize, 2), ch.Style.HasFlag(TextStyle.Bold),
                ch.Style.HasFlag(TextStyle.Italic), $"#{ch.Color.R:x2}{ch.Color.G:x2}{ch.Color.B:x2}");
            if (current is not null && current with { Text = "" } == style)
            {
                current = current with { Text = current.Text + ch.Text };
                continue;
            }
            if (current is not null) spans.Add(current);
            current = style with { Text = ch.Text };
        }
        if (current is not null) spans.Add(current);
    }
}
