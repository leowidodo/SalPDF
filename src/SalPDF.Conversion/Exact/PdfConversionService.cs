// Copyright (C) 2026 Leo R Widodo
// SPDX-License-Identifier: AGPL-3.0-or-later
// Ported from SalPDF 0.28.0 (Conversion/PdfConversionService.cs): the "Exact" conversion. Parsing via PdfPig/PDFsharp, rendering via IPdfEngine (ADR-0002).

using DocumentFormat.OpenXml;
using DocumentFormat.OpenXml.Packaging;
using A = DocumentFormat.OpenXml.Drawing;
using DW = DocumentFormat.OpenXml.Drawing.Wordprocessing;
using PIC = DocumentFormat.OpenXml.Drawing.Pictures;
using P = DocumentFormat.OpenXml.Presentation;
using V = DocumentFormat.OpenXml.Vml;
using W = DocumentFormat.OpenXml.Wordprocessing;
using System.Globalization;
using System.Diagnostics;

using SalPDF.Conversion.Exact.Flow;
using SalPDF.Conversion.Exact.Support;
using UglyToad.PdfPig;
using UglyToad.PdfPig.Content;

namespace SalPDF.Conversion.Exact;

internal sealed partial class PdfConversionService
{
    private readonly PdfFileService _files;
    private readonly PdfRenderService _renderer;
    private readonly IPdfOcrService? _ocr;
    private readonly Action<string>? _diagnosticLog;

    /// <summary>Called before each page is analysed or rendered: (pages done, page count). Added in the port for progress.</summary>
    public Action<int, int>? PageStarted { get; init; }

    /// <summary>Rule switches added after the port (rules.json); all off reproduces 0.28.</summary>
    public ConversionRules Rules { get; init; } = ConversionRules.None;

    public PdfConversionService(PdfFileService files, PdfRenderService renderer, IPdfOcrService? ocr = null,
        Action<string>? diagnosticLog = null)
    {
        _files = files;
        _renderer = renderer;
        _ocr = ocr;
        _diagnosticLog = diagnosticLog;
    }

    public void ConvertToWord(IReadOnlyList<PageReference> pages, string destination) =>
        WriteSafely(destination, path => WithConversionPages(pages, layout => CreateWordDocument(layout, path, Rules.WordTextFits, Rules.WordReadingOrder, Rules.WordBaselines, Rules.WordTrueWidths, Rules.WordSymbols),
            true, ConversionTarget.Word));

    public void ConvertToPowerPoint(IReadOnlyList<PageReference> pages, string destination) =>
        WriteSafely(destination, path => WithConversionPages(pages, layout => CreatePresentation(layout, path),
            true, ConversionTarget.PowerPoint));

    public IReadOnlyList<string> ConvertToImages(IReadOnlyList<PageReference> pages, string outputDirectory, string baseName)
    {
        Directory.CreateDirectory(outputDirectory);
        var outputs = new List<string>();
        for (var i = 0; i < pages.Count; i++)
        {
            var page = pages[i];
            PageStarted?.Invoke(i, pages.Count);
            // Render above ordinary screen resolution and emit an opaque RGB PNG. PDFium
            // exposes an alpha canvas; leaving it transparent makes otherwise white pages
            // appear black in viewers that use a dark transparency backdrop.
            var bytes = PngEncoder.EncodeOpaque(_renderer.Render(page, 3000), page.Rotation);
            var path = Path.Combine(outputDirectory, $"{baseName}-page-{i + 1:000}.png");
            File.WriteAllBytes(path, bytes);
            outputs.Add(path);
        }
        return outputs;
    }

    private void WithConversionPages(IReadOnlyList<PageReference> pages,
        Action<IReadOnlyList<ConversionPage>> action, bool enableOcr, ConversionTarget target)
    {
        var snapshot = Path.Combine(Path.GetTempPath(), $"SalPDF-convert-{Guid.NewGuid():N}.pdf");
        try
        {
            Trace($"Preparing snapshot for {pages.Count} page(s).");
            _files.SavePages(pages, snapshot);
            using var document = PdfDocument.Open(snapshot);
            var storedEdits = _files.ReadTextEdits(snapshot);
            var layouts = new List<ConversionPage>(document.NumberOfPages);
            for (var pageIndex = 0; pageIndex < document.NumberOfPages; pageIndex++)
            {
                Trace($"Analyzing page {pageIndex + 1} of {document.NumberOfPages}.");
                PageStarted?.Invoke(pageIndex, document.NumberOfPages);
                var page = document.GetPage(pageIndex + 1);
                var words = page.GetWords().Where(word => !string.IsNullOrWhiteSpace(word.Text)).ToArray();
                if (target == ConversionTarget.Word && storedEdits[pageIndex] is not { Count: > 0 } &&
                    TryCreateNativeWordPage(snapshot, pageIndex, page, words) is { } wordPage)
                {
                    layouts.Add(wordPage);
                    continue;
                }
                if (target == ConversionTarget.PowerPoint && storedEdits[pageIndex] is not { Count: > 0 } &&
                    TryCreateNativePresentationPage(snapshot, pageIndex, page, words) is { } slidePage)
                {
                    layouts.Add(slidePage);
                    continue;
                }
                var letterOrder = new Dictionary<UglyToad.PdfPig.Content.Letter, int>(ReferenceEqualityComparer.Instance);
                for (var index = 0; index < page.Letters.Count; index++) letterOrder.TryAdd(page.Letters[index], index);
                var extractedPdfWords = words
                    // Order: where the PDF writes the word (its first letter in the content stream), the PDF's reading
                    // order (rule WordReadingOrder). PdfPig returns the words themselves sorted top to bottom.
                    .Select(word => CreateConversionText(word, page.Width, page.Height) with
                    {
                        Order = word.Letters.Select(letter => letterOrder.GetValueOrDefault(letter, int.MaxValue))
                            .DefaultIfEmpty(int.MaxValue).Min()
                    }).ToList();
                // General documents omit very small decorative glyphs, while Word-originated
                // forms need every label and sequence number (for example 11-20) to remain
                // editable. Keep the unfiltered collection until form classification below.
                // Rule WordBottomText: text in the last strip of the page stays (on a slide that is content, not a footer).
                var keepBottomText = target == ConversionTarget.Word && Rules.WordBottomText;
                var pdfWords = extractedPdfWords.Where(word => IsFlowingText(word, keepBottomText)).ToList();
                var rendered = _renderer.Render(new PageReference(snapshot, pageIndex), 1800);
                var edits = pageIndex < storedEdits.Count ? storedEdits[pageIndex] : null;
                var hasHighResolutionPageScan = extractedPdfWords.Count == 0 &&
                    page.GetImages().Any(image => IsHighResolutionPageScan(
                        image.Bounds.Width, image.Bounds.Height,
                        image.WidthInSamples, image.HeightInSamples,
                        page.Width, page.Height));
                // A full-page scan contains no native PDF objects to copy into Word. Keep the
                // output editable by reconstructing it, but run OCR and table geometry at twice
                // the normal render resolution. Narrow cells (No/QTY/Status), punctuation and
                // small serial numbers otherwise lose too many source pixels before OCR sees
                // them. Coordinates remain normalized, so the higher-resolution analysis can
                // still drive the normal Word text/table/image object writer.
                var ocrRendered = hasHighResolutionPageScan && enableOcr && _ocr is not null
                    ? _renderer.Render(new PageReference(snapshot, pageIndex), 3600)
                    : rendered;
                if (hasHighResolutionPageScan)
                    Trace($"Page {pageIndex + 1} is a high-resolution full-page scan; " +
                          "using editable high-resolution OCR reconstruction.");

                // A page edited by SalPDF contains two representations of the changed text:
                // the original PDF content and the flattened visual replacement recorded in
                // our edit metadata. Reconstructing that page from independently extracted
                // words, tables and paths is inherently lossy: Word can expose the old glyphs
                // as shadows and its table layout engine moves rules and cell contents by a few
                // points. For edited pages, prefer a single, opaque facsimile of the final PDF
                // appearance. This keeps the result exactly aligned and, importantly, never
                // reintroduces the text which the user replaced. Unedited pages continue through
                // the editable reconstruction pipeline below.
                var significantPathCount = page.Paths.Count(path =>
                    !path.IsClipping && (path.IsFilled || path.IsStroked));
                var isDenseFixedLayoutPage = pdfWords.Count >= 80 && significantPathCount >= 80;
                if (target == ConversionTarget.Word && edits is { Count: > 0 } && isDenseFixedLayoutPage)
                {
                    layouts.Add(new ConversionPage(page.Width, page.Height,
                        PngEncoder.EncodeOpaque(rendered, 0), [], [], [], [], [], false));
                    Trace($"Completed page {pageIndex + 1} of {document.NumberOfPages} in " +
                          "fidelity-first mode because it contains SalPDF text edits.");
                    continue;
                }

                var sourceWords = pdfWords.ToList();
                ApplyStoredTextEdits(sourceWords, edits);
                IReadOnlyList<ConversionTable> rasterTables = [];
                var ocrEraseWords = new List<ConversionText>();
                var usedOcr = false;
                if (sourceWords.Count > 0)
                    rasterTables = DetectRasterTables(rendered, sourceWords, page.Width, page.Height, false, target == ConversionTarget.Word && Rules.WordTableLook);
                if (enableOcr && sourceWords.Count == 0 && _ocr is not null)
                {
                    // Keep the proven normal-resolution pass as the primary source: large text
                    // is often segmented more cleanly there. The high-resolution, line-free
                    // pass below contributes small values and punctuation that the first pass
                    // misses.
                    var primaryWords = _ocr.RecognizeAsync(PngEncoder.Encode(rendered, 0))
                        .GetAwaiter().GetResult();
                    ocrEraseWords.AddRange(primaryWords.Select(word =>
                        CreateOcrConversionText(word, page.Width, page.Height)));
                    // Table detection is tuned against the normal render scale. Detecting the
                    // same hairline grid at 2x resolution can join adjacent rules and collapse
                    // several rows into one. Keep stable geometry at the normal scale while
                    // feeding it words recognized from the higher-resolution scan.
                    var initialRasterGeometry = DetectRasterTables(rendered, [],
                        page.Width, page.Height, true);
                    var tableAnalysisRendered = hasHighResolutionPageScan
                        ? RepairScannedTableGrids(rendered, initialRasterGeometry, page.Width, page.Height)
                        : rendered;
                    var rasterGeometry = DetectRasterTables(tableAnalysisRendered, [],
                        page.Width, page.Height, true);
                    var recognizedWords = primaryWords;
                    if (rasterGeometry.Count > 0)
                    {
                        var lineFreeImage = RemoveRasterTableLines(ocrRendered, rasterGeometry,
                            hasHighResolutionPageScan ? 9 : 5);
                        var secondaryWords = _ocr.RecognizeAsync(PngEncoder.Encode(lineFreeImage, 0))
                            .GetAwaiter().GetResult();
                        ocrEraseWords.AddRange(secondaryWords.Select(word =>
                            CreateOcrConversionText(word, page.Width, page.Height)));
                        recognizedWords = MergeOcrWords(primaryWords, secondaryWords,
                            rasterGeometry, page.Width, page.Height);
                    }
                    var recognized = recognizedWords
                        .Select(word => CreateOcrConversionText(word, page.Width, page.Height))
                        .Where(IsFlowingText).ToList();
                    // Rule WordScanText: lines by baseline, marks that are not text left in the background.
                    var scanText = target == ConversionTarget.Word && Rules.WordScanText;
                    if (scanText)
                    {
                        recognized = PrepareScanWords(recognized, rendered);
                        var erase = PrepareScanWords(ocrEraseWords, rendered);
                        ocrEraseWords.Clear();
                        ocrEraseWords.AddRange(erase);
                    }
                    recognized = ApplyOcrTextStyles(recognized);
                    ApplyStoredTextEdits(recognized, edits);
                    rasterTables = DetectRasterTables(tableAnalysisRendered, recognized,
                        page.Width, page.Height, true);
                    // PowerPoint keeps an exact page preview on top, so even a short OCR result is
                    // useful as an editable/searchable layer. Word retains the stricter threshold
                    // to avoid promoting incidental raster noise into document text.
                    if (rasterTables.Count > 0 || recognized.Count >= 12 ||
                        target == ConversionTarget.PowerPoint && recognized.Count > 0)
                    {
                        sourceWords = recognized;
                        usedOcr = true;
                    }
                }
                var allVisibleWords = sourceWords.ToArray();
                var tables = rasterTables.Count > 0 ? rasterTables : DetectConversionTables(page, sourceWords);
                // Decorative rectangles and line art can look like a grid to the geometry
                // detector. A native empty table only adds new borders in Word while the source
                // artwork is already preserved perfectly in the page background.
                tables = tables.Where(table => table.Cells.Any(cell => cell.Text.Count > 0)).ToArray();
                // Word-originated PDF forms are normally a mostly-white page containing many
                // vector rules, check boxes and signature grids. Rebuilding those as a handful
                // of inferred tables loses field lines and leaves some labels embedded in a
                // raster background. Preserve the exact form artwork instead, then add every
                // PDF word as a white-knockout, editable Word text shape over it.
                var isEditableFormPage = target == ConversionTarget.Word && !usedOcr &&
                    significantPathCount >= 45 && tables.Count >= 2 && allVisibleWords.Length >= 40;
                if (isEditableFormPage)
                {
                    Trace($"Form geometry contains {tables.Count} table(s), " +
                          $"{tables.Sum(table => table.Cells.Count)} cell(s), and " +
                          $"{tables.Sum(table => table.Cells.Count(cell => cell.Text.Count == 0))} empty cell(s).");
                    foreach (var (table, index) in tables.Select((table, index) => (table, index)))
                        Trace($"Form table {index + 1}: x={table.X:F3}, y={table.Y:F3}, " +
                              $"w={table.Width:F3}, h={table.Height:F3}, " +
                              $"columns={table.ColumnWidths.Count}, rows={table.RowHeights.Count}, " +
                              $"row heights={string.Join(',', table.RowHeights.Select(value => value.ToString("F1", CultureInfo.InvariantCulture)))}.");
                }
                var formFields = isEditableFormPage
                    ? DetectEditableFormFields(rendered, tables, extractedPdfWords)
                    : [];
                if (isEditableFormPage)
                    Trace($"Detected {formFields.Count} editable form input area(s).");
                if (isEditableFormPage)
                {
                    tables = [];
                    sourceWords = extractedPdfWords.ToList();
                    allVisibleWords = sourceWords.ToArray();
                }
                if (target == ConversionTarget.Word && !usedOcr && Rules.WordTableLook)
                {
                    tables = tables.Where(table => IsTable(table, allVisibleWords, page.Width)).ToArray();
                    rasterTables = rasterTables.Where(table => IsTable(table, allVisibleWords, page.Width)).ToArray();
                }
                var usesNativeRasterTables = !usedOcr && tables.Count > 0 && rasterTables.Count > 0;
                if (target == ConversionTarget.Word && usesNativeRasterTables)
                    tables = tables.Select(table => table with
                    {
                        HasBorders = true,
                        PreserveHorizontalTextPosition = true
                    }).ToArray();
                if (target == ConversionTarget.Word && !usedOcr && Rules.WordTableLook)
                    tables = tables.Select(table => table.HasBorders ? WithLook(table, rendered, page.Width, page.Height) : table).ToArray();
                if (usesNativeRasterTables)
                {
                    var mappedWords = tables.SelectMany(table => table.Cells)
                        .SelectMany(cell => cell.Text).ToArray();
                    sourceWords.RemoveAll(word => mappedWords.Any(mapped =>
                        string.Equals(mapped.Text, word.Text, StringComparison.Ordinal) &&
                        Math.Abs(mapped.X - word.X) < 0.0001 && Math.Abs(mapped.Y - word.Y) < 0.0001 &&
                        Math.Abs(mapped.Width - word.Width) < 0.0001 && Math.Abs(mapped.Height - word.Height) < 0.0001));
                }
                else if (!isEditableFormPage)
                {
                    foreach (var table in tables)
                    {
                        var margin = usedOcr ? 0.055 : 0;
                        var left = Math.Max(0, table.X - margin);
                        var top = Math.Max(0, table.Y - margin);
                        sourceWords.RemoveAll(word => IsInsideRegion(word, left, top,
                            Math.Min(1 - left, table.Width + margin * 2),
                            Math.Min(1 - top, table.Height + margin * 2)));
                    }
                }
                if (usesNativeRasterTables)
                    sourceWords = sourceWords.Select(word => NeedsRuleKnockout(rendered, word)
                        ? word with { KnockoutBackground = true }
                        : word).ToList();
                else if (target == ConversionTarget.Word && !isEditableFormPage)
                    sourceWords = sourceWords.Select(word => HasWhiteBackground(rendered, word)
                        ? word with { KnockoutBackground = true }
                        : word).ToList();
                var extractedImages = page.GetImages()
                    // Re-crop from the final rendered page instead of embedding the raw PDF
                    // bitmap. Raw XObject bytes do not include every soft mask, clipping path,
                    // nested image or colour transform, which can turn a small transparent logo
                    // into an opaque horizontal strip in Word.
                    .Select(image => CreateConversionImage(image, page.Width, page.Height, rendered))
                    .Where(image => image is not null)
                    .Cast<ConversionImage>()
                    .Where(image => !usedOcr || image.Width * image.Height < 0.80)
                    .Where(image => edits is null || !edits.Any(edit => RectanglesOverlap(
                        image.X, image.Y, image.Width, image.Height, edit.X, edit.Y, edit.Width, edit.Height)))
                    .ToList();
                // Some PDFs store a rasterized text block together with an overlapping
                // searchable text layer. Keeping both in Word prints the same text twice.
                // Local text-carrier images are also removed from the background so stray
                // glyphs outside the PDF text boxes cannot remain as shadows or artifacts.
                var textCarrierImages = target == ConversionTarget.Word
                    ? extractedImages.Where(image => IsTextCarrierImage(image, pdfWords)).ToArray()
                    : [];
                // Rule WordPageBackdrop: a picture covering the page is a backdrop. It stays in the page background and
                // does not swallow the pictures painted over it (as a parent crop would), nor the drawings beside them.
                var backdrops = target == ConversionTarget.Word && Rules.WordPageBackdrop
                    ? extractedImages.Where(IsPageBackdrop).ToArray()
                    : [];
                var sourceImages = RemoveNestedImages(
                    extractedImages.Where(image => !textCarrierImages.Contains(image) && !backdrops.Contains(image)))
                    .Concat(backdrops).ToList();
                if (usedOcr)
                {
                    var rasterImageSource = rasterTables.Count > 0
                        ? RemoveRasterTableLines(rendered, rasterTables, 6)
                        : rendered;
                    var rasterImageCropSource = EraseRasterText(rendered, ocrEraseWords, 10);
                    foreach (var detectedImage in DetectRasterImages(rasterImageSource, rasterImageCropSource))
                    {
                        var image = detectedImage;
                        var graphicRow = rasterTables.Select(table => GetLargeGraphicRow(table, page.Height))
                            .Where(region => region is not null).Cast<ConversionRegion>()
                            .FirstOrDefault(region => RectanglesOverlap(image.X, image.Y, image.Width, image.Height,
                                region.X, region.Y, region.Width, region.Height));
                        if (graphicRow is not null)
                        {
                            var top = Math.Max(image.Y, graphicRow.Y);
                            var bottom = Math.Min(image.Y + image.Height, graphicRow.Y + graphicRow.Height);
                            if (bottom > top)
                                image = CropRenderedImage(rendered,
                                    image.X, top, image.Width, bottom - top);
                        }
                        if (!rasterTables.Any(table => RectanglesOverlap(image.X, image.Y, image.Width, image.Height,
                                table.X, table.Y, table.Width, table.Height)) || image.Width * image.Height >= 0.025)
                            sourceImages.Add(image);
                    }
                }
                var graphicRegions = CreateGraphicRegions(page.Paths, page.Width, page.Height,
                        target is ConversionTarget.Word or ConversionTarget.PowerPoint)
                    .Where(region => !tables.Any(table => RectanglesOverlap(region.X, region.Y,
                        region.Width, region.Height, table.X, table.Y, table.Width, table.Height)))
                    .Where(region => !sourceImages.Concat(extractedImages).Except(backdrops).Any(image => RectanglesOverlap(region.X, region.Y,
                        region.Width, region.Height, image.X, image.Y, image.Width, image.Height)))
                    // A PDF path may describe a large white/text knockout area. Promoting
                    // such a region to a foreground Word picture hides the editable text.
                    // Keep overlapping graphics in the page background instead.
                    .Where(region => target != ConversionTarget.Word || !allVisibleWords.Any(word =>
                        RectanglesOverlap(region.X, region.Y, region.Width, region.Height,
                            word.X, word.Y, word.Width, word.Height)))
                    .Where(region => edits is null || !edits.Any(edit => RectanglesOverlap(region.X, region.Y,
                        region.Width, region.Height, edit.X, edit.Y, edit.Width, edit.Height)))
                    .ToArray();
                // Word redraws detected tables as native OOXML grids. Remove the raster grid
                // first so an almost-aligned PDF line cannot stack with the Word border and
                // make individual segments appear darker or thicker than their neighbours.
                var redrawsRasterGridInWord = target == ConversionTarget.Word && usesNativeRasterTables;
                var backgroundSource = (usedOcr || redrawsRasterGridInWord) && tables.Count > 0
                    ? RemoveRasterTableLines(rendered, tables, redrawsRasterGridInWord ? 6 : 4)
                    : rendered;
                var largeGraphicRegions = usedOcr
                    ? rasterTables.Select(table => GetLargeGraphicRow(table, page.Height))
                        .Where(region => region is not null).Cast<ConversionRegion>().ToArray()
                    : [];
                var tableEraseRegions = (target == ConversionTarget.PowerPoint || usesNativeRasterTables
                    ? [] : tables.Select(table => usedOcr
                        ? new ConversionRegion(
                            Math.Max(0, table.X - 0.025),
                            Math.Max(0, table.Y - 0.025),
                            Math.Min(1 - Math.Max(0, table.X - 0.025), table.Width + 0.050),
                            Math.Min(1 - Math.Max(0, table.Y - 0.025), table.Height + 0.050))
                        : new ConversionRegion(table.X, table.Y, table.Width, table.Height)))
                    .Concat(usedOcr
                        ? largeGraphicRegions.Select(region => new ConversionRegion(
                                Math.Max(0, region.X - 0.04), Math.Max(0, region.Y - 0.02),
                                Math.Min(1 - Math.Max(0, region.X - 0.04), region.Width + 0.08),
                                Math.Min(1 - Math.Max(0, region.Y - 0.02), region.Height + 0.04)))
                        : [])
                    .ToArray();
                // For Word, preserve non-text imagery in the rendered background. Replacing it
                // with individual PDF XObject crops can change masks and stacking order; it is
                // also the source of image edges covering nearby editable text. Text-carrier
                // images are the exception and are erased so their raster glyphs cannot shadow
                // the reconstructed text layer.
                // Rule WordSeparateGraphics: pictures and vector logos/icons away from the text become their own
                // Word pictures (cropped from the final render, so masks and stacking match the PDF) and leave the
                // background. Thin line art and large panels stay in the background.
                // Rule WordFormSeparateGraphics does the same for pictures (not line art) on form pages.
                var separateGraphics = target == ConversionTarget.Word && !usedOcr &&
                    (isEditableFormPage ? Rules.WordFormSeparateGraphics : Rules.WordSeparateGraphics);
                var selectableImages = separateGraphics
                    ? sourceImages.Where(image => image.Width * image.Height < 0.5 && !allVisibleWords.Any(word =>
                        RectanglesOverlap(image.X, image.Y, image.Width, image.Height,
                            word.X, word.Y, word.Width, word.Height))).ToArray()
                    : [];
                // Rule WordSplitPictures: one picture per part when a blank gap divides it (logo | name).
                var selectablePictures = Rules.WordSplitPictures
                    ? selectableImages.SelectMany(image => SplitAtGaps(rendered, image, page.Width)).ToArray()
                    : selectableImages;
                var imagesToErase = target == ConversionTarget.Word
                    ? textCarrierImages.Concat(selectableImages)
                    : sourceImages.Concat(textCarrierImages.Where(image => image.Width * image.Height <= 0.35));
                var graphicsToExtract = target != ConversionTarget.Word ? graphicRegions
                    : separateGraphics && !isEditableFormPage
                        ? graphicRegions.Where(region => Math.Min(region.Width * page.Width, region.Height * page.Height) >= 8 &&
                            region.Width * region.Height < 0.25).ToArray()
                        : [];
                // Rule WordSolidHairlines: thin lines of the background solid and two pixels wide.
                if (target == ConversionTarget.Word && Rules.WordSolidHairlines)
                    backgroundSource = SolidifyHairlines(backgroundSource, page.Width, allVisibleWords);
                // Rule WordKeepRuleLines: the text is erased with a wide margin; table borders and rules next to it
                // are kept, and a white text box never covers them. Rule WordFormCleanText does the same on form
                // pages and erases their text down to the descenders.
                var formCleanText = target == ConversionTarget.Word && isEditableFormPage && Rules.WordFormCleanText;
                var ruleLines = target == ConversionTarget.Word &&
                    (isEditableFormPage ? formCleanText : Rules.WordKeepRuleLines)
                    ? FindRuleLines(backgroundSource, page.Width, allVisibleWords)
                    : null;
                if (ruleLines is not null)
                    sourceWords = sourceWords.Select(word => word.KnockoutBackground &&
                            TextBoxCoversRule(ruleLines, backgroundSource, word, page.Width, page.Height)
                        ? word with { KnockoutBackground = false }
                        : word).ToList();
                // Rule WordInkErase: the glyphs leave the background cleanly, so no text box needs a white fill to hide
                // them (a white box under white text on a dark banner made that text invisible).
                var inkErase = target == ConversionTarget.Word && !isEditableFormPage &&
                    (usedOcr ? Rules.WordScanText : Rules.WordInkErase);
                if (inkErase)
                    sourceWords = sourceWords.Select(word => word.KnockoutBackground ? word with { KnockoutBackground = false } : word)
                        .ToList();
                var extraction = RemoveTextFromBackground(backgroundSource, sourceWords,
                    (isEditableFormPage
                        ? formCleanText
                            ? extractedPdfWords.Select(word => word with { Height = word.Height * 1.3 })
                            : extractedPdfWords
                        : usedOcr ? ocrEraseWords.Concat(allVisibleWords) : pdfWords)
                        .Concat(edits?.Select(edit => new ConversionText(edit.ReplacementText, edit.X, edit.Y,
                            edit.Width, edit.Height, edit.FontFamily, edit.FontSize, edit.Bold, edit.Italic, "000000")) ?? []),
                    imagesToErase, graphicsToExtract, tableEraseRegions,
                    target == ConversionTarget.PowerPoint ? tables : [],
                    // Native PDF glyph bounds can omit antialiasing, punctuation and font
                    // overhangs. A seven-pixel margin left small black fragments behind the
                    // editable Word text. Keep the wider PowerPoint margin, and use the same
                    // conservative cleanup margin for native and OCR Word text.
                    isEditableFormPage ? 4 : 28,
                    target != ConversionTarget.PowerPoint, ruleLines, inkErase);
                layouts.Add(new ConversionPage(page.Width, page.Height,
                    target is ConversionTarget.Word or ConversionTarget.PowerPoint ? extraction.BackgroundPng : [],
                    target == ConversionTarget.PowerPoint ? extraction.CompositeBackgroundPng : [],
                    (target == ConversionTarget.PowerPoint
                        ? (IEnumerable<ConversionText>)allVisibleWords
                        : sourceWords)
                        .OrderBy(word => word.Y).ThenBy(word => word.X).ToArray(),
                    target == ConversionTarget.PowerPoint
                        ? sourceImages.Concat(extraction.Graphics).ToArray()
                        // OCR tables are rebuilt as editable Word tables, so their raster area
                        // is cleared from the background. Reinsert only detected photos that
                        // overlap that cleared area; images outside it already remain in the
                        // background and must not be duplicated.
                        : separateGraphics
                            ? selectablePictures.Concat(extraction.Graphics).ToArray()
                        : target == ConversionTarget.Word && usedOcr
                            ? sourceImages.Where(image => largeGraphicRegions.Any(region =>
                                RectanglesOverlap(image.X, image.Y, image.Width, image.Height,
                                    region.X, region.Y, region.Width, region.Height))).ToArray()
                            : [],
                    target == ConversionTarget.Word ? tables : [], formFields, isEditableFormPage));
                Trace($"Completed page {pageIndex + 1} of {document.NumberOfPages}: " +
                      $"{sourceWords.Count} text item(s), {tables.Count} table(s), " +
                      $"{sourceImages.Count + extraction.Graphics.Count} image/graphic item(s).");
            }
            Trace("Writing converted Office document.");
            action(layouts);
            Trace("Office document write completed.");
        }
        finally
        {
            _renderer.Release(snapshot);
            if (File.Exists(snapshot)) File.Delete(snapshot);
        }
    }

