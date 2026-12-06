// Copyright (C) 2026 Leo R Widodo
// SPDX-License-Identifier: AGPL-3.0-or-later

using SalPDF.Benchmark.Scoring;
using SalPDF.Conversion;
using SalPDF.Conversion.Text;
using SalPDF.Core;
using SalPDF.Core.Editing;
using SalPDF.Engine;

namespace SalPDF.Benchmark.Converters;

/// <summary>
/// Format <c>json</c>: the product "Extract text" (<see cref="PdfConverter.ExtractTextAsync(IPdfEngine, IReadOnlyList{PageReference}, string, TextExtractFormat, TextExtractOptions, TextExtractSource, IProgress{double}?, CancellationToken)"/>)
/// written as JSON for AI and automation. Paragraphs and table cells in reading order are scored on text, their boxes on
/// layout and the tables on structure. The JSON file stays in the run's output folder for the report. No OCR: the
/// public corpus is born-digital.
/// </summary>
public sealed class TextExtractConverter(IPdfEngine engine) : IBenchConverter
{
    public string Format => "json";

    public BenchDocument Convert(string sourcePdf, string category, string outputDirectory, CancellationToken cancellationToken)
    {
        var pages = PdfComposer.ReadPagesAsync(engine, new PdfSource(sourcePdf), cancellationToken).GetAwaiter().GetResult();
        var output = Path.Combine(outputDirectory, "output.json");
        var options = new TextExtractOptions(OcrMode.Never);
        PdfConverter.ExtractTextAsync(engine, pages, output, TextExtractFormat.Json, options, new TextExtractSource("source.pdf", pages.Count),
            cancellationToken: cancellationToken).GetAwaiter().GetResult();
        var extracted = PdfConverter.ExtractPagesAsync(engine, pages, options, cancellationToken: cancellationToken).GetAwaiter().GetResult();

        var paragraphs = new List<string>();
        var layout = new List<LayoutPage>();
        var tables = new List<BenchTable>();
        foreach (var page in extracted)
        {
            var blocks = new List<LayoutBlock>();
            foreach (var block in page.Blocks)
            {
                switch (block)
                {
                    case ParagraphBlock { Paragraph: var paragraph }:
                        paragraphs.Add(string.Join(' ', paragraph.Lines.Select(l => l.Text)));
                        blocks.Add(Block(BlockType.Paragraph, paragraph.Box));
                        break;
                    case TableBlock { Table: var table }:
                        var grid = table.Grid();
                        paragraphs.AddRange(grid.SelectMany(row => row).Where(cell => cell.Length > 0));
                        tables.Add(new BenchTable(page.Number - 1, [.. grid.Select(row => (IReadOnlyList<BenchCell>)[.. row.Select(cell => new BenchCell(cell))])]));
                        blocks.Add(Block(BlockType.Table, table.Box));
                        break;
                }
            }
            blocks.AddRange(page.Images.Select(image => Block(BlockType.Image, image.Box)));
            layout.Add(new LayoutPage(page.Width, page.Height, blocks));
        }
        return new BenchDocument { Paragraphs = paragraphs, Layout = layout, Tables = tables, Spans = null };
    }

    private static LayoutBlock Block(BlockType type, Box box) => new(type, box.Left, box.Top, box.Width, box.Height);
}
