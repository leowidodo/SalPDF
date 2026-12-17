// Copyright (C) 2026 Leo R Widodo
// SPDX-License-Identifier: AGPL-3.0-or-later
// Ported from SalPDF 0.28.0 (Excel/PdfExcelConversionService.cs): the "Exact" conversion. Parsing via PdfPig/PDFsharp, rendering via IPdfEngine (ADR-0002).


using SalPDF.Conversion.Exact.Support;
using UglyToad.PdfPig;
using UglyToad.PdfPig.Content;

namespace SalPDF.Conversion.Exact.Excel;

/// <summary>
/// Standalone PDF-to-Excel conversion pipeline. It intentionally owns extraction,
/// layout analysis and workbook authoring so changes here cannot alter Word or PowerPoint conversion.
/// </summary>
internal sealed class PdfExcelConversionService
{
    private readonly PdfFileService _files;
    private readonly PdfRenderService _renderer;
    private readonly IPdfOcrService? _ocr;

    /// <summary>Called before each page is analysed: (pages done, page count). Added in the port for progress.</summary>
    public Action<int, int>? PageStarted { get; init; }

    /// <summary>Rule switches (rules.json); the Excel rules are <see cref="ConversionRules.ExcelPageBackground"/> and
    /// <see cref="ConversionRules.ExcelStackedPages"/>.</summary>
    public ConversionRules Rules { get; init; } = ConversionRules.None;

    /// <summary>Read with OCR only what the page does not say itself: a page without text, or a scan with no more than a
    /// stamp or page number on it. Otherwise a page with few words (a title page) is read with OCR too, as in 0.28.</summary>
    public bool OcrScansOnly { get; init; }

    /// <summary>Also list the shapes drawn on each page (<see cref="ExcelPageLayout.Drawings"/>).</summary>
    public bool ListDrawings { get; init; }

    public PdfExcelConversionService(PdfFileService files, PdfRenderService renderer,
        IPdfOcrService? ocr = null)
    {
        _files = files;
        _renderer = renderer;
        _ocr = ocr;
    }

    public void Convert(IReadOnlyList<PageReference> pages, string destination,
        ExcelWorksheetMode mode = ExcelWorksheetMode.OneWorksheetPerPage)
    {
        ArgumentNullException.ThrowIfNull(pages);
        if (pages.Count == 0) throw new ArgumentException("At least one page is required.", nameof(pages));

        WriteSafely(destination, path =>
        {
            var snapshot = Path.Combine(Path.GetTempPath(), $"SalPDF-excel-{Guid.NewGuid():N}.pdf");
            try
            {
                _files.SavePages(pages, snapshot);
                var table = mode is ExcelWorksheetMode.DataTables or ExcelWorksheetMode.SingleWorksheet;
                var layouts = ExtractLayouts(snapshot, rulings: table);
                if (table) ExcelTableWorkbookWriter.Write(layouts, path, singleSheet: mode == ExcelWorksheetMode.SingleWorksheet);
                else ExcelWorkbookWriter.Write(layouts, path, mode, Rules.ExcelStackedPages);
            }
            finally
            {
                _renderer.Release(snapshot);
                if (File.Exists(snapshot)) File.Delete(snapshot);
            }
        });
    }

    /// <summary>
    /// Flowing Word (<see cref="WordLayout.Flowing"/>): the same page analysis as the data tables (text, ruled lines,
    /// pictures as the page shows them), made into paragraphs in reading order (<see cref="Flow.FlowLayout"/>). Each page
    /// is reduced to its flow as soon as it is analysed, so its rendering is not kept.
    /// </summary>
    public void ConvertToFlowingWord(IReadOnlyList<PageReference> pages, string destination, IReadOnlyList<IReadOnlyList<Epub.BookLink>>? links = null)
    {
        ArgumentNullException.ThrowIfNull(pages);
        if (pages.Count == 0) throw new ArgumentException("At least one page is required.", nameof(pages));

        WriteSafely(destination, path =>
        {
            var snapshot = Path.Combine(Path.GetTempPath(), $"SalPDF-word-{Guid.NewGuid():N}.pdf");
            try
            {
                _files.SavePages(pages, snapshot);
                var flow = EnumerateLayouts(snapshot, rulings: true).Select((layout, index) => Flow.FlowLayout.Build(layout, rules: Rules, links: links?[index])).ToList();
                Flow.FlowWordWriter.Write(Flow.FlowDocument.Finish(flow, Rules), path);
            }
            finally
            {
                _renderer.Release(snapshot);
                if (File.Exists(snapshot)) File.Delete(snapshot);
            }
        });
    }

