// Copyright (C) 2026 Leo R Widodo
// SPDX-License-Identifier: AGPL-3.0-or-later

using System.Buffers.Binary;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text;

namespace SalPDF.Engine.MuPdf;

/// <summary>
/// MuPDF (AGPL-3.0) through the project's own thin C layer <c>salpdf_mupdf</c> (docs/adr/0001-pdf-engine.md).
/// Every document owns an independent native context, so different documents can be used from different threads in
/// parallel without shared locks. A single document serialises its own calls.
/// </summary>
public sealed class MuPdfEngine : IPdfEngine
{
    public MuPdfEngine()
    {
        if (!IsAvailable)
            throw new PlatformNotSupportedException("Native library salpdf_mupdf was not found next to the application (native/build-mupdf.*).");
    }

    /// <summary>True when the native salpdf_mupdf library for this RID can be loaded.</summary>
    public static bool IsAvailable => NativeLibrary.TryLoad(Native.Lib, typeof(MuPdfEngine).Assembly, null, out _);

    public string Name => "mupdf";
    public string Version => Marshal.PtrToStringUTF8(Native.Version()) ?? "";

    public PdfEngineCapabilities Capabilities =>
        PdfEngineCapabilities.Render | PdfEngineCapabilities.StructuredText | PdfEngineCapabilities.PageEditing |
        PdfEngineCapabilities.Encryption | PdfEngineCapabilities.Redaction | PdfEngineCapabilities.ContentInsertion |
        PdfEngineCapabilities.ImageDocuments | PdfEngineCapabilities.Metadata | PdfEngineCapabilities.ImageAndPathExtraction | PdfEngineCapabilities.Ocr;

    public unsafe IPdfDocument Open(string path, string? password = null)
    {
        var error = stackalloc byte[512];
        var handle = Native.Open(Path.GetFullPath(path), password, out var status, error, 512);
        return status switch
        {
            Native.Ok => new MuPdfDocument(handle),
            Native.Password => throw new PdfPasswordException(),
            _ => throw new PdfEngineException($"MuPDF could not open the document: {Marshal.PtrToStringUTF8((IntPtr)error)}"),
        };
    }

    public IPdfDocument Open(string path, string? password, ReflowLayout? layout)
    {
        var document = Open(path, password);
        try
        {
            if (layout is not null && document.IsReflowable) document.Layout(layout);
            return document;
        }
        catch
        {
            document.Dispose();
            throw;
        }
    }

    public unsafe IPdfDocument CreateEmpty()
    {
        var error = stackalloc byte[512];
        var handle = Native.Create(out var status, error, 512);
        return status == Native.Ok
            ? new MuPdfDocument(handle)
            : throw new PdfEngineException($"MuPDF could not create a document: {Marshal.PtrToStringUTF8((IntPtr)error)}");
    }

    public void Dispose() { }
}

internal sealed unsafe class MuPdfDocument(IntPtr handle) : IPdfDocument
{
    private static long _nextId;
    private static readonly int BoldFlag = Native.Constant(0);
    private static readonly int PreserveImages = Native.Constant(1);
    private static readonly int CollectVectors = Native.Constant(2);

    private readonly Lock _gate = new();
    private readonly uint _id = (uint)Interlocked.Increment(ref _nextId);
    private IntPtr _handle = handle;
    private uint _version;                // bumped by every change; part of the import cache key
    private (uint Version, byte[] Bytes)? _snapshot;

    private IntPtr Handle => _handle != IntPtr.Zero ? _handle : throw new ObjectDisposedException(nameof(MuPdfDocument));

    private PdfEngineException Error() => new($"MuPDF: {Marshal.PtrToStringUTF8(Native.LastError(Handle))}");

    private void Check(int status)
    {
        if (status == Native.Ok) return;
        if (status == Native.NotPdf) throw new NotSupportedException("This operation needs a PDF document (not an image or other format).");
        throw Error();
    }

