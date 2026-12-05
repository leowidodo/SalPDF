// Copyright (C) 2026 Leo R Widodo
// SPDX-License-Identifier: AGPL-3.0-or-later

using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text;

namespace SalPDF.Engine.Pdfium;

/// <summary>
/// SPIKE-001 comparison/fallback adapter over PDFium. PDFium is not thread-safe, so every native call
/// goes through one process-wide lock (this is measured in gate 4 as "no parallel scaling").
/// </summary>
public sealed class PdfiumEngine : IPdfEngine
{
    internal static readonly Lock Gate = new();
    private static bool _initialized;

    public PdfiumEngine()
    {
        lock (Gate)
        {
            if (_initialized) return;
            Native.InitLibrary();
            _initialized = true;
        }
    }

    public string Name => "pdfium";
    public string Version => "chromium/7961 (bblanchon 152.0.7961)";

    public PdfEngineCapabilities Capabilities =>
        PdfEngineCapabilities.Render | PdfEngineCapabilities.StructuredText | PdfEngineCapabilities.PageEditing |
        PdfEngineCapabilities.ContentInsertion | PdfEngineCapabilities.ImageAndPathExtraction;

    public IPdfDocument Open(string path, string? password = null)
    {
        lock (Gate)
        {
            var handle = Native.LoadDocument(Path.GetFullPath(path), password);
            if (handle != IntPtr.Zero) return new PdfiumDocument(handle);
            var error = Native.GetLastError();
            if (error == Native.ErrPassword) throw new PdfPasswordException();
            throw new PdfEngineException($"PDFium could not open the document (error {error}).");
        }
    }

    public IPdfDocument CreateEmpty()
    {
        lock (Gate) return new PdfiumDocument(Native.CreateNewDocument());
    }

    public void Dispose() { }
}

internal sealed unsafe class PdfiumDocument(IntPtr handle) : IPdfDocument
{
    private IntPtr _handle = handle;
    private static Lock Gate => PdfiumEngine.Gate;

    internal IntPtr Handle => _handle != IntPtr.Zero ? _handle : throw new ObjectDisposedException(nameof(PdfiumDocument));

    public int PageCount { get { lock (Gate) return Native.GetPageCount(Handle); } }

    public bool IsEncrypted { get { lock (Gate) return Native.GetSecurityHandlerRevision(Handle) >= 0; } }

    private T WithPage<T>(int index, Func<IntPtr, T> action)
    {
        lock (Gate)
        {
            var page = Native.LoadPage(Handle, index);
            if (page == IntPtr.Zero) throw new ArgumentOutOfRangeException(nameof(index));
            try { return action(page); }
            finally { Native.ClosePage(page); }
        }
    }

    public PdfSize GetPageSize(int pageIndex) =>
        WithPage(pageIndex, page => new PdfSize(Native.GetPageWidthF(page), Native.GetPageHeightF(page)));

    public int GetPageRotation(int pageIndex) => WithPage(pageIndex, page => Native.PageGetRotation(page) * 90);

    public PdfBitmap Render(int pageIndex, double dpi, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return WithPage(pageIndex, page =>
        {
            var width = (int)Math.Round(Native.GetPageWidthF(page) * dpi / 72);
            var height = (int)Math.Round(Native.GetPageHeightF(page) * dpi / 72);
            var bitmap = Native.BitmapCreate(width, height, 0);
            try
            {
                _ = Native.BitmapFillRect(bitmap, 0, 0, width, height, 0xFFFFFFFF);
                Native.RenderPageBitmap(bitmap, page, 0, 0, width, height, 0, Native.FpdfAnnot);
                var stride = Native.BitmapGetStride(bitmap);
                var pixels = new byte[width * 4 * height];
                var source = (byte*)Native.BitmapGetBuffer(bitmap);
                for (var y = 0; y < height; y++)
                {
                    var row = new Span<byte>(source + (long)y * stride, width * 4);
                    row.CopyTo(pixels.AsSpan(y * width * 4));
                }
                for (var i = 3; i < pixels.Length; i += 4) pixels[i] = 255;
                return new PdfBitmap(width, height, width * 4, pixels);
            }
            finally { Native.BitmapDestroy(bitmap); }
        });
    }

