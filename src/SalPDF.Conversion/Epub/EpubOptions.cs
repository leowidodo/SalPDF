// Copyright (C) 2026 Leo R Widodo
// SPDX-License-Identifier: AGPL-3.0-or-later

namespace SalPDF.Conversion.Epub;

/// <summary>What the e-book made from a PDF says about itself and what it takes along.</summary>
public sealed record EpubOptions
{
    public required string Title { get; init; }

    public string? Author { get; init; }

    /// <summary>Language of the text (BCP 47: <c>id</c>, <c>en</c>, <c>zh-Hans</c>, ...), or null to find it from the text.</summary>
    public string? Language { get; init; }

    /// <summary>The first page as the picture on the cover.</summary>
    public bool Cover { get; init; } = true;

    /// <summary>Pictures of the pages. Without them, tables and formulas that can only be shown as a picture go too.</summary>
    public bool Pictures { get; init; } = true;
}

/// <summary>What was made: pages read, pages read with OCR (check their text), and what the book holds.</summary>
public sealed record EpubSummary(int Pages, int OcrPages, int Chapters, int Pictures, int Tables, int Notes);
