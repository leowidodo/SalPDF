// Copyright (C) 2026 Leo R Widodo
// SPDX-License-Identifier: AGPL-3.0-or-later
// Ported from SalPDF 0.28.0 (Core/Models/RenderedPage.cs): the "Exact" conversion. Parsing via PdfPig/PDFsharp, rendering via IPdfEngine (ADR-0002).

namespace SalPDF.Conversion.Exact.Support;

internal sealed record RenderedPage(byte[] Pixels, int Width, int Height, int Stride);