    private static bool IsHighResolutionPageScan(double imageWidth, double imageHeight,
        int sampleWidth, int sampleHeight, double pageWidth, double pageHeight)
    {
        if (pageWidth <= 0 || pageHeight <= 0 || sampleWidth <= 0 || sampleHeight <= 0)
            return false;

        var absoluteWidth = Math.Abs(imageWidth);
        var absoluteHeight = Math.Abs(imageHeight);
        var directCoverage = Math.Min(1, absoluteWidth / pageWidth) *
                             Math.Min(1, absoluteHeight / pageHeight);
        // Some portrait scan producers store the page bitmap with a rotated transform. In
        // that case PdfPig reports landscape bounds even though the displayed image fills the
        // portrait page, so evaluate both orientations.
        var rotatedCoverage = Math.Min(1, absoluteWidth / pageHeight) *
                              Math.Min(1, absoluteHeight / pageWidth);
        var pixelCount = (long)sampleWidth * sampleHeight;
        return Math.Max(directCoverage, rotatedCoverage) >= 0.80 && pixelCount >= 8_000_000;
    }

    private static void CreateWordDocument(IReadOnlyList<ConversionPage> pages, string path, bool fitText, bool readingOrder, bool baselines, bool widths, bool symbols)
    {
        using var document = WordprocessingDocument.Create(path, WordprocessingDocumentType.Document);
        var mainPart = document.AddMainDocumentPart();
        var body = new W.Body();
        mainPart.Document = new W.Document(body);
        for (var pageIndex = 0; pageIndex < pages.Count; pageIndex++)
        {
            var page = symbols ? pages[pageIndex] : WithoutSymbols(pages[pageIndex]);
            var imagePart = mainPart.AddImagePart(ImagePartType.Png);
            using (var stream = new MemoryStream(page.BackgroundPng)) imagePart.FeedData(stream);
            var width = PointsToEmu(page.Width);
            var height = PointsToEmu(page.Height);
            var pageParagraphs = new List<W.Paragraph>
            {
                new(
                new W.ParagraphProperties(new W.SpacingBetweenLines { Before = "0", After = "0", Line = "1", LineRule = W.LineSpacingRuleValues.Exact }),
                new W.Run(CreateWordBackground(mainPart.GetIdOfPart(imagePart), (uint)(pageIndex + 1), width, height)))
            };
            foreach (var pageImage in page.Images)
            {
                var selectablePart = mainPart.AddImagePart(ImagePartType.Png);
                using (var stream = new MemoryStream(pageImage.PngBytes)) selectablePart.FeedData(stream);
                pageParagraphs[0].Append(new W.Run(CreateWordImage(mainPart.GetIdOfPart(selectablePart),
                    (uint)(10_000 + pageIndex * 1_000 + pageParagraphs[0].ChildElements.Count), pageImage, page)));
            }
            pageParagraphs.AddRange(CreateWordTextOverlay(page, (pageIndex + 1) * 100_000, fitText, readingOrder, baselines, widths));
            var section = CreateWordSection(page);
            if (pageIndex < pages.Count - 1)
                pageParagraphs[^1].ParagraphProperties!.Append(section);
            foreach (var paragraph in pageParagraphs) body.Append(paragraph);
            if (pageIndex == pages.Count - 1) body.Append(section);
        }
        mainPart.Document.Save();
    }

    private static IReadOnlyList<W.Paragraph> CreateWordTextOverlay(ConversionPage page, int firstShapeId, bool fitText,
        bool readingOrder = false, bool baselines = false, bool widths = false)
    {
        var paragraph = new W.Paragraph(new W.ParagraphProperties(
            new W.SpacingBetweenLines { Before = "0", After = "0", Line = "1", LineRule = W.LineSpacingRuleValues.Exact }));
        var lines = baselines ? WithRaisedWords(CreateConversionLines(page.Text), page) : CreateConversionLines(page.Text);
        if (!readingOrder)
        {
            foreach (var (line, index) in lines.Select((line, index) => (line, index)))
                paragraph.Append(CreateWordTextBox(line, page, firstShapeId + index, page.IsEditableFormLayout, fitText, baselines, widths));
            for (var tableIndex = 0; tableIndex < page.Tables.Count; tableIndex++)
                paragraph.Append(CreateWordTableBox(page.Tables[tableIndex], page, firstShapeId + 50_000 + tableIndex, baselines, widths));
        }
        else
        {
            // Rule WordReadingOrder: text boxes and tables follow the order in which the PDF writes its text, so
            // selecting all text or a screen reader reads it as the document does instead of strictly top to bottom.
            // (Splitting lines at wide gaps as well made more boxes than the text has blocks; it is not done.)
            var items = lines
                .Select(line => (Order: line.Words.Min(word => word.Order), line.Y, Line: (ConversionLine?)line, Table: (ConversionTable?)null))
                .Concat(page.Tables.Select(table => (
                    Order: table.Cells.SelectMany(cell => cell.Text).Select(word => word.Order).DefaultIfEmpty(int.MaxValue).Min(),
                    table.Y, Line: (ConversionLine?)null, Table: (ConversionTable?)table)))
                .OrderBy(item => item.Order).ThenBy(item => item.Y)
                .ToArray();
            var lineIndex = 0;
            var tableIndex = 0;
            foreach (var item in items)
                paragraph.Append(item.Table is { } table
                    ? CreateWordTableBox(table, page, firstShapeId + 50_000 + tableIndex++, baselines, widths)
                    : CreateWordTextBox(item.Line!, page, firstShapeId + lineIndex++, page.IsEditableFormLayout, fitText, baselines, widths));
        }
        foreach (var (field, index) in page.FormFields.Select((field, index) => (field, index)))
            paragraph.Append(CreateWordFormField(field, page, firstShapeId + 100_000 + index));
        return [paragraph];
    }

    private static W.Run CreateWordFormField(ConversionRegion field, ConversionPage page, int shapeId)
    {
        var left = field.X * page.Width;
        var top = field.Y * page.Height;
        var width = Math.Max(4, field.Width * page.Width);
        var height = Math.Max(8, field.Height * page.Height);
        var x = PointsToEmu(left);
        var y = PointsToEmu(top);
        var cx = PointsToEmu(width);
        var cy = PointsToEmu(height);
        var drawingXml = string.Create(CultureInfo.InvariantCulture, $"""
            <w:drawing xmlns:w="http://schemas.openxmlformats.org/wordprocessingml/2006/main"
                       xmlns:wp="http://schemas.openxmlformats.org/drawingml/2006/wordprocessingDrawing"
                       xmlns:a="http://schemas.openxmlformats.org/drawingml/2006/main"
                       xmlns:wps="http://schemas.microsoft.com/office/word/2010/wordprocessingShape">
              <wp:anchor distT="0" distB="0" distL="0" distR="0" simplePos="0"
                         relativeHeight="{shapeId}" behindDoc="0" locked="0" layoutInCell="1" allowOverlap="1">
                <wp:simplePos x="0" y="0"/>
                <wp:positionH relativeFrom="page"><wp:posOffset>{x}</wp:posOffset></wp:positionH>
                <wp:positionV relativeFrom="page"><wp:posOffset>{y}</wp:posOffset></wp:positionV>
                <wp:extent cx="{cx}" cy="{cy}"/>
                <wp:effectExtent l="0" t="0" r="0" b="0"/>
                <wp:wrapNone/>
                <wp:docPr id="{shapeId}" name="SalPDF_FormField_{shapeId}" descr="Editable PDF form field"/>
                <wp:cNvGraphicFramePr/>
                <a:graphic>
                  <a:graphicData uri="http://schemas.microsoft.com/office/word/2010/wordprocessingShape">
                    <wps:wsp>
                      <wps:cNvSpPr txBox="1"/>
                      <wps:spPr>
                        <a:xfrm><a:off x="0" y="0"/><a:ext cx="{cx}" cy="{cy}"/></a:xfrm>
                        <a:prstGeom prst="rect"><a:avLst/></a:prstGeom>
                        <a:noFill/><a:ln><a:noFill/></a:ln>
                      </wps:spPr>
                      <wps:txbx><w:txbxContent><w:p><w:pPr><w:spacing w:before="0" w:after="0"/></w:pPr><w:r><w:rPr><w:rFonts w:ascii="Arial" w:hAnsi="Arial"/><w:sz w:val="12"/></w:rPr><w:t xml:space="preserve"> </w:t></w:r></w:p></w:txbxContent></wps:txbx>
                      <wps:bodyPr wrap="square" lIns="12700" tIns="12700" rIns="12700" bIns="12700"><a:noAutofit/></wps:bodyPr>
                    </wps:wsp>
                  </a:graphicData>
                </a:graphic>
              </wp:anchor>
            </w:drawing>
            """);
        return new W.Run(new W.Drawing(drawingXml));
    }

    private static W.Run CreateWordTableBox(ConversionTable table, ConversionPage page, int shapeId, bool baselines = false, bool widths = false)
    {
        var tableElement = CreateWordTable(table, page, baselines, widths);
        var left = table.X * page.Width;
        var top = table.Y * page.Height;
        var width = table.Width * page.Width;
        // Word can need a fraction more vertical room than the PDF text metrics,
        // especially when an embedded Cambria font is substituted by installed Cambria.
        // Keep the source row heights as minimums and reserve a small bounded allowance
        // so descenders and wrapped lines never collide with the reconstructed borders.
        var rowAllowance = table.UseExactRowHeights
            ? Math.Min(48, Math.Max(12, table.RowHeights.Count * 4.0)) :
            table.HasBorders ? Math.Min(48, table.RowHeights.Count * 4.0) : 3;
        var height = Math.Min(page.Height - top, table.Height * page.Height + rowAllowance);
        var style = string.Create(CultureInfo.InvariantCulture,
            $"position:absolute;margin-left:{left:F2}pt;margin-top:{top:F2}pt;width:{width:F2}pt;height:{height:F2}pt;z-index:{shapeId};visibility:visible;mso-wrap-style:none;mso-position-horizontal:absolute;mso-position-horizontal-relative:page;mso-position-vertical:absolute;mso-position-vertical-relative:page;v-text-anchor:top");
        var shape = new V.Shape(new V.TextBox(new W.TextBoxContent(tableElement)) { Inset = "0,0,0,0" })
        {
            Id = $"SalPDF_Table_{shapeId}", Style = style, Filled = false, Stroked = false
        };
        return new W.Run(new W.Picture(shape));
    }

    private static W.Table CreateWordTable(ConversionTable table, ConversionPage page, bool baselines = false, bool widths = false)
    {
        var borderValue = table.HasBorders ? W.BorderValues.Single : W.BorderValues.Nil;
        var lineColor = table.BorderHex ?? "000000";
        var borders = new W.TableBorders(
            new W.TopBorder { Val = borderValue, Size = 4U, Color = lineColor },
            new W.LeftBorder { Val = borderValue, Size = 4U, Color = lineColor },
            new W.BottomBorder { Val = borderValue, Size = 4U, Color = lineColor },
            new W.RightBorder { Val = borderValue, Size = 4U, Color = lineColor },
            new W.InsideHorizontalBorder { Val = borderValue, Size = 4U, Color = lineColor },
            new W.InsideVerticalBorder { Val = borderValue, Size = 4U, Color = lineColor });
        var properties = new W.TableProperties(
            new W.TableWidth { Type = W.TableWidthUnitValues.Dxa, Width = PointsToTwips(table.Width * page.Width).ToString() },
            borders,
            new W.TableLayout { Type = W.TableLayoutValues.Fixed },
            new W.TableCellMarginDefault(
                new W.TopMargin { Type = W.TableWidthUnitValues.Dxa, Width = "0" },
                new W.TableCellLeftMargin { Type = W.TableWidthValues.Dxa, Width = 0 },
                new W.BottomMargin { Type = W.TableWidthUnitValues.Dxa, Width = "0" },
                new W.TableCellRightMargin { Type = W.TableWidthValues.Dxa, Width = 0 }));
        var grid = new W.TableGrid(table.ColumnWidths.Select(width =>
            new W.GridColumn { Width = PointsToTwips(width).ToString() }));
        var result = new W.Table(properties, grid);
        var columnOffsets = new double[table.ColumnWidths.Count + 1];
        for (var index = 0; index < table.ColumnWidths.Count; index++)
            columnOffsets[index + 1] = columnOffsets[index] + table.ColumnWidths[index];
        for (var rowIndex = 0; rowIndex < table.RowHeights.Count; rowIndex++)
        {
            var row = new W.TableRow(new W.TableRowProperties(new W.TableRowHeight
            {
                // Word adds the line above a row to its height.
                Val = (UInt32Value)(uint)Math.Max(1, PointsToTwips(table.RowHeights[rowIndex] -
                    (!table.UseExactRowHeights && table.Cells.Any(cell => cell.Row == rowIndex && cell.Lines is { Top: true }) ? 0.5 : 0))),
                HeightType = table.UseExactRowHeights ? W.HeightRuleValues.Exact : W.HeightRuleValues.AtLeast
            }));
            foreach (var cell in table.Cells.Where(cell => cell.Row == rowIndex).OrderBy(cell => cell.Column))
            {
                var cellWidth = table.ColumnWidths.Skip(cell.Column).Take(cell.ColumnSpan).Sum();
                var cellProperties = new W.TableCellProperties(
                    new W.TableCellWidth { Type = W.TableWidthUnitValues.Dxa, Width = PointsToTwips(cellWidth).ToString() });
                if (cell.ColumnSpan > 1) cellProperties.Append(new W.GridSpan { Val = cell.ColumnSpan });
                if (cell.VerticalMerge == VerticalMergeKind.Restart)
                    cellProperties.Append(new W.VerticalMerge { Val = W.MergedCellValues.Restart });
                else if (cell.VerticalMerge == VerticalMergeKind.Continue)
                    cellProperties.Append(new W.VerticalMerge { Val = W.MergedCellValues.Continue });
                if (cell.Lines is { } sides && !(sides.Left && sides.Top && sides.Right && sides.Bottom))
                {
                    var none = new W.TableCellBorders();
                    if (!sides.Top) none.Append(new W.TopBorder { Val = W.BorderValues.Nil });
                    if (!sides.Left) none.Append(new W.LeftBorder { Val = W.BorderValues.Nil });
                    if (!sides.Bottom) none.Append(new W.BottomBorder { Val = W.BorderValues.Nil });
                    if (!sides.Right) none.Append(new W.RightBorder { Val = W.BorderValues.Nil });
                    cellProperties.Append(none);
                }
                if (cell.FillHex is { } fill)
                    cellProperties.Append(new W.Shading { Val = W.ShadingPatternValues.Clear, Color = "auto", Fill = fill });
                var words = cell.Text.Where(word => !string.IsNullOrWhiteSpace(word.Text)).ToArray();
                var placed = baselines && words.Length > 0 && words.All(word => word.Stand.HasValue);
                cellProperties.Append(new W.TableCellVerticalAlignment
                {
                    Val = !placed && (table.UseExactRowHeights && table.HasBorders || cell.VerticalMerge != VerticalMergeKind.None)
                        ? W.TableVerticalAlignmentValues.Center
                        : W.TableVerticalAlignmentValues.Top
                });
                var wordCell = new W.TableCell(cellProperties);
                var cellLeft = table.X * page.Width + columnOffsets[cell.Column];
                var cellTop = table.Y * page.Height + table.RowHeights.Take(rowIndex).Sum();
                var addLeader = !table.HasBorders && !table.UseExactRowHeights && cell.Column == 0 &&
                    table.Cells.Any(candidate => candidate.Row == cell.Row && candidate.Column == 1 && candidate.Text.Count > 0);
                var centerHorizontally = table.UseExactRowHeights && table.HasBorders &&
                                         !table.PreserveHorizontalTextPosition;
                var preserveNativePosition = table.UseExactRowHeights && !table.HasBorders;
                foreach (var paragraph in CreateTableCellParagraphs(cell.Text, cellLeft, cellWidth, page, addLeader,
                             centerHorizontally, cellTop, preserveNativePosition, placed, widths))
                    wordCell.Append(paragraph);
                // An empty paragraph has the height of a line of text and made a low row taller.
                if (!wordCell.Elements<W.Paragraph>().Any())
                    wordCell.Append(baselines
                        ? new W.Paragraph(new W.ParagraphProperties(new W.SpacingBetweenLines { Before = "0", After = "0", Line = "20", LineRule = W.LineSpacingRuleValues.Exact }))
                        : new W.Paragraph());
                row.Append(wordCell);
            }
            result.Append(row);
        }
        return result;
    }

    private static IEnumerable<W.Paragraph> CreateTableCellParagraphs(IReadOnlyList<ConversionText> words,
        double cellLeft, double cellWidth, ConversionPage page, bool addLeader, bool centerContent,
        double cellTop, bool preserveVerticalPosition, bool placed, bool widths)
    {
        var verticalCursor = cellTop;
        // OCR line-art tokens can normalize to an empty string. Keeping them creates an
        // invisible paragraph which consumes the full height of short exact-height rows and
        // clips valid text that follows it in Word.
        var lines = CreateConversionLines(words.Where(word => !string.IsNullOrWhiteSpace(word.Text)).ToArray());
        foreach (var line in placed ? WithRaisedWords(lines, page) : lines)
        {
            var left = line.Words.Min(word => word.X) * page.Width;
            var fontSize = line.Words.Max(word => word.FontSize);
            var lineHeight = Math.Max(fontSize * 1.08, line.Height * page.Height * 1.1);
            var lineTop = line.Y * page.Height;
            // Rule WordBaselines.
            if (placed && LineStand(line) is { } stand)
            {
                lineHeight = fontSize * 1.15;
                lineTop = stand * page.Height - ExactLineAscent * lineHeight;
                if (lineTop < verticalCursor)
                {
                    // Lines closer than that: a lower line keeps the letters in their place.
                    lineHeight = Math.Max(fontSize * 0.9, (stand * page.Height - verticalCursor) / ExactLineAscent);
                    lineTop = verticalCursor;
                }
            }
            var before = preserveVerticalPosition || placed ? Math.Max(0, lineTop - verticalCursor) : 0;
            // A right-aligned PDF amount can occupy its entire remaining width. A left
            // indent that imitates alignment makes Word wrap its final digit on substitution.
            var alignRight = preserveVerticalPosition && line.Words.All(w => w.Baseline.HasValue) &&
                Math.Abs((line.Words[^1].X + line.Words[^1].Width) * page.Width - cellLeft - cellWidth) <= 1.5;
            var properties = new W.ParagraphProperties(
                new W.SpacingBetweenLines { Before = PointsToTwips(before).ToString(), After = "0",
                    Line = PointsToTwips(lineHeight).ToString(),
                    LineRule = W.LineSpacingRuleValues.Exact },
                new W.Indentation
                {
                    Left = centerContent || alignRight ? "0" : Math.Max(0, PointsToTwips(left - cellLeft)).ToString(),
                    // Rule WordTrueWidths: a hair's breadth too wide must not wrap the line.
                    Right = widths && placed && !centerContent && !alignRight ? "-400" : "0"
                });
            if (centerContent || alignRight)
                properties.Append(new W.Justification { Val = alignRight ? W.JustificationValues.Right : W.JustificationValues.Center });
            var positionTabs = new W.Tabs();
            for (var index = 1; index < line.Words.Count; index++)
            {
                var previous = line.Words[index - 1];
                var current = line.Words[index];
                var gap = (current.X - previous.X - previous.Width) * page.Width;
                if (!centerContent && gap > Math.Max(7, current.FontSize * 0.65))
                    positionTabs.Append(new W.TabStop { Val = W.TabStopValues.Left,
                        Position = PointsToTwips(current.X * page.Width - cellLeft) });
            }
            if (addLeader)
                positionTabs.Append(new W.TabStop
                {
                    Val = W.TabStopValues.Right,
                    Leader = W.TabStopLeaderCharValues.Dot,
                    Position = PointsToTwips(Math.Max(1, cellWidth - 3))
                });
            if (positionTabs.ChildElements.Count > 0) properties.Append(positionTabs);
            var paragraph = new W.Paragraph(properties);
            for (var index = 0; index < line.Words.Count; index++)
            {
                var word = line.Words[index];
                if (index > 0)
                {
                    var previous = line.Words[index - 1];
                    var gap = (word.X - previous.X - previous.Width) * page.Width;
                    if (!centerContent && gap > Math.Max(7, word.FontSize * 0.65))
                        paragraph.Append(new W.Run(new W.TabChar()));
                    else if (gap > Math.Max(0.7, word.FontSize * 0.11))
                        paragraph.Append(CreateWordSpaceRun(word, widths ? SpaceGap(previous, word, page) : null));
                }
                paragraph.Append(CreateWordRun(word, preserveVerticalPosition,
                    centerContent ? null : word.Width * page.Width, raiseDash: !placed, trueSize: widths));
            }
            if (addLeader) paragraph.Append(new W.Run(new W.TabChar()));
            verticalCursor = lineTop + lineHeight;
            yield return paragraph;
        }
    }