    private void CheckPage(int pageIndex)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(pageIndex);
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(pageIndex, CountPages());
    }

    private int CountPages()
    {
        var count = Native.PageCount(Handle);
        return count >= 0 ? count : throw Error();
    }

    private void Changed() => _version++;

    public int PageCount { get { lock (_gate) return CountPages(); } }

    public bool IsEncrypted
    {
        get
        {
            lock (_gate)
            {
                var result = Native.IsEncrypted(Handle);
                return result >= 0 ? result == 1 : throw Error();
            }
        }
    }

    public PdfPermissions Permissions
    {
        get
        {
            lock (_gate)
            {
                var p = Native.Permissions(Handle);
                if (p < 0) throw Error();
                var permissions = PdfPermissions.None;
                if ((p & 1) != 0) permissions |= PdfPermissions.Print;
                if ((p & 2) != 0) permissions |= PdfPermissions.Copy;
                if ((p & 4) != 0) permissions |= PdfPermissions.Modify;
                if ((p & 8) != 0) permissions |= PdfPermissions.Annotate;
                return permissions;
            }
        }
    }

    public PdfSize GetPageSize(int pageIndex)
    {
        lock (_gate)
        {
            CheckPage(pageIndex);
            Check(Native.PageBounds(Handle, pageIndex, out var x0, out var y0, out var x1, out var y1));
            return new PdfSize(x1 - x0, y1 - y0);
        }
    }

    public int GetPageRotation(int pageIndex)
    {
        lock (_gate)
        {
            CheckPage(pageIndex);
            Check(Native.GetRotation(Handle, pageIndex, out var degrees));
            return degrees;
        }
    }

    // --- rendering & extraction ------------------------------------------------------------

    public PdfBitmap Render(int pageIndex, double dpi, CancellationToken cancellationToken = default) =>
        Render(pageIndex, dpi, contentOnly: false, cancellationToken);

    public PdfBitmap RenderContent(int pageIndex, double dpi, CancellationToken cancellationToken = default) =>
        Render(pageIndex, dpi, contentOnly: true, cancellationToken);

    private PdfBitmap Render(int pageIndex, double dpi, bool contentOnly, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        lock (_gate)
        {
            CheckPage(pageIndex);
            var handle = Handle;
            IntPtr pixmap, samples;
            int width, height, stride, n;
            // A page that scrolled away stops rendering at once instead of holding the document for seconds.
            using (cancellationToken.Register(() => Native.Abort(handle)))
                pixmap = Native.Render(handle, pageIndex, (float)dpi, contentOnly ? 1 : 0, out width, out height, out stride, out n, out samples);
            if (pixmap == IntPtr.Zero)
            {
                cancellationToken.ThrowIfCancellationRequested();
                throw Error();
            }
            try
            {
                var pixels = GC.AllocateUninitializedArray<byte>(width * 4 * height);
                fixed (byte* target = pixels)
                {
                    for (var y = 0; y < height; y++)
                    {
                        var s = (byte*)samples + (long)y * stride;
                        var t = target + (long)y * width * 4;
                        for (var x = 0; x < width; x++, s += n, t += 4)
                        {
                            t[0] = s[0]; t[1] = s[1]; t[2] = s[2]; t[3] = 255;
                        }
                    }
                }
                return new PdfBitmap(width, height, width * 4, pixels);
            }
            finally { Native.PixmapDrop(Handle, pixmap); }
        }
    }

    private T WithStext<T>(int pageIndex, int flags, Func<PageRecords, T> map)
    {
        lock (_gate)
        {
            CheckPage(pageIndex);
            var buffer = Native.Stext(Handle, pageIndex, flags, out var data, out var length, out var width, out var height);
            if (buffer == IntPtr.Zero) throw Error();
            try
            {
                var records = PageRecords.Decode(new ReadOnlySpan<byte>((void*)data, checked((int)length)), BoldFlag);
                return map(records with { Size = new PdfSize(width, height) });
            }
            finally { Native.BufferDrop(Handle, buffer); }
        }
    }

    public StructuredTextPage ExtractText(int pageIndex) =>
        WithStext(pageIndex, 0, r => new StructuredTextPage(r.Size, r.Blocks));

    public IReadOnlyList<PdfImageInfo> ExtractImages(int pageIndex) => WithStext(pageIndex, PreserveImages, r => r.Images);

    /// <summary>Tesseract keeps process-wide state, so only one page is recognised at a time.</summary>
    private static readonly Lock s_ocrGate = new();

    public StructuredTextPage RecognizeText(int pageIndex, OcrOptions options, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentException.ThrowIfNullOrWhiteSpace(options.Languages);
        ArgumentOutOfRangeException.ThrowIfLessThan(options.Dpi, 72);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(options.Dpi, 600);
        cancellationToken.ThrowIfCancellationRequested();
        lock (s_ocrGate)
        lock (_gate)
        {
            CheckPage(pageIndex);
            var handle = Handle;
            IntPtr buffer, data;
            nuint length;
            float width, height;
            // salpdf_abort only sets a flag that the OCR progress callback reads, so it is safe without the lock.
            using (cancellationToken.Register(() => Native.Abort(handle)))
                buffer = Native.Ocr(handle, pageIndex, (float)options.Dpi, options.Languages, options.DataDirectory,
                    out data, out length, out width, out height);
            if (buffer == IntPtr.Zero)
            {
                cancellationToken.ThrowIfCancellationRequested();
                throw Error();
            }
            try
            {
                var records = PageRecords.Decode(new ReadOnlySpan<byte>((void*)data, checked((int)length)), BoldFlag);
                return new StructuredTextPage(new PdfSize(width, height), records.Blocks);
            }
            finally { Native.BufferDrop(handle, buffer); }
        }
    }

    /// <summary>
    /// Rule lines for table detection: vector blocks whose bounding box is thin (≤ 3 pt across, ≥ 3× longer), stroked
    /// lines and thin filled rectangles alike (many generators draw table rules as filled rectangles).
    /// </summary>
    public IReadOnlyList<PdfPathSegment> ExtractLines(int pageIndex) => WithStext(pageIndex, CollectVectors, r =>
    {
        const double thin = 3;
        var result = new List<PdfPathSegment>();
        foreach (var v in r.Vectors)
        {
            var b = v.Bounds;
            if (b.Height <= thin && b.Width >= 3 * Math.Max(b.Height, 0.1))
                result.Add(new PdfPathSegment(b.X, b.Y + b.Height / 2, b.Right, b.Y + b.Height / 2));
            else if (b.Width <= thin && b.Height >= 3 * Math.Max(b.Width, 0.1))
                result.Add(new PdfPathSegment(b.X + b.Width / 2, b.Y, b.X + b.Width / 2, b.Bottom));
        }
        return (IReadOnlyList<PdfPathSegment>)result;
    });

    // --- page editing ----------------------------------------------------------------------

    public void SetPageRotation(int pageIndex, int degrees)
    {
        lock (_gate) { CheckPage(pageIndex); Check(Native.SetRotation(Handle, pageIndex, degrees)); Changed(); }
    }

    public void DeletePage(int pageIndex)
    {
        lock (_gate) { CheckPage(pageIndex); Check(Native.DeletePage(Handle, pageIndex)); Changed(); }
    }

    public void MovePage(int fromIndex, int toIndex)
    {
        lock (_gate)
        {
            CheckPage(fromIndex);
            CheckPage(toIndex);
            if (fromIndex == toIndex) return;
            Check(Native.MovePage(Handle, fromIndex, toIndex));
            Changed();
        }
    }

    /// <summary>Decrypted PDF bytes of this document, cached until the next change (used as an import source).</summary>
    private (ulong Key, byte[] Bytes) Snapshot()
    {
        lock (_gate)
        {
            if (_snapshot is not { } cached || cached.Version != _version)
            {
                var buffer = Native.Snapshot(Handle, out var data, out var length);
                if (buffer == IntPtr.Zero)
                {
                    if (Native.IsPdfError(Handle)) throw new NotSupportedException("Only PDF documents can be used as a page source.");
                    throw Error();
                }
                try { cached = (_version, new ReadOnlySpan<byte>((void*)data, checked((int)length)).ToArray()); }
                finally { Native.BufferDrop(Handle, buffer); }
                _snapshot = cached;
            }
            return (((ulong)_id << 32) | cached.Version, cached.Bytes);
        }
    }

    public void InsertPageFrom(IPdfDocument source, int sourcePageIndex, int destinationIndex) =>
        InsertPageFrom(source, sourcePageIndex, destinationIndex, PdfAnnotationCopy.All);

    public void InsertPageFrom(IPdfDocument source, int sourcePageIndex, int destinationIndex, PdfAnnotationCopy annotations)
    {
        var src = source as MuPdfDocument ?? throw new ArgumentException("Source must be a MuPDF document.", nameof(source));
        ArgumentOutOfRangeException.ThrowIfNegative(sourcePageIndex);
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(sourcePageIndex, src.PageCount);
        var (key, bytes) = src.Snapshot(); // taken under the source lock only: no nested locks, no deadlock
        lock (_gate)
        {
            var count = CountPages();
            ArgumentOutOfRangeException.ThrowIfNegative(destinationIndex);
            ArgumentOutOfRangeException.ThrowIfGreaterThan(destinationIndex, count);
            fixed (byte* p = bytes)
                Check(Native.ImportPage(Handle, key, p, (nuint)bytes.Length, sourcePageIndex, destinationIndex == count ? -1 : destinationIndex,
                    (int)annotations));
            Changed();
        }
    }

    // --- content ---------------------------------------------------------------------------

    public void AddText(int pageIndex, string text, double x, double y, double fontSize, PdfColor color, double opacity = 1, double rotation = 0)
    {
        ArgumentNullException.ThrowIfNull(text);
        lock (_gate)
        {
            CheckPage(pageIndex);
            Check(Native.AddText(Handle, pageIndex, text, (float)x, (float)y, (float)fontSize,
                color.R / 255f, color.G / 255f, color.B / 255f, (float)Math.Clamp(opacity, 0, 1), (float)rotation));
            Changed();
        }
    }

    public double MeasureText(string text, double fontSize, TextStyle style = TextStyle.None)
    {
        ArgumentNullException.ThrowIfNull(text);
        lock (_gate)
        {
            Check(Native.TextWidth(Handle, text, (float)fontSize, (int)(style & (TextStyle.Bold | TextStyle.Italic)), out var width));
            return width;
        }
    }

    /// <summary>Largest resolution accepted by <see cref="FlattenPage"/>; an A4 page at 1200 DPI is ~140 MB of pixels.</summary>
    public const double MaxFlattenDpi = 1200;

    public void FlattenPage(int pageIndex, double dpi)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(dpi);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(dpi, MaxFlattenDpi);
        lock (_gate)
        {
            CheckPage(pageIndex);
            Check(Native.FlattenPage(Handle, pageIndex, (float)dpi));
            Changed();
        }
    }

    public void Redact(int pageIndex, PdfRect area) => RedactMode(pageIndex, area, 0);

    public void RemoveText(int pageIndex, PdfRect area) => RedactMode(pageIndex, area, 1);

    public void FlattenAnnotations()
    {
        lock (_gate)
        {
            Check(Native.Bake(Handle));
            Changed();
        }
    }

    public void RemoveGlyphs(int pageIndex, IReadOnlyList<PdfRect> origins)
    {
        ArgumentNullException.ThrowIfNull(origins);
        var boxes = new float[origins.Count * 4];
        for (var i = 0; i < origins.Count; i++)
            (boxes[i * 4], boxes[i * 4 + 1], boxes[i * 4 + 2], boxes[i * 4 + 3]) =
                ((float)origins[i].X, (float)origins[i].Y, (float)origins[i].Right, (float)origins[i].Bottom);
        lock (_gate)
        {
            CheckPage(pageIndex);
            Check(Native.RemoveGlyphs(Handle, pageIndex, boxes, origins.Count));
            Changed();
        }
    }

    public void RemoveContent(int pageIndex, PdfRect area) => RedactMode(pageIndex, area, 2);

    public void RemoveImagePixels(int pageIndex, PdfRect area) => RedactMode(pageIndex, area, 3);

    public void AddImage(int pageIndex, PdfRect area, PdfBitmap image)
    {
        ArgumentNullException.ThrowIfNull(image);
        // BGRA rows (any stride) to tightly packed RGB.
        var rgb = GC.AllocateUninitializedArray<byte>(image.Width * image.Height * 3);
        for (var y = 0; y < image.Height; y++)
        {
            var s = y * image.Stride;
            var t = y * image.Width * 3;
            for (var x = 0; x < image.Width; x++, s += 4, t += 3)
            {
                rgb[t] = image.Pixels[s + 2];
                rgb[t + 1] = image.Pixels[s + 1];
                rgb[t + 2] = image.Pixels[s];
            }
        }
        lock (_gate)
        {
            CheckPage(pageIndex);
            fixed (byte* data = rgb)
                Check(Native.AddImage(Handle, pageIndex, (float)area.X, (float)area.Y, (float)area.Right, (float)area.Bottom,
                    data, image.Width, image.Height));
            Changed();
        }
    }

    private void RedactMode(int pageIndex, PdfRect area, int mode)
    {
        lock (_gate)
        {
            CheckPage(pageIndex);
            Check(Native.RedactMode(Handle, pageIndex, (float)area.X, (float)area.Y, (float)area.Right, (float)area.Bottom, mode));
            Changed();
        }
    }

    public void AddText(int pageIndex, string text, double x, double y, double fontSize, PdfColor color, double opacity,
        double rotation, StandardFont font, TextStyle style, double stretch = 1)
    {
        ArgumentNullException.ThrowIfNull(text);
        lock (_gate)
        {
            CheckPage(pageIndex);
            Check(Native.AddTextStyled(Handle, pageIndex, text, (float)x, (float)y, (float)fontSize,
                color.R / 255f, color.G / 255f, color.B / 255f, (float)Math.Clamp(opacity, 0, 1), (float)rotation,
                (int)font, (int)(style & (TextStyle.Bold | TextStyle.Italic)), (float)stretch));
            Changed();
        }
    }

    public IPageFonts? OpenPageFonts(int pageIndex)
    {
        lock (_gate)
        {
            CheckPage(pageIndex);
            var set = Native.PageFonts(Handle, pageIndex);
            return set == IntPtr.Zero ? throw Error() : new PageFonts(this, set);
        }
    }

    /// <summary>A native font set of one page; used under the document's lock.</summary>
    private sealed class PageFonts(MuPdfDocument document, IntPtr set) : IPageFonts
    {
        private IntPtr _set = set;

        public double? Measure(string fontName, string text, double fontSize)
        {
            ArgumentNullException.ThrowIfNull(fontName);
            ArgumentNullException.ThrowIfNull(text);
            lock (document._gate)
            {
                var status = Native.FontTextWidth(document.Handle, Set, fontName, text, (float)fontSize, out var width);
                if (status == Native.NoFont) return null;
                document.Check(status);
                return width;
            }
        }

        public bool TryAddText(int pageIndex, string fontName, string text, double x, double y, double fontSize, PdfColor color, double stretch = 1)
        {
            ArgumentNullException.ThrowIfNull(fontName);
            ArgumentNullException.ThrowIfNull(text);
            lock (document._gate)
            {
                document.CheckPage(pageIndex);
                var status = Native.AddTextFont(document.Handle, pageIndex, Set, fontName, text, (float)x, (float)y, (float)fontSize,
                    color.R / 255f, color.G / 255f, color.B / 255f, (float)stretch);
                if (status == Native.NoFont) return false;
                document.Check(status);
                document.Changed();
                return true;
            }
        }

        public PdfRect? Ink(string fontName, string text)
        {
            ArgumentNullException.ThrowIfNull(fontName);
            ArgumentNullException.ThrowIfNull(text);
            lock (document._gate)
            {
                var status = Native.FontTextInk(document.Handle, Set, fontName, text, out var x0, out var y0, out var x1, out var y1);
                if (status == Native.NoFont) return null;
                document.Check(status);
                return InkRect(x0, y0, x1, y1);
            }
        }

        public bool AddFile(string fontName, byte[] file, string characters)
        {
            ArgumentNullException.ThrowIfNull(fontName);
            ArgumentNullException.ThrowIfNull(file);
            ArgumentNullException.ThrowIfNull(characters);
            lock (document._gate)
            {
                int status;
                fixed (byte* p = file) status = Native.FontSetAddFile(document.Handle, Set, fontName, p, (nuint)file.Length, characters);
                if (status == Native.NoFont) return false;
                document.Check(status);
                return true;
            }
        }

        private IntPtr Set => _set != IntPtr.Zero ? _set : throw new ObjectDisposedException(nameof(IPageFonts));

        public void Dispose()
        {
            lock (document._gate)
            {
                var set = Interlocked.Exchange(ref _set, IntPtr.Zero);
                if (set != IntPtr.Zero && document._handle != IntPtr.Zero) Native.FontSetDrop(document._handle, set);
            }
        }
    }

    public PdfRect? MeasureInk(string text, StandardFont font, TextStyle style)
    {
        ArgumentNullException.ThrowIfNull(text);
        lock (_gate)
        {
            Check(Native.TextInkStyled(Handle, text, (int)font, (int)(style & (TextStyle.Bold | TextStyle.Italic)), out var x0, out var y0, out var x1, out var y1));
            return InkRect(x0, y0, x1, y1);
        }
    }

    /// <summary>The ink box with y down; null without ink (spaces).</summary>
    private static PdfRect? InkRect(float x0, float y0, float x1, float y1) => x1 > x0 && y1 > y0 ? new PdfRect(x0, -y1, x1 - x0, y1 - y0) : null;

    public double MeasureText(string text, double fontSize, StandardFont font, TextStyle style)
    {
        ArgumentNullException.ThrowIfNull(text);
        lock (_gate)
        {
            Check(Native.TextWidthStyled(Handle, text, (float)fontSize, (int)font, (int)(style & (TextStyle.Bold | TextStyle.Italic)), out var width));
            return width;
        }
    }

    public void FillRectangle(int pageIndex, PdfRect area, PdfColor color)
    {
        lock (_gate)
        {
            CheckPage(pageIndex);
            Check(Native.AddRect(Handle, pageIndex, (float)area.X, (float)area.Y, (float)area.Right, (float)area.Bottom,
                color.R / 255f, color.G / 255f, color.B / 255f));
            Changed();
        }
    }

    // --- metadata & save -------------------------------------------------------------------

    private delegate int StringReader(IntPtr handle, byte* buffer, int size);

    private string? ReadString(StringReader read)
    {
        var size = read(Handle, null, 0);
        if (size == -1) return null;
        if (size < 0) throw Error();
        var buffer = new byte[size];
        fixed (byte* p = buffer) _ = read(Handle, p, size);
        var text = Encoding.UTF8.GetString(buffer, 0, size - 1);
        return text.Length == 0 ? null : text;
    }

    public bool IsReflowable
    {
        get
        {
            lock (_gate) return Reflowable();
        }
    }

    public void Layout(ReflowLayout layout)
    {
        ArgumentNullException.ThrowIfNull(layout);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(layout.PageWidth);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(layout.PageHeight);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(layout.FontSize);
        lock (_gate)
        {
            Check(Native.Layout(Handle, (float)layout.PageWidth, (float)layout.PageHeight, (float)layout.FontSize, layout.StyleSheet));
            Changed();
        }
    }

    public void SaveAsPdf(string path, PdfConversionParts parts, IProgress<double>? progress = null, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        cancellationToken.ThrowIfCancellationRequested();
        var state = new ConversionState(progress, cancellationToken);
        var handle = GCHandle.Alloc(state);
        try
        {
            lock (_gate)
            {
                var status = Native.SaveAsPdf(Handle, path, (int)parts, &ReportConversion, GCHandle.ToIntPtr(handle));
                if (status == Native.Cancelled) throw new OperationCanceledException(cancellationToken);
                Check(status);
            }
        }
        finally { handle.Free(); }
    }

    private sealed record ConversionState(IProgress<double>? Progress, CancellationToken Token);

    /// <summary>Called by the engine after every page; nonzero stops the conversion.</summary>
    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static int ReportConversion(IntPtr user, int done, int total)
    {
        if (GCHandle.FromIntPtr(user).Target is not ConversionState state) return 1;
        if (total > 0) state.Progress?.Report((double)done / total);
        return state.Token.IsCancellationRequested ? 1 : 0;
    }

    // A place in a book: its chapter (bits 40+) and how many letters of that chapter come before it. Letters, not
    // pages or MuPDF's own bookmarks (pointers into one layout of one open file), so the place survives another layout,
    // another theme and reopening the file. Spaces are not counted: line breaks move them around.
    private const int ChapterShift = 40;
    private const long OffsetMask = (1L << ChapterShift) - 1;

    public long MakeBookmark(int pageIndex)
    {
        lock (_gate)
        {
            CheckPage(pageIndex);
            if (!Reflowable()) return pageIndex;
            Check(Native.PageLocation(Handle, pageIndex, out var chapter, out var page));
            long letters = 0;
            for (var p = 0; p < page; p++) letters += Letters(Native.PageNumber(Handle, chapter, p));
            return ((long)chapter << ChapterShift) | Math.Min(letters, OffsetMask);
        }
    }

    public int LookupBookmark(long bookmark)
    {
        lock (_gate)
        {
            if (bookmark < 0) return -1;
            if (!Reflowable()) return bookmark < CountPages() ? (int)bookmark : -1;
            var chapter = (int)Math.Min(int.MaxValue, bookmark >> ChapterShift);
            var target = bookmark & OffsetMask;
            var pages = Native.ChapterPages(Handle, chapter);
            if (pages <= 0) return -1;
            long letters = 0;
            for (var p = 0; p < pages; p++)
            {
                var number = Native.PageNumber(Handle, chapter, p);
                if (number < 0) return -1;
                letters += Letters(number);
                if (letters > target || p == pages - 1) return number;
            }
            return -1;
        }
    }

    private bool Reflowable()
    {
        var result = Native.IsReflowable(Handle);
        return result >= 0 ? result == 1 : throw Error();
    }

    /// <summary>Letters (not spaces) on a page. Caller holds the lock.</summary>
    private long Letters(int pageIndex)
    {
        if (pageIndex < 0) throw Error();
        var buffer = Native.Stext(Handle, pageIndex, 0, out var data, out var length, out _, out _);
        if (buffer == IntPtr.Zero) throw Error();
        try
        {
            // Char records are tag 3 (see the shim's header); count those whose code point is not white space.
            var bytes = new ReadOnlySpan<byte>((void*)data, checked((int)length));
            long letters = 0;
            var at = 0;
            while (at + 4 <= bytes.Length)
            {
                var tag = BinaryPrimitives.ReadInt32LittleEndian(bytes[at..]);
                var fields = tag switch
                {
                    1 or 2 => 4,
                    3 => 10,
                    4 => -1,
                    5 => 6,
                    6 => 6,
                    _ => -2,
                };
                if (fields == -2) break;
                if (tag == 3)
                {
                    var codePoint = BinaryPrimitives.ReadInt32LittleEndian(bytes[(at + 4)..]);
                    if (codePoint > 0x20 && !(codePoint <= 0xFFFF && char.IsWhiteSpace((char)codePoint))) letters++;
                }
                if (fields == -1)
                {
                    var nameLength = BinaryPrimitives.ReadInt32LittleEndian(bytes[(at + 12)..]);
                    at += 16 + ((nameLength + 3) & ~3);
                }
                else at += 4 + fields * 4;
            }
            return letters;
        }
        finally { Native.BufferDrop(Handle, buffer); }
    }

    public IReadOnlyList<OutlineItem> GetOutline()
    {
        lock (_gate)
        {
            var buffer = Native.Outline(Handle, out var data, out var length);
            if (buffer == IntPtr.Zero) throw Error();
            try
            {
                var items = new List<OutlineItem>();
                var bytes = new ReadOnlySpan<byte>((void*)data, checked((int)length));
                var at = 0;
                while (at + 16 <= bytes.Length)
                {
                    var level = BinaryPrimitives.ReadInt32LittleEndian(bytes[at..]);
                    var page = BinaryPrimitives.ReadInt32LittleEndian(bytes[(at + 4)..]);
                    var y = BinaryPrimitives.ReadSingleLittleEndian(bytes[(at + 8)..]);
                    var size = BinaryPrimitives.ReadInt32LittleEndian(bytes[(at + 12)..]);
                    at += 16;
                    if (size < 0 || at + size > bytes.Length) break;
                    var title = System.Text.Encoding.UTF8.GetString(bytes.Slice(at, size));
                    at += (size + 3) & ~3;
                    items.Add(new OutlineItem(string.Join(' ', title.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)), level, page,
                        float.IsFinite(y) ? Math.Max(0, y) : 0));
                }
                return items;
            }
            finally { Native.BufferDrop(Handle, buffer); }
        }
    }

    public IReadOnlyList<PdfLink> GetLinks(int pageIndex)
    {
        lock (_gate)
        {
            CheckPage(pageIndex);
            var buffer = Native.Links(Handle, pageIndex, out var data, out var length);
            if (buffer == IntPtr.Zero) throw Error();
            try
            {
                var links = new List<PdfLink>();
                var bytes = new ReadOnlySpan<byte>((void*)data, checked((int)length));
                var at = 0;
                while (at + 28 <= bytes.Length)
                {
                    var x0 = BinaryPrimitives.ReadSingleLittleEndian(bytes[at..]);
                    var y0 = BinaryPrimitives.ReadSingleLittleEndian(bytes[(at + 4)..]);
                    var x1 = BinaryPrimitives.ReadSingleLittleEndian(bytes[(at + 8)..]);
                    var y1 = BinaryPrimitives.ReadSingleLittleEndian(bytes[(at + 12)..]);
                    var page = BinaryPrimitives.ReadInt32LittleEndian(bytes[(at + 16)..]);
                    var y = BinaryPrimitives.ReadSingleLittleEndian(bytes[(at + 20)..]);
                    var size = BinaryPrimitives.ReadInt32LittleEndian(bytes[(at + 24)..]);
                    at += 28;
                    if (size < 0 || at + size > bytes.Length) break;
                    var uri = Encoding.UTF8.GetString(bytes.Slice(at, size));
                    at += (size + 3) & ~3;
                    links.Add(new PdfLink(new PdfRect(x0, y0, x1 - x0, y1 - y0), uri, page, float.IsFinite(y) ? Math.Max(0, y) : 0));
                }
                return links;
            }
            finally { Native.BufferDrop(Handle, buffer); }
        }
    }

    // --- objects -------------------------------------------------------------------------------

    public IReadOnlyList<PdfPageObject> GetPageObjects(int pageIndex)
    {
        lock (_gate)
        {
            CheckPage(pageIndex);
            var buffer = Native.PageObjects(Handle, pageIndex, out var data, out var length);
            if (buffer == IntPtr.Zero) throw Error();
            try
            {
                var objects = new List<PdfPageObject>();
                var bytes = new ReadOnlySpan<byte>((void*)data, checked((int)length));
                var at = 0;
                while (at < bytes.Length)
                {
                    var name = ReadString(bytes, ref at);
                    if (name is null || at + 16 > bytes.Length) break;
                    var x0 = BinaryPrimitives.ReadSingleLittleEndian(bytes[at..]);
                    var y0 = BinaryPrimitives.ReadSingleLittleEndian(bytes[(at + 4)..]);
                    var x1 = BinaryPrimitives.ReadSingleLittleEndian(bytes[(at + 8)..]);
                    var y1 = BinaryPrimitives.ReadSingleLittleEndian(bytes[(at + 12)..]);
                    at += 16;
                    var description = ReadString(bytes, ref at);
                    if (description is null) break;
                    objects.Add(new PdfPageObject(name, new PdfRect(x0, y0, x1 - x0, y1 - y0), description));
                }
                return objects;
            }
            finally { Native.BufferDrop(Handle, buffer); }
        }

        static string? ReadString(ReadOnlySpan<byte> bytes, ref int at)
        {
            if (at + 4 > bytes.Length) return null;
            var size = BinaryPrimitives.ReadInt32LittleEndian(bytes[at..]);
            at += 4;
            if (size < 0 || at + size > bytes.Length) return null;
            var text = System.Text.Encoding.UTF8.GetString(bytes.Slice(at, size));
            at += (size + 3) & ~3;
            return text;
        }
    }

    public void PutPageObject(int pageIndex, PdfObjectAppearance appearance)
    {
        ArgumentNullException.ThrowIfNull(appearance);
        var b = appearance.Bounds;
        float[] colors =
        [
            appearance.Stroke is { } s ? s.R / 255f : -1, appearance.Stroke is { } s1 ? s1.G / 255f : -1, appearance.Stroke is { } s2 ? s2.B / 255f : -1,
            appearance.Fill is { } f ? f.R / 255f : -1, appearance.Fill is { } f1 ? f1.G / 255f : -1, appearance.Fill is { } f2 ? f2.B / 255f : -1,
            (float)appearance.StrokeWidth,
        ];
        var points = appearance.Points is { Count: > 0 } list ? list.SelectMany(p => new[] { (float)p.X, (float)p.Y }).ToArray() : null;
        var area = appearance.TextArea;
        lock (_gate)
        {
            CheckPage(pageIndex);
            var fonts = IntPtr.Zero;
            try
            {
                if (appearance.Text is { } text)
                {
                    fonts = Native.FontsNew(Handle);
                    if (fonts == IntPtr.Zero) throw Error();
                    foreach (var (name, file) in text.Fonts)
                        fixed (byte* font = file)
                            Check(Native.FontsAdd(Handle, fonts, name, font, (nuint)file.Length));
                }
                fixed (float* c = colors)
                fixed (float* p = points)
                fixed (byte* image = appearance.Image)
                    Check(Native.PutObject(Handle, pageIndex, appearance.Subtype, (float)b.X, (float)b.Y, (float)b.Right, (float)b.Bottom,
                        appearance.Name, appearance.Data, appearance.Contents, appearance.DefaultAppearance, c, p, (points?.Length ?? 0) / 2,
                        appearance.Operations, (float)appearance.Opacity, image, (nuint)(appearance.Image?.Length ?? 0), appearance.ImageOf,
                        appearance.Text?.Html, appearance.Text?.StyleSheet, fonts,
                        (float)area.X, (float)area.Y, (float)area.Right, (float)area.Bottom));
            }
            finally
            {
                if (fonts != IntPtr.Zero) Native.FontsDrop(Handle, fonts);
            }
            Changed();
        }
    }

    public void ArrangePageObjects(int pageIndex, IReadOnlyList<string> names)
    {
        ArgumentNullException.ThrowIfNull(names);
        if (names.Any(n => n.Contains('\n', StringComparison.Ordinal))) throw new ArgumentException("An object name cannot hold a line break.", nameof(names));
        lock (_gate)
        {
            CheckPage(pageIndex);
            Check(Native.ArrangeObjects(Handle, pageIndex, string.Join('\n', names)));
            Changed();
        }
    }

    public byte[] GetObjectImage(int pageIndex, string name)
    {
        ArgumentException.ThrowIfNullOrEmpty(name);
        lock (_gate)
        {
            CheckPage(pageIndex);
            var buffer = Native.ObjectImage(Handle, pageIndex, name, out var data, out var length);
            if (buffer == IntPtr.Zero) throw Error();
            try { return new ReadOnlySpan<byte>((void*)data, checked((int)length)).ToArray(); }
            finally { Native.BufferDrop(Handle, buffer); }
        }
    }

    public double MeasureTextLayout(PdfTextLayout text, double width)
    {
        ArgumentNullException.ThrowIfNull(text);
        lock (_gate)
        {
            var fonts = Native.FontsNew(Handle);
            if (fonts == IntPtr.Zero) throw Error();
            try
            {
                foreach (var (name, file) in text.Fonts)
                    fixed (byte* font = file)
                        Check(Native.FontsAdd(Handle, fonts, name, font, (nuint)file.Length));
                Check(Native.MeasureStory(Handle, text.Html, text.StyleSheet, fonts, (float)width, out var height));
                return height;
            }
            finally { Native.FontsDrop(Handle, fonts); }
        }
    }

    public PdfBitmap DecodeImage(byte[] file)
    {
        ArgumentNullException.ThrowIfNull(file);
        lock (_gate)
        {
            IntPtr buffer;
            int width, height;
            IntPtr data;
            nuint length;
            fixed (byte* bytes = file)
                buffer = Native.DecodeImage(Handle, bytes, (nuint)file.Length, out width, out height, out data, out length);
            if (buffer == IntPtr.Zero) throw Error();
            try { return new PdfBitmap(width, height, width * 4, new ReadOnlySpan<byte>((void*)data, checked((int)length)).ToArray()); }
            finally { Native.BufferDrop(Handle, buffer); }
        }
    }

    public byte[] EncodeJpeg(PdfBitmap image, int quality)
    {
        ArgumentNullException.ThrowIfNull(image);
        ArgumentOutOfRangeException.ThrowIfLessThan(quality, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(quality, 100);
        lock (_gate)
        {
            IntPtr buffer;
            IntPtr data;
            nuint length;
            fixed (byte* pixels = image.Pixels)
                buffer = Native.EncodeJpeg(Handle, pixels, image.Width, image.Height, image.Stride, quality, out data, out length);
            if (buffer == IntPtr.Zero) throw Error();
            try { return new ReadOnlySpan<byte>((void*)data, checked((int)length)).ToArray(); }
            finally { Native.BufferDrop(Handle, buffer); }
        }
    }

    public string? GetMetadata(string key)
    {
        lock (_gate) return ReadString((h, p, n) => Native.GetMetadata(h, "info:" + key, p, n));
    }

    public void SetMetadata(string key, string value)
    {
        lock (_gate) { Check(Native.SetMetadata(Handle, "info:" + key, value)); Changed(); }
    }

    public string? GetPageDictionaryString(int pageIndex, string key)
    {
        lock (_gate)
        {
            CheckPage(pageIndex);
            var size = Native.GetPageString(Handle, pageIndex, key, null, 0);
            if (size == -2 && Native.IsPdfError(Handle)) throw new NotSupportedException("This operation needs a PDF document.");
            return ReadString((h, p, n) => Native.GetPageString(h, pageIndex, key, p, n));
        }
    }

    public void Compress(PdfCompressionOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentOutOfRangeException.ThrowIfNegative(options.ImageDpi);
        ArgumentOutOfRangeException.ThrowIfNegative(options.JpegQuality);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(options.JpegQuality, 100);
        lock (_gate)
        {
            Check(Native.Compress(Handle, options.ImageDpi, options.JpegQuality, options.LosslessToJpeg ? 1 : 0,
                options.SubsetFonts ? 1 : 0, options.RemoveMetadata ? 1 : 0));
        }
    }

    public void Save(string path, PdfSaveOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        var full = Path.GetFullPath(path);
        var temporary = full + ".tmp";
        lock (_gate)
        {
            var encryption = options.Encryption;
            Check(Native.Save(Handle, temporary, options.Compress ? 1 : 0,
                !options.GarbageCollect ? 0 : options.DeduplicateStreams ? 4 : 3,
                encryption is null ? 0 : 1, encryption is null ? 0 : ToPdfPermissions(encryption.Permissions),
                encryption?.UserPassword, encryption?.OwnerPassword));
        }
        File.Move(temporary, full, overwrite: true);
    }

    /// <summary>PDF /P value (ISO 32000-2 table 22): reserved bits set, bits 1-2 clear.</summary>
    private static int ToPdfPermissions(PdfPermissions permissions)
    {
        const int print = 1 << 2, modify = 1 << 3, copy = 1 << 4, annotate = 1 << 5;
        const int fillForms = 1 << 8, accessibility = 1 << 9, assemble = 1 << 10, printHigh = 1 << 11;
        var p = ~(print | modify | copy | annotate | fillForms | accessibility | assemble | printHigh | 0b11);
        p |= accessibility;
        if (permissions.HasFlag(PdfPermissions.Print)) p |= print | printHigh;
        if (permissions.HasFlag(PdfPermissions.Modify)) p |= modify | assemble;
        if (permissions.HasFlag(PdfPermissions.Copy)) p |= copy;
        if (permissions.HasFlag(PdfPermissions.Annotate)) p |= annotate | fillForms;
        return p;
    }

    public void Dispose()
    {
        lock (_gate)
        {
            if (_handle == IntPtr.Zero) return;
            Native.Close(_handle);
            _handle = IntPtr.Zero;
            _snapshot = null;
        }
    }
}

