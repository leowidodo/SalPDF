// Copyright (C) 2026 Leo R Widodo
// SPDX-License-Identifier: AGPL-3.0-or-later

using System.Globalization;
using SalPDF.Conversion.Exact.Excel;
using SalPDF.Conversion.Text;
using SalPDF.Core.Editing;
using SalPDF.Engine;
using ExactPage = SalPDF.Conversion.Exact.Support.PageReference;

namespace SalPDF.Conversion;

/// <summary>What "Extract text" read: pages, pages read with OCR, tables and key–value pairs found.</summary>
public sealed record TextExtractSummary(int Pages, int OcrPages, int Tables, int KeyValues);

public static partial class PdfConverter
{
    /// <summary>Width in pixels of the page image the table lines of a scan are found in.</summary>
    private const int TableScanWidth = 1700;

    /// <summary>
    /// "Extract text": every word of the pages (as shown: rotations, order) with its position, in reading order, with the
    /// tables found from their ruling lines and the key–value pairs printed on the pages, written to
    /// <paramref name="destination"/> in <paramref name="format"/>. Pages without text are read with OCR as
    /// <paramref name="options"/> says. The file is written to a temporary name and moved into place.
    /// </summary>
    public static async Task<TextExtractSummary> ExtractTextAsync(IPdfEngine engine, IReadOnlyList<PageReference> pages, string destination,
        TextExtractFormat format, TextExtractOptions options, TextExtractSource source, IProgress<double>? progress = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(destination);
        var full = Path.GetFullPath(destination);
        var temporary = Path.Combine(Path.GetDirectoryName(full)!, $".{Path.GetFileName(full)}.{Guid.NewGuid():N}.tmp");
        try
        {
            TextExtractSummary summary;
            await using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None, 1 << 16, FileOptions.Asynchronous))
                summary = await ExtractTextAsync(engine, pages, stream, format, options, source, progress, cancellationToken).ConfigureAwait(false);
            File.Move(temporary, full, true);
            return summary;
        }
        finally
        {
            try { File.Delete(temporary); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }

    /// <summary>"Extract text" written to a stream (the command line writes to standard output); the stream stays open.</summary>
    public static async Task<TextExtractSummary> ExtractTextAsync(IPdfEngine engine, IReadOnlyList<PageReference> pages, Stream output,
        TextExtractFormat format, TextExtractOptions options, TextExtractSource source, IProgress<double>? progress = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(output);
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(source);
        TextExtractSummary? summary = null;
        await WithSnapshotAsync(engine, pages, progress, cancellationToken, (snapshot, files, renderer, pageStarted) =>
        {
            summary = ExtractSnapshot(engine, snapshot, renderer, output, format, options, source, pageStarted, cancellationToken);
            return [];
        }).ConfigureAwait(false);
        return summary!;
    }

    /// <summary>The pages of "Extract text" one at a time, without writing them (the AI assistant reads them).</summary>
    public static async Task<IReadOnlyList<ExtractedPage>> ExtractPagesAsync(IPdfEngine engine, IReadOnlyList<PageReference> pages,
        TextExtractOptions options, IProgress<double>? progress = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(options);
        var result = new List<ExtractedPage>();
        await WithSnapshotAsync(engine, pages, progress, cancellationToken, (snapshot, files, renderer, pageStarted) =>
        {
            Read(engine, snapshot, renderer, options, pageStarted, result.Add, cancellationToken);
            return [];
        }).ConfigureAwait(false);
        return result;
    }

    private static TextExtractSummary ExtractSnapshot(IPdfEngine engine, IReadOnlyList<ExactPage> snapshot, Exact.Support.PdfRenderService renderer,
        Stream output, TextExtractFormat format, TextExtractOptions options, TextExtractSource source, Action<int, int> pageStarted,
        CancellationToken cancellationToken)
    {
        using var writer = TextExtractWriter.Create(format, output, "SalPDF " + Version());
        writer.Begin(source with { PageCount = snapshot.Count });
        int ocrPages = 0, tables = 0, pairs = 0;
        Read(engine, snapshot, renderer, options, pageStarted, page =>
        {
            writer.WritePage(page);
            if (page.Source == TextSource.Ocr) ocrPages++;
            tables += page.Tables.Count();
            pairs += page.KeyValues.Count;
        }, cancellationToken);
        writer.End();
        return new TextExtractSummary(snapshot.Count, ocrPages, tables, pairs);
    }

    private static void Read(IPdfEngine engine, IReadOnlyList<ExactPage> snapshot, Exact.Support.PdfRenderService renderer,
        TextExtractOptions options, Action<int, int> pageStarted, Action<ExtractedPage> pageRead, CancellationToken cancellationToken)
    {
        if (snapshot.Count == 0) return;
        var path = snapshot[0].SourcePath;
        using var document = engine.Open(path);
        using var vector = options.DetectTables ? UglyToad.PdfPig.PdfDocument.Open(path) : null;
        for (var index = 0; index < snapshot.Count; index++)
        {
            pageStarted(index, snapshot.Count);
            var text = document.ExtractText(index);
            var source = PageTextAnalyzer.HasText(text) ? TextSource.Text : TextSource.None;
            var useOcr = options.Ocr is not null && options.OcrMode != OcrMode.Never &&
                (options.OcrMode == OcrMode.Always || source == TextSource.None);
            if (useOcr)
            {
                try
                {
                    text = document.RecognizeText(index, options.Ocr!, cancellationToken);
                    source = TextSource.Ocr;
                }
                catch (NotSupportedException)
                {
                }
            }
            IReadOnlyList<TableGrid> grids = [];
            if (vector is not null)
            {
                var size = document.GetPageSize(index);
                var rendered = renderer.Render(snapshot[index], TableScanWidth);
                grids = [.. ExcelLayoutAnalyzer.DetectTables(vector.GetPage(index + 1), rendered).Select(table => new TableGrid(
                    [.. table.Columns.Select(x => Math.Round(x * size.Width, 2))], [.. table.Rows.Select(y => Math.Round(y * size.Height, 2))]))];
            }
            pageRead(PageTextAnalyzer.Analyze(index + 1, text, source, grids, document.ExtractImages(index), options.FindKeyValues));
        }
    }

    private static string Version()
    {
        var version = typeof(PdfConverter).Assembly.GetCustomAttributes(typeof(System.Reflection.AssemblyInformationalVersionAttribute), false)
            .OfType<System.Reflection.AssemblyInformationalVersionAttribute>().FirstOrDefault()?.InformationalVersion ?? "0";
        var plus = version.IndexOf('+', StringComparison.Ordinal);
        return plus < 0 ? version : version[..plus];
    }

    /// <summary>The SHA-256 of a file in lower-case hexadecimal, for <see cref="TextExtractSource.Sha256"/>.</summary>
    public static async Task<string> Sha256Async(string path, CancellationToken cancellationToken = default)
    {
        await using var stream = File.OpenRead(path);
        var hash = await System.Security.Cryptography.SHA256.HashDataAsync(stream, cancellationToken).ConfigureAwait(false);
        return Convert.ToHexString(hash).ToLower(CultureInfo.InvariantCulture);
    }
}