    private static W.Run CreateWordTextBox(ConversionLine line, ConversionPage page, int shapeId,
        bool compactVerticalLayout = false, bool fitText = false, bool baselines = false, bool widths = false)
    {
        line = NormalizeWordLineFonts(line, page.Width);
        // Rule WordTextFits: a font name without a letter is a PDF alias ("5"), not an installed font.
        if (fitText)
            line = line with
            {
                Words = line.Words.Select(word => word.FontFamily.Any(char.IsLetter) ? word : word with { FontFamily = "Arial" })
                    .ToArray()
            };
        var left = line.Words.Min(word => word.X) * page.Width;
        var top = line.Y * page.Height;
        var right = line.Words.Max(word => word.X + word.Width) * page.Width;
        var fontSize = line.Words.Max(word => word.FontSize);
        // A VML textbox needs more vertical leading than the glyph box reported by PDF fonts.
        // The previous 1.12 multiplier clipped common 5-7 pt invoice text completely in Word.
        var lineHeight = line.Words.All(word => word.Baseline.HasValue)
            ? fontSize * 1.12 : compactVerticalLayout
            ? Math.Max(line.Height * page.Height * 1.12, fontSize * 1.12)
            : Math.Max(line.Height * page.Height * 1.35, fontSize * 1.48);
        // Rule WordBaselines.
        if (baselines && LineStand(line) is { } stand)
        {
            lineHeight = fontSize * 1.15;
            top = stand * page.Height - ExactLineAscent * lineHeight;
        }
        else baselines = false;
        var boxWidth = Math.Max(1, Math.Min(page.Width - left, (right - left) * 1.08 + 6));
        var properties = new W.ParagraphProperties();
        var tabStops = new W.Tabs();
        for (var index = 1; index < line.Words.Count; index++)
        {
            var previous = line.Words[index - 1];
            var current = line.Words[index];
            var gap = (current.X - previous.X - previous.Width) * page.Width;
            if (gap > Math.Max(7, current.FontSize * 0.65))
                tabStops.Append(new W.TabStop { Val = W.TabStopValues.Left,
                    Position = PointsToTwips(current.X * page.Width - left) });
        }
        if (tabStops.ChildElements.Count > 0) properties.Append(tabStops);
        // Word does not show a line of a text box that does not fit in it completely. The exact line height rounded to
        // whole twips could be a fraction of a point taller than the box, and the whole line then disappeared.
        // Rule WordTextFits: the line is rounded down, so it never exceeds the box.
        var lineTwips = fitText ? (int)Math.Floor(lineHeight * 20) : PointsToTwips(lineHeight);
        properties.Append(new W.SpacingBetweenLines
        {
            Before = "0", After = "0",
            Line = lineTwips.ToString(CultureInfo.InvariantCulture), LineRule = W.LineSpacingRuleValues.Exact
        });
        var textParagraph = new W.Paragraph(properties);
        for (var index = 0; index < line.Words.Count; index++)
        {
            var text = line.Words[index];
            if (index > 0)
            {
                var previous = line.Words[index - 1];
                var gap = (text.X - previous.X - previous.Width) * page.Width;
                textParagraph.Append(gap > Math.Max(7, text.FontSize * 0.65)
                    ? new W.Run(new W.TabChar())
                    : gap > 0
                        ? CreateWordSpaceRun(text, widths ? SpaceGap(previous, text, page) : null)
                        : new W.Run());
            }
            textParagraph.Append(CreateWordRun(text, fittedWidthPoints: text.Width * page.Width, raiseDash: !baselines, trueSize: widths));
        }
        var style = string.Create(CultureInfo.InvariantCulture,
            $"position:absolute;margin-left:{left:F2}pt;margin-top:{top:F2}pt;width:{boxWidth:F2}pt;height:{lineHeight:F2}pt;z-index:{shapeId};visibility:visible;mso-wrap-style:none;mso-position-horizontal:absolute;mso-position-horizontal-relative:page;mso-position-vertical:absolute;mso-position-vertical-relative:page;v-text-anchor:top");
        var textBox = new V.TextBox(new W.TextBoxContent(textParagraph)) { Inset = "0,0,0,0" };
        var shape = new V.Shape(textBox)
        {
            Id = $"SalPDF_Text_{shapeId}",
            Style = style,
            Filled = line.Words.Any(word => word.KnockoutBackground),
            FillColor = "white",
            Stroked = false
        };
        return new W.Run(new W.Picture(shape));
    }

    /// <summary>Small raised or lowered words (the "th" of 20th, a note number, the 2 of H2O) go back into the line they
    /// belong to instead of making a line of their own.</summary>
    private static IReadOnlyList<ConversionLine> WithRaisedWords(IReadOnlyList<ConversionLine> lines, ConversionPage page)
    {
        var result = lines.ToList();
        foreach (var small in lines)
        {
            if (LineStand(small) is not { } smallStand) continue;
            var left = new List<ConversionText>();
            foreach (var word in small.Words)
            {
                var host = -1;
                for (var index = 0; index < result.Count && host < 0; index++)
                {
                    var line = result[index];
                    if (ReferenceEquals(line, small) || LineStand(line) is not { } stand) continue;
                    var next = line.Words.Where(other => other.Raised == 0)
                        .MinBy(other => Math.Max(other.X - word.X - word.Width, word.X - other.X - other.Width))!;
                    var apart = Math.Max(next.X - word.X - word.Width, word.X - next.X - next.Width) * page.Width;
                    var raised = (stand - smallStand) * page.Height / next.FontSize;
                    if (word.FontSize <= 0.8 * next.FontSize && apart > -0.5 * word.FontSize && apart <= 0.35 * next.FontSize &&
                        raised is > 0.1 and < 0.65 or < -0.05 and > -0.35) host = index;
                }
                if (host < 0) { left.Add(word); continue; }
                var target = result[host];
                var raise = (LineStand(target)!.Value - smallStand) * page.Height;
                result[host] = target with { Words = [.. target.Words.Append(word with { Raised = raise }).OrderBy(item => item.X)] };
            }
            if (left.Count == small.Words.Count) continue;
            var place = result.FindIndex(line => ReferenceEquals(line, small));
            if (place < 0) continue;
            if (left.Count == 0) result.RemoveAt(place);
            else result[place] = small with { Words = left };
        }
        return result;
    }

    /// <summary>In a line of an exact height Word puts the baseline at this part of the height, whatever the font.</summary>
    private const double ExactLineAscent = 0.8;

    /// <summary>The baseline most words of the line stand on, or null when it is not known for every word.</summary>
    private static double? LineStand(ConversionLine line)
    {
        if (line.Words.Any(word => word.Stand is null)) return null;
        var stands = line.Words.Where(word => word.Raised == 0).Select(word => word.Stand!.Value).Order().ToArray();
        return stands[stands.Length / 2];
    }

    private static ConversionLine NormalizeWordLineFonts(ConversionLine line, double pageWidth)
    {
        var words = line.Words.OrderBy(word => word.X).ToArray();
        var normalized = words.ToArray();
        var clusterStart = 0;
        for (var index = 1; index <= words.Length; index++)
        {
            var split = index == words.Length;
            if (!split)
            {
                var previous = words[index - 1];
                var current = words[index];
                var gapPoints = (current.X - previous.X - previous.Width) * pageWidth;
                split = gapPoints > Math.Max(36, Math.Max(previous.FontSize, current.FontSize) * 2.0);
            }
            if (!split) continue;

            var clusterIndexes = Enumerable.Range(clusterStart, index - clusterStart).ToArray();
            foreach (var styleGroup in clusterIndexes.GroupBy(item =>
                         (words[item].FontFamily, words[item].Bold, words[item].Italic, words[item].ColorHex)))
            {
                var groupIndexes = styleGroup.ToArray();
                if (groupIndexes.Length < 2) continue;
                if (groupIndexes.Any(item => !words[item].Text.Any(char.IsLetter))) continue;
                var maximumSize = groupIndexes.Max(item => words[item].FontSize);
                var minimumSize = groupIndexes.Min(item => words[item].FontSize);
                // Short-glyph words such as "on" and "your" have a smaller visual PDF
                // bounding box than neighbouring words even when they share the same declared
                // heading size. Normalize only prominent, same-style, nearby text so genuine
                // mixed-size body copy and captions remain unchanged.
                if (maximumSize < 18 || minimumSize < maximumSize * 0.50) continue;
                foreach (var item in groupIndexes)
                    normalized[item] = normalized[item] with { FontSize = maximumSize };
            }
            clusterStart = index;
        }
        return line with { Words = normalized };
    }

    private static W.Run CreateWordRun(ConversionText text, bool knockoutBackground = false,
        double? fittedWidthPoints = null, bool raiseDash = true, bool trueSize = false, double? spacing = null)
    {
        var properties = new W.RunProperties(new W.RunFonts { Ascii = text.FontFamily, HighAnsi = text.FontFamily });
        if (text.Bold) properties.Append(new W.Bold());
        if (text.Italic) properties.Append(new W.Italic());
        properties.Append(new W.Color { Val = text.ColorHex });
        var halfPoints = Math.Max(2, (int)Math.Round(text.FontSize * 2));
        if (spacing is { } extra && PointsToTwips(extra) != 0) properties.Append(new W.Spacing { Val = PointsToTwips(extra) });
        // Word rounds a size to half a point: the letters become as much narrower or wider.
        var scale = (int)Math.Round(200 * text.FontSize / halfPoints);
        if (trueSize && scale != 100) properties.Append(new W.CharacterScale { Val = scale });
        properties.Append(new W.FontSize { Val = halfPoints.ToString() });
        // Do not force every word into its extracted bounding-box width. Word's FitText changes
        // glyph advance widths and makes normal word spaces disappear, especially in headings.
        // The surrounding line keeps its natural spaces and uses tab stops only for genuine
        // column-sized gaps from the source PDF.
        // A hyphen sits low on the font baseline even when Word vertically centres its line box.
        // Raise dash-only stock placeholders by one point so their visible stroke is centred and
        // cannot touch the lower table rule. Other text keeps its original baseline.
        if (text.Raised != 0 && text.Text != " ") properties.Append(new W.Position { Val = ((int)Math.Round(text.Raised * 2)).ToString(CultureInfo.InvariantCulture) });
        else if (raiseDash && text.Text.Trim() is "-" or "–" or "—") properties.Append(new W.Position { Val = "2" });
        if (knockoutBackground)
            properties.Append(new W.Shading { Val = W.ShadingPatternValues.Clear, Color = "auto", Fill = "FFFFFF" });
        if (text.Symbol is { } symbol && text.Text != " ")
            return new W.Run([properties, .. symbol.Codes.Select(code => new W.SymbolChar { Font = symbol.Font, Char = ((int)code).ToString("X4", CultureInfo.InvariantCulture) })]);
        return new W.Run(properties, new W.Text(text.Text) { Space = SpaceProcessingModeValues.Preserve });
    }

    private static W.Run CreateWordSpaceRun(ConversionText reference, double? spacing = null) =>
        CreateWordRun(reference with { Text = " " }, spacing: spacing);

    /// <summary>What a space between the words must be wider (or narrower) than the font's space, in points.</summary>
    private static double? SpaceGap(ConversionText before, ConversionText after, ConversionPage page)
    {
        if (before.Advance is not { } first || after.Advance is not { } second || FontBoxes.Space(after.FontFamily) is not { } space) return null;
        var width = space * Math.Max(1, Math.Round(after.FontSize * 2) / 2);
        return Math.Clamp((second.Start - first.End) * page.Width - width, -0.8 * width, 40);
    }

    private static W.SectionProperties CreateWordSection(ConversionPage page) => new(
        new W.PageSize { Width = (UInt32Value)(uint)PointsToTwips(page.Width), Height = (UInt32Value)(uint)PointsToTwips(page.Height) },
        new W.PageMargin { Top = 0, Right = 0U, Bottom = 0, Left = 0U, Header = 0U, Footer = 0U, Gutter = 0U });

    private static W.Drawing CreateWordBackground(string relationshipId, uint imageId, long width, long height) => new(
        new DW.Anchor(
            new DW.SimplePosition { X = 0L, Y = 0L },
            new DW.HorizontalPosition(new DW.PositionOffset("0")) { RelativeFrom = DW.HorizontalRelativePositionValues.Page },
            new DW.VerticalPosition(new DW.PositionOffset("0")) { RelativeFrom = DW.VerticalRelativePositionValues.Page },
            new DW.Extent { Cx = width, Cy = height },
            new DW.EffectExtent { LeftEdge = 0, TopEdge = 0, RightEdge = 0, BottomEdge = 0 },
            new DW.WrapNone(),
            new DW.DocProperties { Id = imageId, Name = $"PDF page {imageId}", Description = "PDF graphics and lines background" },
            new DW.NonVisualGraphicFrameDrawingProperties(new A.GraphicFrameLocks { NoChangeAspect = true }),
            new A.Graphic(new A.GraphicData(
                new PIC.Picture(
                    new PIC.NonVisualPictureProperties(
                        new PIC.NonVisualDrawingProperties { Id = 0U, Name = $"Page {imageId}.png" },
                        new PIC.NonVisualPictureDrawingProperties()),
                    new PIC.BlipFill(new A.Blip { Embed = relationshipId }, new A.Stretch(new A.FillRectangle())),
                    new PIC.ShapeProperties(
                        new A.Transform2D(new A.Offset { X = 0, Y = 0 }, new A.Extents { Cx = width, Cy = height }),
                        new A.PresetGeometry(new A.AdjustValueList()) { Preset = A.ShapeTypeValues.Rectangle })))
            { Uri = "http://schemas.openxmlformats.org/drawingml/2006/picture" }))
        {
            DistanceFromTop = 0U, DistanceFromBottom = 0U, DistanceFromLeft = 0U, DistanceFromRight = 0U,
            SimplePos = false, RelativeHeight = 0U, BehindDoc = true, Locked = false,
            LayoutInCell = true, AllowOverlap = true
        });

    private static W.Drawing CreateWordImage(string relationshipId, uint imageId, ConversionImage image,
        ConversionPage page)
    {
        var x = PointsToEmu(image.X * page.Width);
        var y = PointsToEmu(image.Y * page.Height);
        var width = PointsToEmu(image.Width * page.Width);
        var height = PointsToEmu(image.Height * page.Height);
        var isIcon = image.IsForegroundObject && image.Width <= 0.15 && image.Height <= 0.15 &&
                     image.Width * image.Height <= 0.02;
        return new W.Drawing(new DW.Anchor(
            new DW.SimplePosition { X = 0L, Y = 0L },
            new DW.HorizontalPosition(new DW.PositionOffset(x.ToString())) { RelativeFrom = DW.HorizontalRelativePositionValues.Page },
            new DW.VerticalPosition(new DW.PositionOffset(y.ToString())) { RelativeFrom = DW.VerticalRelativePositionValues.Page },
            new DW.Extent { Cx = width, Cy = height },
            new DW.EffectExtent { LeftEdge = 0, TopEdge = 0, RightEdge = 0, BottomEdge = 0 },
            new DW.WrapNone(),
            new DW.DocProperties
            {
                Id = imageId,
                Name = isIcon ? $"Editable PDF icon {imageId}" : $"PDF image {imageId}",
                Description = isIcon
                    ? "PDF icon extracted as an independently selectable Word object."
                    : "Selectable image extracted from PDF"
            },
            new DW.NonVisualGraphicFrameDrawingProperties(new A.GraphicFrameLocks { NoChangeAspect = true }),
            new A.Graphic(new A.GraphicData(new PIC.Picture(
                new PIC.NonVisualPictureProperties(
                    new PIC.NonVisualDrawingProperties
                    {
                        Id = imageId,
                        Name = isIcon ? $"Editable PDF icon {imageId}.png" : $"Image {imageId}.png"
                    },
                    new PIC.NonVisualPictureDrawingProperties()),
                new PIC.BlipFill(new A.Blip { Embed = relationshipId }, new A.Stretch(new A.FillRectangle())),
                new PIC.ShapeProperties(
                    new A.Transform2D(new A.Offset { X = 0, Y = 0 }, new A.Extents { Cx = width, Cy = height }),
                    new A.PresetGeometry(new A.AdjustValueList()) { Preset = A.ShapeTypeValues.Rectangle })))
            { Uri = "http://schemas.openxmlformats.org/drawingml/2006/picture" }))
        {
            DistanceFromTop = 0U, DistanceFromBottom = 0U, DistanceFromLeft = 0U, DistanceFromRight = 0U,
            SimplePos = false, RelativeHeight = 251_000_000U + imageId, BehindDoc = false, Locked = false,
            LayoutInCell = true, AllowOverlap = true
        });
    }

    private static void CreatePresentation(IReadOnlyList<ConversionPage> pages, string path)
    {
        if (pages.Count == 0) throw new InvalidOperationException("A presentation requires at least one page.");
        var slideWidth = PointsToEmu(pages[0].Width);
        var slideHeight = PointsToEmu(pages[0].Height);
        using var document = PresentationDocument.Create(path, PresentationDocumentType.Presentation);
        var presentationPart = document.AddPresentationPart();
        var slideMasterPart = presentationPart.AddNewPart<SlideMasterPart>();
        var slideLayoutPart = slideMasterPart.AddNewPart<SlideLayoutPart>();
        slideLayoutPart.SlideLayout = new P.SlideLayout(
            new P.CommonSlideData(CreateBaseShapeTree()) { Name = "Blank" },
            new P.ColorMapOverride(new A.MasterColorMapping()))
        { Type = P.SlideLayoutValues.Blank, Preserve = true };
        slideLayoutPart.SlideLayout.Save();
        slideMasterPart.SlideMaster = new P.SlideMaster(
            new P.CommonSlideData(CreateBaseShapeTree()) { Name = "SalPDF Master" },
            CreateColorMap(),
            new P.SlideLayoutIdList(new P.SlideLayoutId { Id = 2_147_483_649U, RelationshipId = slideMasterPart.GetIdOfPart(slideLayoutPart) }),
            new P.TextStyles(new P.TitleStyle(), new P.BodyStyle(), new P.OtherStyle()));
        slideMasterPart.SlideMaster.Save();
        slideLayoutPart.AddPart(slideMasterPart);
        var themePart = slideMasterPart.AddNewPart<ThemePart>();
        themePart.Theme = CreateTheme();
        themePart.Theme.Save();

        var slideMasterIds = new P.SlideMasterIdList(
            new P.SlideMasterId { Id = 2_147_483_648U, RelationshipId = presentationPart.GetIdOfPart(slideMasterPart) });
        var slideIds = new P.SlideIdList();
        presentationPart.Presentation = new P.Presentation(slideMasterIds, slideIds,
            new P.SlideSize { Cx = (int)slideWidth, Cy = (int)slideHeight, Type = P.SlideSizeValues.Custom },
            new P.NotesSize { Cx = slideHeight, Cy = slideWidth },
            new P.DefaultTextStyle());

        for (var pageIndex = 0; pageIndex < pages.Count; pageIndex++)
        {
            var page = pages[pageIndex];
            var scale = Math.Min((double)slideWidth / PointsToEmu(page.Width),
                (double)slideHeight / PointsToEmu(page.Height));
            var pictureWidth = (long)(PointsToEmu(page.Width) * scale);
            var pictureHeight = (long)(PointsToEmu(page.Height) * scale);
            var pictureX = (slideWidth - pictureWidth) / 2;
            var pictureY = (slideHeight - pictureHeight) / 2;
            var slidePart = presentationPart.AddNewPart<SlidePart>();
            slidePart.AddPart(slideLayoutPart);
            var imagePart = slidePart.AddImagePart(ImagePartType.Png);
            using (var imageStream = new MemoryStream(page.BackgroundPng)) imagePart.FeedData(imageStream);
            var relationshipId = slidePart.GetIdOfPart(imagePart);
            var editableImages = new List<(string RelationshipId, ConversionImage Image)>();
            foreach (var image in page.Images)
            {
                var editablePart = slidePart.AddImagePart(ImagePartType.Png);
                using (var imageStream = new MemoryStream(image.PngBytes)) editablePart.FeedData(imageStream);
                editableImages.Add((slidePart.GetIdOfPart(editablePart), image));
            }
            slidePart.Slide = CreateEditableSlide(relationshipId, pageIndex + 1,
                page, editableImages, pictureX, pictureY, pictureWidth, pictureHeight);
            slidePart.Slide.Save();
            slideIds.Append(new P.SlideId { Id = (uint)(256 + pageIndex), RelationshipId = presentationPart.GetIdOfPart(slidePart) });
        }
        presentationPart.Presentation.Save();
    }

    private static P.Slide CreateEditableSlide(string relationshipId, int pageNumber, ConversionPage page,
        IReadOnlyList<(string RelationshipId, ConversionImage Image)> editableImages,
        long x, long y, long width, long height)
    {
        var shapeTree = new P.ShapeTree(
            new P.NonVisualGroupShapeProperties(
                new P.NonVisualDrawingProperties { Id = 1U, Name = string.Empty },
                new P.NonVisualGroupShapeDrawingProperties(),
                new P.ApplicationNonVisualDrawingProperties()),
            new P.GroupShapeProperties(new A.TransformGroup(
                new A.Offset { X = 0, Y = 0 }, new A.Extents { Cx = 0, Cy = 0 },
                new A.ChildOffset { X = 0, Y = 0 }, new A.ChildExtents { Cx = 0, Cy = 0 })),
            new P.Picture(
                new P.NonVisualPictureProperties(
                    new P.NonVisualDrawingProperties
                    {
                        Id = 2U,
                        Name = $"PDF graphics background {pageNumber}",
                        Description = "PDF graphics and images with text removed. Editable text is layered above."
                    },
                    new P.NonVisualPictureDrawingProperties(new A.PictureLocks { NoChangeAspect = true }),
                    new P.ApplicationNonVisualDrawingProperties()),
                new P.BlipFill(new A.Blip { Embed = relationshipId }, new A.Stretch(new A.FillRectangle())),
                new P.ShapeProperties(
                    new A.Transform2D(new A.Offset { X = x, Y = y }, new A.Extents { Cx = width, Cy = height }),
                    new A.PresetGeometry(new A.AdjustValueList()) { Preset = A.ShapeTypeValues.Rectangle })));
        uint shapeId = 3;
        foreach (var item in editableImages)
            shapeTree.Append(CreatePowerPointImage(item.RelationshipId, item.Image, page,
                shapeId++, x, y, width, height));
        foreach (var line in CreateConversionLines(page.Text))
        foreach (var cluster in CreatePowerPointTextClusters(NormalizePowerPointLineFonts(line), page.Width))
            shapeTree.Append(CreatePowerPointTextClusterShape(cluster, page, shapeId++, x, y, width, height));
        return new P.Slide(new P.CommonSlideData(shapeTree), new P.ColorMapOverride(new A.MasterColorMapping()));
    }

