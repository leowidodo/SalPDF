// Copyright (C) 2026 Leo R Widodo
// SPDX-License-Identifier: AGPL-3.0-or-later
// Ported from SalPDF 0.28.0 (Excel/ExcelWorkbookWriter.cs): the "Exact" conversion. Parsing via PdfPig/PDFsharp, rendering via IPdfEngine (ADR-0002).

using System.Globalization;
using DocumentFormat.OpenXml;
using DocumentFormat.OpenXml.Packaging;
using A = DocumentFormat.OpenXml.Drawing;
using S = DocumentFormat.OpenXml.Spreadsheet;
using Xdr = DocumentFormat.OpenXml.Drawing.Spreadsheet;

namespace SalPDF.Conversion.Exact.Excel;

internal static class ExcelWorkbookWriter
{
    /// <summary>Rows left empty between two pages stacked in one worksheet.</summary>
    internal const int PageGapRows = 4;

    /// <param name="stackPages">Rule <see cref="ConversionRules.ExcelStackedPages"/>: a single worksheet that is not a
    /// recognised data table holds every page laid out as on its own sheet, one below the other, instead of a plain list
    /// of the text.</param>
    public static void Write(IReadOnlyList<ExcelPageLayout> pages, string path,
        ExcelWorksheetMode mode = ExcelWorksheetMode.OneWorksheetPerPage, bool stackPages = false)
    {
        if (mode == ExcelWorksheetMode.SingleWorksheet && ExcelStructuredWorkbookWriter.TryWrite(pages, path, mode)) return;
        if (mode == ExcelWorksheetMode.SingleWorksheet && !stackPages)
        {
            ExcelStructuredWorkbookWriter.WriteSimpleCombined(pages, path);
            return;
        }
        using var document = SpreadsheetDocument.Create(path, SpreadsheetDocumentType.Workbook);
        var workbookPart = document.AddWorkbookPart();
        workbookPart.Workbook = new S.Workbook(new S.BookViews(new S.WorkbookView()));
        var styles = new StyleCatalog(workbookPart.AddNewPart<WorkbookStylesPart>());
        var sheets = workbookPart.Workbook.AppendChild(new S.Sheets());

        if (mode == ExcelWorksheetMode.SingleWorksheet)
        {
            var worksheetPart = workbookPart.AddNewPart<WorksheetPart>();
            WritePages(worksheetPart, pages, styles);
            sheets.Append(new S.Sheet { Id = workbookPart.GetIdOfPart(worksheetPart), SheetId = 1U, Name = "PDF" });
        }
        else
        for (var pageIndex = 0; pageIndex < pages.Count; pageIndex++)
        {
            var worksheetPart = workbookPart.AddNewPart<WorksheetPart>();
            WritePages(worksheetPart, [pages[pageIndex]], styles);
            sheets.Append(new S.Sheet
            {
                Id = workbookPart.GetIdOfPart(worksheetPart),
                SheetId = (uint)(pageIndex + 1),
                Name = $"Page {pageIndex + 1}"
            });
        }
        var areas = new S.DefinedNames();
        foreach (var sheet in sheets.Elements<S.Sheet>())
        {
            var part = (WorksheetPart)workbookPart.GetPartById(sheet.Id!);
            areas.Append(new S.DefinedName($"'{sheet.Name}'!{part.Worksheet!.GetFirstChild<S.SheetDimension>()!.Reference}")
            { Name = "_xlnm.Print_Area", LocalSheetId = sheet.SheetId!.Value - 1 });
        }
        workbookPart.Workbook.Append(areas);
        styles.Save();
        workbookPart.Workbook.Save();
    }

