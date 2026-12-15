// Copyright (C) 2026 Leo R Widodo
// SPDX-License-Identifier: AGPL-3.0-or-later

using System.Globalization;
using SalPDF.Engine;

namespace SalPDF.Core.Reading;

/// <summary>The paper an e-book is laid out on when it becomes a PDF.</summary>
public enum EbookPageSize
{
    /// <summary>ISO A5 (148 × 210 mm): the size of a paperback, and the default.</summary>
    A5,

    /// <summary>ISO A4 (210 × 297 mm).</summary>
    A4,

    /// <summary>US Letter (8.5 × 11 in).</summary>
    Letter,

    /// <summary>6 × 9 in, the page SalPDF reads books on.</summary>
    Book,
}

/// <summary>White space around the text of every page.</summary>
public enum EbookMargin
{
    Narrow,
    Normal,
    Wide,
}

/// <summary>How an e-book becomes a PDF (<see cref="EbookToPdf"/>).</summary>
public sealed record EbookPdfOptions
{
    public EbookPageSize PageSize { get; init; } = EbookPageSize.A5;

    public EbookMargin Margin { get; init; } = EbookMargin.Normal;

    /// <summary>Body text size in points (<see cref="ReadingLayout.FontSizes"/>).</summary>
    public double FontSize { get; init; } = ReadingLayout.DefaultFontSize;

    /// <summary>The book's colours as read in SalPDF; a PDF to print or share is light by default.</summary>
    public ReaderTheme Theme { get; init; } = ReaderTheme.Light;

    /// <summary>The table of contents becomes the PDF's bookmarks.</summary>
    public bool Bookmarks { get; init; } = true;

    /// <summary>Links to the web and inside the book stay links.</summary>
    public bool Links { get; init; } = true;
}

/// <summary>
/// E-book (EPUB) → PDF: the book laid out on the chosen paper, text kept as text, with its table of contents as
/// bookmarks, its links, and its title and author. The PDF is written to a temporary file next to the
/// destination and moved over it once complete, so a failed or cancelled conversion never leaves half a file.
/// </summary>
public static class EbookToPdf
{
    /// <summary>The paper in points (width, height).</summary>
    public static (double Width, double Height) Size(EbookPageSize size) => size switch
    {
        EbookPageSize.A4 => (595.28, 841.89),
        EbookPageSize.Letter => (612, 792),
        EbookPageSize.Book => (ReadingLayout.PageWidth, ReadingLayout.PageHeight),
        _ => (419.53, 595.28),
    };

    /// <summary>The margin in points.</summary>
    public static double MarginPoints(EbookMargin margin) => margin switch
    {
        EbookMargin.Narrow => 28.35, // 1 cm
        EbookMargin.Wide => 70.87,   // 2.5 cm
        _ => 49.61,                  // 1.75 cm
    };

    /// <summary>The layout of <paramref name="options"/>: its paper, text size, margins and colours.</summary>
    public static ReflowLayout Layout(EbookPdfOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        var (width, height) = Size(options.PageSize);
        // The page margin is all the white space at the sides: the body's own 1em (MuPDF's default) goes.
        var margin = string.Create(CultureInfo.InvariantCulture,
            $"@page{{margin:{MarginPoints(options.Margin):0.##}pt}}body{{margin-left:0 !important;margin-right:0 !important}}");
        var layout = ReadingLayout.Create(options.FontSize, options.Theme);
        return layout with { PageWidth = width, PageHeight = height, StyleSheet = margin + layout.StyleSheet };
    }

    /// <summary>Converts the e-book at <paramref name="source"/> to the PDF <paramref name="destination"/>. Throws
    /// <see cref="NotSupportedException"/> for a book locked with DRM or a file that is not an e-book.</summary>
    public static Task ConvertAsync(IPdfEngine engine, string source, string destination, EbookPdfOptions options,
        IProgress<double>? progress = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(engine);
        ArgumentException.ThrowIfNullOrWhiteSpace(source);
        ArgumentException.ThrowIfNullOrWhiteSpace(destination);
        ArgumentNullException.ThrowIfNull(options);
        return Task.Run(() =>
        {
            if (EpubFile.IsDrmProtected(source)) throw new NotSupportedException("The e-book is locked with DRM.");
            using var document = engine.Open(source, null, Layout(options));
            if (!document.IsReflowable) throw new NotSupportedException("Not an e-book.");
            var parts = PdfConversionParts.Metadata
                        | (options.Bookmarks ? PdfConversionParts.Bookmarks : PdfConversionParts.None)
                        | (options.Links ? PdfConversionParts.Links : PdfConversionParts.None);
            WriteSafely(destination, temporary => document.SaveAsPdf(temporary, parts, progress, cancellationToken));
        }, cancellationToken);
    }

    /// <summary>Writes to a temporary file in the destination's folder, then moves it over the destination.</summary>
    internal static void WriteSafely(string destination, Action<string> write)
    {
        var full = Path.GetFullPath(destination);
        var directory = Path.GetDirectoryName(full) ?? throw new ArgumentException("Invalid output path.", nameof(destination));
        Directory.CreateDirectory(directory);
        var temporary = Path.Combine(directory, $".{Path.GetFileName(full)}.{Guid.NewGuid():N}.tmp");
        try
        {
            write(temporary);
            File.Move(temporary, full, overwrite: true);
        }
        finally
        {
            if (File.Exists(temporary)) File.Delete(temporary);
        }
    }
}
