// Copyright (C) 2026 Leo R Widodo
// SPDX-License-Identifier: AGPL-3.0-or-later

using System.Globalization;
using SalPDF.Conversion.Exact;
using SalPDF.Conversion.Exact.Excel;
using SalPDF.Core.Editing;
using SalPDF.Engine;
using ExactPage = SalPDF.Conversion.Exact.Support.PageReference;
using ExactFiles = SalPDF.Conversion.Exact.Support.PdfFileService;
using ExactRenderer = SalPDF.Conversion.Exact.Support.PdfRenderService;

namespace SalPDF.Conversion;

public enum OfficeFormat
{
    Word,
    PowerPoint,
    Excel,
}

/// <summary>How PDF pages are laid out in an Excel workbook (0.28 Convert to Excel options).</summary>
public enum ExcelLayout
{
    OneWorksheetPerPage,

    /// <summary>All pages on one worksheet as a table, one page below the other: each page laid out as in
    /// <see cref="DataTables"/>, the pages sharing the columns that line up.</summary>
    SingleWorksheet,

    /// <summary>One worksheet per page as a table: each value of the page in a cell of its own, numbers as numbers, on
    /// rows and columns fitted to the page (lines of text, ruled lines and where the values start).</summary>
    DataTables,
}

/// <summary>How PDF pages are laid out in a Word document.</summary>
public enum WordLayout
{
    /// <summary>Every line in a text box at its place on the page, over a picture of the page's graphics (0.28).</summary>
    Exact,

    /// <summary>Paragraphs in reading order that reflow when edited: columns as Word columns, ruled grids as tables,
    /// pictures in line with the text, headings as Heading styles.</summary>
    Flowing,
}

/// <summary>
/// PDF → Word, PowerPoint, Excel and PNG for the pages of an edit (rotations, order and watermarks as shown). The pages are
/// first written to a temporary snapshot PDF; the conversion itself is the 0.28 "Exact" pipeline. Everything runs off the
/// calling thread, reports progress from 0 to 1 and can be cancelled between pages. Outputs are written to a temporary
/// file first and moved into place, so a failed or cancelled conversion leaves no partial file.
/// </summary>
public static partial class PdfConverter
{
    /// <summary>
    /// The conversion pipeline and the versions of the libraries it depends on, for the benchmark toolchain record
    /// (CLAUDE.md §4: scores are only comparable with the same toolchain).
    /// </summary>
    public static string Toolchain { get; } = string.Join("; ",
        "exact-0.28",
        "openxml " + VersionOf(typeof(DocumentFormat.OpenXml.OpenXmlElement)),
        "pdfpig " + VersionOf(typeof(UglyToad.PdfPig.PdfDocument)),
        "pdfsharp " + VersionOf(typeof(PdfSharp.Pdf.PdfDocument)),
        "rules " + ConversionRules.Version.ToString(CultureInfo.InvariantCulture));

    private static string VersionOf(Type type)
    {
        var version = type.Assembly.GetCustomAttributes(typeof(System.Reflection.AssemblyInformationalVersionAttribute), false)
            .OfType<System.Reflection.AssemblyInformationalVersionAttribute>().FirstOrDefault()?.InformationalVersion
            ?? type.Assembly.GetName().Version?.ToString() ?? "?";
        var plus = version.IndexOf('+', StringComparison.Ordinal);
        return plus < 0 ? version : version[..plus];
    }

    /// <summary>The fraction of the progress spent writing the snapshot.</summary>
    private const double SnapshotShare = 0.1;