/// <summary>Decoded page record stream of <c>salpdf_stext</c> (format documented in native/shim/salpdf_mupdf.c).</summary>
internal sealed record PageRecords(PdfSize Size, List<TextBlock> Blocks, List<PdfImageInfo> Images, List<(PdfRect Bounds, int Flags)> Vectors)
{
    public static PageRecords Decode(ReadOnlySpan<byte> s, int boldFlag)
    {
        var fonts = new List<(string Name, TextStyle Style)>();
        var blocks = new List<TextBlock>();
        var images = new List<PdfImageInfo>();
        var vectors = new List<(PdfRect, int)>();
        PdfRect blockBounds = default, lineBounds = default;
        List<TextLine>? lines = null;
        List<TextChar>? chars = null;

        void FlushLine() { if (chars is not null) lines!.Add(new TextLine(lineBounds, chars)); chars = null; }
        void FlushBlock() { FlushLine(); if (lines is not null) blocks.Add(new TextBlock(blockBounds, lines)); lines = null; }
        static int I(ref ReadOnlySpan<byte> span) { var v = BinaryPrimitives.ReadInt32LittleEndian(span); span = span[4..]; return v; }
        static float F(ref ReadOnlySpan<byte> span) { var v = BinaryPrimitives.ReadSingleLittleEndian(span); span = span[4..]; return v; }
        static PdfRect R(ref ReadOnlySpan<byte> span)
        {
            float x0 = F(ref span), y0 = F(ref span), x1 = F(ref span), y1 = F(ref span);
            return new PdfRect(x0, y0, x1 - x0, y1 - y0);
        }

        while (s.Length > 0)
        {
            switch (I(ref s))
            {
                case 1: FlushBlock(); blockBounds = R(ref s); lines = []; break;
                case 2: FlushLine(); lineBounds = R(ref s); chars = []; break;
                case 3:
                {
                    var c = I(ref s);
                    var bounds = R(ref s);
                    var fontSize = F(ref s);
                    var argb = (uint)I(ref s);
                    var fontIndex = I(ref s);
                    var flags = I(ref s);
                    var baseline = F(ref s);
                    var (fontName, style) = fontIndex >= 0 ? fonts[fontIndex] : ("", TextStyle.None);
                    if ((flags & boldFlag) != 0) style |= TextStyle.Bold;
                    chars!.Add(new TextChar(char.ConvertFromUtf32(c), bounds, fontName, fontSize, style,
                        new PdfColor((byte)(argb >> 16), (byte)(argb >> 8), (byte)argb)) { Baseline = baseline, OriginX = bounds.X });
                    break;
                }
                case 7: chars![^1] = chars[^1] with { OriginX = F(ref s) }; break;
                case 4:
                {
                    _ = I(ref s);
                    var style = (TextStyle)I(ref s);
                    var n = I(ref s);
                    var name = Encoding.UTF8.GetString(s[..n]);
                    s = s[((n + 3) & ~3)..];
                    var plus = name.IndexOf('+', StringComparison.Ordinal);
                    fonts.Add((plus == 6 ? name[7..] : name, style));
                    break;
                }
                case 5:
                {
                    var bounds = R(ref s);
                    images.Add(new PdfImageInfo(bounds, I(ref s), I(ref s)));
                    break;
                }
                case 6:
                {
                    var bounds = R(ref s);
                    var flags = I(ref s);
                    _ = I(ref s); // argb
                    vectors.Add((bounds, flags));
                    break;
                }
                default: throw new PdfEngineException("Corrupt page record stream from salpdf_mupdf.");
            }
        }
        FlushBlock();
        return new PageRecords(default, blocks, images, vectors);
    }
}