    /// <summary>The pages of <paramref name="snapshot"/> analysed one at a time for an e-book: words, ruled lines and the
    /// pictures as the page shows them.</summary>
    internal IEnumerable<ExcelPageLayout> EnumerateForBook(string snapshot) => EnumerateLayouts(snapshot, rulings: true);

    /// <param name="rulings">Also find the ruled lines of each page (<see cref="ExcelPageLayout.Rulings"/>).</param>
    private IReadOnlyList<ExcelPageLayout> ExtractLayouts(string snapshot, bool rulings = false) => [.. EnumerateLayouts(snapshot, rulings)];

    /// <summary>The pages analysed one at a time, as they are enumerated.</summary>
    private IEnumerable<ExcelPageLayout> EnumerateLayouts(string snapshot, bool rulings)
    {
        using var document = PdfDocument.Open(snapshot);
        var storedEdits = _files.ReadTextEdits(snapshot);
        for (var index = 0; index < document.NumberOfPages; index++)
        {
            PageStarted?.Invoke(index, document.NumberOfPages);
            var page = document.GetPage(index + 1);
            var rendered = _renderer.Render(new PageReference(snapshot, index), 2200);
            var native = page.GetWords().Where(word => !string.IsNullOrWhiteSpace(word.Text))
                .Select(word => FromPdfWord(word, page.Width, page.Height))
                .Where(IsUsefulText).ToList();

            var scan = page.GetImages().Any(image => image.Bounds.Width * image.Bounds.Height >= 0.72 * page.Width * page.Height);
            var usedOcr = OcrScansOnly && native.Count is > 0 and < 12 ? scan : ShouldUseOcr(native);
            var recognizedPage = false;
            if (usedOcr && _ocr is not null)
            {
                var recognized = _ocr.RecognizeAsync(PngEncoder.Encode(rendered, 0))
                    .GetAwaiter().GetResult()
                    .Where(word => !string.IsNullOrWhiteSpace(word.Text))
                    .Select(word => FromOcrWord(word, page.Height)).Where(IsUsefulText).ToList();
                recognizedPage = recognized.Count > 0;
                if (recognized.Count >= Math.Max(4, native.Count)) native = recognized;
                else MergeMissingOcrWords(native, recognized);
            }

            var edits = index < storedEdits.Count ? storedEdits[index] : null;
            if (edits is not null) ApplyEdits(native, edits);

            // A row of decorative cards is often reported as a one-row "table" by PDF
            // geometry. Keep only grids with at least two rows and two columns as native
            // Excel tables; cards and callout boxes are emitted as selectable drawings.
            var tables = ExcelLayoutAnalyzer.DetectTables(page, rendered)
                .Where(table => table.Rows.Count >= 3 && table.Columns.Count >= 3)
                // Rule ExcelPageBackground: a grid without any text is decoration; it stays in the background picture
                // instead of becoming empty bordered cells drawn twice.
                .Where(table => !Rules.ExcelPageBackground || native.Any(word =>
                    word.X + word.Width / 2 >= table.X && word.X + word.Width / 2 <= table.X + table.Width &&
                    word.Y + word.Height / 2 >= table.Y && word.Y + word.Height / 2 <= table.Y + table.Height))
                .ToArray();
            var sourceImages = page.GetImages().Select(image => FromPdfImage(image, page.Width, page.Height))
                .Where(image => image is not null).Cast<ExcelImage>()
                .Where(image => !usedOcr || image.Width * image.Height < 0.72)
                .ToArray();
            // Rule ExcelPageBackground: a photo covering the page is part of the background; the other pictures are cut
            // from the rendered page, so soft masks, clipping and the true aspect ratio come out as in the PDF (the raw
            // image data has none of them, and a picture reaching past the page edge was squeezed into it).
            if (Rules.ExcelPageBackground)
                sourceImages = sourceImages
                    .Where(image => !(image.Width >= 0.9 && image.Height >= 0.9 || image.Width * image.Height >= 0.75))
                    .Select(image => image with { PngBytes = CropRendered(rendered, image) })
                    .ToArray();
            // Rule ExcelPageBackground: the text leaves by its own pixels (a banner keeps its colour under white text);
            // drawings cut from it and the background pictures then match.
            var textFree = Rules.ExcelPageBackground ? EraseText(rendered, native) : RemoveTextFromGraphics(rendered, native);
            var graphicRegions = CreateGraphicRegions(page.Paths, page.Width, page.Height)
                .Where(region => !tables.Any(table => RectanglesOverlap(region.X, region.Y,
                    region.Width, region.Height, table.X, table.Y, table.Width, table.Height)))
                .Where(region => !sourceImages.Any(image => RectanglesOverlap(region.X, region.Y,
                    region.Width, region.Height, image.X, image.Y, image.Width, image.Height)))
                .ToArray();
            var images = sourceImages.Concat(CropGraphics(textFree, graphicRegions)).ToArray();
            // Data tables: the pictures as the page shows them, found in the rendered page without its text and lines.
            var pageRulings = rulings ? ExcelLayoutAnalyzer.DetectRulings(page, rendered) : [];
            if (rulings)
                images = ExcelPictureFinder.Find(Rules.ExcelPageBackground ? textFree : EraseText(rendered, native), pageRulings).ToArray();
            yield return new ExcelPageLayout(page.Width, page.Height, rendered,
                native.OrderBy(word => word.Y).ThenBy(word => word.X).ToArray(), tables, images)
            {
                Background = Rules.ExcelPageBackground ? CreateBackground(textFree, tables, images) : [],
                Rulings = pageRulings,
                Recognized = recognizedPage,
                Scan = scan,
                Drawings = ListDrawings ? [.. Drawings(page)] : [],
            };
        }
    }

