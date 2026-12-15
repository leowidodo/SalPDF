// Copyright (C) 2026 Leo R Widodo
// SPDX-License-Identifier: AGPL-3.0-or-later

using System.Security.Cryptography;
using SalPDF.Benchmark.Corpus;
using SalPDF.Benchmark.Scoring;
using SalPDF.Core.Editing;
using SalPDF.Core.Restructuring;
using SalPDF.Engine;

namespace SalPDF.Benchmark.Converters;

/// <summary>
/// Format <c>scan-pdf</c>: a scanned PDF rebuilt as a native one (<see cref="ScanRestructurer"/>, default options). The
/// new PDF is read like any other document: text, tables and boxes as "Extract text" finds them
/// (<see cref="TextExtractConverter"/>), fonts as the engine reports them. Needs the OCR files: SALPDF_TESSDATA
/// (packaging/fetch-tessdata.sh), recorded in the toolchain.
/// </summary>
public sealed class ScanPdfConverter(IPdfEngine engine) : IBenchConverter
{
    public const string OutputName = "output.pdf";

    public string Format => "scan-pdf";

    public bool Accepts(string source) => source.EndsWith(CorpusDocument.ScanName, StringComparison.OrdinalIgnoreCase);

    public static string? TessdataDirectory => Environment.GetEnvironmentVariable("SALPDF_TESSDATA") is { Length: > 0 } folder ? folder : null;

    /// <summary>The language files the scans are read with, by hash: another file is another toolchain.</summary>
    public static string TessdataToolchain => TessdataDirectory is not { } folder ? "none"
        : string.Join(" ", Directory.EnumerateFiles(folder, "*.traineddata").Order(StringComparer.Ordinal)
            .Select(f => $"{Path.GetFileNameWithoutExtension(f)}@{System.Convert.ToHexStringLower(SHA256.HashData(File.ReadAllBytes(f)))[..12]}"));

    public BenchDocument Convert(string sourcePdf, string category, string outputDirectory, CancellationToken cancellationToken)
    {
        var ocr = new OcrOptions(TessdataDirectory ?? throw new InvalidOperationException("SALPDF_TESSDATA is not set (packaging/fetch-tessdata.sh)."));
        var output = Path.Combine(outputDirectory, OutputName);
        var pages = PdfComposer.ReadPagesAsync(engine, new PdfSource(sourcePdf), cancellationToken).GetAwaiter().GetResult();
        ScanRestructurer.RestructureAsync(engine, pages, [.. Enumerable.Range(0, pages.Count)], new ScanRestructureOptions(ocr), output,
            cancellationToken: cancellationToken).GetAwaiter().GetResult();
        var structure = new TextExtractConverter(engine).Convert(output, category, outputDirectory, cancellationToken);
        return structure with { Spans = new ExtractionConverter(engine).Convert(output, category, outputDirectory, cancellationToken).Spans };
    }
}