internal static unsafe partial class Native
{
    internal const string Lib = "salpdf_mupdf";
    internal const int Ok = 0, Error = 1, Password = 2, NotPdf = 3, Cancelled = 5;

    [LibraryImport(Lib, EntryPoint = "salpdf_version")] internal static partial IntPtr Version();
    [LibraryImport(Lib, EntryPoint = "salpdf_last_error")] internal static partial IntPtr LastError(IntPtr doc);
    [LibraryImport(Lib, EntryPoint = "salpdf_constant")] internal static partial int Constant(int which);

    [LibraryImport(Lib, EntryPoint = "salpdf_open", StringMarshalling = StringMarshalling.Utf8)]
    internal static partial IntPtr Open(string path, string? password, out int status, byte* error, int errorLength);
    [LibraryImport(Lib, EntryPoint = "salpdf_create")] internal static partial IntPtr Create(out int status, byte* error, int errorLength);
    [LibraryImport(Lib, EntryPoint = "salpdf_close")] internal static partial void Close(IntPtr doc);

    [LibraryImport(Lib, EntryPoint = "salpdf_page_count")] internal static partial int PageCount(IntPtr doc);
    [LibraryImport(Lib, EntryPoint = "salpdf_is_encrypted")] internal static partial int IsEncrypted(IntPtr doc);
    [LibraryImport(Lib, EntryPoint = "salpdf_permissions")] internal static partial int Permissions(IntPtr doc);
    [LibraryImport(Lib, EntryPoint = "salpdf_page_bounds")]
    internal static partial int PageBounds(IntPtr doc, int page, out float x0, out float y0, out float x1, out float y1);
    [LibraryImport(Lib, EntryPoint = "salpdf_get_metadata", StringMarshalling = StringMarshalling.Utf8)]
    internal static partial int GetMetadata(IntPtr doc, string key, byte* buffer, int size);
    [LibraryImport(Lib, EntryPoint = "salpdf_set_metadata", StringMarshalling = StringMarshalling.Utf8)]
    internal static partial int SetMetadata(IntPtr doc, string key, string value);
    [LibraryImport(Lib, EntryPoint = "salpdf_get_page_string", StringMarshalling = StringMarshalling.Utf8)]
    internal static partial int GetPageString(IntPtr doc, int page, string key, byte* buffer, int size);

