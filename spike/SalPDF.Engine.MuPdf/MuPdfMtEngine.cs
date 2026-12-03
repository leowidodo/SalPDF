// Copyright (C) 2026 Leo R Widodo
// SPDX-License-Identifier: AGPL-3.0-or-later

using System.Buffers.Binary;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.Marshalling;
using System.Text;

namespace SalPDF.Engine.MuPdf;

/// <summary>
/// SPIKE-001 experiment ("mupdf-mt"): render and text through native/shim/salpdf_mupdf.c, where every document owns an
/// independent, lock-free fz_context. Documents on different threads therefore share no MuPDF state.
/// Only <see cref="PdfEngineCapabilities.Render"/> and <see cref="PdfEngineCapabilities.StructuredText"/> are implemented.
/// </summary>
public sealed class MuPdfMtEngine : IPdfEngine
{
    public MuPdfMtEngine()
    {
        if (!IsAvailable) throw new PlatformNotSupportedException("Native library salpdf_mupdf was not found (native/build-shim.sh).");
    }

    public static bool IsAvailable => NativeLibrary.TryLoad("salpdf_mupdf", typeof(MuPdfMtEngine).Assembly, null, out _);

    public string Name => "mupdf-mt";
    public string Version => Marshal.PtrToStringUTF8(ShimNative.Version()) ?? "";
    public PdfEngineCapabilities Capabilities => PdfEngineCapabilities.Render | PdfEngineCapabilities.StructuredText;

    public unsafe IPdfDocument Open(string path, string? password = null)
    {
        var error = stackalloc byte[512];
        var handle = ShimNative.Open(Path.GetFullPath(path), password, out var status, error, 512);
        return status switch
        {
            0 => new MuPdfMtDocument(handle),
            2 => throw new PdfPasswordException(),
            _ => throw new PdfEngineException($"MuPDF could not open the document: {Marshal.PtrToStringUTF8((IntPtr)error)}"),
        };
    }

    public IPdfDocument CreateEmpty() => throw new NotSupportedException("mupdf-mt experiment: read-only.");

    public void Dispose() { }
}

internal sealed unsafe class MuPdfMtDocument(IntPtr handle) : IPdfDocument
{
    private readonly Lock _gate = new();
    private IntPtr _handle = handle;
    private static readonly int BoldFlag = ShimNative.StextBoldFlag();

    private IntPtr Handle => _handle != IntPtr.Zero ? _handle : throw new ObjectDisposedException(nameof(MuPdfMtDocument));

    private PdfEngineException LastError() => new($"MuPDF: {Marshal.PtrToStringUTF8(ShimNative.LastError(Handle))}");

    public int PageCount
    {
        get
        {
            lock (_gate)
            {
                var count = ShimNative.PageCount(Handle);
                return count >= 0 ? count : throw LastError();
            }
        }
    }

    public bool IsEncrypted => throw new NotSupportedException();