    /// <summary>
    /// Writes <paramref name="pages"/> into one worksheet, one below the other with <see cref="PageGapRows"/> empty rows
    /// between them, each on the same 6-point grid as a page of its own (one page: exactly the 0.28 sheet).
    /// </summary>
    private static void WritePages(WorksheetPart part, IReadOnlyList<ExcelPageLayout> pages, StyleCatalog styles)
    {
        const double rowHeight = 6;
        var sheetWidth = pages.Max(page => page.Width);
        var columnCount = (int)Math.Ceiling(sheetWidth / 6);
        var offsets = new int[pages.Count];
        var heights = new List<double>();
        for (var index = 0; index < pages.Count; index++)
        {
            if (index > 0) for (var gap = 0; gap < PageGapRows; gap++) heights.Add(rowHeight);
            offsets[index] = heights.Count;
            var pageRows = (int)Math.Ceiling(pages[index].Height / 6);
            for (var row = 1; row <= pageRows; row++)
                heights.Add(Math.Min(rowHeight, pages[index].Height - (row - 1) * rowHeight));
        }
        var rowCount = heights.Count;
        var rows = new SortedDictionary<int, S.Row>();
        var merges = new List<S.MergeCell>();

        S.Row GetRow(int index)
        {
            if (rows.TryGetValue(index, out var existing)) return existing;
            var row = new S.Row { RowIndex = (uint)index, Height = heights[index - 1], CustomHeight = true };
            rows[index] = row;
            return row;
        }

        var drawing = new SheetDrawing(part, columnCount, sheetWidth);
        for (var pageIndex = 0; pageIndex < pages.Count; pageIndex++)
            WritePage(pages[pageIndex], offsets[pageIndex]);

        for (var row = 1; row <= rowCount; row++) GetRow(row);
        var sheetData = new S.SheetData(rows.Values);
        var columns = ExcelGeometry.Columns(sheetWidth, columnCount);
        var dimension = new S.SheetDimension { Reference = $"A1:{CellReference(columnCount, rowCount)}" };
        part.Worksheet = new S.Worksheet(new S.SheetProperties(new S.PageSetupProperties { FitToPage = true }), dimension,
            new S.SheetViews(new S.SheetView
            {
                WorkbookViewId = 0U, ShowGridLines = false, ZoomScale = 100U, ZoomScaleNormal = 100U
            }),
            new S.SheetFormatProperties { DefaultRowHeight = rowHeight, CustomHeight = true }, columns, sheetData);
        if (merges.Count > 0) part.Worksheet.Append(new S.MergeCells(merges));
        part.Worksheet.Append(new S.PageMargins
        {
            Left = 0, Right = 0, Top = 0, Bottom = 0, Header = 0, Footer = 0
        });
        part.Worksheet.Append(ExcelGeometry.PageSetup(pages[0].Width, pages[0].Height));
        if (pages.Count > 1)
            part.Worksheet.Append(new S.RowBreaks(offsets.Skip(1).Select(offset => new S.Break
                { Id = (uint)(offset - PageGapRows), Max = 16383U, ManualPageBreak = true }))
            { Count = (uint)(pages.Count - 1), ManualBreakCount = (uint)(pages.Count - 1) });
        drawing.Finish();
        part.Worksheet.Save();

        void WritePage(ExcelPageLayout page, int rowOffset)
        {
            var pageRows = (int)Math.Ceiling(page.Height / 6);
            var consumedWords = new HashSet<ExcelText>();

            void AddCell(int rowIndex, int columnIndex, int endRow, int endColumn, string text,
                ExcelText styleSource, bool tableCell, string? fill)
            {
                if (string.IsNullOrWhiteSpace(text) && !tableCell) return;
                rowIndex = Math.Clamp(rowIndex, 1, pageRows) + rowOffset;
                columnIndex = Math.Clamp(columnIndex, 1, columnCount);
                endRow = Math.Clamp(Math.Max(rowIndex, endRow + rowOffset), rowIndex, pageRows + rowOffset);
                endColumn = Math.Clamp(Math.Max(columnIndex, endColumn), columnIndex, columnCount);
                for (var row = rowIndex; row <= endRow; row++)
                for (var column = columnIndex; column <= endColumn; column++)
                {
                    var borderMask = tableCell
                        ? (column == columnIndex ? 1 : 0) | (column == endColumn ? 2 : 0) |
                          (row == rowIndex ? 4 : 0) | (row == endRow ? 8 : 0)
                        : 0;
                    var includeValue = row == rowIndex && column == columnIndex;
                    if (!includeValue && borderMask == 0 && fill is null) continue;
                    var reference = CellReference(column, row);
                    var targetRow = GetRow(row);
                    if (targetRow.Elements<S.Cell>().Any(existing => existing.CellReference?.Value == reference)) continue;
                    var cell = new S.Cell
                    {
                        CellReference = reference,
                        StyleIndex = styles.GetStyle(styleSource, borderMask, fill,
                            wrap: includeValue && (tableCell || text.Contains('\n')),
                            centered: includeValue && tableCell && text.Length <= 24)
                    };
                    if (includeValue && TryNumber(text, out var number))
                    {
                        cell.DataType = S.CellValues.Number;
                        cell.CellValue = new S.CellValue(number.ToString(CultureInfo.InvariantCulture));
                    }
                    else if (includeValue && !string.IsNullOrWhiteSpace(text))
                    {
                        cell.DataType = S.CellValues.InlineString;
                        cell.InlineString = new S.InlineString(new S.Text(text)
                            { Space = SpaceProcessingModeValues.Preserve });
                    }
                    InsertCell(targetRow, cell, column);
                }
                if (endRow > rowIndex || endColumn > columnIndex)
                    merges.Add(new S.MergeCell
                    {
                        Reference = $"{CellReference(columnIndex, rowIndex)}:{CellReference(endColumn, endRow)}"
                    });
            }
            foreach (var table in page.Tables)
            {
                for (var row = 0; row < table.Rows.Count - 1; row++)
                {
                    var top = table.Rows[row];
                    var bottom = table.Rows[row + 1];
                    var rowWords = page.Text.Where(word =>
                    {
                        var centerX = word.X + word.Width / 2;
                        var centerY = word.Y + word.Height / 2;
                        return centerX >= table.Columns[0] - 0.0015 &&
                               centerX <= table.Columns[^1] + 0.0015 &&
                               centerY >= top - 0.0015 && centerY <= bottom + 0.0015;
                    }).OrderBy(word => word.Y).ThenBy(word => word.X).ToArray();
                    foreach (var word in rowWords) consumedWords.Add(word);

                    // Many business PDFs draw only the top and bottom of a long detail region.
                    // The previous implementation therefore placed every visual record in one
                    // multi-line cell. Infer internal record bands only when several columns share
                    // the same baselines across a tall region; compact multi-line headers remain
                    // a single source row.
                    var bands = InferDataRowBands(rowWords, table.Columns, top, bottom);
                    foreach (var (bandTop, bandBottom) in bands)
                    {
                        for (var column = 0; column < table.Columns.Count - 1; column++)
                        {
                            var left = table.Columns[column];
                            var right = table.Columns[column + 1];
                            var words = rowWords.Where(word =>
                            {
                                var centerX = word.X + word.Width / 2;
                                var centerY = word.Y + word.Height / 2;
                                return centerX >= left - 0.0015 && centerX <= right + 0.0015 &&
                                       centerY >= bandTop - 0.0005 && centerY <= bandBottom + 0.0005;
                            }).OrderBy(word => word.Y).ThenBy(word => word.X).ToArray();
                            var startColumn = Math.Clamp((int)Math.Floor(left * page.Width / 6) + 1, 1, columnCount);
                            var endColumn = Math.Clamp((int)Math.Floor(right * page.Width / 6), startColumn, columnCount);
                            var startRow = Math.Clamp((int)Math.Floor(bandTop * page.Height / 6) + 1, 1, pageRows);
                            var endRow = Math.Clamp((int)Math.Floor(bandBottom * page.Height / 6), startRow, pageRows);
                            var text = words.Length == 0 ? string.Empty : JoinWords(words);
                            var fill = SampleFill(page, left, bandTop, right, bandBottom);
                            var style = words.Length == 0
                                ? new ExcelText(string.Empty, left, bandTop, right - left, bandBottom - bandTop,
                                    "Arial", 8, false, false, "000000")
                                : DominantStyle(words);
                            AddCell(startRow, startColumn, endRow, endColumn, text, style, true, fill);
                        }
                    }
                }
            }

            var chunks = CreateChunks(page.Text.Where(word => !consumedWords.Contains(word)).ToArray());
            drawing.Add(page, rowOffset, pageRows, chunks);
        }
    }

