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

    /// <summary>The shapes drawn on the page, for an e-book (its figures).</summary>
    public IReadOnlyList<ExcelDrawing> Drawings { get; init; } = [];

    /// <summary>The words were read with OCR.</summary>
    public bool Recognized { get; init; }

    /// <summary>A picture covers the page (a scan, with or without a text layer).</summary>
    public bool Scan { get; init; }
}

/// <summary>A drawn shape as fractions of the page. <paramref name="Curved"/>: not only upright lines and rectangles.</summary>
internal sealed record ExcelDrawing(double X, double Y, double Width, double Height, bool Curved, bool Filled);

internal sealed record ExcelText(string Text, double X, double Y, double Width, double Height,
    string FontFamily, double FontSize, bool Bold, bool Italic, string ColorHex)
{
    /// <summary>Where the letters stand, or not a number when it is not known (OCR).</summary>
    public double Baseline { get; init; } = double.NaN;

    /// <summary>Where a next letter would stand, or not a number when it is not known.</summary>
    public double Advance { get; init; } = double.NaN;
}

internal sealed record ExcelImage(byte[] PngBytes, double X, double Y, double Width, double Height,
    bool IsForegroundObject = false);

internal sealed record ExcelGraphicRegion(double X, double Y, double Width, double Height,
    bool IsForegroundObject = false);

internal sealed record ExcelTable(double X, double Y, double Width, double Height,
    IReadOnlyList<double> Columns, IReadOnlyList<double> Rows);

internal sealed record LineSegment(bool Horizontal, double Coordinate, double Start, double End);