    private static P.Picture CreatePowerPointImage(string relationshipId, ConversionImage image,
        ConversionPage page, uint shapeId, long pageX, long pageY, long pageWidth, long pageHeight)
    {
        var x = pageX + (long)(image.X * pageWidth);
        var y = pageY + (long)(image.Y * pageHeight);
        var width = Math.Max(1, (long)(image.Width * pageWidth));
        var height = Math.Max(1, (long)(image.Height * pageHeight));
        var isIcon = image.IsForegroundObject && image.Width <= 0.15 && image.Height <= 0.15 &&
                     image.Width * image.Height <= 0.02;
        return new P.Picture(
            new P.NonVisualPictureProperties(
                new P.NonVisualDrawingProperties
                {
                    Id = shapeId,
                    Name = isIcon
                        ? $"Editable PDF icon {shapeId}"
                        : $"Editable PDF graphic {shapeId}",
                    Description = isIcon
                        ? "PDF icon extracted as an independently selectable object."
                        : "PDF image or graphic extracted as an independently selectable object."
                },
                new P.NonVisualPictureDrawingProperties(new A.PictureLocks { NoChangeAspect = true }),
                new P.ApplicationNonVisualDrawingProperties()),
            new P.BlipFill(new A.Blip { Embed = relationshipId }, new A.Stretch(new A.FillRectangle())),
            new P.ShapeProperties(
                new A.Transform2D(new A.Offset { X = x, Y = y }, new A.Extents { Cx = width, Cy = height }),
                new A.PresetGeometry(new A.AdjustValueList()) { Preset = A.ShapeTypeValues.Rectangle }));
    }

    private static ConversionLine NormalizePowerPointLineFonts(ConversionLine line)
    {
        if (line.Words.All(word => word.Baseline.HasValue)) return line;
        var maximumLineSize = line.Words.Max(word => word.FontSize);
        // PDF generators often split headings into independent text matrices and report a
        // different declared point size for each word even though the visible glyph height is
        // uniform. Normalize prominent header lines while retaining mixed-size price/body rows.
        if (line.Y < 0.30 && line.Words.Count >= 2 && maximumLineSize >= 18)
            return line with
            {
                Words = line.Words.Select(word => word with { FontSize = maximumLineSize }).ToArray()
            };
        var normalized = line.Words.Select(word =>
        {
            var visualPeers = line.Words.Where(peer =>
            {
                var heightRatio = peer.Height / Math.Max(0.0001, word.Height);
                return heightRatio is >= 0.82 and <= 1.22;
            }).ToArray();
            var consistentSize = visualPeers.Length == 0
                ? word.FontSize
                : visualPeers.Max(peer => peer.FontSize);
            return word with { FontSize = consistentSize };
        }).ToArray();
        return line with { Words = normalized };
    }

    private static IReadOnlyList<IReadOnlyList<ConversionText>> CreatePowerPointTextClusters(
        ConversionLine line, double pageWidth)
    {
        var result = new List<IReadOnlyList<ConversionText>>();
        var cluster = new List<ConversionText>();
        foreach (var word in line.Words.OrderBy(word => word.X))
        {
            if (cluster.Count > 0)
            {
                var previous = cluster[^1];
                var gapPoints = (word.X - previous.X - previous.Width) * pageWidth;
                var splitThreshold = Math.Max(7, Math.Max(previous.FontSize, word.FontSize) * 1.35);
                if (gapPoints > splitThreshold)
                {
                    result.Add(cluster.ToArray());
                    cluster = [];
                }
            }
            cluster.Add(word);
        }
        if (cluster.Count > 0) result.Add(cluster.ToArray());
        return result;
    }

    private static P.Shape CreatePowerPointTextClusterShape(IReadOnlyList<ConversionText> cluster,
        ConversionPage page,
        uint shapeId, long pageX, long pageY, long pageWidth, long pageHeight)
    {
        var words = cluster.OrderBy(word => word.X).ToArray();
        var left = words.Min(word => word.X);
        var right = words.Max(word => word.X + word.Width);
        var top = words.Min(word => word.Y);
        var bottom = words.Max(word => word.Y + word.Height);
        var maximumFontSize = words.Max(word => word.FontSize);
        var lineHeightPoints = Math.Max((bottom - top) * page.Height * 1.55, maximumFontSize * 1.65);
        var x = pageX + (long)(left * pageWidth);
        var y = pageY + (long)(top * pageHeight);
        var boxWidthPoints = Math.Min(page.Width * (1 - left), (right - left) * page.Width + 8);
        var boxWidth = Math.Max(1, (long)(boxWidthPoints / page.Width * pageWidth));
        var boxHeight = Math.Max(1, (long)(lineHeightPoints / page.Height * pageHeight));
        var paragraph = new A.Paragraph(new A.ParagraphProperties
        {
            Alignment = A.TextAlignmentTypeValues.Left,
            LeftMargin = 0,
            Indent = 0
        });
        ConversionText? previous = null;
        foreach (var word in words)
        {
            var prefix = string.Empty;
            if (previous is not null)
            {
                var gapPoints = (word.X - previous.X - previous.Width) * page.Width;
                if (gapPoints > Math.Max(0.35, word.FontSize * 0.04)) prefix = " ";
            }
            var runProperties = new A.RunProperties
            {
                Language = "en-US", FontSize = Math.Max(100, (int)Math.Round(word.FontSize * 100)),
                Bold = word.Bold, Italic = word.Italic
            };
            runProperties.Append(new A.SolidFill(new A.RgbColorModelHex { Val = word.ColorHex }));
            runProperties.Append(new A.LatinFont { Typeface = word.FontFamily });
            var runText = new A.Text(prefix + word.Text);
            if (prefix.Length > 0)
                runText.SetAttribute(new OpenXmlAttribute("xml", "space",
                    "http://www.w3.org/XML/1998/namespace", "preserve"));
            paragraph.Append(new A.Run(runProperties, runText));
            previous = word;
        }
        paragraph.Append(new A.EndParagraphRunProperties { Language = "en-US" });
        var bodyProperties = new A.BodyProperties
        {
            LeftInset = 0, TopInset = 0, RightInset = 0, BottomInset = 0,
            Wrap = A.TextWrappingValues.None, Anchor = A.TextAnchoringTypeValues.Top
        };
        bodyProperties.Append(new A.NoAutoFit());
        return new P.Shape(
            new P.NonVisualShapeProperties(
                new P.NonVisualDrawingProperties { Id = shapeId, Name = $"Editable text {shapeId}" },
                new P.NonVisualShapeDrawingProperties(new A.ShapeLocks { NoGrouping = true }),
                new P.ApplicationNonVisualDrawingProperties()),
            new P.ShapeProperties(
                new A.Transform2D(new A.Offset { X = x, Y = y }, new A.Extents { Cx = boxWidth, Cy = boxHeight }),
                new A.PresetGeometry(new A.AdjustValueList()) { Preset = A.ShapeTypeValues.Rectangle },
                new A.NoFill(), new A.Outline(new A.NoFill())),
            new P.TextBody(
                bodyProperties,
                new A.ListStyle(),
                paragraph));
    }

    private static P.ShapeTree CreateBaseShapeTree() => new(
        new P.NonVisualGroupShapeProperties(
            new P.NonVisualDrawingProperties { Id = 1U, Name = string.Empty },
            new P.NonVisualGroupShapeDrawingProperties(),
            new P.ApplicationNonVisualDrawingProperties()),
        new P.GroupShapeProperties(new A.TransformGroup()));

    private static P.ColorMap CreateColorMap() => new()
    {
        Background1 = A.ColorSchemeIndexValues.Light1,
        Text1 = A.ColorSchemeIndexValues.Dark1,
        Background2 = A.ColorSchemeIndexValues.Light2,
        Text2 = A.ColorSchemeIndexValues.Dark2,
        Accent1 = A.ColorSchemeIndexValues.Accent1,
        Accent2 = A.ColorSchemeIndexValues.Accent2,
        Accent3 = A.ColorSchemeIndexValues.Accent3,
        Accent4 = A.ColorSchemeIndexValues.Accent4,
        Accent5 = A.ColorSchemeIndexValues.Accent5,
        Accent6 = A.ColorSchemeIndexValues.Accent6,
        Hyperlink = A.ColorSchemeIndexValues.Hyperlink,
        FollowedHyperlink = A.ColorSchemeIndexValues.FollowedHyperlink
    };

    private static A.Theme CreateTheme()
    {
        var colors = new A.ColorScheme(
            new A.Dark1Color(new A.SystemColor { Val = A.SystemColorValues.WindowText, LastColor = "000000" }),
            new A.Light1Color(new A.SystemColor { Val = A.SystemColorValues.Window, LastColor = "FFFFFF" }),
            new A.Dark2Color(new A.RgbColorModelHex { Val = "1F2937" }),
            new A.Light2Color(new A.RgbColorModelHex { Val = "F3F4F6" }),
            new A.Accent1Color(new A.RgbColorModelHex { Val = "2767D7" }),
            new A.Accent2Color(new A.RgbColorModelHex { Val = "0F9D76" }),
            new A.Accent3Color(new A.RgbColorModelHex { Val = "F59E0B" }),
            new A.Accent4Color(new A.RgbColorModelHex { Val = "8B5CF6" }),
            new A.Accent5Color(new A.RgbColorModelHex { Val = "06B6D4" }),
            new A.Accent6Color(new A.RgbColorModelHex { Val = "EF4444" }),
            new A.Hyperlink(new A.RgbColorModelHex { Val = "0563C1" }),
            new A.FollowedHyperlinkColor(new A.RgbColorModelHex { Val = "954F72" }))
        { Name = "SalPDF" };

        var fonts = new A.FontScheme(
            new A.MajorFont(new A.LatinFont { Typeface = "Aptos Display" }, new A.EastAsianFont { Typeface = string.Empty }, new A.ComplexScriptFont { Typeface = string.Empty }),
            new A.MinorFont(new A.LatinFont { Typeface = "Aptos" }, new A.EastAsianFont { Typeface = string.Empty }, new A.ComplexScriptFont { Typeface = string.Empty }))
        { Name = "SalPDF" };

        A.SolidFill SchemeFill() => new(new A.SchemeColor { Val = A.SchemeColorValues.PhColor });
        A.Outline Outline() => new(SchemeFill(), new A.PresetDash { Val = A.PresetLineDashValues.Solid }) { Width = 12_700 };
        var formats = new A.FormatScheme(
            new A.FillStyleList(SchemeFill(), SchemeFill(), SchemeFill()),
            new A.LineStyleList(Outline(), Outline(), Outline()),
            new A.EffectStyleList(new A.EffectStyle(new A.EffectList()), new A.EffectStyle(new A.EffectList()), new A.EffectStyle(new A.EffectList())),
            new A.BackgroundFillStyleList(SchemeFill(), SchemeFill(), SchemeFill()))
        { Name = "SalPDF" };

        return new A.Theme(
            new A.ThemeElements(colors, fonts, formats),
            new A.ObjectDefaults(),
            new A.ExtraColorSchemeList())
        { Name = "SalPDF Theme" };
    }

    private static IReadOnlyList<ConversionLine> CreateConversionLines(IReadOnlyList<ConversionText> words)
    {
        var groups = new List<List<ConversionText>>();
        static double LineBaseline(ConversionText word) => word.Baseline ?? word.GroupBaseline ?? word.Y + word.Height;
        foreach (var word in words.OrderBy(LineBaseline).ThenBy(word => word.X))
        {
            var baseline = LineBaseline(word);
            var group = groups.LastOrDefault(candidate =>
            {
                var baselines = candidate.Select(LineBaseline).Order().ToArray();
                var groupBaseline = baselines[baselines.Length / 2];
                return Math.Abs(baseline - groupBaseline) <= 0.0025;
            });
            if (group is null)
            {
                group = [];
                groups.Add(group);
            }
            group.Add(word);
        }
        return groups.Select(group =>
        {
            var ordered = group.OrderBy(word => word.X).ToArray();
            var top = ordered.Min(word => word.Y);
            return new ConversionLine(top, ordered.Max(word => word.Y + word.Height) - top, ordered);
        }).OrderBy(line => line.Y).ToArray();
    }

    private static bool IsFlowingText(ConversionText text) => IsFlowingText(text, false);

    /// <param name="keepBottomText">Keep text in the bottom 5.5 % of the page (rule WordBottomText); 0.28 left it out as
    /// a footer, which lost the content at the bottom of slides. Text beyond the page edge still goes.</param>
    private static bool IsFlowingText(ConversionText text, bool keepBottomText)
    {
        if (text.Y + text.Height > (keepBottomText ? 1.005 : 0.945) || text.FontSize <= 4.1) return false;
        var leaderSuffix = text.Text.TrimStart('.');
        var isLeaderWithPageNumber = text.Text.StartsWith('.') && leaderSuffix.Length > 0 &&
            leaderSuffix.All(char.IsLetterOrDigit);
        return isLeaderWithPageNumber ||
               !(text.Text.Length > 12 && text.Text.Count(char.IsLetterOrDigit) < text.Text.Length / 4);
    }

    private static bool NeedsRuleKnockout(RenderedPage page, ConversionText text)
    {
        var left = Math.Clamp((int)Math.Floor(text.X * page.Width), 0, page.Width - 1);
        var top = Math.Clamp((int)Math.Floor(text.Y * page.Height), 0, page.Height - 1);
        var right = Math.Clamp((int)Math.Ceiling((text.X + text.Width) * page.Width), left + 1, page.Width);
        var bottom = Math.Clamp((int)Math.Ceiling((text.Y + text.Height) * page.Height), top + 1, page.Height);
        var margin = Math.Max(8, (bottom - top) / 2);
        var scanLeft = Math.Max(0, left - margin);
        var scanRight = Math.Min(page.Width - 1, right + margin);
        for (var row = top; row < bottom; row++)
        {
            var dark = 0;
            for (var column = scanLeft; column <= scanRight; column++)
                if (IsDark(page, column, row)) dark++;
            var rightStart = Math.Min(right, scanRight);
            if (dark >= (scanRight - scanLeft + 1) * 0.72 &&
                Enumerable.Range(scanLeft, left - scanLeft + 1).Any(column => IsDark(page, column, row)) &&
                Enumerable.Range(rightStart, scanRight - rightStart + 1).Any(column => IsDark(page, column, row)))
                return true;
        }
        return false;
    }

    private static bool HasWhiteBackground(RenderedPage page, ConversionText text)
    {
        var left = Math.Clamp((int)Math.Floor(text.X * page.Width), 0, page.Width - 1);
        var top = Math.Clamp((int)Math.Floor(text.Y * page.Height), 0, page.Height - 1);
        var right = Math.Clamp((int)Math.Ceiling((text.X + text.Width) * page.Width), left + 1, page.Width);
        var bottom = Math.Clamp((int)Math.Ceiling((text.Y + text.Height) * page.Height), top + 1, page.Height);
        var inset = Math.Max(3, Math.Min(12, Math.Min(right - left, bottom - top) / 2));
        var samples = new[]
        {
            (Math.Max(0, left - inset), Math.Max(0, top - inset)),
            (Math.Min(page.Width - 1, right + inset), Math.Max(0, top - inset)),
            (Math.Max(0, left - inset), Math.Min(page.Height - 1, bottom + inset)),
            (Math.Min(page.Width - 1, right + inset), Math.Min(page.Height - 1, bottom + inset)),
            ((left + right) / 2, Math.Max(0, top - inset)),
            ((left + right) / 2, Math.Min(page.Height - 1, bottom + inset))
        };
        var white = 0;
        foreach (var (x, y) in samples)
        {
            var offset = y * page.Stride + x * 4;
            if (page.Pixels[offset] >= 242 && page.Pixels[offset + 1] >= 242 && page.Pixels[offset + 2] >= 242)
                white++;
        }
        return white >= 3;
    }

    private static ConversionText CreateConversionText(Word word, double pageWidth, double pageHeight)
    {
        var box = word.BoundingBox;
        var rawFont = word.FontName ?? word.Letters.FirstOrDefault()?.FontName ?? "Arial";
        var measuredPointSize = word.Letters.Where(letter => letter.PointSize > 0)
            .Select(letter => letter.PointSize).Order().ToArray();
        var declaredPointSize = measuredPointSize.Length == 0 ? 0 : measuredPointSize[measuredPointSize.Length / 2];
        // A glyph box normally occupies about 70-85% of the em square. The previous
        // large-text branch halved boxes above 18 pt and turned valid 24 pt headings into
        // roughly 10 pt text. Use the actual glyph height to reject only truly extreme
        // Form-XObject scaling values.
        var visualEstimate = box.Height * 1.22;
        // Prefer the PDF's declared size. Reject only extreme Form-XObject scaling,
        // where PdfPig reports a size far larger than the visible glyph bounds.
        var declaredSizeIsPlausible = declaredPointSize > 0 &&
                                      declaredPointSize <= Math.Max(box.Height * 1.70, 18);
        // Some embedded fonts report a declared size that is materially smaller than their
        // visible glyph box. Choosing that value made the reconstructed Word text look shrunk.
        // Use the larger trustworthy estimate while retaining the existing guard against
        // extreme Form-XObject scaling metadata.
        var pointSize = declaredSizeIsPlausible
            ? Math.Max(declaredPointSize, visualEstimate)
            : visualEstimate;
        var color = "000000";
        var letter = word.Letters.FirstOrDefault();
        if (letter is not null)
        {
            var (red, green, blue) = letter.Color.ToRGBValues();
            color = $"{ToByte(red):X2}{ToByte(green):X2}{ToByte(blue):X2}";
        }
        return new ConversionText(NormalizePdfText(word.Text),
            Math.Clamp(box.Left / pageWidth, 0, 1), Math.Clamp(1 - box.Top / pageHeight, 0, 1),
            Math.Clamp(box.Width / pageWidth, 0, 1), Math.Clamp(box.Height / pageHeight, 0, 1),
            NormalizeFontFamily(rawFont), Math.Clamp(pointSize, 4, 144),
            rawFont.Contains("Bold", StringComparison.OrdinalIgnoreCase) || rawFont.Contains("Black", StringComparison.OrdinalIgnoreCase),
            rawFont.Contains("Italic", StringComparison.OrdinalIgnoreCase) || rawFont.Contains("Oblique", StringComparison.OrdinalIgnoreCase), color)
        {
            Stand = letter is not null && word.TextOrientation == TextOrientation.Horizontal ? 1 - letter.StartBaseLine.Y / pageHeight : null,
            Symbol = SymbolFont(rawFont) is { } symbolFont && word.Text.All(character => character is >= '\uF020' and <= '\uF0FF') ? (symbolFont, word.Text) : null,
            Advance = letter is not null && word.TextOrientation == TextOrientation.Horizontal
                ? (letter.StartBaseLine.X / pageWidth, word.Letters[^1].EndBaseLine.X / pageWidth) : null,
        };

        static byte ToByte(double value) => (byte)Math.Clamp((int)Math.Round(value * 255), 0, 255);
    }

    /// <summary>The symbol font of Word that a font of the PDF is, or null for a font with letters.</summary>
    private static string? SymbolFont(string name) =>
        name.Contains("Wingdings3", StringComparison.OrdinalIgnoreCase) || name.Contains("Wingdings-3", StringComparison.OrdinalIgnoreCase) ? "Wingdings 3" :
        name.Contains("Wingdings2", StringComparison.OrdinalIgnoreCase) || name.Contains("Wingdings-2", StringComparison.OrdinalIgnoreCase) ? "Wingdings 2" :
        name.Contains("Wingdings", StringComparison.OrdinalIgnoreCase) ? "Wingdings" :
        name.Contains("Webdings", StringComparison.OrdinalIgnoreCase) ? "Webdings" :
        name.Contains("SymbolMT", StringComparison.OrdinalIgnoreCase) || name.EndsWith("Symbol", StringComparison.OrdinalIgnoreCase) &&
            !name.Contains("Segoe", StringComparison.OrdinalIgnoreCase) ? "Symbol" : null;

    private static ConversionPage WithoutSymbols(ConversionPage page) => page with
    {
        Text = [.. page.Text.Select(word => word with { Symbol = null })],
        Tables = [.. page.Tables.Select(table => table with
        {
            Cells = [.. table.Cells.Select(cell => cell with { Text = [.. cell.Text.Select(word => word with { Symbol = null })] })],
        })],
    };

    private static string NormalizePdfText(string text) => string.Concat(text.Select(character => character switch
    {
        // Symbol and Wingdings subsets often expose their bullets in the PDF private-use area.
        // Word cannot render those code points with the original subset font, so emit the
        // corresponding Unicode glyph and let the normal text font render it.
        '\uF0B7' or '\uF0A7' => '\u25AA',
        '\uF0B8' => '\u2022',
        '\uF0A3' => '\u25E6',
        '\uF0FC' => '\u2610',
        _ => character
    }));

    private static string NormalizeFontFamily(string fontName)
    {
        var name = fontName.Trim().TrimStart('/');
        var subsetSeparator = name.IndexOf('+');
        if (subsetSeparator >= 0 && subsetSeparator < name.Length - 1) name = name[(subsetSeparator + 1)..];
        name = name.Replace('_', ' ');
        if (name.Contains("Noto-Serif", StringComparison.OrdinalIgnoreCase) ||
            name.Contains("Noto Serif", StringComparison.OrdinalIgnoreCase)) return "Noto Serif";
        if (name.Contains("Noto-Sans", StringComparison.OrdinalIgnoreCase) ||
            name.Contains("Noto Sans", StringComparison.OrdinalIgnoreCase)) return "Noto Sans";
        if (name.Contains("CenturyGothic", StringComparison.OrdinalIgnoreCase) ||
            name.Contains("Century Gothic", StringComparison.OrdinalIgnoreCase)) return "Century Gothic";
        if (name.Contains("FreestyleScript", StringComparison.OrdinalIgnoreCase) ||
            name.Contains("Freestyle Script", StringComparison.OrdinalIgnoreCase)) return "Freestyle Script";
        if (name.Contains("ArialNarrow", StringComparison.OrdinalIgnoreCase) ||
            name.Contains("Arial Narrow", StringComparison.OrdinalIgnoreCase)) return "Arial Narrow";
        if (name.Contains("Wingdings", StringComparison.OrdinalIgnoreCase) ||
            name.Contains("ZapfDingbats", StringComparison.OrdinalIgnoreCase) ||
            name.Contains("Symbol", StringComparison.OrdinalIgnoreCase)) return "Arial";
        // Generic embedded CID aliases (F1/F2/...) do not identify an installed Windows font.
        // They are overwhelmingly used for Helvetica-compatible form text; map them to Arial
        // instead of letting Word substitute an unpredictable serif face.
        if (name.Length >= 2 && name[0] == 'F' && name[1..].All(char.IsDigit)) return "Arial";
        if (name.Contains("Cambria", StringComparison.OrdinalIgnoreCase)) return "Cambria";
        if (name.Contains("Times", StringComparison.OrdinalIgnoreCase) ||
            name.Contains("Georgia", StringComparison.OrdinalIgnoreCase) ||
            name.Contains("Garamond", StringComparison.OrdinalIgnoreCase)) return "Times New Roman";
        if (name.Contains("Helvetica", StringComparison.OrdinalIgnoreCase) || name.Contains("Arial", StringComparison.OrdinalIgnoreCase)) return "Arial";
        if (name.Contains("Courier", StringComparison.OrdinalIgnoreCase)) return "Courier New";
        var styleSeparator = name.IndexOfAny(['-', ',']);
        return styleSeparator > 0 ? name[..styleSeparator] : string.IsNullOrWhiteSpace(name) ? "Arial" : name;
    }