    /// <param name="ocr">Tesseract settings to read scanned pages (0.28 behaviour); <c>null</c> converts them as pictures.</param>
    /// <param name="rules">Rule switches (<see cref="ConversionRules"/>); <c>null</c> is the <c>default</c> profile of rules.json.</param>
    /// <param name="wordLayout">How a Word document is laid out (<see cref="WordLayout.Exact"/> as in 0.28).</param>
    public static Task ConvertAsync(IPdfEngine engine, IReadOnlyList<PageReference> pages, OfficeFormat format, string destination,
        ExcelLayout excelLayout = ExcelLayout.OneWorksheetPerPage, OcrOptions? ocr = null, IProgress<double>? progress = null,
        ConversionRules? rules = null, WordLayout wordLayout = WordLayout.Exact, CancellationToken cancellationToken = default)
    {
        rules ??= ConversionRules.Default;
        ArgumentException.ThrowIfNullOrWhiteSpace(destination);
        return WithSnapshotAsync(engine, pages, progress, cancellationToken, (snapshot, files, renderer, pageStarted) =>
        {
            var reader = ocr is null ? null : new Exact.Support.EngineOcrService(engine, ocr, cancellationToken);
            switch (format)
            {
                case OfficeFormat.Word when wordLayout == WordLayout.Flowing:
                    new PdfExcelConversionService(files, renderer, reader) { PageStarted = pageStarted, Rules = rules }.ConvertToFlowingWord(snapshot, destination,
                        rules.WordFlowLinks ? Places(engine, pages, cancellationToken).Links : null);
                    break;
                case OfficeFormat.Word:
                    new PdfConversionService(files, renderer, reader) { PageStarted = pageStarted, Rules = rules }.ConvertToWord(snapshot, destination);
                    break;
                case OfficeFormat.PowerPoint:
                    new PdfConversionService(files, renderer, reader) { PageStarted = pageStarted, Rules = rules }.ConvertToPowerPoint(snapshot, destination);
                    break;
                case OfficeFormat.Excel:
                    var mode = excelLayout switch
                    {
                        ExcelLayout.SingleWorksheet => ExcelWorksheetMode.SingleWorksheet,
                        ExcelLayout.DataTables => ExcelWorksheetMode.DataTables,
                        _ => ExcelWorksheetMode.OneWorksheetPerPage,
                    };
                    new PdfExcelConversionService(files, renderer, reader) { PageStarted = pageStarted, Rules = rules }.Convert(snapshot, destination, mode);
                    break;
                default:
                    throw new ArgumentOutOfRangeException(nameof(format));
            }
            return (IReadOnlyList<string>)[destination];
        });
    }

    /// <summary>One PNG per page, 3000 pixels wide (0.28), named <c>{baseName}-page-001.png</c>, ... in <paramref name="outputDirectory"/>.</summary>
    public static Task<IReadOnlyList<string>> ConvertToImagesAsync(IPdfEngine engine, IReadOnlyList<PageReference> pages, string outputDirectory,
        string baseName, IProgress<double>? progress = null, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(outputDirectory);
        ArgumentException.ThrowIfNullOrWhiteSpace(baseName);
        return WithSnapshotAsync(engine, pages, progress, cancellationToken, (snapshot, files, renderer, pageStarted) =>
            new PdfConversionService(files, renderer) { PageStarted = pageStarted }.ConvertToImages(snapshot, outputDirectory, baseName));
    }

    private static async Task<IReadOnlyList<string>> WithSnapshotAsync(IPdfEngine engine, IReadOnlyList<PageReference> pages, IProgress<double>? progress,
        CancellationToken cancellationToken, Func<IReadOnlyList<ExactPage>, ExactFiles, ExactRenderer, Action<int, int>, IReadOnlyList<string>> convert)
    {
        ArgumentNullException.ThrowIfNull(engine);
        ArgumentNullException.ThrowIfNull(pages);
        if (pages.Count == 0) throw new ArgumentException("At least one page is required.", nameof(pages));
        var snapshot = Path.Combine(Path.GetTempPath(), string.Create(CultureInfo.InvariantCulture, $"salpdf-convert-{Guid.NewGuid():N}.pdf"));
        try
        {
            var snapshotProgress = progress is null ? null : new SyncProgress(value => progress.Report(value * SnapshotShare));
            await PdfComposer.WriteForReadingAsync(engine, pages, snapshot, snapshotProgress, cancellationToken).ConfigureAwait(false);
            return await Task.Run(() =>
            {
                var exactPages = Enumerable.Range(0, pages.Count).Select(i => new ExactPage(snapshot, i)).ToArray();
                var files = new ExactFiles();
                using var renderer = new ExactRenderer(engine, files, cancellationToken);
                void PageStarted(int done, int count)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    progress?.Report(SnapshotShare + (1 - SnapshotShare) * done / Math.Max(1, count));
                }
                var outputs = convert(exactPages, files, renderer, PageStarted);
                progress?.Report(1);
                return outputs;
            }, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            try { File.Delete(snapshot); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }

    /// <summary>Reports on the calling thread (unlike <see cref="Progress{T}"/>, which posts to a captured context).</summary>
    private sealed class SyncProgress(Action<double> report) : IProgress<double>
    {
        public void Report(double value) => report(value);
    }
}
