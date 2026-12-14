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
