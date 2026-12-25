// Copyright (C) 2026 SalSoftware
// SPDX-License-Identifier: AGPL-3.0-or-later

using System.Globalization;
using DocumentFormat.OpenXml;
using DocumentFormat.OpenXml.Packaging;
using A = DocumentFormat.OpenXml.Drawing;
using S = DocumentFormat.OpenXml.Spreadsheet;
using Xdr = DocumentFormat.OpenXml.Drawing.Spreadsheet;

namespace SalPDF.Conversion.Exact.Excel;

/// <summary>
/// Writes <see cref="ExcelWorksheetMode.DataTables"/> workbooks: one worksheet per page laid out by
/// <see cref="ExcelTableGrid"/>, every value in a cell of its own, numbers as numbers in the format of the PDF, ruled
/// lines as borders, coloured areas as fills and pictures as pictures. The columns and rows take the sizes of the page,
/// so the sheet looks like the page and prints on one sheet of paper.
/// </summary>
internal static class ExcelTableWorkbookWriter
{
    /// <summary>Widest digit of the Normal style (Arial 10) in pixels at 96 DPI; Excel column widths count these.</summary>
    private const double DigitPixels = 7;

    /// <param name="singleSheet">All pages on one worksheet, one below the other (<see cref="ExcelTableGrid.Stack"/>),
    /// each starting on a new printed page; otherwise a worksheet per page.</param>
    public static void Write(IReadOnlyList<ExcelPageLayout> pages, string path, bool singleSheet = false)
    {
        using var document = SpreadsheetDocument.Create(path, SpreadsheetDocumentType.Workbook);
        var workbookPart = document.AddWorkbookPart();
        workbookPart.Workbook = new S.Workbook(new S.BookViews(new S.WorkbookView()));
        var styles = new Styles();
        var sheets = workbookPart.Workbook.AppendChild(new S.Sheets());
        var numbers = ExcelTableGrid.Evidence(pages);
        if (singleSheet)
        {
            var worksheetPart = workbookPart.AddNewPart<WorksheetPart>();
            var grid = ExcelTableGrid.Stack([.. pages.Select(page => ExcelTableGrid.Build(page, numbers))], out var pageRows);
            WriteSheet(worksheetPart, pages.MaxBy(page => page.Width)!, grid, styles, pageRows.Skip(1).ToArray());
            sheets.Append(new S.Sheet { Id = workbookPart.GetIdOfPart(worksheetPart), SheetId = 1U, Name = "Pages" });
        }
        else
        {
            for (var index = 0; index < pages.Count; index++)
            {
                var worksheetPart = workbookPart.AddNewPart<WorksheetPart>();
                WriteSheet(worksheetPart, pages[index], ExcelTableGrid.Build(pages[index], numbers), styles, []);
                sheets.Append(new S.Sheet
                {
                    Id = workbookPart.GetIdOfPart(worksheetPart), SheetId = (uint)(index + 1),
                    Name = string.Create(CultureInfo.InvariantCulture, $"Page {index + 1}")
                });
            }
        }
        var stylesPart = workbookPart.AddNewPart<WorkbookStylesPart>();
        stylesPart.Stylesheet = styles.Stylesheet();
        stylesPart.Stylesheet.Save();
        workbookPart.Workbook.Save();
    }

