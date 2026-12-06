// Copyright (C) 2026 Leo R Widodo
// SPDX-License-Identifier: AGPL-3.0-or-later

using SalPDF.Core.Editing;
using SalPDF.Engine;

namespace SalPDF.Core.Imaging;

/// <summary>
/// "Enhance scan": writes a new PDF in which the chosen pages are replaced by cleaned-up images of themselves
/// (<see cref="ScanFilter"/>), the same size as before; the other pages are copied unchanged. The result reads better
/// and gives OCR (edit text, extract text) much better input. One page is processed at a time, so memory stays at
/// one page image whatever the length of the document.
/// </summary>
public static class ScanEnhancer
{
    /// <summary>A preview of one page with <paramref name="options"/>, at a low resolution for speed.</summary>
    public static PdfBitmap Preview(IPdfDocument document, int pageIndex, ScanEnhanceOptions options, double dpi,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(document);
        ArgumentNullException.ThrowIfNull(options);
        var page = document.Render(pageIndex, dpi, cancellationToken);
        return ScanFilter.Enhance(page, options, dpi, cancellationToken).ToBitmap();
    }

    /// <param name="pages">The document as shown (edits, rotation and watermarks are applied first).</param>
    /// <param name="selected">Zero-based indices of the pages to enhance.</param>
    public static Task EnhanceAsync(IPdfEngine engine, IReadOnlyList<PageReference> pages, IReadOnlyCollection<int> selected,
        ScanEnhanceOptions options, string destination, IProgress<double>? progress = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(engine);
        ArgumentNullException.ThrowIfNull(pages);
        ArgumentNullException.ThrowIfNull(selected);
        ArgumentNullException.ThrowIfNull(options);
        ArgumentException.ThrowIfNullOrWhiteSpace(destination);
        if (pages.Count == 0) throw new InvalidOperationException("The document has no pages.");
        if (selected.Count == 0) throw new ArgumentException("Choose at least one page.", nameof(selected));
        foreach (var index in selected)
            if ((uint)index >= (uint)pages.Count) throw new ArgumentOutOfRangeException(nameof(selected), index, "Page index is outside the document.");
        if (options.Dpi is < 72 or > 600) throw new ArgumentOutOfRangeException(nameof(options), options.Dpi, "Resolution must be 72-600 dpi.");
        var snapshot = pages.ToArray();
        var chosen = selected.ToHashSet();
        return EnhanceCoreAsync(engine, snapshot, chosen, options, destination, progress, cancellationToken);
    }

    private static async Task EnhanceCoreAsync(IPdfEngine engine, PageReference[] pages, HashSet<int> chosen,
        ScanEnhanceOptions options, string destination, IProgress<double>? progress, CancellationToken cancellationToken)
    {
        var fullDestination = Path.GetFullPath(destination);
        var directory = Path.GetDirectoryName(fullDestination) ?? throw new ArgumentException("Invalid output path.", nameof(destination));
        Directory.CreateDirectory(directory);
        var work = Path.Combine(directory, $".{Path.GetFileName(fullDestination)}.{Guid.NewGuid():N}");
        var flat = work + ".src.tmp";
        var image = work + ".page.png";
        var temporary = work + ".tmp";
        try
        {
            // 1. The document as shown, with edits and rotation applied, so each page renders as the user sees it.
            await PdfComposer.WriteAsync(engine, pages, flat, null,
                progress is null ? null : new Progress<double>(p => progress.Report(0.05 * p)), cancellationToken).ConfigureAwait(false);

            await Task.Run(() =>
            {
                using var source = engine.Open(flat);
                using var output = engine.CreateEmpty();
                var done = 0;
                for (var i = 0; i < source.PageCount; i++)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    if (!chosen.Contains(i))
                    {
                        output.InsertPageFrom(source, i, i);
                        continue;
                    }
                    // 2. Render, clean up and put the image back at the page's size (the PNG carries the resolution).
                    var bitmap = source.Render(i, options.Dpi, cancellationToken);
                    var enhanced = ScanFilter.Enhance(bitmap, options, options.Dpi, cancellationToken);
                    using (var file = File.Create(image)) PngWriter.Write(enhanced, options.Dpi, file);
                    using (var picture = engine.Open(image)) output.InsertPageFrom(picture, 0, i);
                    progress?.Report(0.05 + 0.85 * ++done / chosen.Count);
                }
                cancellationToken.ThrowIfCancellationRequested();
                // 3. Grey and colour images as JPEG; black and white stays a 1-bit lossless image (already small).
                output.Compress(options.ColorMode == ScanColorMode.BlackAndWhite
                    ? new PdfCompressionOptions { SubsetFonts = true }
                    : new PdfCompressionOptions { JpegQuality = 85, LosslessToJpeg = true, SubsetFonts = true });
                cancellationToken.ThrowIfCancellationRequested();
                output.Save(temporary, new PdfSaveOptions { DeduplicateStreams = true });
            }, cancellationToken).ConfigureAwait(false);

            File.Move(temporary, fullDestination, overwrite: true);
            progress?.Report(1);
        }
        finally
        {
            foreach (var path in (string[])[flat, image, temporary])
                if (File.Exists(path)) File.Delete(path);
        }
    }
}