    private static IReadOnlyList<ExcelText> CreateChunks(IReadOnlyList<ExcelText> words)
    {
        var lines = new List<List<ExcelText>>();
        foreach (var word in words.OrderBy(word => word.Y + word.Height).ThenBy(word => word.X))
        {
            var baseline = word.Y + word.Height;
            var line = lines.LastOrDefault(candidate =>
            {
                var baselines = candidate.Select(item => item.Y + item.Height).Order().ToArray();
                var lineBaseline = baselines[baselines.Length / 2];
                var tolerance = IsPunctuationToken(word.Text) ? 0.030 : 0.004;
                return Math.Abs(baseline - lineBaseline) <= tolerance;
            });
            if (line is null) { line = []; lines.Add(line); }
            line.Add(word);
        }

        var chunks = new List<ExcelText>();
        foreach (var line in lines)
        {
            var current = new List<ExcelText>();
            foreach (var word in line.OrderBy(word => word.X))
            {
                if (current.Count > 0)
                {
                    var previous = current[^1];
                    var averageCharacterWidth = previous.Width / Math.Max(1, previous.Text.Length);
                    var gap = word.X - previous.X - previous.Width;
                    var split = Math.Max(0.010, averageCharacterWidth * 2.8 + Math.Max(word.Height, previous.Height) * 0.18);
                    if (gap > split) { chunks.Add(Combine(current)); current.Clear(); }
                }
                current.Add(word);
            }
            if (current.Count > 0) chunks.Add(Combine(current));
        }
        return chunks;

        static ExcelText Combine(IReadOnlyList<ExcelText> items)
        {
            var first = DominantStyle(items);
            var left = items.Min(item => item.X);
            var top = items.Min(item => item.Y);
            var right = items.Max(item => item.X + item.Width);
            var bottom = items.Max(item => item.Y + item.Height);
            return first with { Text = JoinWords(items), X = left, Y = top, Width = right - left, Height = bottom - top };
        }
    }

