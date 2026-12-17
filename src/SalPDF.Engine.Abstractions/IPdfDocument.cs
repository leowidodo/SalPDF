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

    /// <summary>
    /// What the document allows whoever opened it: everything for an unrestricted file or one opened with its
    /// permissions (owner) password; less for a file that forbids copying or printing.
    /// </summary>
    PdfPermissions Permissions => PdfPermissions.All;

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

    /// <summary>As <see cref="InsertPageFrom(IPdfDocument, int, int)"/>, keeping only the annotations
    /// <paramref name="annotations"/> says.</summary>
    void InsertPageFrom(IPdfDocument source, int sourcePageIndex, int destinationIndex, PdfAnnotationCopy annotations) =>
        InsertPageFrom(source, sourcePageIndex, destinationIndex);

    /// <summary>Makes the visible annotations of every page part of its content, as text, pictures and drawings.</summary>
    void FlattenAnnotations() => throw new NotSupportedException();

    // --- content ------------------------------------------------------------------------
    /// <summary>Adds text using a built-in Helvetica font (characters outside Windows-1252 become '?').
    /// (<paramref name="x"/>, <paramref name="y"/>) is the start of the baseline in points from the top-left corner of
    /// the page as displayed; the text is turned <paramref name="rotation"/> degrees clockwise around that point.</summary>
    void AddText(int pageIndex, string text, double x, double y, double fontSize, PdfColor color, double opacity = 1, double rotation = 0);

    /// <summary>Width in points of <paramref name="text"/> in Helvetica as <see cref="AddText"/> would set it;
    /// <paramref name="style"/> Bold and Italic select the Helvetica-Bold / -Oblique / -BoldOblique metrics.</summary>
    double MeasureText(string text, double fontSize, TextStyle style = TextStyle.None);

    /// <summary>Replaces a page by an image of itself (content, annotations, added text) rendered at
    /// <paramref name="dpi"/>, keeping its displayed size. Afterwards the page has no selectable text.</summary>
    void FlattenPage(int pageIndex, double dpi);

    /// <summary>Removes all content under the rectangle (true redaction, not overlay).</summary>
    void Redact(int pageIndex, PdfRect area);

    /// <summary>Like <see cref="AddText"/>, in one of the standard Latin faces (<paramref name="font"/>, Bold/Italic
    /// <paramref name="style"/>). <paramref name="stretch"/> widens the letters along the line (1 = as designed).</summary>
    void AddText(int pageIndex, string text, double x, double y, double fontSize, PdfColor color, double opacity,
        double rotation, StandardFont font, TextStyle style, double stretch = 1) => throw new NotSupportedException();

    /// <summary>Width in points of <paramref name="text"/> as the styled <see cref="AddText(int, string, double, double, double, PdfColor, double, double, StandardFont, TextStyle, double)"/> sets it.</summary>
    double MeasureText(string text, double fontSize, StandardFont font, TextStyle style) => throw new NotSupportedException();

    /// <summary>Where <paramref name="text"/> has ink in a standard face; see <see cref="IPageFonts.Ink"/>.</summary>
    PdfRect? MeasureInk(string text, StandardFont font, TextStyle style) => null;

    /// <summary>
    /// The embedded fonts of the text on page <paramref name="pageIndex"/>, so new text can be set in the same font as
    /// the text it replaces. Null when the engine cannot. Open it before removing the original text.
    /// </summary>
    IPageFonts? OpenPageFonts(int pageIndex) => null;

    /// <summary>Fills a rectangle (points, page as displayed) with an opaque colour, on top of the content.</summary>
    void FillRectangle(int pageIndex, PdfRect area, PdfColor color) => throw new NotSupportedException();

    /// <summary>Removes the text under the rectangle only (images, lines and backgrounds stay), so it can be replaced.</summary>
    void RemoveText(int pageIndex, PdfRect area) => throw new NotSupportedException();

    /// <summary>
    /// Removes exactly the characters drawn from a point (<see cref="TextChar.OriginX"/>, <see cref="TextChar.Baseline"/>)
    /// inside one of the boxes. Unlike <see cref="RemoveText"/>, a tall font on a nearby line is never touched.
    /// </summary>
    void RemoveGlyphs(int pageIndex, IReadOnlyList<PdfRect> origins) => throw new NotSupportedException();

    /// <summary>
    /// Removes what an area edit replaces: the text touching the rectangle, the image pixels it covers (left black) and
    /// line art lying wholly inside it. Nothing is drawn: the caller paints the area again with <see cref="AddImage"/>.
    /// </summary>
    void RemoveContent(int pageIndex, PdfRect area) => throw new NotSupportedException();

    /// <summary>Removes the image pixels under the rectangle only (left black; text and lines stay): the caller paints the area again.</summary>
    void RemoveImagePixels(int pageIndex, PdfRect area) => throw new NotSupportedException();

    /// <summary>Draws <paramref name="image"/> (opaque, as <see cref="Render"/> returns it) stretched over the rectangle (points, page as
    /// displayed), on top of the content and upright on screen whatever the page's rotation.</summary>
    void AddImage(int pageIndex, PdfRect area, PdfBitmap image) => throw new NotSupportedException();

    /// <summary>Recognises the text of a page from its rendered image (OCR). Positions are in points, like
    /// <see cref="ExtractText"/>. Slow: run it off the UI thread.</summary>
    StructuredTextPage RecognizeText(int pageIndex, OcrOptions options, CancellationToken cancellationToken = default) =>
        throw new NotSupportedException();

    // --- objects (text boxes, images, shapes) ---------------------------------------------

    /// <summary>The objects on a page (see <see cref="PdfPageObject"/>), bottom to top.</summary>
    IReadOnlyList<PdfPageObject> GetPageObjects(int pageIndex) => [];

    /// <summary>Writes an object onto a page, replacing the object of the same name.</summary>
    void PutPageObject(int pageIndex, PdfObjectAppearance appearance) => throw new NotSupportedException();

    /// <summary>Keeps the objects named in <paramref name="names"/> on a page, in that order (bottom to top), above the
    /// page's other annotations; its other objects are removed.</summary>
    void ArrangePageObjects(int pageIndex, IReadOnlyList<string> names) => throw new NotSupportedException();

    /// <summary>The image of an image object as a file (JPEG as stored, others as PNG).</summary>
    byte[] GetObjectImage(int pageIndex, string name) => throw new NotSupportedException();

    /// <summary>The height <paramref name="text"/> takes laid out <paramref name="width"/> points wide.</summary>
    double MeasureTextLayout(PdfTextLayout text, double width) => throw new NotSupportedException();

    /// <summary>Decodes an image file (PNG, JPEG, GIF, BMP, TIFF, ...) to BGRA pixels whose alpha is the image's own
    /// transparency (not premultiplied).</summary>
    PdfBitmap DecodeImage(byte[] file) => throw new NotSupportedException();

    /// <summary>The opaque pixels of <paramref name="image"/> as a JPEG file, <paramref name="quality"/> 1-100.</summary>
    byte[] EncodeJpeg(PdfBitmap image, int quality) => throw new NotSupportedException();

    /// <summary>Like <see cref="Render"/>, without the page's annotations: its own content only.</summary>
    PdfBitmap RenderContent(int pageIndex, double dpi, CancellationToken cancellationToken = default) =>
        Render(pageIndex, dpi, cancellationToken);

    // --- reflowable documents and outline ---------------------------------------------
    /// <summary>True for a document whose text flows into pages (EPUB): its pages depend on <see cref="Layout"/>.</summary>
    bool IsReflowable => false;

    /// <summary>Lays a reflowable document out again; <see cref="PageCount"/> and every page change. Keep the reader's
    /// place with <see cref="MakeBookmark"/> before and <see cref="LookupBookmark"/> after.</summary>
    void Layout(ReflowLayout layout) => throw new NotSupportedException();

    /// <summary>A place (the start of page <paramref name="pageIndex"/>) that survives another layout and reopening
    /// the file. For fixed pages it is the page index.</summary>
    long MakeBookmark(int pageIndex) => pageIndex;

    /// <summary>The page that holds <paramref name="bookmark"/> now, or -1.</summary>
    int LookupBookmark(long bookmark) => bookmark >= 0 && bookmark < PageCount ? (int)bookmark : -1;

    /// <summary>The table of contents (PDF bookmarks, EPUB navigation) in reading order; empty when it has none.</summary>
    IReadOnlyList<OutlineItem> GetOutline() => [];

    /// <summary>The links on page <paramref name="pageIndex"/>.</summary>
    IReadOnlyList<PdfLink> GetLinks(int pageIndex) => [];

    /// <summary>
    /// Writes a document that is not a PDF (an e-book, as laid out now) to <paramref name="path"/> as a PDF, page by
    /// page, with the <paramref name="parts"/> asked for. Text stays text. Slow on long books: run it off the UI thread.
    /// Cancelling throws <see cref="OperationCanceledException"/> before anything is written.
    /// </summary>
    void SaveAsPdf(string path, PdfConversionParts parts, IProgress<double>? progress = null, CancellationToken cancellationToken = default) =>
        throw new NotSupportedException();

    // --- metadata & save ----------------------------------------------------------------
    string? GetMetadata(string key);

    void SetMetadata(string key, string value);

    /// <summary>Reads a raw entry of a page dictionary (for legacy SalPDF metadata such as <c>/SalPDFTextEdits</c>).</summary>
    string? GetPageDictionaryString(int pageIndex, string key);

    /// <summary>
    /// Makes the document smaller before it is saved: downsamples and re-encodes images, subsets embedded fonts and
    /// removes metadata, as <paramref name="options"/> says. An image is only replaced when the new one is smaller.
    /// Slow on large documents: run it off the UI thread. Save with <see cref="PdfSaveOptions.DeduplicateStreams"/>.
    /// </summary>
    void Compress(PdfCompressionOptions options) => throw new NotSupportedException();

    void Save(string path, PdfSaveOptions options);
}