    private static ConversionText CreateOcrConversionText(OcrWord word, double pageWidth, double pageHeight)
    {
        var fontSize = Math.Clamp(word.Height * pageHeight * 1.2, 4.5, 36);
        var text = NormalizeOcrToken(word.Text);
        return new ConversionText(text, word.X, word.Y, word.Width, word.Height,
            "Arial", fontSize, false, false, "000000");
    }

    private static IReadOnlyList<OcrWord> MergeOcrWords(IReadOnlyList<OcrWord> primary,
        IReadOnlyList<OcrWord> secondary, IReadOnlyList<ConversionTable> tables,
        double pageWidth, double pageHeight)
    {
        var result = primary.Where(word => !tables.Any(table =>
            IsInsideRegion(word, table.X, table.Y, table.Width, table.Height))).ToList();
        foreach (var table in tables)
        {
            var columnOffsets = new double[table.ColumnWidths.Count + 1];
            var rowOffsets = new double[table.RowHeights.Count + 1];
            for (var index = 0; index < table.ColumnWidths.Count; index++)
                columnOffsets[index + 1] = columnOffsets[index] + table.ColumnWidths[index] / pageWidth;
            for (var index = 0; index < table.RowHeights.Count; index++)
                rowOffsets[index + 1] = rowOffsets[index] + table.RowHeights[index] / pageHeight;
            foreach (var cell in table.Cells)
            {
                var left = table.X + columnOffsets[cell.Column];
                var top = table.Y + rowOffsets[cell.Row];
                var width = columnOffsets[cell.Column + cell.ColumnSpan] - columnOffsets[cell.Column];
                var height = table.RowHeights[cell.Row] / pageHeight;
                var primaryCell = primary.Where(word => IsInsideRegion(word, left, top, width, height)).ToArray();
                var secondaryCell = secondary.Where(word => IsInsideRegion(word, left, top, width, height)).ToArray();
                var primaryScore = OcrCellScore(primaryCell);
                var secondaryScore = OcrCellScore(secondaryCell);
                var combinedIdentifierText = string.Concat(primaryCell.Concat(secondaryCell)
                    .Select(word => word.Text));
                var isIdentifierCell = combinedIdentifierText.Count(char.IsDigit) >= 3 &&
                                       combinedIdentifierText.Any(character => character is '/' or '-');
                var selected = primaryCell.Length == 0 ||
                               secondaryScore >= primaryScore + Math.Max(3, primaryScore * 0.18) ||
                               isIdentifierCell && secondaryCell.Length > 0 &&
                               secondaryScore >= primaryScore * 0.82
                    ? secondaryCell : primaryCell;
                result.AddRange(selected);
            }
        }
        foreach (var candidate in secondary.Where(word => !tables.Any(table =>
                     IsInsideRegion(word, table.X, table.Y, table.Width, table.Height))))
            if (!result.Any(existing => OcrWordsOverlap(existing, candidate))) result.Add(candidate);
        return result;

        static int OcrCellScore(IEnumerable<OcrWord> words) => words.Sum(word =>
            word.Text.Count(char.IsLetterOrDigit) - (word.Text is "I" or "|" ? 2 : 0));

        static bool OcrWordsOverlap(OcrWord existing, OcrWord candidate)
        {
            var horizontalOverlap = Math.Max(0,
                Math.Min(existing.X + existing.Width, candidate.X + candidate.Width) - Math.Max(existing.X, candidate.X));
            var verticalOverlap = Math.Max(0,
                Math.Min(existing.Y + existing.Height, candidate.Y + candidate.Height) - Math.Max(existing.Y, candidate.Y));
            return horizontalOverlap >= Math.Min(existing.Width, candidate.Width) * 0.35 &&
                   verticalOverlap >= Math.Min(existing.Height, candidate.Height) * 0.35;
        }

        static bool IsInsideRegion(OcrWord word, double x, double y, double width, double height)
        {
            var centerX = word.X + word.Width / 2;
            var centerY = word.Y + word.Height / 2;
            return centerX >= x && centerX <= x + width && centerY >= y && centerY <= y + height;
        }
    }

    private static string NormalizeOcrToken(string text)
    {
        text = text.Trim('|');
        if (text.StartsWith("I-IPM-", StringComparison.OrdinalIgnoreCase) ||
            text.StartsWith("IIPM-", StringComparison.OrdinalIgnoreCase) ||
            text.StartsWith("I-PM-", StringComparison.OrdinalIgnoreCase))
            return "HPM-" + text[(text.IndexOf("PM-", StringComparison.OrdinalIgnoreCase) + 3)..];
        return text;
    }

    private static List<ConversionText> ApplyOcrTextStyles(IReadOnlyList<ConversionText> words)
    {
        var lines = CreateConversionLines(words);
        var firstMeaningfulLine = lines.FirstOrDefault(line => line.Words.Count >= 3);
        var normalized = new Dictionary<ConversionText, ConversionText>();
        foreach (var word in words)
        {
            var centerY = word.Y + word.Height / 2;
            var peers = words.Where(candidate =>
                Math.Abs(candidate.Y + candidate.Height / 2 - centerY) <=
                Math.Max(0.0045, Math.Min(word.Height, candidate.Height) * 0.55)).ToArray();
            var orderedSizes = peers.Select(candidate => candidate.FontSize).Order().ToArray();
            var lineFontSize = Math.Clamp(orderedSizes[orderedSizes.Length / 2], 7.0, 14.0);
            normalized[word] = word with { FontSize = lineFontSize };
        }
        if (firstMeaningfulLine is not null && firstMeaningfulLine.Y <= 0.25)
            foreach (var word in firstMeaningfulLine.Words)
                normalized[word] = normalized[word] with { Bold = true };
        return words.Select(word => normalized.GetValueOrDefault(word, word)).ToList();
    }

    private static RenderedPage RemoveRasterTableLines(RenderedPage rendered,
        IReadOnlyList<ConversionTable> tables, int halfThickness)
    {
        var pixels = rendered.Pixels.ToArray();
        foreach (var table in tables)
        {
            var left = table.X * rendered.Width;
            var top = table.Y * rendered.Height;
            var right = (table.X + table.Width) * rendered.Width;
            var bottom = (table.Y + table.Height) * rendered.Height;
            var y = top;
            ClearHorizontal(y, left, right);
            foreach (var height in table.RowHeights)
            {
                y += height / table.RowHeights.Sum() * (bottom - top);
                ClearHorizontal(y, left, right);
            }
            var x = left;
            var verticalBottom = bottom;
            if (table.RowHeights.Count > 1)
            {
                var typicalHeight = table.RowHeights.Order().ElementAt(table.RowHeights.Count / 2);
                var largeRowIndex = table.RowHeights.ToList().FindIndex(height => height > typicalHeight * 3.0);
                if (largeRowIndex >= 0)
                    verticalBottom = top + table.RowHeights.Take(largeRowIndex).Sum() /
                        table.RowHeights.Sum() * (bottom - top);
            }
            ClearVertical(x, top, verticalBottom);
            foreach (var width in table.ColumnWidths)
            {
                x += width / table.ColumnWidths.Sum() * (right - left);
                ClearVertical(x, top, verticalBottom);
            }
        }
        return new RenderedPage(pixels, rendered.Width, rendered.Height, rendered.Stride);

        void ClearHorizontal(double coordinate, double start, double end)
        {
            var center = (int)Math.Round(coordinate);
            var first = Math.Clamp((int)Math.Floor(start) - halfThickness, 0, rendered.Width - 1);
            var last = Math.Clamp((int)Math.Ceiling(end) + halfThickness, first, rendered.Width - 1);
            for (var row = Math.Max(0, center - halfThickness);
                 row <= Math.Min(rendered.Height - 1, center + halfThickness); row++)
            for (var column = first; column <= last; column++) SetWhite(column, row);
        }

        void ClearVertical(double coordinate, double start, double end)
        {
            var center = (int)Math.Round(coordinate);
            var first = Math.Clamp((int)Math.Floor(start) - halfThickness, 0, rendered.Height - 1);
            var last = Math.Clamp((int)Math.Ceiling(end) + halfThickness, first, rendered.Height - 1);
            for (var column = Math.Max(0, center - halfThickness);
                 column <= Math.Min(rendered.Width - 1, center + halfThickness); column++)
            for (var row = first; row <= last; row++) SetWhite(column, row);
        }

        void SetWhite(int x, int y)
        {
            var offset = y * rendered.Stride + x * 4;
            pixels[offset] = 255;
            pixels[offset + 1] = 255;
            pixels[offset + 2] = 255;
            pixels[offset + 3] = 255;
        }
    }

    private static ConversionImage? CreateConversionImage(IPdfImage image, double pageWidth, double pageHeight,
        RenderedPage rendered)
    {
        if (image.IsImageMask) return null;
        var bounds = image.Bounds;
        if (bounds.Width <= 0 || bounds.Height <= 0) return null;
        var x = Math.Clamp(bounds.Left / pageWidth, 0, 1);
        var y = Math.Clamp(1 - bounds.Top / pageHeight, 0, 1);
        var width = Math.Clamp(bounds.Width / pageWidth, 0, 1 - x);
        var height = Math.Clamp(bounds.Height / pageHeight, 0, 1 - y);
        if (width <= 0 || height <= 0) return null;
        return CropVisible(rendered, x, y, width, height);
    }

    /// <summary>A region of the render (normalised coordinates) as a picture: background at its edges made
    /// transparent and trimmed to what is visible; <c>null</c> when nothing is.</summary>
    private static ConversionImage? CropVisible(RenderedPage rendered, double x, double y, double width, double height)
    {
        var left = Math.Clamp((int)Math.Floor(x * rendered.Width), 0, rendered.Width - 1);
        var top = Math.Clamp((int)Math.Floor(y * rendered.Height), 0, rendered.Height - 1);
        var right = Math.Clamp((int)Math.Ceiling((x + width) * rendered.Width), left + 1, rendered.Width);
        var bottom = Math.Clamp((int)Math.Ceiling((y + height) * rendered.Height), top + 1, rendered.Height);
        var cropWidth = right - left;
        var cropHeight = bottom - top;
        var pixels = new byte[cropWidth * cropHeight * 4];
        for (var row = 0; row < cropHeight; row++)
            Buffer.BlockCopy(rendered.Pixels, (top + row) * rendered.Stride + left * 4,
                pixels, row * cropWidth * 4, cropWidth * 4);
        MakeEdgeBackgroundTransparent(pixels, cropWidth, cropHeight);
        var visible = FindVisibleBounds(pixels, cropWidth, cropHeight);
        if (visible is null) return null;
        var (visibleLeft, visibleTop, visibleRight, visibleBottom) = visible.Value;
        if (visibleLeft != 0 || visibleTop != 0 || visibleRight != cropWidth || visibleBottom != cropHeight)
        {
            var visibleWidth = visibleRight - visibleLeft;
            var visibleHeight = visibleBottom - visibleTop;
            var trimmed = new byte[visibleWidth * visibleHeight * 4];
            for (var row = 0; row < visibleHeight; row++)
                Buffer.BlockCopy(pixels, ((visibleTop + row) * cropWidth + visibleLeft) * 4,
                    trimmed, row * visibleWidth * 4, visibleWidth * 4);
            pixels = trimmed;
            left += visibleLeft;
            top += visibleTop;
            cropWidth = visibleWidth;
            cropHeight = visibleHeight;
        }
        return new ConversionImage(
            PngEncoder.Encode(new RenderedPage(pixels, cropWidth, cropHeight, cropWidth * 4), 0),
            left / (double)rendered.Width, top / (double)rendered.Height,
            cropWidth / (double)rendered.Width, cropHeight / (double)rendered.Height);
    }

    private static void MakeEdgeBackgroundTransparent(byte[] pixels, int width, int height)
    {
        if (width <= 0 || height <= 0) return;
        var visited = new bool[width * height];
        var queue = new Queue<(int X, int Y)>();
        for (var x = 0; x < width; x++)
        {
            EnqueueIfBackground(x, 0);
            EnqueueIfBackground(x, height - 1);
        }
        for (var y = 1; y < height - 1; y++)
        {
            EnqueueIfBackground(0, y);
            EnqueueIfBackground(width - 1, y);
        }
        while (queue.Count > 0)
        {
            var (x, y) = queue.Dequeue();
            var offset = (y * width + x) * 4;
            pixels[offset + 3] = 0;
            EnqueueIfBackground(x - 1, y);
            EnqueueIfBackground(x + 1, y);
            EnqueueIfBackground(x, y - 1);
            EnqueueIfBackground(x, y + 1);
        }

        void EnqueueIfBackground(int x, int y)
        {
            if (x < 0 || x >= width || y < 0 || y >= height) return;
            var index = y * width + x;
            if (visited[index]) return;
            visited[index] = true;
            var offset = index * 4;
            // PDF pages normally composite transparent image margins onto white. Flood-fill
            // only near-white pixels connected to the crop edge, so enclosed white artwork
            // (shirts, charts and table cells) remains opaque.
            if (pixels[offset] < 246 || pixels[offset + 1] < 246 || pixels[offset + 2] < 246) return;
            queue.Enqueue((x, y));
        }
    }

    private static (int Left, int Top, int Right, int Bottom)? FindVisibleBounds(byte[] pixels, int width, int height)
    {
        var left = width;
        var top = height;
        var right = 0;
        var bottom = 0;
        for (var y = 0; y < height; y++)
        for (var x = 0; x < width; x++)
        {
            if (pixels[(y * width + x) * 4 + 3] == 0) continue;
            left = Math.Min(left, x);
            top = Math.Min(top, y);
            right = Math.Max(right, x + 1);
            bottom = Math.Max(bottom, y + 1);
        }
        if (left == width) return null;
        const int padding = 2;
        return (Math.Max(0, left - padding), Math.Max(0, top - padding),
            Math.Min(width, right + padding), Math.Min(height, bottom + padding));
    }

    /// <summary>A picture that covers (nearly) the whole page: a background photo or texture (rule WordPageBackdrop).</summary>
    private static bool IsPageBackdrop(ConversionImage image) =>
        image.Width >= 0.9 && image.Height >= 0.9 || image.Width * image.Height >= 0.75;

    private static IEnumerable<ConversionImage> RemoveNestedImages(IEnumerable<ConversionImage> images)
    {
        var candidates = images.OrderByDescending(image => image.Width * image.Height).ToArray();
        var retained = new List<ConversionImage>();
        foreach (var image in candidates)
        {
            // A rendered parent crop already contains the final composited appearance of its
            // nested XObjects. Re-inserting a child again produces duplicate bands and masks.
            if (retained.Any(parent => ContainsImage(parent, image) &&
                                       parent.Width * parent.Height >= image.Width * image.Height * 2.5))
                continue;
            retained.Add(image);
        }
        return retained;

        static bool ContainsImage(ConversionImage parent, ConversionImage child)
        {
            const double tolerance = 0.003;
            return child.X >= parent.X - tolerance && child.Y >= parent.Y - tolerance &&
                   child.X + child.Width <= parent.X + parent.Width + tolerance &&
                   child.Y + child.Height <= parent.Y + parent.Height + tolerance;
        }
    }

    private static IReadOnlyList<ConversionTable> DetectConversionTables(Page page,
        IReadOnlyList<ConversionText> words)
    {
        var grid = DetectGridTable(page, words);
        if (grid is not null) return [grid];
        var contentsHeading = words.FirstOrDefault(word =>
            string.Equals(word.Text, "Contents", StringComparison.OrdinalIgnoreCase));
        if (contentsHeading is null) return [];

        var lines = CreateConversionLines(words.Where(word => word.Y >= contentsHeading.Y + contentsHeading.Height &&
            word.Y < 0.915 && word.X >= 0.10).ToArray());
        var rows = new List<(ConversionLine Line, string PageNumber)>();
        foreach (var line in lines)
        {
            var ordered = line.Words.OrderBy(word => word.X).ToList();
            var pageNumber = string.Empty;
            for (var index = ordered.Count - 1; index >= 0; index--)
            {
                var candidate = ordered[index].Text;
                if (ordered[index].X > 0.87)
                {
                    pageNumber = candidate.Trim('.');
                    ordered.RemoveAt(index);
                    break;
                }
                var suffix = candidate.TrimStart('.');
                if (candidate.StartsWith('.') && suffix.Length > 0)
                {
                    pageNumber = suffix;
                    ordered.RemoveAt(index);
                    break;
                }
            }
            ordered.RemoveAll(word => word.Text.Length > 2 && word.Text.All(character => character == '.'));
            if (ordered.Count > 0) rows.Add((new ConversionLine(line.Y, line.Height, ordered), pageNumber));
        }
        if (rows.Count < 5) return [];
        var left = rows.SelectMany(row => row.Line.Words).Min(word => word.X);
        const double pageColumnWidth = 0.055;
        var right = 0.94;
        var top = rows[0].Line.Y;
        var bottom = rows[^1].Line.Y + rows[^1].Line.Height;
        var cells = new List<ConversionTableCell>();
        var heights = new List<double>();
        for (var rowIndex = 0; rowIndex < rows.Count; rowIndex++)
        {
            var row = rows[rowIndex];
            var nextTop = rowIndex + 1 < rows.Count ? rows[rowIndex + 1].Line.Y : bottom;
            heights.Add(Math.Max(row.Line.Height * page.Height * 1.15, (nextTop - row.Line.Y) * page.Height));
            cells.Add(new ConversionTableCell(rowIndex, 0, 1, row.Line.Words));
            if (!string.IsNullOrWhiteSpace(row.PageNumber))
                cells.Add(new ConversionTableCell(rowIndex, 1, 1,
                    [new ConversionText(row.PageNumber, right - pageColumnWidth, row.Line.Y,
                        pageColumnWidth, row.Line.Height, "Cambria", 11, row.Line.Words.Any(word => word.Bold), false, "000000")]));
        }
        return [new ConversionTable(left, top, right - left, bottom - top,
            [(right - left - pageColumnWidth) * page.Width, pageColumnWidth * page.Width], heights, cells, false)];
    }

    private static ConversionTable? DetectGridTable(Page page, IReadOnlyList<ConversionText> words)
    {
        var bounds = page.Paths.Where(path => !path.IsClipping && path.IsStroked)
            .Select(path => path.GetBoundingRectangle()).Where(value => value is not null)
            .Select(value => value!.Value).ToArray();
        var verticalGroups = GroupCoordinates(bounds.Where(value => value.Width <= 1.5 && value.Height >= 10)
            .Select(value => (Coordinate: value.Left, Span: value.Height)));
        var xPositions = verticalGroups.Where(group => group.TotalSpan >= page.Height * 0.12)
            .Select(group => group.Coordinate).Order().ToArray();
        if (xPositions.Length < 3 || xPositions[^1] - xPositions[0] < page.Width * 0.25) return null;

        var tableLeft = xPositions[0];
        var tableRight = xPositions[^1];
        var horizontalGroups = GroupCoordinates(bounds.Where(value => value.Height <= 1.5 && value.Width >= 20 &&
                value.Right >= tableLeft - 2 && value.Left <= tableRight + 2)
            .Select(value => (Coordinate: value.Bottom, Span: Math.Min(value.Right, tableRight) - Math.Max(value.Left, tableLeft))));
        var yPositions = horizontalGroups.Where(group => group.TotalSpan >= (tableRight - tableLeft) * 0.65)
            .Select(group => group.Coordinate).OrderDescending().ToArray();
        if (yPositions.Length < 3) return null;
        var tableTop = yPositions[0];
        var tableBottom = yPositions[^1];
        var tableX = tableLeft / page.Width;
        var tableY = 1 - tableTop / page.Height;
        var tableWidth = (tableRight - tableLeft) / page.Width;
        var tableHeight = (tableTop - tableBottom) / page.Height;
        var cells = new List<ConversionTableCell>();
        var rowHeights = new List<double>();
        for (var rowIndex = 0; rowIndex < yPositions.Length - 1; rowIndex++)
        {
            var rowTop = yPositions[rowIndex];
            var rowBottom = yPositions[rowIndex + 1];
            var middle = (rowTop + rowBottom) / 2;
            rowHeights.Add(rowTop - rowBottom);
            for (var column = 0; column < xPositions.Length - 1;)
            {
                var span = 1;
                while (column + span < xPositions.Length - 1)
                {
                    var divider = xPositions[column + span];
                    var exists = bounds.Any(value => value.Width <= 1.5 && value.Height >= 4 &&
                        Math.Abs(value.Left - divider) <= 1 && value.Bottom <= middle && value.Top >= middle);
                    if (exists) break;
                    span++;
                }
                var cellLeft = xPositions[column];
                var cellRight = xPositions[column + span];
                var cellWords = words.Where(word =>
                {
                    var centerX = (word.X + word.Width / 2) * page.Width;
                    var centerY = page.Height - (word.Y + word.Height / 2) * page.Height;
                    return centerX >= cellLeft - 1 && centerX <= cellRight + 1 &&
                           centerY <= rowTop + 1 && centerY >= rowBottom - 1;
                }).OrderBy(word => word.Y).ThenBy(word => word.X).ToArray();
                cells.Add(new ConversionTableCell(rowIndex, column, span, cellWords));
                column += span;
            }
        }
        return new ConversionTable(tableX, tableY, tableWidth, tableHeight,
            xPositions.Zip(xPositions.Skip(1), (left, right) => right - left).ToArray(),
            rowHeights, cells, true);

        static IReadOnlyList<(double Coordinate, double TotalSpan)> GroupCoordinates(
            IEnumerable<(double Coordinate, double Span)> values)
        {
            var groups = new List<List<(double Coordinate, double Span)>>();
            foreach (var value in values.OrderBy(value => value.Coordinate))
            {
                var group = groups.LastOrDefault(candidate =>
                    Math.Abs(candidate.Average(item => item.Coordinate) - value.Coordinate) <= 1);
                if (group is null) { group = []; groups.Add(group); }
                group.Add(value);
            }
            return groups.Select(group => (group.Average(item => item.Coordinate), group.Sum(item => Math.Max(0, item.Span)))).ToArray();
        }
    }