    [LibraryImport(Lib, EntryPoint = "salpdf_is_reflowable")] internal static partial int IsReflowable(IntPtr doc);
    [LibraryImport(Lib, EntryPoint = "salpdf_save_as_pdf", StringMarshalling = StringMarshalling.Utf8)]
    internal static partial int SaveAsPdf(IntPtr doc, string path, int flags, delegate* unmanaged[Cdecl]<IntPtr, int, int, int> progress, IntPtr user);
    [LibraryImport(Lib, EntryPoint = "salpdf_layout", StringMarshalling = StringMarshalling.Utf8)]
    internal static partial int Layout(IntPtr doc, float width, float height, float em, string? userCss);
    [LibraryImport(Lib, EntryPoint = "salpdf_page_location")] internal static partial int PageLocation(IntPtr doc, int page, out int chapter, out int pageInChapter);
    [LibraryImport(Lib, EntryPoint = "salpdf_chapter_pages")] internal static partial int ChapterPages(IntPtr doc, int chapter);
    [LibraryImport(Lib, EntryPoint = "salpdf_page_number")] internal static partial int PageNumber(IntPtr doc, int chapter, int page);
    [LibraryImport(Lib, EntryPoint = "salpdf_links")] internal static partial IntPtr Links(IntPtr doc, int page, out IntPtr data, out nuint length);
    [LibraryImport(Lib, EntryPoint = "salpdf_outline")] internal static partial IntPtr Outline(IntPtr doc, out IntPtr data, out nuint length);

