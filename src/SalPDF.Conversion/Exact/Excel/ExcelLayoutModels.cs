// Copyright (C) 2026 Leo R Widodo
// SPDX-License-Identifier: AGPL-3.0-or-later
// Ported from SalPDF 0.28.0 (Excel/ExcelLayoutModels.cs): the "Exact" conversion. Parsing via PdfPig/PDFsharp, rendering via IPdfEngine (ADR-0002).

using SalPDF.Conversion.Exact.Support;

namespace SalPDF.Conversion.Exact.Excel;

internal sealed record ExcelPageLayout(double Width, double Height, RenderedPage Rendered,
    IReadOnlyList<ExcelText> Text, IReadOnlyList<ExcelTable> Tables, IReadOnlyList<ExcelImage> Images)
{
    /// <summary>The page's look without its text, in pieces that leave the tables free (rule ExcelPageBackground).</summary>
    public IReadOnlyList<ExcelImage> Background { get; init; } = [];

    /// <summary>The ruled lines of the page, for <see cref="ExcelWorksheetMode.DataTables"/>.</summary>
    public IReadOnlyList<LineSegment> Rulings { get; init; } = [];
}

internal sealed record ExcelText(string Text, double X, double Y, double Width, double Height,
    string FontFamily, double FontSize, bool Bold, bool Italic, string ColorHex);

internal sealed record ExcelImage(byte[] PngBytes, double X, double Y, double Width, double Height,
    bool IsForegroundObject = false);

internal sealed record ExcelGraphicRegion(double X, double Y, double Width, double Height,
    bool IsForegroundObject = false);

internal sealed record ExcelTable(double X, double Y, double Width, double Height,
    IReadOnlyList<double> Columns, IReadOnlyList<double> Rows);

internal sealed record LineSegment(bool Horizontal, double Coordinate, double Start, double End);