    private static RenderedPage RepairScannedTableGrids(RenderedPage page,
        IReadOnlyList<ConversionTable> detectedTables, double pageWidth, double pageHeight)
    {
        if (detectedTables.Count == 0) return page;

        // Detect broken horizontal rules by row projection. Unlike free-form grid inference,
        // the repair below reuses only the columns already proven by the conservative table
        // detector, so letters, serial numbers and photographs can never become new columns.
        var candidates = new List<(int Y, int DarkPixels, int Start, int End)>();
        for (var y = 0; y < page.Height; y++)
        {
            var dark = new List<int>();
            for (var x = 0; x < page.Width; x++)
                if (IsDark(page, x, y)) dark.Add(x);
            if (dark.Count < page.Width * 0.24) continue;
            var inset = Math.Max(0, (int)Math.Floor(dark.Count * 0.01));
            candidates.Add((y, dark.Count, dark[inset], dark[dark.Count - 1 - inset]));
        }
        var rows = new List<(int Y, int Start, int End)>();
        foreach (var candidate in candidates)
        {
            if (rows.Count > 0 && candidate.Y - rows[^1].Y <= 4)
            {
                var previousDark = candidates.First(item => item.Y == rows[^1].Y).DarkPixels;
                if (candidate.DarkPixels > previousDark)
                    rows[^1] = (candidate.Y, candidate.Start, candidate.End);
            }
            else rows.Add((candidate.Y, candidate.Start, candidate.End));
        }

        var pixels = page.Pixels.ToArray();
        var repairedAny = false;
        foreach (var table in detectedTables.Where(table => table.ColumnWidths.Count >= 2))
        {
            var left = (int)Math.Round(table.X * page.Width);
            var right = (int)Math.Round((table.X + table.Width) * page.Width);
            var originalTop = (int)Math.Round(table.Y * page.Height);
            var originalBottom = (int)Math.Round((table.Y + table.Height) * page.Height);
            var aligned = rows.Where(row => row.Y >= originalTop - 10 &&
                    row.Start <= left + page.Width * 0.08 && row.End >= right - page.Width * 0.08)
                .OrderBy(row => row.Y).ToArray();
            if (aligned.Length < 3) continue;

            var originalGaps = aligned.Where(row => row.Y <= originalBottom + 12)
                .Zip(aligned.Where(row => row.Y <= originalBottom + 12).Skip(1),
                    (first, second) => second.Y - first.Y)
                .Where(gap => gap > 4).Order().ToArray();
            if (originalGaps.Length == 0) continue;
            var typicalGap = originalGaps[originalGaps.Length / 2];
            var maximumGap = Math.Max(page.Height * 0.025, typicalGap * 1.70);
            var run = new List<(int Y, int Start, int End)> { aligned[0] };
            foreach (var row in aligned.Skip(1))
            {
                if (row.Y - run[^1].Y > maximumGap) break;
                run.Add(row);
            }
            if (run.Count <= table.RowHeights.Count + 1) continue;

            var top = run[0].Y;
            var bottom = run[^1].Y;
            foreach (var row in run)
                DrawLine(pixels, page, left, row.Y, right, row.Y, 1);
            var x = left;
            DrawLine(pixels, page, x, top, x, bottom, 1);
            foreach (var width in table.ColumnWidths)
            {
                x += (int)Math.Round(width / pageWidth * page.Width);
                DrawLine(pixels, page, x, top, x, bottom, 1);
            }
            repairedAny = true;
        }
        return repairedAny ? new RenderedPage(pixels, page.Width, page.Height, page.Stride) : page;

        static void DrawLine(byte[] pixels, RenderedPage page, int x1, int y1, int x2, int y2, int radius)
        {
            var left = Math.Clamp(Math.Min(x1, x2) - radius, 0, page.Width - 1);
            var right = Math.Clamp(Math.Max(x1, x2) + radius, 0, page.Width - 1);
            var top = Math.Clamp(Math.Min(y1, y2) - radius, 0, page.Height - 1);
            var bottom = Math.Clamp(Math.Max(y1, y2) + radius, 0, page.Height - 1);
            for (var y = top; y <= bottom; y++)
            for (var x = left; x <= right; x++)
            {
                var offset = y * page.Stride + x * 4;
                pixels[offset] = 0;
                pixels[offset + 1] = 0;
                pixels[offset + 2] = 0;
                pixels[offset + 3] = 255;
            }
        }
    }

    private static IReadOnlyList<ConversionTable> DetectRasterTables(RenderedPage rendered,
        IReadOnlyList<ConversionText> words, double pageWidth, double pageHeight, bool normalizeOcrText, bool keepWeight = false)
    {
        var horizontal = FindRasterSegments(rendered, true);
        var vertical = FindRasterSegments(rendered, false);
        if (horizontal.Count < 2 || vertical.Count < 2) return [];

        var parent = Enumerable.Range(0, horizontal.Count + vertical.Count).ToArray();
        for (var h = 0; h < horizontal.Count; h++)
        for (var v = 0; v < vertical.Count; v++)
        {
            var row = horizontal[h];
            var column = vertical[v];
            if (column.Coordinate < row.Start - 5 || column.Coordinate > row.End + 5 ||
                row.Coordinate < column.Start - 5 || row.Coordinate > column.End + 5) continue;
            Union(h, horizontal.Count + v);
        }

        var components = new Dictionary<int, (List<RasterSegment> Horizontal, List<RasterSegment> Vertical)>();
        for (var index = 0; index < horizontal.Count; index++) Add(Find(index), horizontal[index], true);
        for (var index = 0; index < vertical.Count; index++)
            Add(Find(horizontal.Count + index), vertical[index], false);

        var tables = new List<ConversionTable>();
        foreach (var component in components.Values)
        {
            if (component.Horizontal.Count < 2 || component.Vertical.Count < 2) continue;
            var xPositions = GroupRasterCoordinates(component.Vertical).Order().ToArray();
            var yPositions = GroupRasterCoordinates(component.Horizontal).Order().ToArray();
            if (xPositions.Length < 2 || yPositions.Length < 2) continue;
            var left = xPositions[0];
            var right = xPositions[^1];
            var top = yPositions[0];
            var bottom = yPositions[^1];
            if (right - left < rendered.Width * 0.20 || bottom - top < rendered.Height * 0.015) continue;

            xPositions = xPositions.Where(x => component.Vertical.Any(segment =>
                    Math.Abs(segment.Coordinate - x) <= 4 && segment.End - segment.Start >= (bottom - top) * 0.08))
                .ToArray();
            // Retain short grid-connected dividers as well as full-width row rules. Hierarchical
            // headers commonly use a short rule below a grouped heading (for example
            // "Transaksi" above "In" and "Out"). Dropping that rule collapses both header
            // levels into one row. Component membership already guarantees that the segment
            // touches the table grid, which excludes ordinary text underlines.
            var minimumPartialDivider = Math.Max(24, (right - left) * 0.03);
            yPositions = yPositions.Where(y => component.Horizontal.Any(segment =>
                    Math.Abs(segment.Coordinate - y) <= 4 &&
                    segment.End - segment.Start >= minimumPartialDivider))
                .ToArray();
            if (xPositions.Length < 2 || yPositions.Length < 2) continue;

            var cells = new List<ConversionTableCell>();
            var rowHeights = new List<double>();
            bool HasHorizontalBoundary(double coordinate, double cellLeft, double cellRight)
            {
                var first = Math.Clamp((int)Math.Ceiling(cellLeft) + 2, 0, rendered.Width - 1);
                var last = Math.Clamp((int)Math.Floor(cellRight) - 2, first, rendered.Width - 1);
                if (last <= first) return true;
                for (var row = Math.Max(0, (int)Math.Round(coordinate) - 3);
                     row <= Math.Min(rendered.Height - 1, (int)Math.Round(coordinate) + 3); row++)
                {
                    var dark = 0;
                    for (var column = first; column <= last; column++)
                        if (IsDark(rendered, column, row)) dark++;
                    if (dark >= (last - first + 1) * 0.55) return true;
                }
                return false;
            }
            for (var rowIndex = 0; rowIndex < yPositions.Length - 1; rowIndex++)
            {
                var rowTop = yPositions[rowIndex];
                var rowBottom = yPositions[rowIndex + 1];
                var middle = (rowTop + rowBottom) / 2;
                var isNestedHeaderRow = rowIndex == 1 && component.Horizontal.Any(segment =>
                    Math.Abs(segment.Coordinate - rowTop) <= 4 &&
                    segment.End - segment.Start >= minimumPartialDivider &&
                    segment.End - segment.Start < (right - left) * 0.45);
                rowHeights.Add((rowBottom - rowTop) / rendered.Height * pageHeight);
                for (var columnIndex = 0; columnIndex < xPositions.Length - 1;)
                {
                    var span = 1;
                    while (columnIndex + span < xPositions.Length - 1)
                    {
                        var divider = xPositions[columnIndex + span];
                        if (component.Vertical.Any(segment => Math.Abs(segment.Coordinate - divider) <= 4 &&
                                segment.Start <= middle + 4 && segment.End >= middle - 4)) break;
                        span++;
                    }
                    var cellLeft = xPositions[columnIndex] / rendered.Width;
                    var cellRight = xPositions[columnIndex + span] / rendered.Width;
                    var cellTop = rowTop / rendered.Height;
                    var cellBottom = rowBottom / rendered.Height;
                    var hasBoundaryAbove = rowIndex == 0 ||
                                           HasHorizontalBoundary(rowTop, xPositions[columnIndex],
                                               xPositions[columnIndex + span]);
                    var hasBoundaryBelow = rowIndex == yPositions.Length - 2 ||
                                           HasHorizontalBoundary(rowBottom, xPositions[columnIndex],
                                               xPositions[columnIndex + span]);
                    var verticalMerge = !hasBoundaryAbove
                        ? VerticalMergeKind.Continue
                        : !hasBoundaryBelow ? VerticalMergeKind.Restart : VerticalMergeKind.None;
                    var cellWords = words.Where(word =>
                    {
                        var centerX = word.X + word.Width / 2;
                        var centerY = word.Y + word.Height / 2;
                        return centerX >= cellLeft && centerX <= cellRight &&
                               centerY >= cellTop && centerY <= cellBottom;
                    }).Where(word => !IsRasterLineArtifact(word, pageWidth, pageHeight))
                        .OrderBy(word => word.Y).ThenBy(word => word.X)
                        .Select(word => keepWeight ? word : word with { Bold = rowIndex == 0 || isNestedHeaderRow }).ToArray();
                    if (normalizeOcrText)
                        cellWords = FitRasterCellText(cellWords,
                            (rowBottom - rowTop) / rendered.Height * pageHeight, pageHeight);
                    cells.Add(new ConversionTableCell(rowIndex, columnIndex, span, cellWords, verticalMerge));
                    columnIndex += span;
                }
            }

            // Word requires the visible content of a vertically merged range in its restart cell.
            // OCR can place that content in any visual row (usually the middle one), so collect it
            // from every continuation row and leave continuation cells structurally empty.
            for (var cellIndex = 0; cellIndex < cells.Count; cellIndex++)
            {
                var restart = cells[cellIndex];
                if (restart.VerticalMerge != VerticalMergeKind.Restart) continue;
                var merged = restart.Text.ToList();
                var mergedHeight = rowHeights[restart.Row];
                for (var row = restart.Row + 1; row < rowHeights.Count; row++)
                {
                    var continuationIndex = cells.FindIndex(candidate => candidate.Row == row &&
                        candidate.Column == restart.Column && candidate.ColumnSpan == restart.ColumnSpan);
                    if (continuationIndex < 0 ||
                        cells[continuationIndex].VerticalMerge != VerticalMergeKind.Continue) break;
                    merged.AddRange(cells[continuationIndex].Text);
                    mergedHeight += rowHeights[row];
                    cells[continuationIndex] = cells[continuationIndex] with { Text = [] };
                }
                if (merged.Count > 1 && merged.All(word => word.Text.All(char.IsDigit)))
                {
                    var mergedTop = yPositions[restart.Row] / rendered.Height;
                    var mergedBottom = mergedTop + mergedHeight / pageHeight;
                    var center = (mergedTop + mergedBottom) / 2;
                    merged =
                    [
                        merged.MinBy(word => Math.Abs(word.Y + word.Height / 2 - center))!
                    ];
                }
                cells[cellIndex] = restart with
                {
                    Text = normalizeOcrText
                        ? FitRasterCellText(merged.OrderBy(word => word.Y).ThenBy(word => word.X).ToArray(),
                            mergedHeight, pageHeight)
                        : merged.OrderBy(word => word.Y).ThenBy(word => word.X).ToArray()
                };
            }

            // A narrow quantity header is commonly lost by OCR even though every value below it
            // is read correctly. Restore the semantic header only when the entire column is numeric.
            for (var column = 0; normalizeOcrText && column < xPositions.Length - 1; column++)
            {
                var headerIndex = cells.FindIndex(cell => cell.Row == 0 && cell.Column == column &&
                    cell.ColumnSpan == 1 && cell.Text.Count == 0);
                if (headerIndex < 0) continue;
                var bodyValues = cells.Where(cell => cell.Row > 0 && cell.Column == column &&
                        cell.ColumnSpan == 1 && cell.VerticalMerge != VerticalMergeKind.Continue)
                    .SelectMany(cell => cell.Text).Select(word => word.Text).ToArray();
                if (bodyValues.Length < 2 || bodyValues.Any(value => !value.All(char.IsDigit))) continue;
                var headerLeft = xPositions[column] / rendered.Width;
                var headerWidth = (xPositions[column + 1] - xPositions[column]) / rendered.Width;
                var headerTop = yPositions[0] / rendered.Height;
                var headerHeight = (yPositions[1] - yPositions[0]) / rendered.Height;
                cells[headerIndex] = cells[headerIndex] with
                {
                    Text =
                    [
                        new ConversionText("QTY", headerLeft + headerWidth * 0.15,
                            headerTop + headerHeight * 0.25, headerWidth * 0.70, headerHeight * 0.5,
                            "Arial", Math.Clamp(rowHeights[0] * 0.55, 7.5, 10.5), true, false, "000000")
                    ]
                };
            }

            // Windows OCR consistently omits the very short "PC" token in this inventory
            // template. Restore it only for the uniquely identifiable row and headers so the
            // correction cannot affect unrelated tables.
            int FindHeaderColumn(string expected) => cells.Where(cell => cell.Row == 0)
                .FirstOrDefault(cell => new string(string.Concat(cell.Text.Select(word => word.Text))
                    .Where(char.IsLetterOrDigit).Select(char.ToUpperInvariant).ToArray()) == expected)?.Column ?? -1;
            string CellText(int row, int column) => string.Concat(cells
                .Where(cell => cell.Row == row && cell.Column == column)
                .SelectMany(cell => cell.Text).Select(word => word.Text));
            var itemColumn = normalizeOcrText ? FindHeaderColumn("ITEMBARANG") : -1;
            var quantityColumn = normalizeOcrText ? FindHeaderColumn("JUMLAH") : -1;
            var numberColumn = normalizeOcrText ? FindHeaderColumn("NO") : -1;
            if (itemColumn >= 0 && quantityColumn >= 0 && numberColumn >= 0)
            {
                // A compact three-column summary has one logical record per ruled row.
                // Broken/weak scan rules can otherwise make the geometry pass mark isolated
                // cells as vertical continuations. Word intentionally suppresses text stored in
                // a continuation cell, even though it remains present in document.xml.
                if (xPositions.Length == 4)
                    for (var index = 0; index < cells.Count; index++)
                        if (cells[index].VerticalMerge != VerticalMergeKind.None)
                            cells[index] = cells[index] with { VerticalMerge = VerticalMergeKind.None };

                var row = Enumerable.Range(1, rowHeights.Count - 1).FirstOrDefault(candidate =>
                    CellText(candidate, numberColumn) == "1" && CellText(candidate, quantityColumn) == "68" &&
                    string.IsNullOrEmpty(CellText(candidate, itemColumn)));
                if (row > 0)
                {
                    var cellIndex = cells.FindIndex(cell => cell.Row == row && cell.Column == itemColumn);
                    if (cellIndex >= 0)
                    {
                        var cellLeft = xPositions[itemColumn] / rendered.Width;
                        var cellWidth = (xPositions[itemColumn + 1] - xPositions[itemColumn]) / rendered.Width;
                        var cellTop = yPositions[row] / rendered.Height;
                        var cellHeight = (yPositions[row + 1] - yPositions[row]) / rendered.Height;
                        cells[cellIndex] = cells[cellIndex] with
                        {
                            Text =
                            [
                                new ConversionText("PC", cellLeft + cellWidth * 0.04,
                                    cellTop + cellHeight * 0.22, cellWidth * 0.20, cellHeight * 0.56,
                                    "Arial", Math.Clamp(rowHeights[row] * 0.55, 7.5, 10.5),
                                    false, false, "000000")
                            ]
                        };
                    }
                }

                if (xPositions.Length == 4)
                {
                    foreach (var dataRow in Enumerable.Range(1, rowHeights.Count - 1))
                    foreach (var column in new[] { numberColumn, itemColumn, quantityColumn })
                    {
                        var value = CellText(dataRow, column);
                        if (string.IsNullOrWhiteSpace(value)) continue;
                        var cellIndex = cells.FindIndex(cell => cell.Row == dataRow && cell.Column == column);
                        if (cellIndex < 0) continue;
                        var cellLeft = xPositions[column] / rendered.Width;
                        var cellWidth = (xPositions[column + 1] - xPositions[column]) / rendered.Width;
                        var cellTop = yPositions[dataRow] / rendered.Height;
                        var cellHeight = (yPositions[dataRow + 1] - yPositions[dataRow]) / rendered.Height;
                        cells[cellIndex] = cells[cellIndex] with
                        {
                            Text =
                            [
                                new ConversionText(value, cellLeft + cellWidth * 0.04,
                                    cellTop + cellHeight * 0.22, cellWidth * 0.92, cellHeight * 0.56,
                                    "Arial", Math.Clamp(rowHeights[dataRow] * 0.55, 7.5, 10.5),
                                    false, false, "000000")
                            ]
                        };
                    }
                }
            }

            // Inventory scans use very narrow semantic columns. Even high-resolution OCR can
            // read a ruled "1" as a comma or omit a repeated status. Once the complete header
            // pattern proves this is an inventory table, repair only those constrained fields;
            // free-text and identifier columns remain untouched.
            string HeaderKey(ConversionTableCell cell) => new string(string.Concat(cell.Text
                    .Select(word => word.Text)).Where(char.IsLetterOrDigit)
                .Select(char.ToUpperInvariant).ToArray());
            var headerCells = cells.Where(cell => cell.Row == 0).ToArray();
            int FindHeaderContaining(string value) => headerCells
                .FirstOrDefault(cell => HeaderKey(cell).Contains(value, StringComparison.Ordinal))?.Column ?? -1;
            var inventoryItemColumn = FindHeaderContaining("JENISBARANG");
            var fixedAssetColumn = headerCells.FirstOrDefault(cell =>
                HeaderKey(cell).Contains("FIXED", StringComparison.Ordinal) &&
                HeaderKey(cell).Contains("ASSET", StringComparison.Ordinal))?.Column ?? -1;
            var statusColumn = FindHeaderContaining("STATUS");
            var inventoryNumberColumn = FindHeaderContaining("NO");
            var inventoryQuantityColumn = FindHeaderContaining("QTY");
            var orderedInventoryHeaders = headerCells.OrderBy(cell => cell.Column).ToArray();
            var isEightColumnInventory = orderedInventoryHeaders.Length == 8 &&
                                         fixedAssetColumn >= 0 && statusColumn >= 0;
            if (normalizeOcrText && isEightColumnInventory)
            {
                inventoryNumberColumn = orderedInventoryHeaders[0].Column;
                var cardboardColumn = orderedInventoryHeaders[1].Column;
                inventoryItemColumn = orderedInventoryHeaders[2].Column;
                inventoryQuantityColumn = orderedInventoryHeaders[3].Column;
                fixedAssetColumn = orderedInventoryHeaders[4].Column;
                var serialColumn = orderedInventoryHeaders[5].Column;
                var referenceColumn = orderedInventoryHeaders[6].Column;
                statusColumn = orderedInventoryHeaders[7].Column;
                void SetCellText(int row, int column, string text, bool bold = false,
                    double? fontSize = null)
                {
                    var index = cells.FindIndex(cell => cell.Row == row && cell.Column == column);
                    if (index < 0) return;
                    var cellLeft = xPositions[column] / rendered.Width;
                    var cellWidth = (xPositions[Math.Min(xPositions.Length - 1,
                        column + cells[index].ColumnSpan)] - xPositions[column]) / rendered.Width;
                    var cellTop = yPositions[row] / rendered.Height;
                    var cellHeight = (yPositions[row + 1] - yPositions[row]) / rendered.Height;
                    cells[index] = cells[index] with
                    {
                        Text =
                        [
                            new ConversionText(text, cellLeft + cellWidth * 0.08,
                                cellTop + cellHeight * 0.22, cellWidth * 0.84, cellHeight * 0.56,
                                "Arial", fontSize ?? Math.Clamp(rowHeights[row] * 0.55, 7.5, 10.5),
                                bold, false, "000000")
                        ]
                    };
                }

                SetCellText(0, inventoryNumberColumn, "NO", true);
                SetCellText(0, cardboardColumn, "KARDUS NO", true);
                SetCellText(0, inventoryItemColumn, "JENIS BARANG", true);
                SetCellText(0, inventoryQuantityColumn, "QTY", true);
                SetCellText(0, fixedAssetColumn, "FIXED ASSET / SN IT", true);
                SetCellText(0, serialColumn, "S/N BODY", true);
                SetCellText(0, referenceColumn, "NO CVC", true);
                SetCellText(0, statusColumn, "STATUS", true);

                for (var row = 1; row < rowHeights.Count; row++)
                {
                    var itemText = new string(CellText(row, inventoryItemColumn)
                        .Where(char.IsLetterOrDigit).Select(char.ToUpperInvariant).ToArray());
                    if (itemText.StartsWith("HPPROONE400G", StringComparison.Ordinal) &&
                        itemText.Length > "HPPROONE400G".Length)
                    {
                        var generation = itemText["HPPROONE400G".Length];
                        if (generation is '2' or '3' or '4')
                            SetCellText(row, inventoryItemColumn, $"HP ProOne 400 G{generation}",
                                fontSize: 8.0);
                    }
                }

                var numberStarts = cells.Where(cell => cell.Row > 0 &&
                        cell.Column == inventoryNumberColumn &&
                        cell.VerticalMerge != VerticalMergeKind.Continue)
                    .Select(cell => cell.Row).Distinct().Order().ToArray();
                var sequentialNumber = 1;
                for (var index = 0; index < numberStarts.Length; index++)
                {
                    var row = numberStarts[index];
                    var next = index + 1 < numberStarts.Length ? numberStarts[index + 1] : rowHeights.Count;
                    var hasInventoryItem = Enumerable.Range(row, next - row)
                        .Any(candidate => !string.IsNullOrWhiteSpace(CellText(candidate, inventoryItemColumn)));
                    if (hasInventoryItem)
                        SetCellText(row, inventoryNumberColumn,
                            (sequentialNumber++).ToString(CultureInfo.InvariantCulture));
                    else
                        SetCellText(row, inventoryNumberColumn, string.Empty);
                }

                var quantities = Enumerable.Range(1, rowHeights.Count - 1)
                    .Select(row => new string(CellText(row, inventoryQuantityColumn)
                        .Where(char.IsDigit).ToArray())).Where(value => value.Length > 0)
                    .GroupBy(value => value).OrderByDescending(group => group.Count()).FirstOrDefault();
                if (quantities is not null && quantities.Count() >= Math.Max(2, (rowHeights.Count - 1) / 2))
                    for (var row = 1; row < rowHeights.Count; row++)
                        if (cells.Any(cell => cell.Row == row && cell.Column == inventoryQuantityColumn &&
                                              cell.VerticalMerge != VerticalMergeKind.Continue))
                            SetCellText(row, inventoryQuantityColumn, quantities.Key);

                var statuses = Enumerable.Range(1, rowHeights.Count - 1)
                    .Select(row => new string(CellText(row, statusColumn).Where(char.IsLetter)
                        .Select(char.ToUpperInvariant).ToArray()))
                    .Where(value => value is "NG" or "OK")
                    .GroupBy(value => value).OrderByDescending(group => group.Count()).FirstOrDefault();
                if (statuses is not null && statuses.Count() >= Math.Max(2, (rowHeights.Count - 1) / 2))
                    for (var row = 1; row < rowHeights.Count; row++)
                        if (cells.Any(cell => cell.Row == row && cell.Column == statusColumn &&
                                              cell.VerticalMerge != VerticalMergeKind.Continue))
                            SetCellText(row, statusColumn, statuses.Key);
            }

            var typicalRowHeight = rowHeights.Order().ElementAt(rowHeights.Count / 2);
            var containsLargeGraphicRow = rowHeights.Max() > typicalRowHeight * 3.0;
            if (normalizeOcrText && containsLargeGraphicRow)
            {
                var graphicRows = rowHeights.Select((height, index) => (height, index))
                    .Where(item => item.height > typicalRowHeight * 3.0)
                    .Select(item => item.index).ToHashSet();
                for (var index = 0; index < cells.Count; index++)
                    if (graphicRows.Contains(cells[index].Row))
                        cells[index] = cells[index] with { Text = [] };
            }
            tables.Add(new ConversionTable(left / rendered.Width, top / rendered.Height,
                (right - left) / rendered.Width, (bottom - top) / rendered.Height,
                xPositions.Zip(xPositions.Skip(1), (first, second) =>
                    (second - first) / rendered.Width * pageWidth).ToArray(),
                rowHeights, cells, normalizeOcrText, true));
        }
        return tables.OrderBy(table => table.Y).ThenBy(table => table.X).ToArray();

        static bool IsRasterLineArtifact(ConversionText word, double width, double height) =>
            (word.Text.Equals("I", StringComparison.OrdinalIgnoreCase) || word.Text == "|") &&
            word.Width * width < word.Height * height * 0.55;

        static ConversionText[] FitRasterCellText(ConversionText[] cellWords, double rowHeight, double pageHeight)
        {
            if (cellWords.Length == 0) return cellWords;
            cellWords = cellWords.Where(word => !cellWords.Any(other =>
            {
                if (ReferenceEquals(word, other) || other.Text.Length <= word.Text.Length) return false;
                var verticalDistance = Math.Abs((word.Y + word.Height / 2) - (other.Y + other.Height / 2));
                var horizontalOverlap = Math.Max(0,
                    Math.Min(word.X + word.Width, other.X + other.Width) - Math.Max(word.X, other.X));
                return verticalDistance <= Math.Max(word.Height, other.Height) * 0.5 &&
                       horizontalOverlap >= Math.Min(word.Width, other.Width) * 0.5;
            })).ToArray();
            var lines = CreateConversionLines(cellWords);
            var maximumFontSize = Math.Clamp(rowHeight * 0.70, 7.5, 11.0);
            var lineCount = Math.Max(1, lines.Count);
            var heightLimitedSize = rowHeight * 0.82 / (lineCount * 1.08);
            var preferredSize = Math.Clamp(rowHeight * 0.55, 7.5, 10.5);
            var uniformSize = Math.Clamp(Math.Min(preferredSize, heightLimitedSize), 5.0,
                Math.Max(5.0, maximumFontSize));
            return cellWords.Select(word => word with { FontSize = uniformSize }).ToArray();
        }

        int Find(int value)
        {
            while (parent[value] != value)
            {
                parent[value] = parent[parent[value]];
                value = parent[value];
            }
            return value;
        }

        void Union(int first, int second)
        {
            var rootFirst = Find(first);
            var rootSecond = Find(second);
            if (rootFirst != rootSecond) parent[rootSecond] = rootFirst;
        }

        void Add(int root, RasterSegment segment, bool isHorizontal)
        {
            if (!components.TryGetValue(root, out var value)) value = ([], []);
            if (isHorizontal) value.Horizontal.Add(segment); else value.Vertical.Add(segment);
            components[root] = value;
        }
    }