    [LibraryImport(Lib, EntryPoint = "salpdf_render")]
    internal static partial IntPtr Render(IntPtr doc, int page, float dpi, int contentOnly, out int width, out int height, out int stride, out int components, out IntPtr samples);
    [LibraryImport(Lib, EntryPoint = "salpdf_pixmap_drop")] internal static partial void PixmapDrop(IntPtr doc, IntPtr pixmap);
    [LibraryImport(Lib, EntryPoint = "salpdf_stext")]
    internal static partial IntPtr Stext(IntPtr doc, int page, int flags, out IntPtr data, out nuint length, out float width, out float height);
    [LibraryImport(Lib, EntryPoint = "salpdf_page_objects")]
    internal static partial IntPtr PageObjects(IntPtr doc, int page, out IntPtr data, out nuint length);
    [LibraryImport(Lib, EntryPoint = "salpdf_put_object", StringMarshalling = StringMarshalling.Utf8)]
    internal static partial int PutObject(IntPtr doc, int page, string subtype, float x0, float y0, float x1, float y1,
        string name, string data, string? contents, string? da, float* colors, float* points, int pointCount,
        string ops, float opacity, byte* image, nuint imageLength, string? imageOf,
        string? html, string? css, IntPtr fonts, float tx0, float ty0, float tx1, float ty1);
    [LibraryImport(Lib, EntryPoint = "salpdf_arrange_objects", StringMarshalling = StringMarshalling.Utf8)]
    internal static partial int ArrangeObjects(IntPtr doc, int page, string names);
    [LibraryImport(Lib, EntryPoint = "salpdf_object_image", StringMarshalling = StringMarshalling.Utf8)]
    internal static partial IntPtr ObjectImage(IntPtr doc, int page, string name, out IntPtr data, out nuint length);
    [LibraryImport(Lib, EntryPoint = "salpdf_fonts_new")] internal static partial IntPtr FontsNew(IntPtr doc);
    [LibraryImport(Lib, EntryPoint = "salpdf_fonts_add", StringMarshalling = StringMarshalling.Utf8)]
    internal static partial int FontsAdd(IntPtr doc, IntPtr fonts, string name, byte* data, nuint length);
    [LibraryImport(Lib, EntryPoint = "salpdf_fonts_drop")] internal static partial void FontsDrop(IntPtr doc, IntPtr fonts);
    [LibraryImport(Lib, EntryPoint = "salpdf_measure_story", StringMarshalling = StringMarshalling.Utf8)]
    internal static partial int MeasureStory(IntPtr doc, string html, string css, IntPtr fonts, float width, out float height);
    [LibraryImport(Lib, EntryPoint = "salpdf_decode_image")]
    internal static partial IntPtr DecodeImage(IntPtr doc, byte* file, nuint length, out int width, out int height, out IntPtr data, out nuint dataLength);
    [LibraryImport(Lib, EntryPoint = "salpdf_encode_jpeg")]
    internal static partial IntPtr EncodeJpeg(IntPtr doc, byte* pixels, int width, int height, int stride, int quality, out IntPtr data, out nuint dataLength);
    [LibraryImport(Lib, EntryPoint = "salpdf_buffer_drop")] internal static partial void BufferDrop(IntPtr doc, IntPtr buffer);