    private void CheckPage(int pageIndex)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(pageIndex);
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(pageIndex, ShimNative.PageCount(Handle));
    }

    public PdfSize GetPageSize(int pageIndex)
    {
        lock (_gate)
        {
            CheckPage(pageIndex);
            if (ShimNative.PageBounds(Handle, pageIndex, out var x0, out var y0, out var x1, out var y1) != 0) throw LastError();
            return new PdfSize(x1 - x0, y1 - y0);
        }
    }

    public PdfBitmap Render(int pageIndex, double dpi, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        lock (_gate)
        {
            CheckPage(pageIndex);
            var pixmap = ShimNative.Render(Handle, pageIndex, (float)dpi, out var width, out var height, out var stride, out var n, out var samples);
            if (pixmap == IntPtr.Zero) throw LastError();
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
            finally { ShimNative.PixmapDrop(Handle, pixmap); }
        }
    }

    public StructuredTextPage ExtractText(int pageIndex)
    {
        lock (_gate)
        {
            CheckPage(pageIndex);
            var buffer = ShimNative.Stext(Handle, pageIndex, 0, out var data, out var length, out var width, out var height);
            if (buffer == IntPtr.Zero) throw LastError();
            try { return Decode(new ReadOnlySpan<byte>((void*)data, checked((int)length)), new PdfSize(width, height)); }
            finally { ShimNative.BufferDrop(Handle, buffer); }
        }
    }

    private static StructuredTextPage Decode(ReadOnlySpan<byte> s, PdfSize size)
    {
        var fonts = new List<(string Name, TextStyle Style)>();
        var blocks = new List<TextBlock>();
        PdfRect blockBounds = default, lineBounds = default;
        List<TextLine>? lines = null;
        List<TextChar>? chars = null;

        void FlushLine() { if (chars is not null) lines!.Add(new TextLine(lineBounds, chars)); chars = null; }
        void FlushBlock() { FlushLine(); if (lines is not null) blocks.Add(new TextBlock(blockBounds, lines)); lines = null; }
        int I(ref ReadOnlySpan<byte> span) { var v = BinaryPrimitives.ReadInt32LittleEndian(span); span = span[4..]; return v; }
        float F(ref ReadOnlySpan<byte> span) { var v = BinaryPrimitives.ReadSingleLittleEndian(span); span = span[4..]; return v; }
        PdfRect R(ref ReadOnlySpan<byte> span)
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
                case 4:
                {
                    _ = I(ref s);
                    var style = (TextStyle)I(ref s);
                    var n = I(ref s);
                    var name = Encoding.UTF8.GetString(s[..n]);
                    s = s[n..];
                    var plus = name.IndexOf('+', StringComparison.Ordinal);
                    fonts.Add((plus == 6 ? name[7..] : name, style));
                    break;
                }
                case 3:
                {
                    var c = I(ref s);
                    var bounds = R(ref s);
                    var fontSize = F(ref s);
                    var argb = (uint)I(ref s);
                    var fontIndex = I(ref s);
                    var flags = I(ref s);
                    var (fontName, style) = fontIndex >= 0 ? fonts[fontIndex] : ("", TextStyle.None);
                    if ((flags & BoldFlag) != 0) style |= TextStyle.Bold;
                    chars!.Add(new TextChar(char.ConvertFromUtf32(c), bounds, fontName, fontSize, style,
                        new PdfColor((byte)(argb >> 16), (byte)(argb >> 8), (byte)argb)));
                    break;
                }
                default: throw new PdfEngineException("Corrupt structured-text stream from salpdf_mupdf.");
            }
        }
        FlushBlock();
        return new StructuredTextPage(size, blocks);
    }

    public int GetPageRotation(int pageIndex) => throw new NotSupportedException();
    public IReadOnlyList<PdfImageInfo> ExtractImages(int pageIndex) => throw new NotSupportedException();
    public IReadOnlyList<PdfPathSegment> ExtractLines(int pageIndex) => throw new NotSupportedException();
    public void SetPageRotation(int pageIndex, int degrees) => throw new NotSupportedException();
    public void DeletePage(int pageIndex) => throw new NotSupportedException();
    public void MovePage(int fromIndex, int toIndex) => throw new NotSupportedException();
    public void InsertPageFrom(IPdfDocument source, int sourcePageIndex, int destinationIndex) => throw new NotSupportedException();
    public void AddText(int pageIndex, string text, double x, double y, double fontSize, PdfColor color, double opacity = 1) => throw new NotSupportedException();
    public void Redact(int pageIndex, PdfRect area) => throw new NotSupportedException();
    public string? GetMetadata(string key) => throw new NotSupportedException();
    public void SetMetadata(string key, string value) => throw new NotSupportedException();
    public string? GetPageDictionaryString(int pageIndex, string key) => throw new NotSupportedException();
    public void Save(string path, PdfSaveOptions options) => throw new NotSupportedException();

    public void Dispose()
    {
        lock (_gate)
        {
            if (_handle == IntPtr.Zero) return;
            ShimNative.Close(_handle);
            _handle = IntPtr.Zero;
        }
    }
}

internal static unsafe partial class ShimNative
{
    private const string Lib = "salpdf_mupdf";

    [LibraryImport(Lib, EntryPoint = "salpdf_version")] internal static partial IntPtr Version();
    [LibraryImport(Lib, EntryPoint = "salpdf_last_error")] internal static partial IntPtr LastError(IntPtr doc);
    [LibraryImport(Lib, EntryPoint = "salpdf_open", StringMarshalling = StringMarshalling.Utf8)]
    internal static partial IntPtr Open(string path, string? password, out int status, byte* error, int errorLength);
    [LibraryImport(Lib, EntryPoint = "salpdf_close")] internal static partial void Close(IntPtr doc);
    [LibraryImport(Lib, EntryPoint = "salpdf_page_count")] internal static partial int PageCount(IntPtr doc);
    [LibraryImport(Lib, EntryPoint = "salpdf_page_bounds")]
    internal static partial int PageBounds(IntPtr doc, int page, out float x0, out float y0, out float x1, out float y1);
    [LibraryImport(Lib, EntryPoint = "salpdf_render")]
    internal static partial IntPtr Render(IntPtr doc, int page, float dpi, out int width, out int height, out int stride, out int components, out IntPtr samples);
    [LibraryImport(Lib, EntryPoint = "salpdf_pixmap_drop")] internal static partial void PixmapDrop(IntPtr doc, IntPtr pixmap);
    [LibraryImport(Lib, EntryPoint = "salpdf_stext")]
    internal static partial IntPtr Stext(IntPtr doc, int page, int flags, out IntPtr data, out nuint length, out float width, out float height);
    [LibraryImport(Lib, EntryPoint = "salpdf_buffer_drop")] internal static partial void BufferDrop(IntPtr doc, IntPtr buffer);
    [LibraryImport(Lib, EntryPoint = "salpdf_stext_bold_flag")] internal static partial int StextBoldFlag();
}