    /// <summary>Rule ExcelPageBackground: the rendered page without its text; only the glyph pixels go (found by the
    /// colour of the text), filled in from around them.</summary>
    private static RenderedPage EraseText(RenderedPage rendered, IReadOnlyList<ExcelText> words)
    {
        var pixels = rendered.Pixels.ToArray();
        int Px(double value, int size) => Math.Clamp((int)Math.Round(value * size), 0, size);
        foreach (var word in words)
        {
            int left = Px(word.X, rendered.Width), top = Px(word.Y, rendered.Height);
            int right = Px(word.X + word.Width, rendered.Width), bottom = Px(word.Y + word.Height, rendered.Height);
            var margin = Math.Max(3, (int)Math.Round((bottom - top) * 0.35));
            (left, top) = (Math.Max(0, left - margin), Math.Max(0, top - margin));
            (right, bottom) = (Math.Min(rendered.Width, right + margin), Math.Min(rendered.Height, bottom + margin));
            var erased = int.TryParse(word.ColorHex, System.Globalization.NumberStyles.HexNumber,
                             System.Globalization.CultureInfo.InvariantCulture, out var rgb) &&
                         BackgroundFill.EraseInk(pixels, rendered.Width, rendered.Height, rendered.Stride, left, top, right,
                             bottom, [new BackgroundFill.Ink(left, top, right, bottom, (byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb)],
                             null, null);
            if (!erased)
                BackgroundFill.FillRectangle(pixels, rendered.Width, rendered.Height, rendered.Stride, left, top, right, bottom, null);
        }
        return new RenderedPage(pixels, rendered.Width, rendered.Height, rendered.Stride);
    }

    /// <summary>
    /// Rule ExcelPageBackground: the page without its text and without the pictures that are placed on their own, cut
    /// into pieces around the tables. Excel draws pictures over the cells and a click on a picture selects it, so the
    /// tables, whose cells hold their text, stay free.
    /// </summary>
    /// <param name="textFree">The rendered page with its text erased (<see cref="EraseText"/>).</param>
    private static IReadOnlyList<ExcelImage> CreateBackground(RenderedPage textFree, IReadOnlyList<ExcelTable> tables,
        IReadOnlyList<ExcelImage> images)
    {
        var rendered = textFree;
        var pixels = textFree.Pixels.ToArray();
        int Px(double value, int size) => Math.Clamp((int)Math.Round(value * size), 0, size);
        foreach (var image in images)
            BackgroundFill.FillRectangle(pixels, rendered.Width, rendered.Height, rendered.Stride,
                Math.Max(0, Px(image.X, rendered.Width) - 2), Math.Max(0, Px(image.Y, rendered.Height) - 2),
                Math.Min(rendered.Width, Px(image.X + image.Width, rendered.Width) + 2),
                Math.Min(rendered.Height, Px(image.Y + image.Height, rendered.Height) + 2), null);

        // Pieces: horizontal bands between the table edges; in a band, the spans beside the tables crossing it.
        var holes = tables.Select(table => (Left: Px(table.X, rendered.Width), Top: Px(table.Y, rendered.Height),
            Right: Px(table.X + table.Width, rendered.Width), Bottom: Px(table.Y + table.Height, rendered.Height))).ToArray();
        var edges = holes.SelectMany(hole => new[] { hole.Top, hole.Bottom }).Append(0).Append(rendered.Height)
            .Distinct().Order().ToArray();
        var pieces = new List<ExcelImage>();
        for (var band = 0; band < edges.Length - 1; band++)
        {
            int top = edges[band], bottom = edges[band + 1];
            if (bottom - top < 2) continue;
            var x = 0;
            foreach (var hole in holes.Where(hole => hole.Top < bottom && hole.Bottom > top).OrderBy(hole => hole.Left))
            {
                if (hole.Left - x >= 2) pieces.Add(Piece(x, top, hole.Left, bottom));
                x = Math.Max(x, hole.Right);
            }
            if (rendered.Width - x >= 2) pieces.Add(Piece(x, top, rendered.Width, bottom));
        }
        return pieces;

        ExcelImage Piece(int left, int top, int right, int bottom)
        {
            var width = right - left;
            var height = bottom - top;
            var crop = new byte[width * height * 4];
            for (var row = 0; row < height; row++)
                Buffer.BlockCopy(pixels, (top + row) * rendered.Stride + left * 4, crop, row * width * 4, width * 4);
            return new ExcelImage(PngEncoder.EncodeOpaque(new RenderedPage(crop, width, height, width * 4), 0),
                left / (double)rendered.Width, top / (double)rendered.Height,
                width / (double)rendered.Width, height / (double)rendered.Height);
        }
    }

    private static byte[] CropRendered(RenderedPage rendered, ExcelImage image)
    {
        var left = Math.Clamp((int)Math.Floor(image.X * rendered.Width), 0, rendered.Width - 1);
        var top = Math.Clamp((int)Math.Floor(image.Y * rendered.Height), 0, rendered.Height - 1);
        var right = Math.Clamp((int)Math.Ceiling((image.X + image.Width) * rendered.Width), left + 1, rendered.Width);
        var bottom = Math.Clamp((int)Math.Ceiling((image.Y + image.Height) * rendered.Height), top + 1, rendered.Height);
        var width = right - left;
        var height = bottom - top;
        var crop = new byte[width * height * 4];
        for (var row = 0; row < height; row++)
            Buffer.BlockCopy(rendered.Pixels, (top + row) * rendered.Stride + left * 4, crop, row * width * 4, width * 4);
        return PngEncoder.EncodeOpaque(new RenderedPage(crop, width, height, width * 4), 0);
    }

    private static bool ShouldUseOcr(IReadOnlyCollection<ExcelText> words)
    {
        if (words.Count < 12) return true;
        var characters = words.SelectMany(word => word.Text).ToArray();
        return characters.Length > 0 && characters.Count(char.IsLetterOrDigit) < characters.Length * 0.42;
    }

    private static void MergeMissingOcrWords(List<ExcelText> target, IEnumerable<ExcelText> candidates)
    {
        foreach (var candidate in candidates)
        {
            var centerX = candidate.X + candidate.Width / 2;
            var centerY = candidate.Y + candidate.Height / 2;
            if (target.Any(existing => centerX >= existing.X - 0.003 && centerX <= existing.X + existing.Width + 0.003 &&
                                       centerY >= existing.Y - 0.003 && centerY <= existing.Y + existing.Height + 0.003))
                continue;
            target.Add(candidate);
        }
    }

    private static ExcelText FromPdfWord(Word word, double pageWidth, double pageHeight)
    {
        var box = word.BoundingBox;
        var rawFont = word.FontName ?? word.Letters.FirstOrDefault()?.FontName ?? "Arial";
        var sizes = word.Letters.Where(letter => letter.PointSize > 0).Select(letter => letter.PointSize)
            .Order().ToArray();
        var declared = sizes.Length == 0 ? 0 : sizes[sizes.Length / 2];
        var visual = box.Height > 18 ? box.Height * 0.55 : box.Height > 10 ? box.Height : box.Height * 1.12;
        var size = declared > 0 && declared <= Math.Max(visual * 3.0, 48) ? declared : visual;
        var color = "000000";
        var first = word.Letters.FirstOrDefault();
        if (first is not null)
        {
            var (r, g, b) = first.Color.ToRGBValues();
            color = $"{ToByte(r):X2}{ToByte(g):X2}{ToByte(b):X2}";
        }
        return new ExcelText(word.Text,
            Math.Clamp(box.Left / pageWidth, 0, 1), Math.Clamp(1 - box.Top / pageHeight, 0, 1),
            Math.Clamp(box.Width / pageWidth, 0, 1), Math.Clamp(box.Height / pageHeight, 0, 1),
            NormalizeFont(rawFont), Math.Clamp(size, 4.5, 72),
            rawFont.Contains("Bold", StringComparison.OrdinalIgnoreCase) || rawFont.Contains("Black", StringComparison.OrdinalIgnoreCase),
            rawFont.Contains("Italic", StringComparison.OrdinalIgnoreCase) || rawFont.Contains("Oblique", StringComparison.OrdinalIgnoreCase),
            color)
        {
            Baseline = first is not null && word.TextOrientation == TextOrientation.Horizontal ? 1 - first.StartBaseLine.Y / pageHeight : double.NaN,
            Advance = first is not null && word.TextOrientation == TextOrientation.Horizontal ? word.Letters[^1].EndBaseLine.X / pageWidth : double.NaN,
        };

        static byte ToByte(double value) => (byte)Math.Clamp((int)Math.Round(value * 255), 0, 255);
    }

    private static ExcelText FromOcrWord(OcrWord word, double pageHeight) => new(word.Text,
        Math.Clamp(word.X, 0, 1), Math.Clamp(word.Y, 0, 1), Math.Clamp(word.Width, 0, 1),
        Math.Clamp(word.Height, 0, 1), "Arial", Math.Clamp(word.Height * pageHeight * 0.78, 6, 18),
        false, false, "000000");

    private static ExcelImage? FromPdfImage(IPdfImage image, double pageWidth, double pageHeight)
    {
        if (image.IsImageMask || !image.TryGetPng(out var png) || png.Length == 0) return null;
        var box = image.Bounds;
        if (box.Width <= 1 || box.Height <= 1) return null;
        return new ExcelImage(png, Math.Clamp(box.Left / pageWidth, 0, 1),
            Math.Clamp(1 - box.Top / pageHeight, 0, 1), Math.Clamp(box.Width / pageWidth, 0, 1),
            Math.Clamp(box.Height / pageHeight, 0, 1));
    }

    private static RenderedPage RemoveTextFromGraphics(RenderedPage rendered, IEnumerable<ExcelText> words)
    {
        var pixels = rendered.Pixels.ToArray();
        foreach (var word in words)
        {
            var padding = Math.Max(24, (int)Math.Round(word.FontSize * rendered.Width / 960 * 0.32));
            var left = Math.Clamp((int)Math.Floor(word.X * rendered.Width) - padding, 0, rendered.Width - 1);
            var top = Math.Clamp((int)Math.Floor(word.Y * rendered.Height) - padding, 0, rendered.Height - 1);
            var right = Math.Clamp((int)Math.Ceiling((word.X + word.Width) * rendered.Width) + padding,
                left + 1, rendered.Width);
            var bottom = Math.Clamp((int)Math.Ceiling((word.Y + word.Height) * rendered.Height) + padding,
                top + 1, rendered.Height);
            var color = SampleBackground(pixels, rendered, left, top, right, bottom);
            for (var row = top; row < bottom; row++)
            for (var column = left; column < right; column++)
            {
                var offset = row * rendered.Stride + column * 4;
                pixels[offset] = color.B;
                pixels[offset + 1] = color.G;
                pixels[offset + 2] = color.R;
                pixels[offset + 3] = 255;
            }
        }
        return new RenderedPage(pixels, rendered.Width, rendered.Height, rendered.Stride);
    }

    /// <summary>The shapes a page draws, one for each path that shows; straight lines are its rulings.</summary>
    private static IEnumerable<ExcelDrawing> Drawings(Page page)
    {
        foreach (var path in page.Paths.Where(path => !path.IsClipping && (path.IsStroked || path.IsFilled)))
        {
            if (path.IsStroked ? ExcelLayoutAnalyzer.IsWhite(path.StrokeColor) && (!path.IsFilled || ExcelLayoutAnalyzer.IsWhite(path.FillColor))
                : ExcelLayoutAnalyzer.IsWhite(path.FillColor)) continue;
            if (path.GetBoundingRectangle() is not { } box || box.Width < 1 && box.Height < 1) continue;
            var curved = path.SelectMany(subpath => subpath.Commands).Any(command =>
                command is UglyToad.PdfPig.Core.PdfSubpath.BezierCurve ||
                command is UglyToad.PdfPig.Core.PdfSubpath.Line line && Math.Abs(line.From.X - line.To.X) > 0.7 && Math.Abs(line.From.Y - line.To.Y) > 0.7);
            yield return new ExcelDrawing(box.Left / page.Width, 1 - box.Top / page.Height, box.Width / page.Width, box.Height / page.Height, curved,
                path.IsFilled && !ExcelLayoutAnalyzer.IsWhite(path.FillColor));
        }
    }

    private static IReadOnlyList<ExcelGraphicRegion> CreateGraphicRegions(
        IReadOnlyList<UglyToad.PdfPig.Graphics.PdfPath> paths, double pageWidth, double pageHeight)
    {
        var candidates = paths.Where(path => !path.IsClipping && (path.IsFilled || path.IsStroked))
            .Select(path => path.GetBoundingRectangle()).Where(bounds => bounds is not null)
            .Select(bounds => bounds!.Value).Where(bounds => bounds.Width > 0 && bounds.Height > 0)
            .Select(bounds => new ExcelGraphicRegion(bounds.Left / pageWidth, 1 - bounds.Top / pageHeight,
                bounds.Width / pageWidth, bounds.Height / pageHeight))
            .Where(region => !(region.Width > 0.15 && region.Height < 0.004))
            .Where(region => region.Width < 0.95 || region.Height < 0.95)
            .ToList();
        var groups = new List<ExcelGraphicRegion>();
        foreach (var candidate in candidates)
        {
            var region = candidate;
            for (var index = groups.Count - 1; index >= 0; index--)
            {
                var existing = groups[index];
                if (ContainsGraphicRegion(existing, region) || ContainsGraphicRegion(region, existing))
                    continue;
                if (!RectanglesOverlap(region.X - 0.01, region.Y - 0.01,
                        region.Width + 0.02, region.Height + 0.02,
                        existing.X, existing.Y, existing.Width, existing.Height)) continue;
                var left = Math.Min(region.X, existing.X);
                var top = Math.Min(region.Y, existing.Y);
                var right = Math.Max(region.X + region.Width, existing.X + existing.Width);
                var bottom = Math.Max(region.Y + region.Height, existing.Y + existing.Height);
                region = new ExcelGraphicRegion(left, top, right - left, bottom - top);
                groups.RemoveAt(index);
            }
            groups.Add(region);
        }
        var retained = groups.Where(region => region.Width * pageWidth >= 6 && region.Height * pageHeight >= 6)
            .ToArray();
        return retained.Select(region => new ExcelGraphicRegion(
                Math.Max(0, region.X - 2 / pageWidth), Math.Max(0, region.Y - 2 / pageHeight),
                Math.Min(1 - Math.Max(0, region.X - 2 / pageWidth), region.Width + 4 / pageWidth),
                Math.Min(1 - Math.Max(0, region.Y - 2 / pageHeight), region.Height + 4 / pageHeight),
                retained.Any(container => !ReferenceEquals(container, region) &&
                    ContainsGraphicRegion(container, region))))
            .ToArray();
    }

    private static IEnumerable<ExcelImage> CropGraphics(RenderedPage rendered,
        IEnumerable<ExcelGraphicRegion> regions)
    {
        var materialized = regions.OrderBy(region => region.IsForegroundObject)
            .ThenByDescending(region => region.Width * region.Height).ToArray();
        foreach (var region in materialized)
        {
            var left = Math.Clamp((int)Math.Floor(region.X * rendered.Width), 0, rendered.Width - 1);
            var top = Math.Clamp((int)Math.Floor(region.Y * rendered.Height), 0, rendered.Height - 1);
            var right = Math.Clamp((int)Math.Ceiling((region.X + region.Width) * rendered.Width),
                left + 1, rendered.Width);
            var bottom = Math.Clamp((int)Math.Ceiling((region.Y + region.Height) * rendered.Height),
                top + 1, rendered.Height);
            var width = right - left;
            var height = bottom - top;
            var pixels = new byte[width * height * 4];
            for (var row = 0; row < height; row++)
                Buffer.BlockCopy(rendered.Pixels, (top + row) * rendered.Stride + left * 4,
                    pixels, row * width * 4, width * 4);
            if (!region.IsForegroundObject)
            {
                foreach (var child in materialized.Where(child => child.IsForegroundObject &&
                             ContainsGraphicRegion(region, child)))
                    PaintNestedRegion(pixels, width, height, left, top, child);
            }
            else if (!MakeBackgroundTransparent(pixels, width, height, left, top))
            {
                continue;
            }
            yield return new ExcelImage(PngEncoder.Encode(
                new RenderedPage(pixels, width, height, width * 4), 0),
                region.X, region.Y, region.Width, region.Height, region.IsForegroundObject);

            void PaintNestedRegion(byte[] crop, int cropWidth, int cropHeight, int cropLeft, int cropTop,
                ExcelGraphicRegion child)
            {
                var childLeft = Math.Clamp((int)Math.Floor(child.X * rendered.Width), cropLeft,
                    cropLeft + cropWidth);
                var childTop = Math.Clamp((int)Math.Floor(child.Y * rendered.Height), cropTop,
                    cropTop + cropHeight);
                var childRight = Math.Clamp((int)Math.Ceiling((child.X + child.Width) * rendered.Width),
                    childLeft, cropLeft + cropWidth);
                var childBottom = Math.Clamp((int)Math.Ceiling((child.Y + child.Height) * rendered.Height),
                    childTop, cropTop + cropHeight);
                var color = SampleBackground(rendered.Pixels, rendered, childLeft, childTop,
                    childRight, childBottom);
                for (var row = childTop; row < childBottom; row++)
                for (var column = childLeft; column < childRight; column++)
                {
                    var offset = ((row - cropTop) * cropWidth + column - cropLeft) * 4;
                    crop[offset] = color.B;
                    crop[offset + 1] = color.G;
                    crop[offset + 2] = color.R;
                    crop[offset + 3] = 255;
                }
            }

            bool MakeBackgroundTransparent(byte[] crop, int cropWidth, int cropHeight,
                int cropLeft, int cropTop)
            {
                var color = SampleBackground(rendered.Pixels, rendered, cropLeft, cropTop,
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
        }
    }

    private static bool ContainsGraphicRegion(ExcelGraphicRegion outer, ExcelGraphicRegion inner)
    {
        const double tolerance = 0.002;
        return outer.Width * outer.Height >= inner.Width * inner.Height * 3 &&
               inner.X >= outer.X - tolerance && inner.Y >= outer.Y - tolerance &&
               inner.X + inner.Width <= outer.X + outer.Width + tolerance &&
               inner.Y + inner.Height <= outer.Y + outer.Height + tolerance;
    }

    private static (byte R, byte G, byte B) SampleBackground(byte[] pixels, RenderedPage page,
        int left, int top, int right, int bottom)
    {
        var samples = new List<(byte R, byte G, byte B)>();
        const int distance = 3;
        const int count = 12;
        for (var step = 0; step <= count; step++)
        {
            var x = left + (right - left - 1) * step / count;
            var y = top + (bottom - top - 1) * step / count;
            Add(x, top - distance); Add(x, bottom + distance);
            Add(left - distance, y); Add(right + distance, y);
        }
        if (samples.Count == 0) return (255, 255, 255);
        return (UpperQuartile(samples.Select(value => value.R)),
            UpperQuartile(samples.Select(value => value.G)),
            UpperQuartile(samples.Select(value => value.B)));

        void Add(int x, int y)
        {
            x = Math.Clamp(x, 0, page.Width - 1);
            y = Math.Clamp(y, 0, page.Height - 1);
            var offset = y * page.Stride + x * 4;
            var alpha = pixels[offset + 3];
            static byte Composite(byte channel, byte a) =>
                (byte)((channel * a + 255 * (255 - a) + 127) / 255);
            samples.Add((Composite(pixels[offset + 2], alpha), Composite(pixels[offset + 1], alpha),
                Composite(pixels[offset], alpha)));
        }

        static byte UpperQuartile(IEnumerable<byte> values)
        {
            var ordered = values.Order().ToArray();
            return ordered[Math.Min(ordered.Length - 1, ordered.Length * 3 / 4)];
        }
    }

    private static bool RectanglesOverlap(double x1, double y1, double width1, double height1,
        double x2, double y2, double width2, double height2) =>
        x1 < x2 + width2 && x1 + width1 > x2 && y1 < y2 + height2 && y1 + height1 > y2;

    private static bool IsUsefulText(ExcelText word)
    {
        if (word.Width <= 0 || word.Height <= 0 || word.Y > 0.985) return false;
        var text = word.Text.Trim();
        if (text.Length == 0) return false;
        return text.Length < 16 || text.Count(char.IsLetterOrDigit) >= Math.Max(2, text.Length / 5);
    }

    private static string NormalizeFont(string font)
    {
        var value = font.Trim().TrimStart('/');
        var subset = value.IndexOf('+');
        if (subset >= 0 && subset < value.Length - 1) value = value[(subset + 1)..];
        if (value.Length >= 2 && value[0] == 'F' && value[1..].All(char.IsDigit)) return "Arial";
        if (value.Contains("Times", StringComparison.OrdinalIgnoreCase) ||
            value.Contains("Georgia", StringComparison.OrdinalIgnoreCase) ||
            value.Contains("Garamond", StringComparison.OrdinalIgnoreCase)) return "Times New Roman";
        if (value.Contains("Courier", StringComparison.OrdinalIgnoreCase)) return "Courier New";
        if (value.Contains("Helvetica", StringComparison.OrdinalIgnoreCase) ||
            value.Contains("Arial", StringComparison.OrdinalIgnoreCase)) return "Arial";
        var style = value.IndexOfAny(['-', ',']);
        return style > 0 ? value[..style] : string.IsNullOrWhiteSpace(value) ? "Arial" : value;
    }

    private static void ApplyEdits(List<ExcelText> words, IReadOnlyList<PdfTextEdit> edits)
    {
        foreach (var edit in edits)
        {
            words.RemoveAll(word =>
            {
                var x = word.X + word.Width / 2;
                var y = word.Y + word.Height / 2;
                return x >= edit.X - 0.004 && x <= edit.X + edit.Width + 0.004 &&
                       y >= edit.Y - 0.004 && y <= edit.Y + edit.Height + 0.004;
            });
            var lines = edit.ReplacementText.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');
            var lineHeight = edit.Height / Math.Max(1, lines.Length);
            for (var i = 0; i < lines.Length; i++)
                if (!string.IsNullOrWhiteSpace(lines[i]))
                    words.Add(new ExcelText(lines[i], edit.X, edit.Y + i * lineHeight, edit.Width, lineHeight,
                        NormalizeFont(edit.FontFamily), edit.FontSize, edit.Bold, edit.Italic, "000000"));
        }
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
}