    private static IReadOnlyList<(double Top, double Bottom)> InferDataRowBands(
        IReadOnlyList<ExcelText> words, IReadOnlyList<double> columns, double top, double bottom)
    {
        if (words.Count < 4 || bottom - top < 0.075) return [(top, bottom)];

        var lines = new List<List<ExcelText>>();
        foreach (var word in words.OrderBy(word => word.Y + word.Height / 2).ThenBy(word => word.X))
        {
            var center = word.Y + word.Height / 2;
            var line = lines.LastOrDefault(candidate =>
                Math.Abs(candidate.Average(item => item.Y + item.Height / 2) - center) <=
                Math.Max(0.003, word.Height * 0.60));
            if (line is null)
            {
                line = [];
                lines.Add(line);
            }
            line.Add(word);
        }
        if (lines.Count < 2) return [(top, bottom)];

        static int ColumnOf(ExcelText word, IReadOnlyList<double> boundaries)
        {
            var center = word.X + word.Width / 2;
            for (var index = 0; index < boundaries.Count - 1; index++)
                if (center >= boundaries[index] - 0.0015 && center <= boundaries[index + 1] + 0.0015)
                    return index;
            return -1;
        }

        var sharedLines = lines.Count(line => line.Select(word => ColumnOf(word, columns))
            .Where(index => index >= 0).Distinct().Count() >= 2);
        var populatedColumns = words.Select(word => ColumnOf(word, columns))
            .Where(index => index >= 0).Distinct().Count();
        if (sharedLines < 2 || populatedColumns < 2) return [(top, bottom)];

        var centers = lines.Select(line => line.Average(word => word.Y + word.Height / 2)).ToArray();
        var boundaries = new double[centers.Length + 1];
        boundaries[0] = top;
        boundaries[^1] = bottom;
        for (var index = 1; index < boundaries.Length - 1; index++)
            boundaries[index] = (centers[index - 1] + centers[index]) / 2;

        // Reject accidental line grouping that would create an unusably thin spreadsheet row.
        if (boundaries.Zip(boundaries.Skip(1), (first, second) => second - first).Any(height => height < 0.0035))
            return [(top, bottom)];
        return boundaries.Zip(boundaries.Skip(1), (first, second) => (first, second)).ToArray();
    }

    private static string JoinWords(IReadOnlyList<ExcelText> words)
    {
        var lines = new List<List<ExcelText>>();
        foreach (var word in words.OrderBy(word => word.Y).ThenBy(word => word.X))
        {
            var line = lines.LastOrDefault(candidate => Math.Abs(candidate.Average(item => item.Y + item.Height / 2) -
                (word.Y + word.Height / 2)) <= (IsPunctuationToken(word.Text)
                    ? 0.030 : Math.Max(0.003, word.Height * 0.6)));
            if (line is null) { line = []; lines.Add(line); }
            line.Add(word);
        }
        return string.Join('\n', lines.Select(line => string.Join(' ', line.OrderBy(word => word.X)
            .Select(word => word.Text.Trim())).Trim()));
    }

    private static bool IsPunctuationToken(string text)
    {
        var value = text.Trim();
        return value.Length > 0 && value.All(character => char.IsPunctuation(character) || char.IsSymbol(character));
    }

