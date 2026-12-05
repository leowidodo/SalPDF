// Copyright (C) 2026 Leo R Widodo
// SPDX-License-Identifier: AGPL-3.0-or-later
// Ported from SalPDF 0.28.0 (Excel/ExcelGeometry.cs): the "Exact" conversion. Parsing via PdfPig/PDFsharp, rendering via IPdfEngine (ADR-0002).

using DocumentFormat.OpenXml.Spreadsheet;

namespace SalPDF.Conversion.Exact.Excel;

internal static class ExcelGeometry
{
    // The Normal style is Courier New 10. Its digit advance is 6 points (8 px at 96 DPI).
    // Stored width includes Excel's padding. ISO 29500's pixel conversion is
    // floor(((256 * width + floor(128 / MDW)) / 256) * MDW).
    internal static double ColumnWidth(double points) =>
        Math.Floor(Math.Round(points * 96 / 72) / 8 * 256) / 256;

    internal static double ColumnBoundary(double points, int index, int count) =>
        Math.Min(Math.Round(points * 96 / 72), index * 8);

    internal static Columns Columns(double points, int count)
    {
        var columns = new Columns();
        for (var index = 0; index < count; index++)
        {
            var pixels = ColumnBoundary(points, index + 1, count) - ColumnBoundary(points, index, count);
            columns.Append(new Column
            {
                Min = (uint)index + 1, Max = (uint)index + 1,
                Width = ColumnWidth(pixels * 72 / 96), CustomWidth = true
            });
        }
        return columns;
    }

    internal static PageSetup PageSetup(double width, double height) => new()
    {
        Orientation = width > height ? OrientationValues.Landscape : OrientationValues.Portrait,
        PaperSize = Math.Abs(Math.Min(width, height) - 612) < 1 && Math.Abs(Math.Max(width, height) - 792) < 1 ? 1U :
            Math.Abs(Math.Min(width, height) - 595.276) < 1 && Math.Abs(Math.Max(width, height) - 841.89) < 1 ? 9U : null,
        FitToWidth = 1U, FitToHeight = 1U
    };
}
