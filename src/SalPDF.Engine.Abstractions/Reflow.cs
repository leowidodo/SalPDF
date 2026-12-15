// Copyright (C) 2026 Leo R Widodo
// SPDX-License-Identifier: AGPL-3.0-or-later

namespace SalPDF.Engine;

/// <summary>
/// How a reflowable document (EPUB and the like) is laid out into pages: page size in points, body text size in points,
/// and an optional style sheet applied on top of the book's own (colours of a reading theme, for example).
/// Fixed-page documents (PDF, images) ignore it.
/// </summary>
public sealed record ReflowLayout(double PageWidth, double PageHeight, double FontSize, string? StyleSheet = null);

/// <summary>An entry of a document's table of contents. <see cref="PageIndex"/> is -1 for an entry that leads nowhere;
/// <see cref="Y"/> is in points from the top of that page.</summary>
public sealed record OutlineItem(string Title, int Level, int PageIndex, double Y);

/// <summary>A link on a page: where it is (points, origin top-left), and where it leads: <see cref="PageIndex"/> (and
/// <see cref="Y"/> on it) inside the document, or <see cref="Uri"/> on the web (<see cref="PageIndex"/> is then -1).</summary>
public sealed record PdfLink(PdfRect Bounds, string Uri, int PageIndex, double Y)
{
    public bool IsExternal => PageIndex < 0;
}

/// <summary>What a document that is not a PDF keeps when it is written as one (<see cref="IPdfDocument.SaveAsPdf"/>).</summary>
[Flags]
public enum PdfConversionParts
{
    /// <summary>Only the pages.</summary>
    None = 0,

    /// <summary>The table of contents, as bookmarks.</summary>
    Bookmarks = 1,

    /// <summary>Links to the web and to places in the document.</summary>
    Links = 2,

    /// <summary>Title and author (and subject and keywords when the source has them).</summary>
    Metadata = 4,

    All = Bookmarks | Links | Metadata,
}