    private static ExcelText DominantStyle(IReadOnlyList<ExcelText> words) => words
        .GroupBy(word => (word.FontFamily, Size: Math.Round(word.FontSize * 2) / 2, word.Bold, word.Italic, word.ColorHex))
        .OrderByDescending(group => group.Sum(word => Math.Max(1, word.Text.Length)))
        .Select(group => group.First()).First();

    private static string? SampleFill(ExcelPageLayout page, double left, double top, double right, double bottom)
    {
        var colors = new List<(byte R, byte G, byte B)>();
        foreach (var px in new[] { 0.12, 0.31, 0.50, 0.69, 0.88 })
        foreach (var py in new[] { 0.15, 0.32, 0.50, 0.68, 0.85 })
        {
            var x = Math.Clamp((int)Math.Round((left + (right - left) * px) * page.Rendered.Width), 0, page.Rendered.Width - 1);
            var y = Math.Clamp((int)Math.Round((top + (bottom - top) * py) * page.Rendered.Height), 0, page.Rendered.Height - 1);
            var offset = y * page.Rendered.Stride + x * 4;
            var alpha = page.Rendered.Pixels[offset + 3];
            static byte Composite(byte channel, byte alpha) =>
                (byte)((channel * alpha + 255 * (255 - alpha) + 127) / 255);
            colors.Add((Composite(page.Rendered.Pixels[offset + 2], alpha),
                Composite(page.Rendered.Pixels[offset + 1], alpha),
                Composite(page.Rendered.Pixels[offset], alpha)));
        }
        if (colors.Count == 0) return null;
        var darkCount = colors.Count(color => color.R < 48 && color.G < 48 && color.B < 48);
        if (darkCount < colors.Count * 0.70) colors.RemoveAll(color => color.R < 48 && color.G < 48 && color.B < 48);
        var mode = colors.GroupBy(color => (R: color.R / 24, G: color.G / 24, B: color.B / 24))
            .OrderByDescending(group => group.Count()).First().ToArray();
        var r = (byte)mode.Average(color => color.R);
        var g = (byte)mode.Average(color => color.G);
        var b = (byte)mode.Average(color => color.B);
        if (r > 244 && g > 244 && b > 244) return null;
        return $"{r:X2}{g:X2}{b:X2}";
    }

    private static bool TryNumber(string text, out double value)
    {
        value = 0;
        var trimmed = text.Trim();
        if (trimmed.Length == 0 || trimmed.Contains('\n') || trimmed.Contains(' ') ||
            trimmed.Length > 1 && trimmed[0] == '0' && char.IsDigit(trimmed[1])) return false;
        return double.TryParse(trimmed, NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint |
            NumberStyles.AllowThousands, CultureInfo.InvariantCulture, out value);
    }

    /// <summary>The drawing layer of a worksheet: pictures and text boxes of every page on it, created when needed.</summary>
    private sealed class SheetDrawing(WorksheetPart worksheetPart, int columnCount, double sheetWidth)
    {
        private DrawingsPart? _drawings;
        private uint _id = 1;

        private DrawingsPart Drawings
        {
            get
            {
                if (_drawings is not null) return _drawings;
                _drawings = worksheetPart.AddNewPart<DrawingsPart>();
                _drawings.WorksheetDrawing = new Xdr.WorksheetDrawing();
                return _drawings;
            }
        }