public sealed record PdfSaveOptions
{
    public bool Compress { get; init; } = true;
    public bool GarbageCollect { get; init; } = true;
    public PdfEncryption? Encryption { get; init; }

    /// <summary>Also merges streams with the same content (slower; used when compressing).</summary>
    public bool DeduplicateStreams { get; init; }
}

/// <summary>What <see cref="IPdfDocument.Compress"/> changes.</summary>
public sealed record PdfCompressionOptions
{
    /// <summary>Images above 1.5 times this resolution (pixels per inch on the page) are downsampled to it; 0 keeps every image's resolution.
    /// Black-and-white images keep at least 300 (twice this value).</summary>
    public int ImageDpi { get; init; }

    /// <summary>JPEG quality 1-100 for re-encoded images; 0 keeps the encoding of JPEG images.</summary>
    public int JpegQuality { get; init; }

    /// <summary>Also stores losslessly compressed colour and grey images (screenshots, scans saved as PNG) as JPEG.</summary>
    public bool LosslessToJpeg { get; init; }

    /// <summary>Embedded fonts keep only the glyphs the document uses.</summary>
    public bool SubsetFonts { get; init; }

    /// <summary>Removes the document information (title, author, ...), XMP metadata, page thumbnails and private application data.</summary>
    public bool RemoveMetadata { get; init; }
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
