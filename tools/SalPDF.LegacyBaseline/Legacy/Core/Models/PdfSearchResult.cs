// Copyright (C) 2026 Leo R Widodo
// SPDX-License-Identifier: AGPL-3.0-or-later
// Frozen copy of SalPDF 0.28.0 (Core/Models/PdfSearchResult.cs); see tools/SalPDF.LegacyBaseline/README.md. Do not change behaviour.

namespace SalPDF.Legacy.Core.Models;

public sealed record PdfHighlight(double X, double Y, double Width, double Height);

public sealed record PdfSearchResult(
    int DocumentPageIndex,
    int PageNumber,
    string Snippet,
    int MatchCount,
    IReadOnlyList<PdfHighlight> Highlights);