    /// <param name="pageBreaks">Rows that start a new printed page (0-based).</param>
    private static void WriteSheet(WorksheetPart part, ExcelPageLayout page, ExcelTableGrid grid, Styles styles,
        IReadOnlyList<int> pageBreaks)
    {
        var rows = new SortedDictionary<int, SortedDictionary<int, S.Cell>>();
        S.Cell CellAt(int row, int column)
        {
            if (!rows.TryGetValue(row, out var cells)) rows[row] = cells = [];
            if (!cells.TryGetValue(column, out var cell))
                cells[column] = cell = new S.Cell { CellReference = Reference(column, row) };
            return cell;
        }

        var merges = new List<S.MergeCell>();
        var covered = new HashSet<(int, int)>();
        foreach (var value in grid.Cells)
        {
            for (var row = value.Row; row <= value.EndRow; row++)
            for (var column = value.Column; column <= value.EndColumn; column++) covered.Add((row, column));
            var wrap = value.Text.Contains('\n', StringComparison.Ordinal);
            var cell = CellAt(value.Row, value.Column);
            if (value.Number is { } number)
            {
                cell.DataType = S.CellValues.Number;
                cell.CellValue = new S.CellValue(number.Value);
            }
            else
            {
                cell.DataType = S.CellValues.InlineString;
                cell.InlineString = new S.InlineString(new S.Text(value.Text) { Space = SpaceProcessingModeValues.Preserve });
            }
            if (value.EndColumn > value.Column || value.EndRow > value.Row)
                merges.Add(new S.MergeCell { Reference = $"{Reference(value.Column, value.Row)}:{Reference(value.EndColumn, value.EndRow)}" });
            // A merged range shows the borders and fill of the cells under it.
            for (var row = value.Row; row <= value.EndRow; row++)
            for (var column = value.Column; column <= value.EndColumn; column++)
                CellAt(row, column).StyleIndex = styles.Get(value.Style, value.Alignment, value.Number?.Format,
                    grid.Borders.GetValueOrDefault((row, column)), grid.Fills.GetValueOrDefault((row, column)), wrap);
        }
        foreach (var key in grid.Borders.Keys.Concat(grid.Fills.Keys).Distinct())
        {
            if (covered.Contains(key)) continue;
            CellAt(key.Row, key.Column).StyleIndex = styles.Get(null, ExcelGridAlignment.Left, null,
                grid.Borders.GetValueOrDefault(key), grid.Fills.GetValueOrDefault(key), false);
        }

        var sheetData = new S.SheetData();
        for (var row = 0; row < grid.RowCount; row++)
        {
            var element = new S.Row
            {
                RowIndex = (uint)(row + 1), Height = Math.Max(0.75, Math.Round(grid.RowHeights[row], 2)),
                CustomHeight = true
            };
            if (rows.TryGetValue(row, out var cells)) element.Append(cells.Values);
            sheetData.Append(element);
        }

        var columns = new S.Columns();
        for (var column = 0; column < grid.ColumnCount; column++)
        {
            var pixels = Math.Max(1, Math.Round((grid.Columns[column + 1] - grid.Columns[column]) * 96 / 72));
            columns.Append(new S.Column
            {
                Min = (uint)(column + 1), Max = (uint)(column + 1),
                Width = Math.Round(pixels / DigitPixels * 256) / 256, CustomWidth = true
            });
        }

        part.Worksheet = new S.Worksheet(
            new S.SheetProperties(new S.PageSetupProperties { FitToPage = true }),
            new S.SheetDimension { Reference = $"A1:{Reference(Math.Max(0, grid.ColumnCount - 1), Math.Max(0, grid.RowCount - 1))}" },
            new S.SheetViews(new S.SheetView { WorkbookViewId = 0U }),
            new S.SheetFormatProperties { DefaultRowHeight = 12.75 },
            columns, sheetData);
        if (merges.Count > 0) part.Worksheet.Append(new S.MergeCells(merges) { Count = (uint)merges.Count });
        part.Worksheet.Append(new S.PageMargins { Left = 0.25, Right = 0.25, Top = 0.25, Bottom = 0.25, Header = 0, Footer = 0 });
        var setup = ExcelGeometry.PageSetup(page.Width, page.Height);
        setup.FitToHeight = 0U;
        part.Worksheet.Append(setup);
        if (pageBreaks.Count > 0)
        {
            // A break goes after the row whose number (1-based) it carries: the row above the page's first row.
            part.Worksheet.Append(new S.RowBreaks(pageBreaks.Select(row => new S.Break
            {
                Id = (uint)row, Max = 16383U, ManualPageBreak = true
            })) { Count = (uint)pageBreaks.Count, ManualBreakCount = (uint)pageBreaks.Count });
        }
        AddPictures(part, grid);
        part.Worksheet.Save();
    }