    public StructuredTextPage ExtractText(int pageIndex) => WithPage(pageIndex, page =>
    {
        var height = Native.GetPageHeightF(page);
        var size = new PdfSize(Native.GetPageWidthF(page), height);
        var textPage = Native.TextLoadPage(page);
        try
        {
            var blocks = new List<TextBlock>();
            var current = new List<TextChar>();
            void Flush()
            {
                if (current.Count == 0) return;
                var bounds = Union(current.Select(c => c.Bounds));
                var line = new TextLine(bounds, current.ToArray());
                blocks.Add(new TextBlock(bounds, [line]));
                current.Clear();
            }

            var count = Native.TextCountChars(textPage);
            var nameBuffer = stackalloc byte[256];
            for (var i = 0; i < count; i++)
            {
                var code = Native.TextGetUnicode(textPage, i);
                if (code is '\r' or '\n') { Flush(); continue; }
                Native.TextGetCharBox(textPage, i, out var left, out var right, out var bottom, out var top);
                int flags;
                var nameLength = Native.TextGetFontInfo(textPage, i, nameBuffer, 256, &flags);
                var fontName = nameLength > 1 ? Encoding.UTF8.GetString(nameBuffer, (int)nameLength - 1) : "";
                var style = TextStyle.None;
                if (Native.TextGetFontWeight(textPage, i) >= 600 || fontName.Contains("Bold", StringComparison.OrdinalIgnoreCase)) style |= TextStyle.Bold;
                if ((flags & (1 << 6)) != 0) style |= TextStyle.Italic;
                if ((flags & 1) != 0) style |= TextStyle.Monospace;
                if ((flags & 2) != 0) style |= TextStyle.Serif;
                Native.TextGetFillColor(textPage, i, out var r, out var g, out var b, out _);
                var text = char.ConvertFromUtf32((int)code);
                current.Add(new TextChar(text, new PdfRect(left, height - top, right - left, top - bottom), fontName,
                    Native.TextGetFontSize(textPage, i), style, new PdfColor((byte)r, (byte)g, (byte)b)));
            }
            Flush();
            return new StructuredTextPage(size, blocks);
        }
        finally { Native.TextClosePage(textPage); }
    });

    private static PdfRect Union(IEnumerable<PdfRect> rects)
    {
        var list = rects.Where(r => r.Width > 0 || r.Height > 0).ToList();
        if (list.Count == 0) return default;
        var x = list.Min(r => r.X); var y = list.Min(r => r.Y);
        return new PdfRect(x, y, list.Max(r => r.Right) - x, list.Max(r => r.Bottom) - y);
    }

    public IReadOnlyList<PdfImageInfo> ExtractImages(int pageIndex) => WithPage(pageIndex, page =>
    {
        var height = Native.GetPageHeightF(page);
        var result = new List<PdfImageInfo>();
        for (var i = 0; i < Native.PageCountObjects(page); i++)
        {
            var obj = Native.PageGetObject(page, i);
            if (Native.PageObjGetType(obj) != Native.ObjImage) continue;
            Native.PageObjGetBounds(obj, out var l, out var b, out var r, out var t);
            Native.ImageObjGetImagePixelSize(obj, out var w, out var h);
            result.Add(new PdfImageInfo(new PdfRect(l, height - t, r - l, t - b), (int)w, (int)h));
        }
        return (IReadOnlyList<PdfImageInfo>)result;
    });

    public IReadOnlyList<PdfPathSegment> ExtractLines(int pageIndex) => WithPage(pageIndex, page =>
    {
        var height = Native.GetPageHeightF(page);
        var result = new List<PdfPathSegment>();
        for (var i = 0; i < Native.PageCountObjects(page); i++)
        {
            var obj = Native.PageGetObject(page, i);
            if (Native.PageObjGetType(obj) != Native.ObjPath) continue;
            Native.PageObjGetMatrix(obj, out var m);
            (double X, double Y)? previous = null;
            for (var s = 0; s < Native.PathCountSegments(obj); s++)
            {
                var segment = Native.PathGetPathSegment(obj, s);
                Native.PathSegmentGetPoint(segment, out var px, out var py);
                var x = m.A * px + m.C * py + m.E;
                var y = height - (m.B * px + m.D * py + m.F);
                if (Native.PathSegmentGetType(segment) == Native.SegLineTo && previous is { } p)
                    result.Add(new PdfPathSegment(p.X, p.Y, x, y));
                previous = (x, y);
            }
        }
        return (IReadOnlyList<PdfPathSegment>)result;
    });

