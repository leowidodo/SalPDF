// Copyright (C) 2026 Leo R Widodo
// SPDX-License-Identifier: AGPL-3.0-or-later

using SalPDF.Benchmark.Readers;
using SalPDF.Benchmark.Scoring;
using SalPDF.Conversion;
using SalPDF.Core;
using SalPDF.Core.Editing;
using SalPDF.Engine;

namespace SalPDF.Benchmark.Converters;

/// <summary>
/// Formats <c>docx</c>, <c>pptx</c> and <c>xlsx</c>: the product conversion (<see cref="PdfConverter"/>) of every page, read
/// back with the same readers that score the 0.28 outputs, so the two scores compare like for like. The output file
/// stays in the run's output folder for the report. Each document is converted with the rules.json profile of its
/// category (<see cref="ConversionRules.For"/>). Format <c>xlsx-table</c> is Excel with <see cref="ExcelLayout.DataTables"/>
/// (every value in a cell of its own), written as <c>output-table.xlsx</c>; format <c>xlsx-single</c> is Excel with
/// <see cref="ExcelLayout.SingleWorksheet"/> (the same table, all pages on one worksheet), written as
/// <c>output-single.xlsx</c>; format <c>docx-flow</c> is Word with
/// <see cref="WordLayout.Flowing"/> (paragraphs in reading order), written as <c>output-flow.docx</c>.
/// </summary>
public sealed class OfficeConverter(IPdfEngine engine, OfficeFormat format, ExcelLayout excelLayout = ExcelLayout.OneWorksheetPerPage,
    WordLayout wordLayout = WordLayout.Exact) : IBenchConverter
{
    public string Format { get; } = format switch
    {
        OfficeFormat.Word when wordLayout == WordLayout.Flowing => "docx-flow",
        OfficeFormat.Word => "docx",
        OfficeFormat.PowerPoint => "pptx",
        OfficeFormat.Excel when excelLayout == ExcelLayout.DataTables => "xlsx-table",
        OfficeFormat.Excel when excelLayout == ExcelLayout.SingleWorksheet => "xlsx-single",
        OfficeFormat.Excel => "xlsx",
        _ => throw new ArgumentOutOfRangeException(nameof(format)),
    };

    /// <summary>The output file in a document's output folder.</summary>
    public string FileName => Format switch
    {
        "xlsx-table" => "output-table.xlsx",
        "xlsx-single" => "output-single.xlsx",
        "docx-flow" => "output-flow.docx",
        _ => $"output.{Format}",
    };

    public BenchDocument Convert(string sourcePdf, string category, string outputDirectory, CancellationToken cancellationToken)
    {
        var pages = PdfComposer.ReadPagesAsync(engine, new PdfSource(sourcePdf), cancellationToken).GetAwaiter().GetResult();
        var output = Path.Combine(outputDirectory, FileName);
        PdfConverter.ConvertAsync(engine, pages, format, output, excelLayout, rules: ConversionRules.For(category), wordLayout: wordLayout,
            cancellationToken: cancellationToken)
            .GetAwaiter().GetResult();
        return OfficeReader.Read(output);
    }

    /// <summary>Word: <see cref="Metrics.Rules"/>, when the source has ruled lines.</summary>
    public IReadOnlyDictionary<string, double> Measure(string sourcePdf, string outputDirectory, CancellationToken cancellationToken)
    {
        var measured = new Dictionary<string, double>(StringComparer.Ordinal);
        if (Format == "docx" && RuleMetric.Score(engine, sourcePdf, Path.Combine(outputDirectory, "output.docx"), cancellationToken) is { } rules)
            measured[Metrics.Rules] = rules;
        return measured;
    }
}