        /// <param name="rowOffset">Rows of the sheet above the page.</param>
        /// <param name="pageRows">Rows the page takes.</param>
        public void Add(ExcelPageLayout page, int rowOffset, int pageRows, IReadOnlyList<ExcelText> text)
        {
            var pageWidth = page.Width;
            var pageHeight = page.Height;
            var rowCount = pageRows;
            T Marker<T>(double x, double y) where T : OpenXmlCompositeElement, new()
            {
                var pixelX = Math.Clamp(x, 0, 1) * pageWidth * 96 / 72;
                var column = 0;
                while (column < columnCount && ExcelGeometry.ColumnBoundary(sheetWidth, column + 1, columnCount) <= pixelX)
                    column++;
                var row = Math.Min(rowCount - 1, (int)Math.Floor(Math.Clamp(y, 0, 1) * pageHeight / 6));
                var marker = new T();
                marker.Append(new Xdr.ColumnId(column.ToString(CultureInfo.InvariantCulture)),
                    new Xdr.ColumnOffset(((long)Math.Round((pixelX - ExcelGeometry.ColumnBoundary(sheetWidth, column, columnCount)) * 9525)).ToString(CultureInfo.InvariantCulture)),
                    new Xdr.RowId((row + rowOffset).ToString(CultureInfo.InvariantCulture)),
                    new Xdr.RowOffset(((long)Math.Round((y * pageHeight - row * 6) * 12700)).ToString(CultureInfo.InvariantCulture)));
                return marker;
            }

            // Rule ExcelPageBackground: the page's look under everything else, in pieces around the tables.
            foreach (var piece in page.Background)
            {
                var part = Drawings.AddImagePart(ImagePartType.Png);
                using (var stream = new MemoryStream(piece.PngBytes)) part.FeedData(stream);
                var picture = new Xdr.Picture(
                    new Xdr.NonVisualPictureProperties(
                        new Xdr.NonVisualDrawingProperties
                        {
                            Id = _id, Name = $"PDF page background {_id}",
                            Description = "The look of the PDF page (colours, lines, shapes) behind the editable text."
                        },
                        new Xdr.NonVisualPictureDrawingProperties(new A.PictureLocks { NoChangeAspect = true, NoMove = true, NoResize = true })),
                    new Xdr.BlipFill(new A.Blip { Embed = Drawings.GetIdOfPart(part) }, new A.Stretch(new A.FillRectangle())),
                    new Xdr.ShapeProperties(new A.Transform2D(),
                        new A.PresetGeometry(new A.AdjustValueList()) { Preset = A.ShapeTypeValues.Rectangle }));
                Drawings.WorksheetDrawing!.Append(new Xdr.TwoCellAnchor(
                    Marker<Xdr.FromMarker>(piece.X, piece.Y),
                    Marker<Xdr.ToMarker>(piece.X + piece.Width, piece.Y + piece.Height),
                    picture, new Xdr.ClientData()) { EditAs = Xdr.EditAsValues.Absolute });
                _id++;
            }

            var materialized = page.Images.Where(image => image.Width * image.Height >= 0.00004).Take(180).ToArray();
            var editableText = text.Where(item => !string.IsNullOrWhiteSpace(item.Text)).Take(500).ToArray();
            if (materialized.Length == 0 && editableText.Length == 0) return;
            var drawings = Drawings;
            ref var id = ref _id;
            foreach (var image in materialized)
            {
                var isIcon = image.IsForegroundObject && image.Width <= 0.15 && image.Height <= 0.15 &&
                             image.Width * image.Height <= 0.02;
                var imagePart = drawings.AddImagePart(ImagePartType.Png);
                using (var stream = new MemoryStream(image.PngBytes)) imagePart.FeedData(stream);
                var relationship = drawings.GetIdOfPart(imagePart);
                var picture = new Xdr.Picture(
                    new Xdr.NonVisualPictureProperties(
                        new Xdr.NonVisualDrawingProperties
                        {
                            Id = id,
                            Name = isIcon ? $"Editable PDF icon {id}" : $"PDF image {id}",
                            Description = isIcon
                                ? "PDF icon extracted as an independently selectable object."
                                : "PDF image or graphic extracted as an independently selectable object."
                        },
                        new Xdr.NonVisualPictureDrawingProperties(new A.PictureLocks { NoChangeAspect = true })),
                    new Xdr.BlipFill(new A.Blip { Embed = relationship }, new A.Stretch(new A.FillRectangle())),
                    new Xdr.ShapeProperties(new A.Transform2D(),
                        new A.PresetGeometry(new A.AdjustValueList()) { Preset = A.ShapeTypeValues.Rectangle }));
                drawings.WorksheetDrawing!.Append(new Xdr.TwoCellAnchor(
                    Marker<Xdr.FromMarker>(image.X, image.Y),
                    Marker<Xdr.ToMarker>(image.X + image.Width, image.Y + image.Height),
                    picture, new Xdr.ClientData()));
                id++;
            }
            foreach (var item in editableText)
            {
                var paddedRight = Math.Min(1, item.X + item.Width * 1.10 + 0.006);
                var paddedBottom = Math.Min(1, item.Y + Math.Max(item.Height * 1.45,
                    item.FontSize * 1.55 / Math.Max(1, rowCount * 4.5)));
                var runProperties = new A.RunProperties
                {
                    Language = "en-US",
                    FontSize = Math.Max(100, (int)Math.Round(item.FontSize * 100)),
                    Bold = item.Bold,
                    Italic = item.Italic
                };
                runProperties.Append(new A.SolidFill(new A.RgbColorModelHex { Val = item.ColorHex }));
                runProperties.Append(new A.LatinFont { Typeface = item.FontFamily });
                var runText = new A.Text(item.Text);
                runText.SetAttribute(new OpenXmlAttribute("xml", "space",
                    "http://www.w3.org/XML/1998/namespace", "preserve"));
                var paragraph = new A.Paragraph(
                    new A.ParagraphProperties { Alignment = A.TextAlignmentTypeValues.Left },
                    new A.Run(runProperties, runText),
                    new A.EndParagraphRunProperties { Language = "en-US" });
                var bodyProperties = new A.BodyProperties
                {
                    LeftInset = 0,
                    TopInset = 0,
                    RightInset = 0,
                    BottomInset = 0,
                    Wrap = A.TextWrappingValues.None,
                    Anchor = A.TextAnchoringTypeValues.Top
                };
                bodyProperties.Append(new A.NoAutoFit());
                var shape = new Xdr.Shape(
                    new Xdr.NonVisualShapeProperties(
                        new Xdr.NonVisualDrawingProperties { Id = id, Name = $"Editable PDF text {id}" },
                        new Xdr.NonVisualShapeDrawingProperties(new A.ShapeLocks { NoGrouping = true })),
                    new Xdr.ShapeProperties(
                        new A.Transform2D(),
                        new A.PresetGeometry(new A.AdjustValueList()) { Preset = A.ShapeTypeValues.Rectangle },
                        new A.NoFill(),
                        new A.Outline(new A.NoFill())),
                    new Xdr.TextBody(bodyProperties, new A.ListStyle(), paragraph));
                drawings.WorksheetDrawing!.Append(new Xdr.TwoCellAnchor(
                    Marker<Xdr.FromMarker>(item.X, item.Y),
                    Marker<Xdr.ToMarker>(paddedRight, paddedBottom), shape, new Xdr.ClientData()));
                id++;
            }
        }