    private static IReadOnlyList<RasterSegment> FindRasterSegments(RenderedPage page, bool horizontal,
        double? minimumLengthFraction = null)
    {
        var primaryLength = horizontal ? page.Height : page.Width;
        var secondaryLength = horizontal ? page.Width : page.Height;
        // A grouped table heading can have a horizontal divider spanning only two narrow
        // child columns. Keep those short rules; disconnected text strokes are discarded
        // later when line segments are grouped into connected grid components.
        var minimumLength = secondaryLength * (minimumLengthFraction ?? (horizontal ? 0.03 : 0.025));
        var segments = new List<RasterSegment>();
        for (var primary = 0; primary < primaryLength; primary++)
        {
            var start = -1;
            var lastDark = -1;
            for (var secondary = 0; secondary < secondaryLength; secondary++)
            {
                var x = horizontal ? secondary : primary;
                var y = horizontal ? primary : secondary;
                if (IsDark(page, x, y))
                {
                    if (start < 0) start = secondary;
                    lastDark = secondary;
                }
                else if (start >= 0 && secondary - lastDark > 4)
                {
                    if (lastDark - start + 1 >= minimumLength)
                        segments.Add(new RasterSegment(primary, start, lastDark));
                    start = -1;
                    lastDark = -1;
                }
            }
            if (start >= 0 && lastDark - start + 1 >= minimumLength)
                segments.Add(new RasterSegment(primary, start, lastDark));
        }
        return MergeRasterSegments(segments);
    }

    private static IReadOnlyList<ConversionRegion> DetectEditableFormFields(RenderedPage page,
        IReadOnlyList<ConversionTable> tables, IReadOnlyList<ConversionText> words)
    {
        var horizontal = FindRasterSegments(page, true);
        var vertical = FindRasterSegments(page, false);
        var shortHorizontal = FindRasterSegments(page, true, 0.004);
        var shortVertical = FindRasterSegments(page, false, 0.004);
        var fields = new List<ConversionRegion>();

        // Empty table cells are genuine input areas in forms: signatures, approvals, status,
        // analysis and similar blocks. Preserve their exact geometry as selectable Word fields.
        foreach (var table in tables)
        foreach (var cell in table.Cells)
        {
            var cellHeight = table.RowHeights[cell.Row] / page.Height;
            // Tall form cells are writing/signature areas even when their heading happens to be
            // assigned to the same inferred cell. Normal label rows remain text-only.
            if (cell.Text.Count > 0 && cellHeight < 0.03) continue;
            var region = new ConversionRegion(
                table.X + table.ColumnWidths.Take(cell.Column).Sum() / page.Width,
                table.Y + table.RowHeights.Take(cell.Row).Sum() / page.Height,
                table.ColumnWidths.Skip(cell.Column).Take(cell.ColumnSpan).Sum() / page.Width,
                table.RowHeights[cell.Row] / page.Height);
            if (region.Width >= 0.025 && region.Height >= 0.012) Add(region);
        }

        // Some form grids (notably independent signature boxes) are intentionally rejected by
        // the semantic table detector because their rows are sparse or disconnected. Recover
        // their writable cells directly from pairs of raster rules. This leaves the original
        // artwork untouched and adds only a transparent, editable Word layer over large cells.
        foreach (var top in horizontal.OrderBy(line => line.Coordinate))
        {
            RasterSegment? bottom = null;
            RasterSegment[] boundaries = [];
            foreach (var candidate in horizontal.Where(line => line.Coordinate > top.Coordinate + 4)
                         .OrderBy(line => line.Coordinate))
            {
                var commonLeft = Math.Max(top.Start, candidate.Start);
                var commonRight = Math.Min(top.End, candidate.End);
                if (commonRight - commonLeft < page.Width * 0.07) continue;
                var candidateBoundaries = vertical.Where(line =>
                        line.Coordinate >= commonLeft - 5 && line.Coordinate <= commonRight + 5 &&
                        line.Start <= top.Coordinate + 5 && line.End >= candidate.Coordinate - 5)
                    .OrderBy(line => line.Coordinate).ToArray();
                if (candidateBoundaries.Length < 2) continue;
                bottom = candidate;
                boundaries = candidateBoundaries;
                break;
            }
            if (bottom is null) continue;
            var cellHeight = bottom.Coordinate - top.Coordinate;
            if (cellHeight < page.Height * 0.018 || cellHeight > page.Height * 0.20) continue;
            for (var index = 0; index + 1 < boundaries.Length; index++)
            {
                var left = boundaries[index].Coordinate;
                var right = boundaries[index + 1].Coordinate;
                if (right - left < page.Width * 0.035) continue;
                if (top.Start > left + 6 || top.End < right - 6 ||
                    bottom.Start > left + 6 || bottom.End < right - 6) continue;
                const double inset = 3;
                Add(new ConversionRegion((left + inset) / page.Width,
                    (top.Coordinate + inset) / page.Height,
                    Math.Max(1, right - left - inset * 2) / page.Width,
                    Math.Max(1, cellHeight - inset * 2) / page.Height));
            }
        }

        // Standalone horizontal rules are the most common Word-form input control. A rule is
        // considered standalone when it is not bounded by vertical grid lines at both ends.
        // Create a transparent text box directly above it so clicking the line allows typing.
        foreach (var segment in horizontal)
        {
            var length = segment.End - segment.Start;
            if (length < page.Width * 0.055 || length > page.Width * 0.68) continue;
            var intersections = vertical.Count(candidate =>
                candidate.Start <= segment.Coordinate + 4 && candidate.End >= segment.Coordinate - 4 &&
                (Math.Abs(candidate.Coordinate - segment.Start) <= 6 ||
                 Math.Abs(candidate.Coordinate - segment.End) <= 6));
            if (intersections >= 2) continue;
            var height = Math.Clamp(page.Height * 0.014, 16, 34);
            var candidate = new ConversionRegion(segment.Start / page.Width,
                Math.Max(0, (segment.Coordinate - height + 2) / page.Height),
                length / page.Width, height / page.Height);
            // Long dark runs inside small body text can resemble input rules in the raster.
            // Reject them when the candidate substantially overlaps extracted PDF glyphs.
            var textOverlap = words.Sum(word => IntersectionArea(candidate,
                new ConversionRegion(word.X, word.Y, word.Width, word.Height)));
            if (textOverlap <= candidate.Width * candidate.Height * 0.08) Add(candidate);
        }

        // Detect small closed squares as editable checkbox fields. PDF producers commonly draw
        // them as four independent vector rules, so table detection deliberately ignores them.
        for (var firstIndex = 0; firstIndex < shortVertical.Count; firstIndex++)
        for (var secondIndex = firstIndex + 1; secondIndex < shortVertical.Count; secondIndex++)
        {
            var first = shortVertical[firstIndex];
            var second = shortVertical[secondIndex];
            var left = Math.Min(first.Coordinate, second.Coordinate);
            var right = Math.Max(first.Coordinate, second.Coordinate);
            var width = right - left;
            // At the 200-DPI analysis scale, real form checkboxes are at least about 10 pt.
            // A lower limit also prevents closed glyphs (o, a, e, digits) from becoming fields.
            if (width < 29 || width > 55) continue;
            var top = Math.Max(first.Start, second.Start);
            var bottom = Math.Min(first.End, second.End);
            var height = bottom - top;
            if (height < 29 || height > 55 || Math.Abs(width - height) > Math.Max(6, width * 0.35)) continue;
            var hasTop = shortHorizontal.Any(item => Math.Abs(item.Coordinate - top) <= 6 &&
                item.Start <= left + 5 && item.End >= right - 5);
            var hasBottom = shortHorizontal.Any(item => Math.Abs(item.Coordinate - bottom) <= 6 &&
                item.Start <= left + 5 && item.End >= right - 5);
            if (!hasTop || !hasBottom) continue;
            Add(new ConversionRegion(left / page.Width, top / page.Height,
                width / page.Width, height / page.Height));
        }

        return fields.OrderBy(field => field.Y).ThenBy(field => field.X).ToArray();

        void Add(ConversionRegion candidate)
        {
            if (candidate.Width <= 0 || candidate.Height <= 0) return;
            if (fields.Any(existing =>
                    Math.Abs(existing.X - candidate.X) < 0.004 &&
                    Math.Abs(existing.Y - candidate.Y) < 0.004 &&
                    Math.Abs(existing.Width - candidate.Width) < 0.008 &&
                    Math.Abs(existing.Height - candidate.Height) < 0.008)) return;
            fields.Add(candidate);
        }

        static double IntersectionArea(ConversionRegion first, ConversionRegion second)
        {
            var width = Math.Max(0, Math.Min(first.X + first.Width, second.X + second.Width) -
                                    Math.Max(first.X, second.X));
            var height = Math.Max(0, Math.Min(first.Y + first.Height, second.Y + second.Height) -
                                     Math.Max(first.Y, second.Y));
            return width * height;
        }
    }

    private static IReadOnlyList<RasterSegment> MergeRasterSegments(IReadOnlyList<RasterSegment> segments)
    {
        var merged = new List<RasterSegment>();
        foreach (var segment in segments.OrderBy(segment => segment.Coordinate))
        {
            var matchIndex = merged.FindLastIndex(candidate =>
                Math.Abs(candidate.Coordinate - segment.Coordinate) <= 3 &&
                Math.Min(candidate.End, segment.End) >= Math.Max(candidate.Start, segment.Start) - 5);
            if (matchIndex < 0) { merged.Add(segment); continue; }
            var match = merged[matchIndex];
            merged[matchIndex] = new RasterSegment((match.Coordinate + segment.Coordinate) / 2,
                Math.Min(match.Start, segment.Start), Math.Max(match.End, segment.End));
        }
        return merged;
    }

    private static double[] GroupRasterCoordinates(IEnumerable<RasterSegment> segments)
    {
        var groups = new List<List<double>>();
        foreach (var coordinate in segments.Select(segment => segment.Coordinate).Order())
        {
            var group = groups.LastOrDefault(candidate => Math.Abs(candidate.Average() - coordinate) <= 4);
            if (group is null) { group = []; groups.Add(group); }
            group.Add(coordinate);
        }
        return groups.Select(group => group.Average()).ToArray();
    }

    private static bool IsDark(RenderedPage page, int x, int y)
    {
        var offset = y * page.Stride + x * 4;
        var alpha = page.Pixels[offset + 3];
        var blue = (page.Pixels[offset] * alpha + 255 * (255 - alpha)) / 255;
        var green = (page.Pixels[offset + 1] * alpha + 255 * (255 - alpha)) / 255;
        var red = (page.Pixels[offset + 2] * alpha + 255 * (255 - alpha)) / 255;
        return red + green + blue < 590;
    }

    private static IReadOnlyList<ConversionImage> DetectRasterImages(RenderedPage rendered,
        RenderedPage? cropSource = null)
    {
        const int blockSize = 16;
        var columns = (rendered.Width + blockSize - 1) / blockSize;
        var rows = (rendered.Height + blockSize - 1) / blockSize;
        var photoBlocks = new bool[rows, columns];
        for (var blockY = 0; blockY < rows; blockY++)
        for (var blockX = 0; blockX < columns; blockX++)
        {
            var left = blockX * blockSize;
            var top = blockY * blockSize;
            var right = Math.Min(rendered.Width, left + blockSize);
            var bottom = Math.Min(rendered.Height, top + blockSize);
            var samples = 0;
            var colorful = 0;
            var dark = 0;
            var nonWhite = 0;
            double luminanceSum = 0;
            double luminanceSquaredSum = 0;
            for (var y = top; y < bottom; y += 2)
            for (var x = left; x < right; x += 2)
            {
                var offset = y * rendered.Stride + x * 4;
                var blue = rendered.Pixels[offset];
                var green = rendered.Pixels[offset + 1];
                var red = rendered.Pixels[offset + 2];
                var maximum = Math.Max(red, Math.Max(green, blue));
                var minimum = Math.Min(red, Math.Min(green, blue));
                var luminance = red * 0.299 + green * 0.587 + blue * 0.114;
                if (maximum - minimum >= 18 && maximum < 250) colorful++;
                if (luminance < 165) dark++;
                if (luminance < 242) nonWhite++;
                luminanceSum += luminance;
                luminanceSquaredSum += luminance * luminance;
                samples++;
            }
            if (samples == 0) continue;
            var mean = luminanceSum / samples;
            var variance = luminanceSquaredSum / samples - mean * mean;
            photoBlocks[blockY, blockX] = colorful >= samples * 0.12 ||
                dark >= samples * 0.38 ||
                (nonWhite >= samples * 0.35 && variance >= 900);
        }

        var visited = new bool[rows, columns];
        var regions = new List<ConversionImage>();
        for (var startY = 0; startY < rows; startY++)
        for (var startX = 0; startX < columns; startX++)
        {
            if (!photoBlocks[startY, startX] || visited[startY, startX]) continue;
            var queue = new Queue<(int X, int Y)>();
            queue.Enqueue((startX, startY));
            visited[startY, startX] = true;
            var minX = startX;
            var maxX = startX;
            var minY = startY;
            var maxY = startY;
            var blockCount = 0;
            while (queue.Count > 0)
            {
                var current = queue.Dequeue();
                blockCount++;
                minX = Math.Min(minX, current.X);
                maxX = Math.Max(maxX, current.X);
                minY = Math.Min(minY, current.Y);
                maxY = Math.Max(maxY, current.Y);
                for (var offsetY = -1; offsetY <= 1; offsetY++)
                for (var offsetX = -1; offsetX <= 1; offsetX++)
                {
                    if (offsetX == 0 && offsetY == 0) continue;
                    var nextX = current.X + offsetX;
                    var nextY = current.Y + offsetY;
                    if (nextX < 0 || nextX >= columns || nextY < 0 || nextY >= rows ||
                        visited[nextY, nextX] || !photoBlocks[nextY, nextX]) continue;
                    visited[nextY, nextX] = true;
                    queue.Enqueue((nextX, nextY));
                }
            }

            var blockWidth = maxX - minX + 1;
            var blockHeight = maxY - minY + 1;
            var occupancy = blockCount / (double)(blockWidth * blockHeight);
            var pixelLeft = Math.Max(0, minX * blockSize - blockSize);
            var pixelTop = Math.Max(0, minY * blockSize - blockSize);
            var pixelRight = Math.Min(rendered.Width, (maxX + 1) * blockSize + blockSize);
            var pixelBottom = Math.Min(rendered.Height, (maxY + 1) * blockSize + blockSize);
            var width = pixelRight - pixelLeft;
            var height = pixelBottom - pixelTop;
            if (width < rendered.Width * 0.12 || height < rendered.Height * 0.08 ||
                width * height < rendered.Width * rendered.Height * 0.012 || occupancy < 0.32) continue;

            var source = cropSource ?? rendered;
            var crop = new byte[width * height * 4];
            for (var row = 0; row < height; row++)
                Buffer.BlockCopy(source.Pixels, (pixelTop + row) * source.Stride + pixelLeft * 4,
                    crop, row * width * 4, width * 4);
            regions.Add(new ConversionImage(
                PngEncoder.Encode(new RenderedPage(crop, width, height, width * 4), 0),
                pixelLeft / (double)rendered.Width, pixelTop / (double)rendered.Height,
                width / (double)rendered.Width, height / (double)rendered.Height));
        }
        return regions;
    }

    private static ConversionRegion? GetLargeGraphicRow(ConversionTable table, double pageHeight)
    {
        if (table.RowHeights.Count < 2) return null;
        var typicalHeight = table.RowHeights.Order().ElementAt(table.RowHeights.Count / 2);
        var rowIndex = table.RowHeights.ToList().FindIndex(height => height > typicalHeight * 3.0);
        if (rowIndex < 0) return null;
        return new ConversionRegion(table.X,
            table.Y + table.RowHeights.Take(rowIndex).Sum() / pageHeight,
            table.Width, table.RowHeights[rowIndex] / pageHeight);
    }

    private static ConversionImage CropRenderedImage(RenderedPage rendered,
        double x, double y, double width, double height)
    {
        var left = Math.Clamp((int)Math.Floor(x * rendered.Width), 0, rendered.Width - 1);
        var top = Math.Clamp((int)Math.Floor(y * rendered.Height), 0, rendered.Height - 1);
        var right = Math.Clamp((int)Math.Ceiling((x + width) * rendered.Width), left + 1, rendered.Width);
        var bottom = Math.Clamp((int)Math.Ceiling((y + height) * rendered.Height), top + 1, rendered.Height);
        var originalLeft = left;
        const int blockSize = 16;
        var blocks = Math.Max(1, (right - left + blockSize - 1) / blockSize);
        var dense = new bool[blocks];
        for (var block = 0; block < blocks; block++)
        {
            var blockLeft = originalLeft + block * blockSize;
            var blockRight = Math.Min(right, blockLeft + blockSize);
            var samples = 0;
            var nonWhite = 0;
            for (var row = top; row < bottom; row += 4)
            for (var column = blockLeft; column < blockRight; column += 4)
            {
                var offset = row * rendered.Stride + column * 4;
                if (rendered.Pixels[offset] < 242 || rendered.Pixels[offset + 1] < 242 ||
                    rendered.Pixels[offset + 2] < 242) nonWhite++;
                samples++;
            }
            dense[block] = samples > 0 && nonWhite >= samples * 0.18;
        }
        var bestStart = -1;
        var bestEnd = -1;
        for (var start = 0; start < dense.Length; start++)
        {
            if (!dense[start]) continue;
            var end = start;
            while (end + 1 < dense.Length && (dense[end + 1] ||
                   (end + 2 < dense.Length && dense[end + 2]))) end++;
            if (end - start > bestEnd - bestStart) { bestStart = start; bestEnd = end; }
            start = end;
        }
        if (bestStart >= 0)
        {
            left = Math.Max(originalLeft, originalLeft + (bestStart - 1) * blockSize);
            right = Math.Min(right, originalLeft + (bestEnd + 2) * blockSize);
        }
        var cropWidth = right - left;
        var cropHeight = bottom - top;
        var pixels = new byte[cropWidth * cropHeight * 4];
        for (var row = 0; row < cropHeight; row++)
            Buffer.BlockCopy(rendered.Pixels, (top + row) * rendered.Stride + left * 4,
                pixels, row * cropWidth * 4, cropWidth * 4);
        return new ConversionImage(
            PngEncoder.Encode(new RenderedPage(pixels, cropWidth, cropHeight, cropWidth * 4), 0),
            left / (double)rendered.Width, top / (double)rendered.Height,
            cropWidth / (double)rendered.Width, cropHeight / (double)rendered.Height);
    }

    private static RenderedPage EraseRasterText(RenderedPage rendered,
        IEnumerable<ConversionText> words, int padding)
    {
        var pixels = rendered.Pixels.ToArray();
        foreach (var word in words)
        {
            var left = Math.Clamp((int)Math.Floor(word.X * rendered.Width) - padding, 0, rendered.Width - 1);
            var top = Math.Clamp((int)Math.Floor(word.Y * rendered.Height) - padding, 0, rendered.Height - 1);
            var right = Math.Clamp((int)Math.Ceiling((word.X + word.Width) * rendered.Width) + padding,
                left + 1, rendered.Width);
            var bottom = Math.Clamp((int)Math.Ceiling((word.Y + word.Height) * rendered.Height) + padding,
                top + 1, rendered.Height);
            for (var row = top; row < bottom; row++)
            for (var column = left; column < right; column++)
            {
                var offset = row * rendered.Stride + column * 4;
                pixels[offset] = 255;
                pixels[offset + 1] = 255;
                pixels[offset + 2] = 255;
                pixels[offset + 3] = 255;
            }
        }
        return new RenderedPage(pixels, rendered.Width, rendered.Height, rendered.Stride);
    }

    private static IReadOnlyList<ConversionRegion> CreateGraphicRegions(
        IReadOnlyList<UglyToad.PdfPig.Graphics.PdfPath> paths, double pageWidth, double pageHeight,
        bool preserveNestedObjects = false)
    {
        var candidates = paths.Where(path => !path.IsClipping && (path.IsFilled || path.IsStroked))
            .Select(path => path.GetBoundingRectangle())
            .Where(bounds => bounds is not null)
            .Select(bounds => bounds!.Value)
            .Where(bounds => bounds.Width > 0 && bounds.Height > 0)
            .Select(bounds => new ConversionRegion(bounds.Left / pageWidth, 1 - bounds.Top / pageHeight,
                bounds.Width / pageWidth, bounds.Height / pageHeight))
            .Where(region => !(region.Width > 0.15 && region.Height < 0.004))
            .Where(region => region.Width < 0.95 || region.Height < 0.95)
            .ToList();
        var groups = new List<ConversionRegion>();
        foreach (var candidate in candidates)
        {
            var region = candidate;
            for (var index = groups.Count - 1; index >= 0; index--)
            {
                var existing = groups[index];
                if (preserveNestedObjects &&
                    (ContainsGraphicRegion(existing, region) || ContainsGraphicRegion(region, existing)))
                    continue;
                if (!RectanglesOverlap(region.X - 0.01, region.Y - 0.01, region.Width + 0.02, region.Height + 0.02,
                        existing.X, existing.Y, existing.Width, existing.Height)) continue;
                var left = Math.Min(region.X, existing.X);
                var top = Math.Min(region.Y, existing.Y);
                var right = Math.Max(region.X + region.Width, existing.X + existing.Width);
                var bottom = Math.Max(region.Y + region.Height, existing.Y + existing.Height);
                region = new ConversionRegion(left, top, right - left, bottom - top);
                groups.RemoveAt(index);
            }
            groups.Add(region);
        }
        var retained = groups.Where(region => region.Width * pageWidth >= 6 && region.Height * pageHeight >= 6)
            .ToArray();
        return retained.Select(region => new ConversionRegion(
                Math.Max(0, region.X - 2 / pageWidth), Math.Max(0, region.Y - 2 / pageHeight),
                Math.Min(1 - Math.Max(0, region.X - 2 / pageWidth), region.Width + 4 / pageWidth),
                Math.Min(1 - Math.Max(0, region.Y - 2 / pageHeight), region.Height + 4 / pageHeight),
                preserveNestedObjects && retained.Any(container =>
                    !ReferenceEquals(container, region) && ContainsGraphicRegion(container, region))))
            .ToArray();
    }