    private static void AddPictures(WorksheetPart part, ExcelTableGrid grid)
    {
        if (grid.Pictures.Count == 0) return;
        var drawings = part.AddNewPart<DrawingsPart>();
        drawings.WorksheetDrawing = new Xdr.WorksheetDrawing();
        uint id = 1;
        foreach (var picture in grid.Pictures)
        {
            var imagePart = drawings.AddImagePart(ImagePartType.Png);
            using (var stream = new MemoryStream(picture.PngBytes)) imagePart.FeedData(stream);
            var element = new Xdr.Picture(
                new Xdr.NonVisualPictureProperties(
                    new Xdr.NonVisualDrawingProperties
                    {
                        Id = id, Name = string.Create(CultureInfo.InvariantCulture, $"PDF image {id}"),
                        Description = "Picture from the PDF page."
                    },
                    new Xdr.NonVisualPictureDrawingProperties(new A.PictureLocks { NoChangeAspect = true })),
                new Xdr.BlipFill(new A.Blip { Embed = drawings.GetIdOfPart(imagePart) }, new A.Stretch(new A.FillRectangle())),
                new Xdr.ShapeProperties(new A.Transform2D(),
                    new A.PresetGeometry(new A.AdjustValueList()) { Preset = A.ShapeTypeValues.Rectangle }));
            drawings.WorksheetDrawing.Append(new Xdr.TwoCellAnchor(
                Marker<Xdr.FromMarker>(grid, picture.Left, picture.Top),
                Marker<Xdr.ToMarker>(grid, picture.Right, picture.Bottom),
                element, new Xdr.ClientData()) { EditAs = Xdr.EditAsValues.OneCell });
            id++;
        }
        drawings.WorksheetDrawing.Save();
        part.Worksheet!.Append(new S.Drawing { Id = part.GetIdOfPart(drawings) });
    }

    private static T Marker<T>(ExcelTableGrid grid, double x, double y) where T : OpenXmlCompositeElement, new()
    {
        var column = Math.Clamp(LastAtOrBefore(grid.Columns, x), 0, grid.ColumnCount - 1);
        var row = Math.Clamp(LastAtOrBefore(grid.Rows, y), 0, grid.RowCount - 1);
        const double emuPerPoint = 12700;
        var marker = new T();
        marker.Append(
            new Xdr.ColumnId(column.ToString(CultureInfo.InvariantCulture)),
            new Xdr.ColumnOffset(((long)Math.Round(Math.Max(0, x - grid.Columns[column]) * emuPerPoint)).ToString(CultureInfo.InvariantCulture)),
            new Xdr.RowId(row.ToString(CultureInfo.InvariantCulture)),
            new Xdr.RowOffset(((long)Math.Round(Math.Max(0, y - grid.Rows[row]) * emuPerPoint)).ToString(CultureInfo.InvariantCulture)));
        return marker;

        static int LastAtOrBefore(IReadOnlyList<double> boundaries, double value)
        {
            var index = 0;
            while (index + 1 < boundaries.Count && boundaries[index + 1] <= value) index++;
            return index;
        }
    }

    internal static string Reference(int column, int row)
    {
        var name = string.Empty;
        for (var number = column + 1; number > 0; number = (number - 1) / 26)
            name = (char)('A' + (number - 1) % 26) + name;
        return name + (row + 1).ToString(CultureInfo.InvariantCulture);
    }