    public void SetPageRotation(int pageIndex, int degrees) =>
        WithPage(pageIndex, page => { Native.PageSetRotation(page, ((degrees / 90) % 4 + 4) % 4); return 0; });

    public void DeletePage(int pageIndex) { lock (Gate) Native.PageDelete(Handle, pageIndex); }

    public void MovePage(int fromIndex, int toIndex)
    {
        lock (Gate)
        {
            var index = fromIndex;
            if (Native.MovePages(Handle, &index, 1, toIndex) == 0) throw new PdfEngineException("FPDF_MovePages failed.");
        }
    }

    public void InsertPageFrom(IPdfDocument source, int sourcePageIndex, int destinationIndex)
    {
        var src = source as PdfiumDocument ?? throw new ArgumentException("Source must be a PDFium document.", nameof(source));
        lock (Gate)
        {
            var index = sourcePageIndex;
            if (Native.ImportPagesByIndex(Handle, src.Handle, &index, 1, destinationIndex) == 0)
                throw new PdfEngineException("FPDF_ImportPagesByIndex failed.");
        }
    }

    public double MeasureText(string text, double fontSize, TextStyle style = TextStyle.None) => throw new NotSupportedException("Not part of the PDFium spike.");

    public void FlattenPage(int pageIndex, double dpi) => throw new NotSupportedException("Not part of the PDFium spike.");

    public void AddText(int pageIndex, string text, double x, double y, double fontSize, PdfColor color, double opacity = 1, double rotation = 0) =>
        WithPage(pageIndex, page =>
        {
            var obj = Native.NewTextObj(Handle, "Helvetica", (float)fontSize);
            Native.TextSetText(obj, text);
            var (sin, cos) = Math.SinCos(rotation * Math.PI / 180); // clockwise as displayed = clockwise in y-up PDF space
            Native.PageObjTransform(obj, cos, -sin, sin, cos, x, Native.GetPageHeightF(page) - y);
            _ = Native.PageObjSetFillColor(obj, color.R, color.G, color.B, (uint)Math.Round(opacity * 255));
            Native.PageInsertObject(page, obj);
            if (Native.PageGenerateContent(page) == 0) throw new PdfEngineException("FPDFPage_GenerateContent failed.");
            return 0;
        });

    public void Redact(int pageIndex, PdfRect area) => throw new NotSupportedException("PDFium has no redaction API.");

    public string? GetMetadata(string key)
    {
        lock (Gate)
        {
            var length = Native.GetMetaText(Handle, key, null, 0);
            if (length <= 2) return null;
            var buffer = new byte[(int)length];
            fixed (byte* p = buffer) Native.GetMetaText(Handle, key, p, length);
            return Encoding.Unicode.GetString(buffer, 0, buffer.Length - 2);
        }
    }

    public void SetMetadata(string key, string value) => throw new NotSupportedException("PDFium cannot write document metadata.");

    public string? GetPageDictionaryString(int pageIndex, string key) =>
        throw new NotSupportedException("PDFium has no public API for arbitrary page dictionary entries.");

    public void Save(string path, PdfSaveOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        if (options.Encryption is not null) throw new NotSupportedException("PDFium cannot write encrypted PDFs.");
        var temporary = path + ".tmp";
        using (var stream = File.Create(temporary))
        {
            var handle = GCHandle.Alloc(stream);
            try
            {
                var writer = new Native.FileWrite { Version = 1, WriteBlock = &WriteBlock, Handle = GCHandle.ToIntPtr(handle) };
                lock (Gate)
                    if (Native.SaveAsCopy(Handle, &writer, Native.NoIncremental) == 0)
                        throw new PdfEngineException("FPDF_SaveAsCopy failed.");
            }
            finally { handle.Free(); }
        }
        File.Move(temporary, path, overwrite: true);
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static int WriteBlock(Native.FileWrite* self, byte* data, nuint size)
    {
        try
        {
            var stream = (Stream)GCHandle.FromIntPtr(self->Handle).Target!;
            stream.Write(new ReadOnlySpan<byte>(data, checked((int)size)));
            return 1;
        }
        catch (IOException) { return 0; }
    }

    public void Dispose()
    {
        lock (Gate)
        {
            if (_handle == IntPtr.Zero) return;
            Native.CloseDocument(_handle);
            _handle = IntPtr.Zero;
        }
    }
}
