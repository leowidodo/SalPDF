// Copyright (C) 2026 Leo R Widodo
// SPDX-License-Identifier: AGPL-3.0-or-later
// Frozen copy of SalPDF 0.28.0 (Excel/ExcelLayoutModels.cs); see tools/SalPDF.LegacyBaseline/README.md. Do not change behaviour.

using SalPDF.Legacy.Core.Models;

namespace SalPDF.Legacy.Excel;

internal sealed record ExcelPageLayout(double Width, double Height, RenderedPage Rendered,
    IReadOnlyList<ExcelText> Text, IReadOnlyList<ExcelTable> Tables, IReadOnlyList<ExcelImage> Images);

internal sealed record ExcelText(string Text, double X, double Y, double Width, double Height,
    string FontFamily, double FontSize, bool Bold, bool Italic, string ColorHex);

internal sealed record ExcelImage(byte[] PngBytes, double X, double Y, double Width, double Height,
    bool IsForegroundObject = false);

internal sealed record ExcelGraphicRegion(double X, double Y, double Width, double Height,
    bool IsForegroundObject = false);

internal sealed record ExcelTable(double X, double Y, double Width, double Height,
    IReadOnlyList<double> Columns, IReadOnlyList<double> Rows);

internal sealed record LineSegment(bool Horizontal, double Coordinate, double Start, double End);