    [LibraryImport(Lib, EntryPoint = "salpdf_get_rotation")] internal static partial int GetRotation(IntPtr doc, int page, out int degrees);
    [LibraryImport(Lib, EntryPoint = "salpdf_set_rotation")] internal static partial int SetRotation(IntPtr doc, int page, int degrees);
    [LibraryImport(Lib, EntryPoint = "salpdf_delete_page")] internal static partial int DeletePage(IntPtr doc, int page);
    [LibraryImport(Lib, EntryPoint = "salpdf_move_page")] internal static partial int MovePage(IntPtr doc, int from, int to);
    [LibraryImport(Lib, EntryPoint = "salpdf_snapshot")] internal static partial IntPtr Snapshot(IntPtr doc, out IntPtr data, out nuint length);
    [LibraryImport(Lib, EntryPoint = "salpdf_import_page")]
    internal static partial int ImportPage(IntPtr doc, ulong sourceKey, byte* data, nuint length, int sourcePage, int to, int annotations);

    [LibraryImport(Lib, EntryPoint = "salpdf_add_text", StringMarshalling = StringMarshalling.Utf8)]
    internal static partial int AddText(IntPtr doc, int page, string text, float x, float y, float size, float r, float g, float b, float opacity, float rotation);
    [LibraryImport(Lib, EntryPoint = "salpdf_text_width", StringMarshalling = StringMarshalling.Utf8)]
    internal static partial int TextWidth(IntPtr doc, string text, float size, int style, out float width);
    [LibraryImport(Lib, EntryPoint = "salpdf_flatten_page")]
    internal static partial int FlattenPage(IntPtr doc, int page, float dpi);
    [LibraryImport(Lib, EntryPoint = "salpdf_add_image")]
    internal static partial int AddImage(IntPtr doc, int page, float x0, float y0, float x1, float y1, byte* rgb, int width, int height);
    [LibraryImport(Lib, EntryPoint = "salpdf_redact_mode")]
    internal static partial int RedactMode(IntPtr doc, int page, float x0, float y0, float x1, float y1, int mode);
    [LibraryImport(Lib, EntryPoint = "salpdf_bake")] internal static partial int Bake(IntPtr doc);
    [LibraryImport(Lib, EntryPoint = "salpdf_remove_glyphs")]
    internal static partial int RemoveGlyphs(IntPtr doc, int page, float[] boxes, int count);
    internal const int NoFont = 4;