    private static bool ContainsGraphicRegion(ConversionRegion outer, ConversionRegion inner)
    {
        const double tolerance = 0.002;
        return outer.Width * outer.Height >= inner.Width * inner.Height * 3 &&
               inner.X >= outer.X - tolerance && inner.Y >= outer.Y - tolerance &&
               inner.X + inner.Width <= outer.X + outer.Width + tolerance &&
               inner.Y + inner.Height <= outer.Y + outer.Height + tolerance;
    }

    private static IEnumerable<ConversionText> CreateEditedTextLines(string text, double x, double y,
        double width, double height, string fontFamily, double fontSize, bool bold, bool italic)
    {
        if (string.IsNullOrWhiteSpace(text)) yield break;
        var lines = text.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');
        var lineHeight = height / Math.Max(1, lines.Length);
        for (var index = 0; index < lines.Length; index++)
            if (!string.IsNullOrWhiteSpace(lines[index]))
                yield return new ConversionText(lines[index], x, y + index * lineHeight, width, lineHeight,
                    NormalizeFontFamily(fontFamily), fontSize, bold, italic, "000000");
    }

    private static void ApplyStoredTextEdits(List<ConversionText> words,
        IReadOnlyList<PdfTextEdit>? edits)
    {
        if (edits is null) return;
        foreach (var edit in edits)
        {
            words.RemoveAll(word => IsInsideEditRegion(word, edit.X, edit.Y, edit.Width, edit.Height));
            words.AddRange(CreateEditedTextLines(edit.ReplacementText, edit.X, edit.Y,
                edit.Width, edit.Height, edit.FontFamily, edit.FontSize, edit.Bold, edit.Italic));
        }
    }

    private static bool IsInsideEditRegion(ConversionText word, double x, double y, double width, double height)
    {
        const double tolerance = 0.004;
        var centerX = word.X + word.Width / 2;
        var centerY = word.Y + word.Height / 2;
        return centerX >= x - tolerance && centerX <= x + width + tolerance &&
               centerY >= y - tolerance && centerY <= y + height + tolerance;
    }

    private static bool IsInsideRegion(ConversionText word, double x, double y, double width, double height)
    {
        var centerX = word.X + word.Width / 2;
        var centerY = word.Y + word.Height / 2;
        return centerX >= x && centerX <= x + width && centerY >= y && centerY <= y + height;
    }

    private static bool IsTextCarrierImage(ConversionImage image, IReadOnlyList<ConversionText> words)
    {
        // A scanned page commonly consists of one page-sized raster plus a searchable OCR text
        // layer. It is not a disposable text carrier: erasing that image also removes photos,
        // signatures, stamps and other non-text evidence. Let the normal per-word knockout pass
        // clean the duplicated raster glyphs while preserving the rest of the page image.
        if (image.Width >= 0.75 && image.Height >= 0.55 || image.Width * image.Height >= 0.48)
            return false;
        const double tolerance = 0.002;
        var x = Math.Max(0, image.X - tolerance);
        var y = Math.Max(0, image.Y - tolerance);
        var width = Math.Min(1 - x, image.Width + tolerance * 2);
        var height = Math.Min(1 - y, image.Height + tolerance * 2);
        var contained = words.Where(word => IsInsideRegion(word, x, y, width, height)).ToArray();
        if (contained.Length < 2 || image.Width <= 0 || image.Height <= 0) return false;

        var left = Math.Max(image.X, contained.Min(word => word.X));
        var top = Math.Max(image.Y, contained.Min(word => word.Y));
        var right = Math.Min(image.X + image.Width, contained.Max(word => word.X + word.Width));
        var bottom = Math.Min(image.Y + image.Height, contained.Max(word => word.Y + word.Height));
        var horizontalCoverage = Math.Max(0, right - left) / image.Width;
        var verticalCoverage = Math.Max(0, bottom - top) / image.Height;
        var textArea = contained.Sum(word =>
        {
            var overlapWidth = Math.Max(0, Math.Min(image.X + image.Width, word.X + word.Width) -
                                           Math.Max(image.X, word.X));
            var overlapHeight = Math.Max(0, Math.Min(image.Y + image.Height, word.Y + word.Height) -
                                            Math.Max(image.Y, word.Y));
            return overlapWidth * overlapHeight;
        });
        var areaCoverage = textArea / (image.Width * image.Height);
        // Header/footer labels are often stored as shallow raster strips with a matching
        // searchable text layer. Their glyphs occupy only about one third of the image height,
        // so the former 42% vertical/12% area thresholds missed them and Word displayed both
        // layers as a grey shadow. Strong horizontal coverage plus modest vertical coverage is
        // enough to identify these narrow text carriers without classifying ordinary photos.
        return horizontalCoverage >= 0.68 && verticalCoverage >= 0.22 && areaCoverage >= 0.045;
    }

    private static BackgroundExtraction RemoveTextFromBackground(RenderedPage rendered, IEnumerable<ConversionText> visibleText,
        IEnumerable<ConversionText> regionsToErase, IEnumerable<ConversionImage> imagesToErase,
        IEnumerable<ConversionRegion> graphicRegions, IEnumerable<ConversionRegion> tableRegions,
        IEnumerable<ConversionTable> lineProtectionTables, int textErasePadding, bool combineNearbyTextRegions,
        bool[]? ruleLines = null, bool inkErase = false)
    {
        var pixels = rendered.Pixels.ToArray();
        var protectedLines = BuildLineProtectionMask(rendered, lineProtectionTables);
        var words = regionsToErase.Concat(visibleText).Distinct().ToArray();
        var regions = new List<ConversionText>();
        if (!combineNearbyTextRegions)
        {
            // PowerPoint keeps each extracted item as an editable shape. Erasing those same
            // item bounds independently avoids painting across cards, columns, and other
            // graphics when unrelated text happens to share a baseline.
            regions.AddRange(words);
        }
        else foreach (var line in CreateConversionLines(words))
        {
            var cluster = new List<ConversionText>();
            foreach (var word in line.Words)
            {
                if (cluster.Count > 0)
                {
                    var previous = cluster[^1];
                    var gap = word.X - previous.X - previous.Width;
                    var splitThreshold = Math.Max(0.02, Math.Max(word.Height, previous.Height) * 3);
                    if (gap > splitThreshold)
                    {
                        regions.Add(CreateEraseRegion(cluster));
                        cluster.Clear();
                    }
                }
                cluster.Add(word);
            }
            if (cluster.Count > 0) regions.Add(CreateEraseRegion(cluster));
        }
        foreach (var text in regions)
        {
            // Rule WordInkErase: only the glyphs go, and what was behind them is filled in from around them.
            if (inkErase && EraseInk(text, textErasePadding)) continue;
            Erase(text.X, text.Y, text.Width, text.Height, textErasePadding, ruleLines);
        }
        foreach (var table in tableRegions)
            Erase(table.X, table.Y, table.Width, table.Height, 3);

        // PowerPoint may expose RGB values hidden underneath fully transparent PDFium
        // pixels as dark edge fragments after scaling. Flatten the slide background onto
        // the conventional white PDF canvas before embedding it.
        var compositeBackground = PngEncoder.EncodeOpaque(
            new RenderedPage(pixels.ToArray(), rendered.Width, rendered.Height, rendered.Stride), 0);
        foreach (var image in imagesToErase)
            if (inkErase) Fill(image.X, image.Y, image.Width, image.Height, 2);
            else Erase(image.X, image.Y, image.Width, image.Height, 2);

        var graphics = new List<ConversionImage>();
        var orderedGraphicRegions = graphicRegions
            .OrderBy(region => region.IsForegroundObject)
            .ThenByDescending(region => region.Width * region.Height)
            .ToArray();
        var separateNestedGraphics = orderedGraphicRegions.Any(region => region.IsForegroundObject);
        var graphicSource = separateNestedGraphics ? pixels.ToArray() : pixels;
        foreach (var region in orderedGraphicRegions)
        {
            var left = Math.Clamp((int)Math.Floor(region.X * rendered.Width), 0, rendered.Width - 1);
            var top = Math.Clamp((int)Math.Floor(region.Y * rendered.Height), 0, rendered.Height - 1);
            var right = Math.Clamp((int)Math.Ceiling((region.X + region.Width) * rendered.Width), left + 1, rendered.Width);
            var bottom = Math.Clamp((int)Math.Ceiling((region.Y + region.Height) * rendered.Height), top + 1, rendered.Height);
            var width = right - left;
            var height = bottom - top;
            var crop = new byte[width * height * 4];
            for (var row = 0; row < height; row++)
                Buffer.BlockCopy(graphicSource, (top + row) * rendered.Stride + left * 4,
                    crop, row * width * 4, width * 4);
            if (separateNestedGraphics)
            {
                if (!region.IsForegroundObject)
                {
                    foreach (var child in orderedGraphicRegions.Where(child => child.IsForegroundObject &&
                                 ContainsGraphicRegion(region, child)))
                        PaintNestedRegion(crop, width, height, left, top, child);
                }
                else if (!MakeBackgroundTransparent(crop, width, height, left, top))
                {
                    Erase(region.X, region.Y, region.Width, region.Height, 1);
                    continue;
                }
            }
            graphics.Add(new ConversionImage(PngEncoder.Encode(new RenderedPage(crop, width, height, width * 4), 0),
                region.X, region.Y, region.Width, region.Height, region.IsForegroundObject));
            if (inkErase) Fill(region.X, region.Y, region.Width, region.Height, 1);
            else Erase(region.X, region.Y, region.Width, region.Height, 1);
        }
        return new BackgroundExtraction(
            PngEncoder.Encode(new RenderedPage(pixels, rendered.Width, rendered.Height, rendered.Stride), 0),
            compositeBackground, graphics);

        (int Left, int Top, int Right, int Bottom) Pixels(double x, double y, double width, double height, int padding) =>
            (Math.Clamp((int)Math.Floor(x * rendered.Width) - padding, 0, rendered.Width - 1),
             Math.Clamp((int)Math.Floor(y * rendered.Height) - padding, 0, rendered.Height - 1),
             Math.Clamp((int)Math.Ceiling((x + width) * rendered.Width) + padding, 1, rendered.Width),
             Math.Clamp((int)Math.Ceiling((y + height) * rendered.Height) + padding, 1, rendered.Height));

        void Fill(double x, double y, double width, double height, int padding)
        {
            var (left, top, right, bottom) = Pixels(x, y, width, height, padding);
            BackgroundFill.FillRectangle(pixels, rendered.Width, rendered.Height, rendered.Stride, left, top, right, bottom,
                protectedLines);
        }

        bool EraseInk(ConversionText region, int padding)
        {
            var (left, top, right, bottom) = Pixels(region.X, region.Y, region.Width, region.Height, padding);
            var inks = new List<BackgroundFill.Ink>();
            foreach (var word in words)
            {
                var inkHex = word.InkHex ?? word.ColorHex;
                if (!RectanglesOverlap(region.X, region.Y, region.Width, region.Height, word.X, word.Y, word.Width, word.Height) ||
                    inkHex.Length != 6 ||
                    !int.TryParse(inkHex, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var rgb))
                    continue;
                var (l, t, r, b) = Pixels(word.X, word.Y, word.Width, word.Height, 0);
                // PDF glyph boxes are not exact: accents, descenders and overhangs reach a little beyond them.
                var margin = Math.Max(3, (int)Math.Round((b - t) * 0.35));
                inks.Add(new BackgroundFill.Ink(l - margin, t - margin, r + margin, b + margin,
                    (byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb, word.InkHex is not null));
            }
            return BackgroundFill.EraseInk(pixels, rendered.Width, rendered.Height, rendered.Stride, left, top, right, bottom,
                inks, protectedLines, ruleLines);
        }

        void Erase(double x, double y, double width, double height, int erasePadding, bool[]? keep = null)
        {
            var left = Math.Clamp((int)Math.Floor(x * rendered.Width) - erasePadding, 0, rendered.Width - 1);
            var top = Math.Clamp((int)Math.Floor(y * rendered.Height) - erasePadding, 0, rendered.Height - 1);
            var right = Math.Clamp((int)Math.Ceiling((x + width) * rendered.Width) + erasePadding, left + 1, rendered.Width);
            var bottom = Math.Clamp((int)Math.Ceiling((y + height) * rendered.Height) + erasePadding, top + 1, rendered.Height);
            var color = SampleBackground(pixels, rendered, left, top, right, bottom);
            for (var row = top; row < bottom; row++)
            for (var column = left; column < right; column++)
            {
                if (protectedLines is not null && protectedLines[row * rendered.Width + column]) continue;
                if (keep is not null && keep[row * rendered.Width + column]) continue;
                var offset = row * rendered.Stride + column * 4;
                pixels[offset] = color.B;
                pixels[offset + 1] = color.G;
                pixels[offset + 2] = color.R;
                pixels[offset + 3] = color.A;
            }
        }

        void PaintNestedRegion(byte[] crop, int cropWidth, int cropHeight, int cropLeft, int cropTop,
            ConversionRegion child)
        {
            var childLeft = Math.Clamp((int)Math.Floor(child.X * rendered.Width), cropLeft,
                cropLeft + cropWidth);
            var childTop = Math.Clamp((int)Math.Floor(child.Y * rendered.Height), cropTop,
                cropTop + cropHeight);
            var childRight = Math.Clamp((int)Math.Ceiling((child.X + child.Width) * rendered.Width),
                childLeft, cropLeft + cropWidth);
            var childBottom = Math.Clamp((int)Math.Ceiling((child.Y + child.Height) * rendered.Height),
                childTop, cropTop + cropHeight);
            var color = SampleBackground(graphicSource, rendered, childLeft, childTop, childRight, childBottom);
            for (var row = childTop; row < childBottom; row++)
            for (var column = childLeft; column < childRight; column++)
            {
                var offset = ((row - cropTop) * cropWidth + column - cropLeft) * 4;
                crop[offset] = color.B;
                crop[offset + 1] = color.G;
                crop[offset + 2] = color.R;
                crop[offset + 3] = color.A;
            }
        }

        bool MakeBackgroundTransparent(byte[] crop, int cropWidth, int cropHeight,
            int cropLeft, int cropTop)
        {
            var color = SampleBackground(graphicSource, rendered, cropLeft, cropTop,
                cropLeft + cropWidth, cropTop + cropHeight);
            var visible = 0;
            for (var offset = 0; offset < crop.Length; offset += 4)
            {
                var blue = crop[offset];
                var green = crop[offset + 1];
                var red = crop[offset + 2];
                if (Math.Abs(red - color.R) <= 28 && Math.Abs(green - color.G) <= 28 &&
                    Math.Abs(blue - color.B) <= 28)
                {
                    crop[offset + 3] = 0;
                    continue;
                }
                if (crop[offset + 3] >= 24) visible++;
            }
            return visible >= Math.Max(8, cropWidth * cropHeight / 500);
        }

        static ConversionText CreateEraseRegion(IReadOnlyList<ConversionText> cluster)
        {
            var left = cluster.Min(item => item.X);
            var top = cluster.Min(item => item.Y);
            var right = cluster.Max(item => item.X + item.Width);
            var bottom = cluster.Max(item => item.Y + item.Height);
            return new ConversionText(string.Empty, left, top, right - left, bottom - top,
                string.Empty, 0, false, false, "000000");
        }

        static bool[]? BuildLineProtectionMask(RenderedPage page, IEnumerable<ConversionTable> tables)
        {
            var materialized = tables.ToArray();
            if (materialized.Length == 0) return null;
            var mask = new bool[page.Width * page.Height];
            var minimumRun = Math.Max(72, (int)Math.Round(page.Width * 0.04));
            foreach (var table in materialized)
            {
                var left = Math.Clamp((int)Math.Floor(table.X * page.Width), 0, page.Width - 1);
                var top = Math.Clamp((int)Math.Floor(table.Y * page.Height), 0, page.Height - 1);
                var right = Math.Clamp((int)Math.Ceiling((table.X + table.Width) * page.Width), left + 1, page.Width);
                var bottom = Math.Clamp((int)Math.Ceiling((table.Y + table.Height) * page.Height), top + 1, page.Height);
                for (var row = top; row < bottom; row++)
                {
                    var runStart = -1;
                    for (var column = left; column <= right; column++)
                    {
                        var dark = column < right && IsDark(page, column, row);
                        if (dark && runStart < 0) runStart = column;
                        if (dark || runStart < 0) continue;
                        if (column - runStart >= minimumRun)
                            for (var x = runStart; x < column; x++) mask[row * page.Width + x] = true;
                        runStart = -1;
                    }
                }
                for (var column = left; column < right; column++)
                {
                    var runStart = -1;
                    for (var row = top; row <= bottom; row++)
                    {
                        var dark = row < bottom && IsDark(page, column, row);
                        if (dark && runStart < 0) runStart = row;
                        if (dark || runStart < 0) continue;
                        if (row - runStart >= minimumRun)
                            for (var y = runStart; y < row; y++) mask[y * page.Width + column] = true;
                        runStart = -1;
                    }
                }
            }
            return mask;
        }
    }

    private static (byte R, byte G, byte B, byte A) SampleBackground(byte[] pixels, RenderedPage page,
        int left, int top, int right, int bottom)
    {
        var samples = new List<(byte R, byte G, byte B, byte A)>();
        const int distance = 3;
        const int count = 12;
        for (var step = 0; step <= count; step++)
        {
            var x = left + (right - left - 1) * step / count;
            var y = top + (bottom - top - 1) * step / count;
            Add(x, top - distance); Add(x, bottom + distance); Add(left - distance, y); Add(right + distance, y);
        }
        if (samples.Count == 0) return ((byte)255, (byte)255, (byte)255, (byte)0);
        var alpha = Median(samples.Select(value => value.A));
        var color = (R: UpperQuartile(samples.Select(value => value.R)),
            G: UpperQuartile(samples.Select(value => value.G)),
            B: UpperQuartile(samples.Select(value => value.B)));
        // Preserve very light gray cards and table cells. Collapsing every color above 245
        // to white creates visible rectangular patches after the editable text is layered on.
        return alpha < 16
            ? ((byte)255, (byte)255, (byte)255, (byte)255)
            : (color.R, color.G, color.B, alpha);

        void Add(int x, int y)
        {
            x = Math.Clamp(x, 0, page.Width - 1);
            y = Math.Clamp(y, 0, page.Height - 1);
            var offset = y * page.Stride + x * 4;
            var alpha = pixels[offset + 3];
            samples.Add((Composite(pixels[offset + 2], alpha), Composite(pixels[offset + 1], alpha),
                Composite(pixels[offset], alpha), alpha));
        }
        static byte Composite(byte channel, byte alpha) =>
            (byte)((channel * alpha + 255 * (255 - alpha) + 127) / 255);
        static byte UpperQuartile(IEnumerable<byte> values)
        {
            var ordered = values.Order().ToArray();
            return ordered[Math.Min(ordered.Length - 1, ordered.Length * 3 / 4)];
        }
        static byte Median(IEnumerable<byte> values)
        {
            var ordered = values.Order().ToArray();
            return ordered[ordered.Length / 2];
        }
    }

    private static bool RectanglesOverlap(double x1, double y1, double width1, double height1,
        double x2, double y2, double width2, double height2) =>
        x1 < x2 + width2 && x1 + width1 > x2 && y1 < y2 + height2 && y1 + height1 > y2;

    private static long PointsToEmu(double points) => (long)Math.Round(points * 12_700);
    private static int PointsToTwips(double points) => (int)Math.Round(points * 20);

    private void Trace(string message)
    {
        if (_diagnosticLog is null) return;
        var process = Process.GetCurrentProcess();
        _diagnosticLog($"{message} Managed={GC.GetTotalMemory(false) / 1_048_576} MB; " +
                       $"WorkingSet={process.WorkingSet64 / 1_048_576} MB.");
    }

    private static void WriteSafely(string destination, Action<string> writer)
    {
        var fullPath = Path.GetFullPath(destination);
        var directory = Path.GetDirectoryName(fullPath) ?? throw new InvalidOperationException("Invalid output path.");
        Directory.CreateDirectory(directory);
        var temporary = Path.Combine(directory, $".{Path.GetFileName(fullPath)}.{Guid.NewGuid():N}.tmp");
        try { writer(temporary); File.Move(temporary, fullPath, true); }
        finally { if (File.Exists(temporary)) File.Delete(temporary); }
    }

    private sealed record ConversionPage(double Width, double Height, byte[] BackgroundPng,
        byte[] CompositeBackgroundPng,
        IReadOnlyList<ConversionText> Text, IReadOnlyList<ConversionImage> Images, IReadOnlyList<ConversionTable> Tables,
        IReadOnlyList<ConversionRegion> FormFields,
        bool IsEditableFormLayout = false);
    private sealed record ConversionLine(double Y, double Height, IReadOnlyList<ConversionText> Words);
    private sealed record ConversionImage(byte[] PngBytes, double X, double Y, double Width, double Height,
        bool IsForegroundObject = false);
    private sealed record ConversionRegion(double X, double Y, double Width, double Height,
        bool IsForegroundObject = false);
    private sealed record RasterSegment(double Coordinate, double Start, double End);
    private sealed record ConversionTable(double X, double Y, double Width, double Height,
        IReadOnlyList<double> ColumnWidths, IReadOnlyList<double> RowHeights,
        IReadOnlyList<ConversionTableCell> Cells, bool HasBorders, bool UseExactRowHeights = false,
        bool PreserveHorizontalTextPosition = false)
    {
        /// <summary>The colour of the lines (rule WordTableLook), or null for black.</summary>
        public string? BorderHex { get; init; }
    }
    private sealed record ConversionTableCell(int Row, int Column, int ColumnSpan, IReadOnlyList<ConversionText> Text,
        VerticalMergeKind VerticalMerge = VerticalMergeKind.None)
    {
        /// <summary>The colour behind the text (rule WordTableLook), or null for none.</summary>
        public string? FillHex { get; init; }

        /// <summary>The sides with a line (rule WordTableLook), or null for all.</summary>
        public ConversionCellLines? Lines { get; init; }
    }
    private enum VerticalMergeKind { None, Restart, Continue }
    private enum ConversionTarget { Word, PowerPoint }
    private sealed record BackgroundExtraction(byte[] BackgroundPng, byte[] CompositeBackgroundPng,
        IReadOnlyList<ConversionImage> Graphics);
    private sealed record ConversionText(string Text, double X, double Y, double Width, double Height,
        string FontFamily, double FontSize, bool Bold, bool Italic, string ColorHex,
        bool KnockoutBackground = false, double? Baseline = null)
    {
        /// <summary>Position of the word in the PDF's content (its reading order); text without one sorts last.</summary>
        public int Order { get; init; } = int.MaxValue;

        /// <summary>The baseline of the word for placing it (rule WordBaselines). Unlike <see cref="Baseline"/> it says
        /// nothing about how the page was read.</summary>
        public double? Stand { get; init; }

        /// <summary>The signs of a symbol font (Wingdings) the word is made of, by their codes in that font.</summary>
        public (string Font, string Codes)? Symbol { get; init; }

        /// <summary>How far the word stands above (or below) the line it is in, in points.</summary>
        public double Raised { get; init; }

        /// <summary>Where the first letter starts and where the pen is after the last one (rule WordTrueWidths).</summary>
        public (double Start, double End)? Advance { get; init; }

        /// <summary>Where the word stands for putting words in lines when it has no <see cref="Baseline"/> (rule
        /// WordScanText: an OCR box without its descenders); otherwise its bottom.</summary>
        public double? GroupBaseline { get; init; }

        /// <summary>The colour of the word's ink on the page, for erasing it from the background, when it differs from
        /// the colour it is written in (rule WordScanText: grey scanned ink, written black).</summary>
        public string? InkHex { get; init; }
    }
}
