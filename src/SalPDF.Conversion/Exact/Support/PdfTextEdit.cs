// Copyright (C) 2026 Leo R Widodo
// SPDX-License-Identifier: AGPL-3.0-or-later
// Ported from SalPDF 0.28.0 (Core/Models/PdfTextEdit.cs): the "Exact" conversion. Parsing via PdfPig/PDFsharp, rendering via IPdfEngine (ADR-0002).

namespace SalPDF.Conversion.Exact.Support;

internal enum PdfTextAlignment { Left, Center, Right }

internal sealed record PdfTextSelection(string Text, IReadOnlyList<PdfHighlight> Highlights);

internal sealed record PdfTextEdit(
    string OriginalText,
    string ReplacementText,
    double X,
    double Y,
    double Width,
    double Height,
    double PageWidth,
    double PageHeight,
    string FontFamily,
    double OriginalFontSize,
    double FontSize,
    bool Bold,
    bool Italic,
    PdfTextAlignment Alignment,
    double OffsetX,
    double OffsetY,
    byte[] PngData,
    byte BackgroundRed = 255,
    byte BackgroundGreen = 255,
    byte BackgroundBlue = 255,
    bool IsCommitted = false,
    double EraseWidth = 0,
    double EraseHeight = 0,
    double EraseX = 0,
    double EraseY = 0,
    byte TextRed = 0,
    byte TextGreen = 0,
    byte TextBlue = 0,
    bool IsScanned = false,
    int? GlyphBlockOffset = null);

internal sealed record PdfTextHit(
    string Text,
    double X,
    double Y,
    double Width,
    double Height,
    double PageWidth,
    double PageHeight,
    string FontFamily,
    double FontSize,
    bool Bold,
    bool Italic,
    int? ExistingEditIndex = null,
    double EraseWidth = 0,
    double EraseHeight = 0,
    double EraseX = 0,
    double EraseY = 0,
    byte TextRed = 0,
    byte TextGreen = 0,
    byte TextBlue = 0,
    bool IsScanned = false,
    int? GlyphBlockOffset = null);
