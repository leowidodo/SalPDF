// Copyright (C) 2026 Leo R Widodo
// SPDX-License-Identifier: AGPL-3.0-or-later
// Ported from SalPDF 0.28.0 (Core/IPdfOcrService.cs): the "Exact" conversion. Parsing via PdfPig/PDFsharp, rendering via IPdfEngine (ADR-0002).

namespace SalPDF.Conversion.Exact.Support;

internal interface IPdfOcrService
{
    Task<IReadOnlyList<OcrWord>> RecognizeAsync(byte[] pngBytes);
}

internal sealed record OcrWord(string Text, double X, double Y, double Width, double Height);