        public void Finish()
        {
            if (_drawings is null) return;
            _drawings.WorksheetDrawing!.Save();
            worksheetPart.Worksheet!.Append(new S.Drawing { Id = worksheetPart.GetIdOfPart(_drawings) });
        }
    }

    private static void InsertCell(S.Row row, S.Cell cell, int column)
    {
        var next = row.Elements<S.Cell>().FirstOrDefault(existing =>
            ColumnIndex(existing.CellReference?.Value) > column);
        if (next is null) row.Append(cell); else row.InsertBefore(cell, next);
    }

    private static int ColumnIndex(string? reference)
    {
        var value = 0;
        foreach (var character in reference ?? string.Empty)
        {
            if (!char.IsLetter(character)) break;
            value = value * 26 + char.ToUpperInvariant(character) - 'A' + 1;
        }
        return value;
    }

    private static string CellReference(int column, int row) => $"{ColumnName(column)}{row}";

    private static string ColumnName(int number)
    {
        var result = string.Empty;
        while (number > 0)
        {
            number--;
            result = (char)('A' + number % 26) + result;
            number /= 26;
        }
        return result;
    }

    private sealed class StyleCatalog
    {
        private readonly WorkbookStylesPart _part;
        private readonly S.Fonts _fonts = new(new S.Font(new S.FontSize { Val = 10 },
            new S.FontName { Val = "Courier New" }));
        private readonly S.Fills _fills = new(new S.Fill(new S.PatternFill { PatternType = S.PatternValues.None }),
            new S.Fill(new S.PatternFill { PatternType = S.PatternValues.Gray125 }));
        private readonly S.Borders _borders = new(new S.Border());
        private readonly S.CellFormats _formats = new(new S.CellFormat());
        private readonly Dictionary<string, uint> _fontIds = new(StringComparer.Ordinal);
        private readonly Dictionary<string, uint> _fillIds = new(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<int, uint> _borderIds = [];
        private readonly Dictionary<string, uint> _styleIds = new(StringComparer.Ordinal);

        public StyleCatalog(WorkbookStylesPart part)
        {
            _part = part;
            _fontIds["Courier New|10|False|False|000000"] = 0;
            _borderIds[0] = 0;
        }

        public uint GetStyle(ExcelText source, int borderMask, string? fill, bool wrap, bool centered)
        {
            var fontKey = $"{source.FontFamily}|{Math.Round(source.FontSize * 2) / 2}|{source.Bold}|{source.Italic}|{source.ColorHex}";
            if (!_fontIds.TryGetValue(fontKey, out var fontId))
            {
                var font = new S.Font();
                if (source.Bold) font.Append(new S.Bold());
                if (source.Italic) font.Append(new S.Italic());
                font.Append(new S.FontSize { Val = Math.Round(source.FontSize * 2) / 2 });
                font.Append(new S.Color { Rgb = "FF" + source.ColorHex });
                font.Append(new S.FontName { Val = source.FontFamily });
                _fonts.Append(font);
                fontId = (uint)(_fonts.ChildElements.Count - 1);
                _fontIds[fontKey] = fontId;
            }
            var fillKey = fill ?? string.Empty;
            if (!_fillIds.TryGetValue(fillKey, out var fillId))
            {
                if (fill is null) fillId = 0;
                else
                {
                    _fills.Append(new S.Fill(new S.PatternFill(new S.ForegroundColor { Rgb = "FF" + fill },
                        new S.BackgroundColor { Indexed = 64U }) { PatternType = S.PatternValues.Solid }));
                    fillId = (uint)(_fills.ChildElements.Count - 1);
                }
                _fillIds[fillKey] = fillId;
            }
            if (!_borderIds.TryGetValue(borderMask, out var borderId))
            {
                S.Color Color() => new() { Rgb = "FF6B7280" };
                S.LeftBorder Left()
                {
                    var edge = new S.LeftBorder();
                    if ((borderMask & 1) != 0) { edge.Style = S.BorderStyleValues.Thin; edge.Append(Color()); }
                    return edge;
                }
                S.RightBorder Right()
                {
                    var edge = new S.RightBorder();
                    if ((borderMask & 2) != 0) { edge.Style = S.BorderStyleValues.Thin; edge.Append(Color()); }
                    return edge;
                }
                S.TopBorder Top()
                {
                    var edge = new S.TopBorder();
                    if ((borderMask & 4) != 0) { edge.Style = S.BorderStyleValues.Thin; edge.Append(Color()); }
                    return edge;
                }
                S.BottomBorder Bottom()
                {
                    var edge = new S.BottomBorder();
                    if ((borderMask & 8) != 0) { edge.Style = S.BorderStyleValues.Thin; edge.Append(Color()); }
                    return edge;
                }
                _borders.Append(new S.Border(
                    Left(), Right(), Top(), Bottom(),
                    new S.DiagonalBorder()));
                borderId = (uint)(_borders.ChildElements.Count - 1);
                _borderIds[borderMask] = borderId;
            }
            var key = $"{fontId}|{fillId}|{borderId}|{wrap}|{centered}";
            if (_styleIds.TryGetValue(key, out var styleId)) return styleId;
            var format = new S.CellFormat
            {
                FontId = fontId, FillId = fillId, BorderId = borderId,
                ApplyFont = true, ApplyFill = fillId > 0, ApplyBorder = borderMask != 0, ApplyAlignment = true,
                Alignment = new S.Alignment
                {
                    Horizontal = centered ? S.HorizontalAlignmentValues.Center : S.HorizontalAlignmentValues.Left,
                    Vertical = S.VerticalAlignmentValues.Center, WrapText = wrap, ShrinkToFit = false,
                    Indent = borderMask != 0 ? 1U : 0U
                }
            };
            _formats.Append(format);
            styleId = (uint)(_formats.ChildElements.Count - 1);
            _styleIds[key] = styleId;
            return styleId;
        }

        public void Save()
        {
            _fonts.Count = (uint)_fonts.ChildElements.Count;
            _fills.Count = (uint)_fills.ChildElements.Count;
            _borders.Count = (uint)_borders.ChildElements.Count;
            _formats.Count = (uint)_formats.ChildElements.Count;
            _part.Stylesheet = new S.Stylesheet(_fonts, _fills, _borders,
                new S.CellStyleFormats(new S.CellFormat()) { Count = 1U }, _formats,
                new S.CellStyles(new S.CellStyle { Name = "Normal", FormatId = 0U, BuiltinId = 0U }) { Count = 1U },
                new S.DifferentialFormats { Count = 0U }, new S.TableStyles
                {
                    Count = 0U, DefaultTableStyle = "TableStyleMedium2", DefaultPivotStyle = "PivotStyleLight16"
                });
            _part.Stylesheet.Save();
        }
    }
}
