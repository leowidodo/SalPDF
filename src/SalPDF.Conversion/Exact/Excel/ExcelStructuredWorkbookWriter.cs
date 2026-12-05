// Copyright (C) 2026 Leo R Widodo
// SPDX-License-Identifier: AGPL-3.0-or-later
// Ported from SalPDF 0.28.0 (Excel/ExcelStructuredWorkbookWriter.cs): the "Exact" conversion. Parsing via PdfPig/PDFsharp, rendering via IPdfEngine (ADR-0002).

using System.Globalization;
using DocumentFormat.OpenXml;
using DocumentFormat.OpenXml.Packaging;
using S = DocumentFormat.OpenXml.Spreadsheet;

namespace SalPDF.Conversion.Exact.Excel;

internal static class ExcelStructuredWorkbookWriter
{
    private const int MinimumStructuredColumns = 4;
    private const double MinimumStructuredArea = 0.10;

    public static bool TryWrite(IReadOnlyList<ExcelPageLayout> pages, string path, ExcelWorksheetMode mode)
    {
        var tables = new List<TableData>(pages.Count);
        foreach (var page in pages)
        {
            var table = page.Tables
                .Where(candidate => candidate.Columns.Count - 1 >= MinimumStructuredColumns &&
                                    candidate.Rows.Count >= 3 &&
                                    candidate.Width * candidate.Height >= MinimumStructuredArea)
                .OrderByDescending(candidate => candidate.Width * candidate.Height)
                .FirstOrDefault();
            if (table is null) return false;
            tables.Add(ExtractTable(page, table));
        }

        if (mode == ExcelWorksheetMode.SingleWorksheet &&
            tables.Select(table => table.ColumnCount).Distinct().Count() != 1)
            return false;

        using var document = SpreadsheetDocument.Create(path, SpreadsheetDocumentType.Workbook);
        var workbookPart = document.AddWorkbookPart();
        workbookPart.Workbook = new S.Workbook(new S.BookViews(new S.WorkbookView()));
        WriteStyles(workbookPart.AddNewPart<WorkbookStylesPart>());
        var sheets = workbookPart.Workbook.AppendChild(new S.Sheets());

        if (mode == ExcelWorksheetMode.SingleWorksheet)
        {
            var part = workbookPart.AddNewPart<WorksheetPart>();
            WriteStructuredSheet(part, pages, tables, true);
            sheets.Append(new S.Sheet
            {
                Id = workbookPart.GetIdOfPart(part), SheetId = 1U, Name = "Table 1"
            });
        }
        else
        {
            for (var index = 0; index < pages.Count; index++)
            {
                var part = workbookPart.AddNewPart<WorksheetPart>();
                WriteStructuredSheet(part, [pages[index]], [tables[index]], false);
                sheets.Append(new S.Sheet
                {
                    Id = workbookPart.GetIdOfPart(part), SheetId = (uint)(index + 1),
                    Name = $"Page {index + 1}"
                });
            }
        }

        workbookPart.Workbook.Save();
        return true;
    }

    public static void WriteSimpleCombined(IReadOnlyList<ExcelPageLayout> pages, string path)
    {
        using var document = SpreadsheetDocument.Create(path, SpreadsheetDocumentType.Workbook);
        var workbookPart = document.AddWorkbookPart();
        workbookPart.Workbook = new S.Workbook(new S.BookViews(new S.WorkbookView()));
        WriteStyles(workbookPart.AddNewPart<WorkbookStylesPart>());
        var worksheetPart = workbookPart.AddNewPart<WorksheetPart>();
        var rows = new List<S.Row>();
        var rowNumber = 1;
        var merges = new List<S.MergeCell>();
        for (var pageIndex = 0; pageIndex < pages.Count; pageIndex++)
        {
            var titleRow = NewRow(rowNumber, 24);
            titleRow.Append(TextCell(1, rowNumber, $"Page {pageIndex + 1}", 2U));
            rows.Add(titleRow);
            merges.Add(new S.MergeCell { Reference = $"A{rowNumber}:J{rowNumber}" });
            rowNumber++;

            foreach (var line in GroupLines(pages[pageIndex].Text))
            {
                var row = NewRow(rowNumber, 18);
                row.Append(TextCell(1, rowNumber, JoinWords(line), 1U));
                rows.Add(row);
                merges.Add(new S.MergeCell { Reference = $"A{rowNumber}:J{rowNumber}" });
                rowNumber++;
            }
            rowNumber++;
        }

        worksheetPart.Worksheet = CreateWorksheet(10, Math.Max(1, rowNumber - 1),
            Enumerable.Repeat(16D, 10).ToArray(), rows, merges, false);
        worksheetPart.Worksheet.Save();
        var sheets = workbookPart.Workbook.AppendChild(new S.Sheets());
        sheets.Append(new S.Sheet
        {
            Id = workbookPart.GetIdOfPart(worksheetPart), SheetId = 1U, Name = "Table 1"
        });
        workbookPart.Workbook.Save();
    }

