// Copyright (C) 2026 Leo R Widodo
// SPDX-License-Identifier: AGPL-3.0-or-later
// Frozen copy of SalPDF 0.28.0 (Core/Models/PdfTextEdit.cs); see tools/SalPDF.LegacyBaseline/README.md. Do not change behaviour.

namespace SalPDF.Legacy.Core.Models;

public enum PdfTextAlignment { Left, Center, Right }

public sealed record PdfTextSelection(string Text, IReadOnlyList<PdfHighlight> Highlights);

public sealed record PdfTextEdit(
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

public sealed record PdfTextHit(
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