    /// <summary>Fonts, fills, borders, number formats and cell formats, shared by the worksheets.</summary>
    private sealed class Styles
    {
        private readonly List<S.Font> _fonts = [new(new S.FontSize { Val = 10 }, new S.FontName { Val = "Arial" })];
        private readonly List<S.Fill> _fills =
        [
            new(new S.PatternFill { PatternType = S.PatternValues.None }),
            new(new S.PatternFill { PatternType = S.PatternValues.Gray125 }),
        ];
        private readonly List<S.Border> _borders = [new(new S.LeftBorder(), new S.RightBorder(), new S.TopBorder(), new S.BottomBorder(), new S.DiagonalBorder())];
        private readonly List<S.NumberingFormat> _numberFormats = [];
        private readonly List<S.CellFormat> _formats = [new() { FontId = 0U, FillId = 0U, BorderId = 0U }];
        private readonly Dictionary<string, uint> _fontIds = new(StringComparer.Ordinal) { ["Arial|10|False|False|000000"] = 0 };
        private readonly Dictionary<string, uint> _fillIds = new(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<ExcelEdges, uint> _borderIds = new() { [ExcelEdges.None] = 0 };
        private readonly Dictionary<string, uint> _numberFormatIds = new(StringComparer.Ordinal)
        {
            ["0"] = 1, ["0.00"] = 2, ["#,##0"] = 3, ["#,##0.00"] = 4,
        };
        private readonly Dictionary<string, uint> _formatIds = new(StringComparer.Ordinal);

        public uint Get(ExcelText? font, ExcelGridAlignment alignment, string? numberFormat, ExcelEdges edges, string? fill, bool wrap)
        {
            var fontId = font is null ? 0U : FontId(font);
            var fillId = fill is null ? 0U : FillId(fill);
            var borderId = BorderId(edges);
            var numberFormatId = numberFormat is null ? 0U : NumberFormatId(numberFormat);
            var key = string.Create(CultureInfo.InvariantCulture, $"{fontId}|{fillId}|{borderId}|{numberFormatId}|{alignment}|{wrap}");
            if (_formatIds.TryGetValue(key, out var id)) return id;
            _formats.Add(new S.CellFormat
            {
                FontId = fontId, FillId = fillId, BorderId = borderId, NumberFormatId = numberFormatId, FormatId = 0U,
                ApplyFont = fontId != 0, ApplyFill = fillId != 0, ApplyBorder = borderId != 0,
                ApplyNumberFormat = numberFormatId != 0, ApplyAlignment = true,
                Alignment = new S.Alignment
                {
                    Horizontal = alignment switch
                    {
                        ExcelGridAlignment.Center => S.HorizontalAlignmentValues.Center,
                        ExcelGridAlignment.Right => S.HorizontalAlignmentValues.Right,
                        _ => S.HorizontalAlignmentValues.Left,
                    },
                    Vertical = S.VerticalAlignmentValues.Center,
                    WrapText = wrap ? true : null,
                },
            });
            id = (uint)(_formats.Count - 1);
            _formatIds[key] = id;
            return id;
        }

        private uint FontId(ExcelText source)
        {
            var size = Math.Round(source.FontSize * 2) / 2;
            var key = string.Create(CultureInfo.InvariantCulture, $"{source.FontFamily}|{size}|{source.Bold}|{source.Italic}|{source.ColorHex}");
            if (_fontIds.TryGetValue(key, out var id)) return id;
            var font = new S.Font();
            if (source.Bold) font.Append(new S.Bold());
            if (source.Italic) font.Append(new S.Italic());
            font.Append(new S.FontSize { Val = size }, new S.Color { Rgb = "FF" + source.ColorHex }, new S.FontName { Val = source.FontFamily });
            _fonts.Add(font);
            return _fontIds[key] = (uint)(_fonts.Count - 1);
        }

        private uint FillId(string color)
        {
            if (_fillIds.TryGetValue(color, out var id)) return id;
            _fills.Add(new S.Fill(new S.PatternFill(new S.ForegroundColor { Rgb = "FF" + color }, new S.BackgroundColor { Indexed = 64U })
                { PatternType = S.PatternValues.Solid }));
            return _fillIds[color] = (uint)(_fills.Count - 1);
        }

        private uint BorderId(ExcelEdges edges)
        {
            if (_borderIds.TryGetValue(edges, out var id)) return id;
            T Edge<T>(ExcelEdges edge) where T : S.BorderPropertiesType, new()
            {
                var element = new T();
                if (edges.HasFlag(edge)) { element.Style = S.BorderStyleValues.Thin; element.Append(new S.Color { Rgb = "FF000000" }); }
                return element;
            }
            _borders.Add(new S.Border(Edge<S.LeftBorder>(ExcelEdges.Left), Edge<S.RightBorder>(ExcelEdges.Right),
                Edge<S.TopBorder>(ExcelEdges.Top), Edge<S.BottomBorder>(ExcelEdges.Bottom), new S.DiagonalBorder()));
            return _borderIds[edges] = (uint)(_borders.Count - 1);
        }

        private uint NumberFormatId(string code)
        {
            if (_numberFormatIds.TryGetValue(code, out var id)) return id;
            id = (uint)(164 + _numberFormats.Count);
            _numberFormats.Add(new S.NumberingFormat { NumberFormatId = id, FormatCode = code });
            return _numberFormatIds[code] = id;
        }

        public S.Stylesheet Stylesheet()
        {
            var stylesheet = new S.Stylesheet();
            if (_numberFormats.Count > 0)
                stylesheet.Append(new S.NumberingFormats(_numberFormats) { Count = (uint)_numberFormats.Count });
            stylesheet.Append(
                new S.Fonts(_fonts) { Count = (uint)_fonts.Count },
                new S.Fills(_fills) { Count = (uint)_fills.Count },
                new S.Borders(_borders) { Count = (uint)_borders.Count },
                new S.CellStyleFormats(new S.CellFormat { FontId = 0U, FillId = 0U, BorderId = 0U }) { Count = 1U },
                new S.CellFormats(_formats) { Count = (uint)_formats.Count },
                new S.CellStyles(new S.CellStyle { Name = "Normal", FormatId = 0U, BuiltinId = 0U }) { Count = 1U });
            return stylesheet;
        }
    }
}