    private static void WriteStructuredSheet(WorksheetPart part, IReadOnlyList<ExcelPageLayout> pages,
        IReadOnlyList<TableData> tables, bool combined)
    {
        var columns = tables[0].ColumnCount;
        var widths = ColumnWidths(tables[0].Bounds, pages[0].Width);
        var rows = new List<S.Row>();
        var merges = new List<S.MergeCell>();
        var rowNumber = 1;

        WriteMetadata(rows, merges, pages[0], tables[0].Bounds, columns, ref rowNumber);
        var transaction = FindTransactionColumns(tables[0].Rows[0]);
        WriteHeader(rows, merges, tables[0].Rows[0], transaction, combined, ref rowNumber);
        var numericColumns = NumericColumns(tables);

        foreach (var table in tables)
        {
            for (var sourceRow = 1; sourceRow < table.Rows.Count; sourceRow++)
            {
                var row = NewRow(rowNumber, 18);
                for (var column = 0; column < table.ColumnCount; column++)
                {
                    var value = table.Rows[sourceRow][column];
                    row.Append(ValueCell(column + 1, rowNumber, value.Text,
                        numericColumns[column] && IsNumeric(value.Text) ? 5U : 4U,
                        numericColumns[column]));
                }
                rows.Add(row);
                rowNumber++;
            }
        }

        part.Worksheet = CreateWorksheet(columns, rowNumber - 1, widths, rows, merges,
            pages[0].Width > pages[0].Height);
        part.Worksheet.Save();
    }

    private static void WriteMetadata(List<S.Row> rows, List<S.MergeCell> merges, ExcelPageLayout page,
        ExcelTable table, int columnCount, ref int rowNumber)
    {
        var metadata = ExtractMetadata(page, table);
        var lastColumn = ColumnName(columnCount);
        var rightStart = Math.Min(4, columnCount);
        var centerColumn = Math.Min(3, columnCount);

        var first = NewRow(rowNumber, 30);
        first.Append(TextCell(1, rowNumber, metadata.TopLeft, 1U));
        if (columnCount >= 2) merges.Add(new S.MergeCell { Reference = $"A{rowNumber}:B{rowNumber}" });
        first.Append(TextCell(centerColumn, rowNumber, metadata.TopCenter, 2U));
        first.Append(TextCell(rightStart, rowNumber, metadata.TopRight, 6U));
        if (rightStart < columnCount)
            merges.Add(new S.MergeCell { Reference = $"{ColumnName(rightStart)}{rowNumber}:{lastColumn}{rowNumber}" });
        rows.Add(first);
        rowNumber++;

        var second = NewRow(rowNumber, 22);
        second.Append(TextCell(1, rowNumber, metadata.BottomLeftLabel, 1U));
        if (columnCount >= 2) second.Append(TextCell(2, rowNumber, metadata.BottomLeftValue, 1U));
        if (columnCount >= 3)
            merges.Add(new S.MergeCell { Reference = $"B{rowNumber}:C{rowNumber}" });
        second.Append(TextCell(rightStart, rowNumber, metadata.BottomRightLabel, 1U));
        if (rightStart < columnCount)
        {
            second.Append(TextCell(rightStart + 1, rowNumber, metadata.BottomRightValue, 1U));
            if (rightStart + 1 < columnCount)
                merges.Add(new S.MergeCell
                {
                    Reference = $"{ColumnName(rightStart + 1)}{rowNumber}:{lastColumn}{rowNumber}"
                });
        }
        rows.Add(second);
        rowNumber++;
    }

