// Copyright (C) 2026 Leo R Widodo
// SPDX-License-Identifier: AGPL-3.0-or-later

namespace SalPDF.Engine;

/// <summary>
/// An open document. Instances are not required to be thread-safe; use one instance per thread
/// unless the adapter states otherwise. Page indices are zero-based.
/// </summary>
public interface IPdfDocument : IDisposable
{
    int PageCount { get; }

    bool IsEncrypted { get; }

    PdfSize GetPageSize(int pageIndex);

    /// <summary>Page rotation in degrees (0, 90, 180, 270).</summary>
    int GetPageRotation(int pageIndex);

    /// <summary>Renders a page (including annotations) to straight BGRA, white background.</summary>
    PdfBitmap Render(int pageIndex, double dpi, CancellationToken cancellationToken = default);

    StructuredTextPage ExtractText(int pageIndex);

    IReadOnlyList<PdfImageInfo> ExtractImages(int pageIndex);

    IReadOnlyList<PdfPathSegment> ExtractLines(int pageIndex);

    // --- page editing -------------------------------------------------------------------
    void SetPageRotation(int pageIndex, int degrees);

    void DeletePage(int pageIndex);

    void MovePage(int fromIndex, int toIndex);

    /// <summary>Copies a page of <paramref name="source"/> to position <paramref name="destinationIndex"/>.</summary>
    void InsertPageFrom(IPdfDocument source, int sourcePageIndex, int destinationIndex);

    // --- content ------------------------------------------------------------------------
    /// <summary>Adds text using a built-in Helvetica font. Coordinates are PDF points from the top-left corner.</summary>
    void AddText(int pageIndex, string text, double x, double y, double fontSize, PdfColor color, double opacity = 1);

    /// <summary>Removes all content under the rectangle (true redaction, not overlay).</summary>
    void Redact(int pageIndex, PdfRect area);

    // --- metadata & save ----------------------------------------------------------------
    string? GetMetadata(string key);

    void SetMetadata(string key, string value);

    /// <summary>Reads a raw entry of a page dictionary (for legacy SalPDF metadata such as <c>/SalPDFTextEdits</c>).</summary>
    string? GetPageDictionaryString(int pageIndex, string key);

    void Save(string path, PdfSaveOptions options);
}

public sealed record PdfSaveOptions
{
    public bool Compress { get; init; } = true;
    public bool GarbageCollect { get; init; } = true;
    public PdfEncryption? Encryption { get; init; }
}

public sealed record PdfEncryption(string UserPassword, string OwnerPassword, PdfPermissions Permissions);

[Flags]
public enum PdfPermissions
{
    None = 0,
    Print = 1 << 0,
    Copy = 1 << 1,
    Modify = 1 << 2,
    Annotate = 1 << 3,
    All = Print | Copy | Modify | Annotate,
}