    [LibraryImport(Lib, EntryPoint = "salpdf_page_fonts")] internal static partial IntPtr PageFonts(IntPtr doc, int page);
    [LibraryImport(Lib, EntryPoint = "salpdf_fontset_drop")] internal static partial void FontSetDrop(IntPtr doc, IntPtr set);
    [LibraryImport(Lib, EntryPoint = "salpdf_font_text_width", StringMarshalling = StringMarshalling.Utf8)]
    internal static partial int FontTextWidth(IntPtr doc, IntPtr set, string name, string text, float size, out float width);
    [LibraryImport(Lib, EntryPoint = "salpdf_add_text_font", StringMarshalling = StringMarshalling.Utf8)]
    internal static partial int AddTextFont(IntPtr doc, int page, IntPtr set, string name, string text, float x, float y, float size,
        float r, float g, float b, float stretch);
    [LibraryImport(Lib, EntryPoint = "salpdf_font_text_ink", StringMarshalling = StringMarshalling.Utf8)]
    internal static partial int FontTextInk(IntPtr doc, IntPtr set, string name, string text, out float x0, out float y0, out float x1, out float y1);
    [LibraryImport(Lib, EntryPoint = "salpdf_fontset_add_file", StringMarshalling = StringMarshalling.Utf8)]
    internal static partial int FontSetAddFile(IntPtr doc, IntPtr set, string name, byte* data, nuint length, string text);
    [LibraryImport(Lib, EntryPoint = "salpdf_text_ink_styled", StringMarshalling = StringMarshalling.Utf8)]
    internal static partial int TextInkStyled(IntPtr doc, string text, int family, int style, out float x0, out float y0, out float x1, out float y1);

    [LibraryImport(Lib, EntryPoint = "salpdf_add_text_styled", StringMarshalling = StringMarshalling.Utf8)]
    internal static partial int AddTextStyled(IntPtr doc, int page, string text, float x, float y, float size, float r, float g, float b,
        float opacity, float rotation, int family, int style, float stretch);
    [LibraryImport(Lib, EntryPoint = "salpdf_text_width_styled", StringMarshalling = StringMarshalling.Utf8)]
    internal static partial int TextWidthStyled(IntPtr doc, string text, float size, int family, int style, out float width);
    [LibraryImport(Lib, EntryPoint = "salpdf_add_rect")]
    internal static partial int AddRect(IntPtr doc, int page, float x0, float y0, float x1, float y1, float r, float g, float b);
    [LibraryImport(Lib, EntryPoint = "salpdf_ocr", StringMarshalling = StringMarshalling.Utf8)]
    internal static partial IntPtr Ocr(IntPtr doc, int page, float dpi, string languages, string? dataDirectory,
        out IntPtr data, out nuint length, out float width, out float height);
    [LibraryImport(Lib, EntryPoint = "salpdf_abort")] internal static partial void Abort(IntPtr doc);
    [LibraryImport(Lib, EntryPoint = "salpdf_compress")]
    internal static partial int Compress(IntPtr doc, int imageDpi, int jpegQuality, int losslessToJpeg, int subsetFonts, int stripMetadata);
    [LibraryImport(Lib, EntryPoint = "salpdf_save", StringMarshalling = StringMarshalling.Utf8)]
    internal static partial int Save(IntPtr doc, string path, int compress, int garbage, int encrypt, int permissions, string? userPassword, string? ownerPassword);

    /// <summary>True when the last failure was "operation needs a PDF document".</summary>
    internal static bool IsPdfError(IntPtr doc) =>
        Marshal.PtrToStringUTF8(LastError(doc))?.Contains("needs a PDF", StringComparison.Ordinal) == true;
}