    private static void WriteHeader(List<S.Row> rows, List<S.MergeCell> merges,
        IReadOnlyList<CellData> header, (int Start, int End)? transaction, bool twoRows, ref int rowNumber)
    {
        if (!twoRows)
        {
            var row = NewRow(rowNumber, 34);
            for (var column = 0; column < header.Count; column++)
            {
                if (transaction is { } span && column == span.Start)
                {
                    row.Append(TextCell(column + 1, rowNumber, TransactionTitle(header, span, true), 3U));
                    for (var mergedColumn = span.Start + 1; mergedColumn <= span.End; mergedColumn++)
                        row.Append(TextCell(mergedColumn + 1, rowNumber, string.Empty, 3U));
                    merges.Add(new S.MergeCell
                    {
                        Reference = $"{ColumnName(column + 1)}{rowNumber}:{ColumnName(span.End + 1)}{rowNumber}"
                    });
                    column = span.End;
                }
                else row.Append(TextCell(column + 1, rowNumber, header[column].Text, 3U));
            }
            rows.Add(row);
            rowNumber++;
            return;
        }

        var top = NewRow(rowNumber, 24);
        var bottom = NewRow(rowNumber + 1, 22);
        for (var column = 0; column < header.Count; column++)
        {
            if (transaction is { } span && column == span.Start)
            {
                top.Append(TextCell(column + 1, rowNumber, TransactionTitle(header, span, false), 3U));
                for (var mergedColumn = span.Start + 1; mergedColumn <= span.End; mergedColumn++)
                    top.Append(TextCell(mergedColumn + 1, rowNumber, string.Empty, 3U));
                merges.Add(new S.MergeCell
                {
                    Reference = $"{ColumnName(column + 1)}{rowNumber}:{ColumnName(span.End + 1)}{rowNumber}"
                });
                bottom.Append(TextCell(column + 1, rowNumber + 1, "In", 3U));
                bottom.Append(TextCell(span.End + 1, rowNumber + 1, "Out", 3U));
                column = span.End;
                continue;
            }
            top.Append(TextCell(column + 1, rowNumber, header[column].Text, 3U));
            bottom.Append(TextCell(column + 1, rowNumber + 1, string.Empty, 3U));
            merges.Add(new S.MergeCell
            {
                Reference = $"{ColumnName(column + 1)}{rowNumber}:{ColumnName(column + 1)}{rowNumber + 1}"
            });
        }
        rows.Add(top);
        rows.Add(bottom);
        rowNumber += 2;
    }

    private static string TransactionTitle(IReadOnlyList<CellData> header, (int Start, int End) span,
        bool includeSubheaders)
    {
        var words = string.Join(' ', header.Skip(span.Start).Take(span.End - span.Start + 1)
            .Select(cell => cell.Text.Replace('\n', ' ')))
            .Split(' ', StringSplitOptions.RemoveEmptyEntries)
            .Where(word => !word.Equals("In", StringComparison.OrdinalIgnoreCase) &&
                           !word.Equals("Out", StringComparison.OrdinalIgnoreCase));
        var title = string.Join(' ', words.Distinct(StringComparer.OrdinalIgnoreCase));
        if (string.IsNullOrWhiteSpace(title)) title = "Transaction";
        return includeSubheaders ? $"{title}\nIn Out" : title;
    }

    private static (int Start, int End)? FindTransactionColumns(IReadOnlyList<CellData> header)
    {
        for (var column = 0; column < header.Count - 1; column++)
        {
            var combined = (header[column].Text + " " + header[column + 1].Text)
                .Replace('\n', ' ').ToLowerInvariant();
            var words = combined.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if ((combined.Contains("transaksi") || combined.Contains("transaction")) &&
                words.Any(word => word == "in") && words.Any(word => word == "out"))
                return (column, column + 1);
        }
        return null;
    }

    private static TableData ExtractTable(ExcelPageLayout page, ExcelTable table)
    {
        var rows = new List<IReadOnlyList<CellData>>(table.Rows.Count - 1);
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

            foreach (var (bandTop, bandBottom) in InferDataRowBands(rowWords, table.Columns, top, bottom))
            {
                var values = new List<CellData>(table.Columns.Count - 1);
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
                    values.Add(new CellData(words.Length == 0 ? string.Empty : JoinWords(words)));
                }
                rows.Add(values);
            }
        }
        return new TableData(table, rows);
    }

    private static IReadOnlyList<(double Top, double Bottom)> InferDataRowBands(
        IReadOnlyList<ExcelText> words, IReadOnlyList<double> columns, double top, double bottom)
    {
        if (words.Count < 6 || bottom - top < 0.075) return [(top, bottom)];

        var lines = GroupLines(words);
        int ColumnOf(ExcelText word)
        {
            var center = word.X + word.Width / 2;
            for (var index = 0; index < columns.Count - 1; index++)
                if (center >= columns[index] - 0.0015 && center <= columns[index + 1] + 0.0015)
                    return index;
            return -1;
        }

        // A logical record anchor appears on the same visual baseline in several columns.
        // Wrapped description-only lines are intentionally excluded and remain with the
        // surrounding record instead of becoming a new spreadsheet row.
        var anchors = lines.Where(line => line.Select(ColumnOf).Where(index => index >= 0)
                .Distinct().Count() >= 3)
            .Select(line => line.Average(word => word.Y + word.Height / 2))
            .Order().ToArray();
        if (anchors.Length < 2) return [(top, bottom)];

        var boundaries = new double[anchors.Length + 1];
        boundaries[0] = top;
        boundaries[^1] = bottom;
        for (var index = 1; index < boundaries.Length - 1; index++)
            boundaries[index] = (anchors[index - 1] + anchors[index]) / 2;
        if (boundaries.Zip(boundaries.Skip(1), (first, second) => second - first)
            .Any(height => height < 0.0035)) return [(top, bottom)];
        return boundaries.Zip(boundaries.Skip(1), (first, second) => (first, second)).ToArray();
    }

    private static Metadata ExtractMetadata(ExcelPageLayout page, ExcelTable table)
    {
        var words = page.Text.Where(word => word.Y + word.Height / 2 < table.Y - 0.002)
            .OrderBy(word => word.Y).ThenBy(word => word.X).ToArray();
        if (words.Length == 0) return new Metadata("", "", "", "", "", "", "");

        var lines = GroupLines(words);
        var split = lines.Count;
        if (lines.Count > 1)
        {
            var centers = lines.Select(line => line.Average(word => word.Y + word.Height / 2)).ToArray();
            var gaps = Enumerable.Range(0, centers.Length - 1).Select(index => centers[index + 1] - centers[index]).ToArray();
            var largest = Array.IndexOf(gaps, gaps.Max());
            if (gaps[largest] >= 0.018) split = largest + 1;
        }

        var top = lines.Take(split).SelectMany(line => line).ToArray();
        var bottom = lines.Skip(split).SelectMany(line => line).ToArray();
        var first = ZoneText(top, table, 0);
        var center = ZoneText(top, table, 1);
        var right = ZoneText(top, table, 2);
        if (bottom.Length == 0) bottom = top;
        var midpoint = table.X + table.Width / 2;
        var leftPair = SplitLabelValue(bottom.Where(word => word.X + word.Width / 2 < midpoint).ToArray());
        var rightPair = SplitLabelValue(bottom.Where(word => word.X + word.Width / 2 >= midpoint).ToArray());
        return new Metadata(first, center, right, leftPair.Label, leftPair.Value,
            rightPair.Label, rightPair.Value);
    }

    private static string ZoneText(IReadOnlyList<ExcelText> words, ExcelTable table, int zone)
    {
        var left = table.X + table.Width * zone / 3.0;
        var right = table.X + table.Width * (zone + 1) / 3.0;
        var selected = words.Where(word => word.X + word.Width / 2 >= left &&
                                           word.X + word.Width / 2 < right).ToArray();
        return selected.Length == 0 ? string.Empty : JoinWords(selected);
    }

    private static (string Label, string Value) SplitLabelValue(IReadOnlyList<ExcelText> words)
    {
        if (words.Count == 0) return (string.Empty, string.Empty);
        var ordered = words.OrderBy(word => word.X).ToArray();
        var colon = Array.FindLastIndex(ordered, word => word.Text.Trim() == ":" || word.Text.Contains(':'));
        if (colon >= 0)
            return (JoinWords(ordered[..(colon + 1)]), JoinWords(ordered[(colon + 1)..]));
        var largestGap = -1D;
        var split = Math.Max(1, ordered.Length / 2);
        for (var index = 0; index < ordered.Length - 1; index++)
        {
            var gap = ordered[index + 1].X - ordered[index].X - ordered[index].Width;
            if (gap <= largestGap) continue;
            largestGap = gap;
            split = index + 1;
        }
        return (JoinWords(ordered[..split]), JoinWords(ordered[split..]));
    }

    private static IReadOnlyList<List<ExcelText>> GroupLines(IEnumerable<ExcelText> source)
    {
        var lines = new List<List<ExcelText>>();
        foreach (var word in source.OrderBy(word => word.Y + word.Height / 2).ThenBy(word => word.X))
        {
            var center = word.Y + word.Height / 2;
            var line = lines.LastOrDefault(candidate => Math.Abs(candidate.Average(item => item.Y + item.Height / 2) - center)
                <= Math.Max(0.004, word.Height * 0.55));
            if (line is null) { line = []; lines.Add(line); }
            line.Add(word);
        }
        return lines;
    }

    private static string JoinWords(IEnumerable<ExcelText> source)
    {
        var lines = GroupLines(source);
        return string.Join('\n', lines.Select(line => string.Join(' ', line.OrderBy(word => word.X)
            .Select(word => word.Text.Trim()).Where(text => text.Length > 0))));
    }

    private static double[] ColumnWidths(ExcelTable table, double pageWidth)
    {
        var widths = new double[table.Columns.Count - 1];
        for (var index = 0; index < widths.Length; index++)
        {
            widths[index] = ExcelGeometry.ColumnWidth((table.Columns[index + 1] - table.Columns[index]) * pageWidth);
        }
        return widths;
    }

    private static bool[] NumericColumns(IReadOnlyList<TableData> tables)
    {
        var result = new bool[tables[0].ColumnCount];
        for (var column = 0; column < result.Length; column++)
        {
            var values = tables.SelectMany(table => table.Rows.Skip(1))
                .Select(row => row[column].Text.Trim())
                .Where(value => value.Length > 0 && value != "-")
                .ToArray();
            result[column] = values.Length > 0 &&
                             values.Count(IsNumeric) >= Math.Ceiling(values.Length * 0.70);
        }
        return result;
    }

    private static S.Worksheet CreateWorksheet(int columnCount, int rowCount, IReadOnlyList<double> widths,
        IEnumerable<S.Row> rows, IReadOnlyList<S.MergeCell> merges, bool landscape)
    {
        var columns = new S.Columns();
        for (var index = 0; index < columnCount; index++)
            columns.Append(new S.Column
            {
                Min = (uint)(index + 1), Max = (uint)(index + 1), Width = widths[index], CustomWidth = true
            });
        var worksheet = new S.Worksheet(
            new S.SheetDimension { Reference = $"A1:{ColumnName(columnCount)}{rowCount}" },
            new S.SheetViews(new S.SheetView
            {
                WorkbookViewId = 0U, ShowGridLines = false, ZoomScale = 100U, ZoomScaleNormal = 100U
            }),
            new S.SheetFormatProperties { DefaultRowHeight = 18D }, columns, new S.SheetData(rows));
        if (merges.Count > 0) worksheet.Append(new S.MergeCells(merges));
        worksheet.Append(new S.PageMargins
        {
            Left = 0.25, Right = 0.25, Top = 0.4, Bottom = 0.4, Header = 0.2, Footer = 0.2
        });
        worksheet.Append(new S.PageSetup
        {
            Orientation = landscape ? S.OrientationValues.Landscape : S.OrientationValues.Portrait,
            Scale = 100U
        });
        return worksheet;
    }

    private static S.Row NewRow(int row, double height) => new()
    {
        RowIndex = (uint)row, Height = height, CustomHeight = true
    };

    private static S.Cell TextCell(int column, int row, string text, uint style) => new()
    {
        CellReference = $"{ColumnName(column)}{row}", DataType = S.CellValues.InlineString,
        StyleIndex = style,
        InlineString = new S.InlineString(new S.Text(text ?? string.Empty)
            { Space = SpaceProcessingModeValues.Preserve })
    };

    private static S.Cell ValueCell(int column, int row, string text, uint style, bool numericColumn)
    {
        if (numericColumn && IsNumeric(text) && double.TryParse(text.Trim(), NumberStyles.Float | NumberStyles.AllowThousands,
                CultureInfo.InvariantCulture, out var number))
            return new S.Cell
            {
                CellReference = $"{ColumnName(column)}{row}", DataType = S.CellValues.Number,
                StyleIndex = style, CellValue = new S.CellValue(number.ToString(CultureInfo.InvariantCulture))
            };
        return TextCell(column, row, text, style);
    }

    private static bool IsNumeric(string text)
    {
        var value = text.Trim();
        return value.Length > 0 && !value.Contains('\n') && !value.Contains(' ') &&
               !(value.Length > 1 && value[0] == '0' && char.IsDigit(value[1])) &&
               double.TryParse(value, NumberStyles.Float | NumberStyles.AllowThousands,
                   CultureInfo.InvariantCulture, out _);
    }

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

    private static void WriteStyles(WorkbookStylesPart part)
    {
        var fonts = new S.Fonts(
            new S.Font(new S.FontSize { Val = 10 }, new S.FontName { Val = "Courier New" }), Font(9.5, false), Font(15, true), Font(10, true), Font(9.5, false));
        var fills = new S.Fills(
            new S.Fill(new S.PatternFill { PatternType = S.PatternValues.None }),
            new S.Fill(new S.PatternFill { PatternType = S.PatternValues.Gray125 }),
            new S.Fill(new S.PatternFill(new S.ForegroundColor { Rgb = "FFF2F4F7" },
                new S.BackgroundColor { Indexed = 64U }) { PatternType = S.PatternValues.Solid }));
        var thin = new S.Border(
            Border<S.LeftBorder>(), Border<S.RightBorder>(), Border<S.TopBorder>(), Border<S.BottomBorder>(),
            new S.DiagonalBorder());
        var borders = new S.Borders(new S.Border(), thin);
        var formats = new S.CellFormats(
            new S.CellFormat(),
            Format(1, 0, 0, S.HorizontalAlignmentValues.Left, true),
            Format(2, 0, 0, S.HorizontalAlignmentValues.Center, true),
            Format(3, 0, 1, S.HorizontalAlignmentValues.Center, true),
            Format(4, 0, 1, S.HorizontalAlignmentValues.Left, true),
            Format(4, 0, 1, S.HorizontalAlignmentValues.Center, false),
            Format(3, 0, 0, S.HorizontalAlignmentValues.Center, true));
        fonts.Count = (uint)fonts.ChildElements.Count;
        fills.Count = (uint)fills.ChildElements.Count;
        borders.Count = (uint)borders.ChildElements.Count;
        formats.Count = (uint)formats.ChildElements.Count;
        part.Stylesheet = new S.Stylesheet(fonts, fills, borders,
            new S.CellStyleFormats(new S.CellFormat()) { Count = 1U }, formats,
            new S.CellStyles(new S.CellStyle { Name = "Normal", FormatId = 0U, BuiltinId = 0U }) { Count = 1U },
            new S.DifferentialFormats { Count = 0U }, new S.TableStyles
            {
                Count = 0U, DefaultTableStyle = "TableStyleMedium2", DefaultPivotStyle = "PivotStyleLight16"
            });
        part.Stylesheet.Save();

        static S.Font Font(double size, bool bold)
        {
            var font = new S.Font();
            if (bold) font.Append(new S.Bold());
            font.Append(new S.FontSize { Val = size }, new S.FontName { Val = "Arial" });
            return font;
        }

        static T Border<T>() where T : S.BorderPropertiesType, new() => new()
        {
            Style = S.BorderStyleValues.Medium,
            Color = new S.Color { Rgb = "FF000000" }
        };

        static S.CellFormat Format(uint font, uint fill, uint border,
            S.HorizontalAlignmentValues horizontal, bool wrap) => new()
        {
            FontId = font, FillId = fill, BorderId = border,
            ApplyFont = true, ApplyFill = fill > 0, ApplyBorder = border > 0, ApplyAlignment = true,
            Alignment = new S.Alignment
            {
                Horizontal = horizontal, Vertical = S.VerticalAlignmentValues.Center,
                WrapText = wrap, ShrinkToFit = false
            }
        };
    }

    private sealed record CellData(string Text);
    private sealed record TableData(ExcelTable Bounds, IReadOnlyList<IReadOnlyList<CellData>> Rows)
    {
        public int ColumnCount => Rows[0].Count;
    }
    private sealed record Metadata(string TopLeft, string TopCenter, string TopRight,
        string BottomLeftLabel, string BottomLeftValue, string BottomRightLabel, string BottomRightValue);
}
