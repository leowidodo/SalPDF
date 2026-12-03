// Copyright (C) 2026 Leo R Widodo
// SPDX-License-Identifier: AGPL-3.0-or-later

#if SALPDF_MUPDF
using System.Globalization;
using System.Text;
using mupdf;
using Mu = global::mupdf.mupdf;

namespace SalPDF.Engine.MuPdf;

/// <summary>
/// SPIKE-001 adapter over MuPDF (AGPL-3.0) through its official SWIG C# bindings.
/// The C++ binding layer gives every thread its own fz_context, so separate documents can be used from separate
/// threads concurrently. A single document is not thread-safe, so each document serialises its own calls.
/// </summary>
public sealed class MuPdfEngine : IPdfEngine
{
    public MuPdfEngine()
    {
        if (!MuPdfNative.IsAvailable) throw new PlatformNotSupportedException(MuPdfNative.UnavailableReason);
    }

    public string Name => "mupdf";
    public string Version => Mu.FZ_VERSION;

    public PdfEngineCapabilities Capabilities =>
        PdfEngineCapabilities.Render | PdfEngineCapabilities.StructuredText | PdfEngineCapabilities.PageEditing |
        PdfEngineCapabilities.Encryption | PdfEngineCapabilities.Redaction | PdfEngineCapabilities.ContentInsertion |
        PdfEngineCapabilities.ImageDocuments | PdfEngineCapabilities.Metadata | PdfEngineCapabilities.ImageAndPathExtraction;

    public IPdfDocument Open(string path, string? password = null)
    {
        FzDocument? document = null;
        try
        {
            document = new FzDocument(Path.GetFullPath(path));
            if (document.fz_needs_password() != 0 &&
                (password is null || document.fz_authenticate_password(password) == 0))
                throw new PdfPasswordException();
            var result = new MuPdfDocument(document);
            document = null;
            return result;
        }
        catch (Exception ex) when (ex is not PdfEngineException)
        {
            throw new PdfEngineException($"MuPDF could not open the document: {ex.Message}", ex);
        }
        finally
        {
            document?.Dispose();
        }
    }

    public IPdfDocument CreateEmpty()
    {
        var pdf = new PdfDocument();
        return new MuPdfDocument(pdf.super(), pdf);
    }

    public void Dispose() { }
}

internal sealed class MuPdfDocument : IPdfDocument
{
    private readonly Lock _gate = new();
    private FzDocument? _document;
    private readonly PdfDocument? _pdf;
    private int _resourceCounter;

    public MuPdfDocument(FzDocument document, PdfDocument? pdf = null)
    {
        _document = document;
        pdf ??= document.pdf_specifics();
        _pdf = pdf.m_internal_value() != 0 ? pdf : null;
    }

    private FzDocument Document => _document ?? throw new ObjectDisposedException(nameof(MuPdfDocument));

    private PdfDocument Pdf => _pdf ?? throw new NotSupportedException("This operation needs a PDF document (not an image or other format).");

    internal PdfDocument PdfForGraft => Pdf;

    private T Run<T>(Func<T> action)
    {
        lock (_gate)
        {
            try { return action(); }
            catch (Exception ex) when (ex is not (PdfEngineException or ArgumentException or NotSupportedException or ObjectDisposedException or OperationCanceledException))
            {
                throw new PdfEngineException($"MuPDF: {ex.Message}", ex);
            }
        }
    }

    private void Run(Action action) => Run(() => { action(); return 0; });

    private void CheckPage(int pageIndex)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(pageIndex);
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(pageIndex, Document.fz_count_pages());
    }

    private T WithPage<T>(int pageIndex, Func<FzPage, T> action) => Run(() =>
    {
        CheckPage(pageIndex);
        using var page = Document.fz_load_page(pageIndex);
        return action(page);
    });

    public int PageCount => Run(() => Document.fz_count_pages());

    public bool IsEncrypted => Run(() =>
    {
        var value = Document.fz_lookup_metadata2("encryption");
        return !string.IsNullOrEmpty(value) && !value.Equals("None", StringComparison.OrdinalIgnoreCase);
    });

    public PdfSize GetPageSize(int pageIndex) => WithPage(pageIndex, page =>
    {
        using var bounds = page.fz_bound_page();
        return new PdfSize(bounds.x1 - bounds.x0, bounds.y1 - bounds.y0);
    });

    public int GetPageRotation(int pageIndex) => Run(() =>
    {
        CheckPage(pageIndex);
        var value = Mu.pdf_dict_gets_inheritable(Pdf.pdf_lookup_page_obj(pageIndex), "Rotate").pdf_to_int();
        return ((value % 360) + 360) % 360;
    });

    public unsafe PdfBitmap Render(int pageIndex, double dpi, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return WithPage(pageIndex, page =>
        {
            var scale = (float)(dpi / 72.0);
            using var ctm = FzMatrix.fz_scale(scale, scale);
            using var colorspace = Mu.fz_device_bgr();
            using var pixmap = page.fz_new_pixmap_from_page(ctm, colorspace, 0);
            int width = pixmap.fz_pixmap_width(), height = pixmap.fz_pixmap_height();
            int n = pixmap.fz_pixmap_components(), stride = pixmap.fz_pixmap_stride();
            var source = (byte*)pixmap.fz_pixmap_samples_int();
            var pixels = GC.AllocateUninitializedArray<byte>(width * 4 * height);
            fixed (byte* target = pixels)
            {
                for (var y = 0; y < height; y++)
                {
                    var s = source + (long)y * stride;
                    var t = target + (long)y * width * 4;
                    for (var x = 0; x < width; x++, s += n, t += 4)
                    {
                        t[0] = s[0]; t[1] = s[1]; t[2] = s[2]; t[3] = 255;
                    }
                }
            }
            return new PdfBitmap(width, height, width * 4, pixels);
        });
    }

    public StructuredTextPage ExtractText(int pageIndex) => WithPage(pageIndex, page =>
    {
        using var bounds = page.fz_bound_page();
        using var options = new FzStextOptions(0);
        using var text = new FzStextPage(page, options);
        var blocks = new List<TextBlock>();
        var fontCache = new Dictionary<string, (string Name, TextStyle Style)>(StringComparer.Ordinal);
        var textType = Mu.FZ_STEXT_BLOCK_TEXT;
        var boldFlag = Mu.FZ_STEXT_BOLD;

        var blockEnd = text.end().m_internal_value();
        for (var block = text.begin(); block.m_internal_value() != blockEnd; block.__increment__())
        {
            using var rawBlock = block.m_internal;
            if (rawBlock.type != textType) continue;
            var lines = new List<TextLine>();
            var lineEnd = block.end().m_internal_value();
            for (var line = block.begin(); line.m_internal_value() != lineEnd; line.__increment__())
            {
                var chars = new List<TextChar>();
                var charEnd = line.end().m_internal_value();
                for (var ch = line.begin(); ch.m_internal_value() != charEnd; ch.__increment__())
                {
                    using var raw = ch.m_internal;
                    using var font = raw.font;
                    var fontKey = Mu.ll_fz_font_name(font) ?? "";
                    if (!fontCache.TryGetValue(fontKey, out var info))
                    {
                        var style = TextStyle.None;
                        if (Mu.ll_fz_font_is_bold(font) != 0) style |= TextStyle.Bold;
                        if (Mu.ll_fz_font_is_italic(font) != 0) style |= TextStyle.Italic;
                        if (Mu.ll_fz_font_is_monospaced(font) != 0) style |= TextStyle.Monospace;
                        if (Mu.ll_fz_font_is_serif(font) != 0) style |= TextStyle.Serif;
                        info = (StripSubsetPrefix(fontKey), style);
                        fontCache[fontKey] = info;
                    }
                    var charStyle = info.Style | ((raw.flags & boldFlag) != 0 ? TextStyle.Bold : TextStyle.None);
                    var argb = raw.argb;
                    chars.Add(new TextChar(char.ConvertFromUtf32(raw.c), QuadBounds(raw.quad), info.Name, raw.size, charStyle,
                        new PdfColor((byte)(argb >> 16), (byte)(argb >> 8), (byte)argb)));
                }
                using var lineRaw = line.m_internal;
                lines.Add(new TextLine(ToRect(lineRaw.bbox), chars));
            }
            blocks.Add(new TextBlock(ToRect(rawBlock.bbox), lines));
        }
        return new StructuredTextPage(new PdfSize(bounds.x1 - bounds.x0, bounds.y1 - bounds.y0), blocks);
    });

    private static string StripSubsetPrefix(string name) =>
        name.Length > 7 && name[6] == '+' && name.AsSpan(0, 6).ToString().All(char.IsAsciiLetterUpper) ? name[7..] : name;

    private static PdfRect ToRect(fz_rect r)
    {
        using (r) return new PdfRect(r.x0, r.y0, r.x1 - r.x0, r.y1 - r.y0);
    }

    private static PdfRect QuadBounds(fz_quad q)
    {
        using (q)
        using (var ul = q.ul)
        using (var ur = q.ur)
        using (var ll = q.ll)
        using (var lr = q.lr)
        {
            var x0 = Math.Min(Math.Min(ul.x, ll.x), Math.Min(ur.x, lr.x));
            var x1 = Math.Max(Math.Max(ul.x, ll.x), Math.Max(ur.x, lr.x));
            var y0 = Math.Min(Math.Min(ul.y, ll.y), Math.Min(ur.y, lr.y));
            var y1 = Math.Max(Math.Max(ul.y, ll.y), Math.Max(ur.y, lr.y));
            return new PdfRect(x0, y0, x1 - x0, y1 - y0);
        }
    }

    public IReadOnlyList<PdfImageInfo> ExtractImages(int pageIndex) => WithPage(pageIndex, page =>
    {
        using var options = new FzStextOptions(Mu.FZ_STEXT_PRESERVE_IMAGES);
        using var text = new FzStextPage(page, options);
        var result = new List<PdfImageInfo>();
        var imageType = Mu.FZ_STEXT_BLOCK_IMAGE;
        var end = text.end().m_internal_value();
        for (var block = text.begin(); block.m_internal_value() != end; block.__increment__())
        {
            using var raw = block.m_internal;
            if (raw.type != imageType) continue;
            using var image = block.i_image();
            result.Add(new PdfImageInfo(ToRect(raw.bbox), image.w(), image.h()));
        }
        return (IReadOnlyList<PdfImageInfo>)result;
    });

    /// <summary>
    /// Rule lines for table detection. The SWIG layer does not expose the vector-block union, so a vector block
    /// whose bounding box is thin (≤ 3 pt across, ≥ 3× longer) is reported as one segment along its centre line.
    /// This also catches thin filled rectangles, which many generators use for table rules.
    /// </summary>
    public IReadOnlyList<PdfPathSegment> ExtractLines(int pageIndex) => WithPage(pageIndex, page =>
    {
        using var options = new FzStextOptions(Mu.FZ_STEXT_COLLECT_VECTORS);
        using var text = new FzStextPage(page, options);
        var result = new List<PdfPathSegment>();
        var vectorType = Mu.FZ_STEXT_BLOCK_VECTOR;
        var end = text.end().m_internal_value();
        for (var block = text.begin(); block.m_internal_value() != end; block.__increment__())
        {
            using var raw = block.m_internal;
            if (raw.type != vectorType) continue;
            var r = ToRect(raw.bbox);
            const double thin = 3;
            if (r.Height <= thin && r.Width >= 3 * Math.Max(r.Height, 0.1))
                result.Add(new PdfPathSegment(r.X, r.Y + r.Height / 2, r.Right, r.Y + r.Height / 2));
            else if (r.Width <= thin && r.Height >= 3 * Math.Max(r.Width, 0.1))
                result.Add(new PdfPathSegment(r.X + r.Width / 2, r.Y, r.X + r.Width / 2, r.Bottom));
        }
        return (IReadOnlyList<PdfPathSegment>)result;
    });

    // --- page editing ------------------------------------------------------------------------

    public void SetPageRotation(int pageIndex, int degrees) => Run(() =>
    {
        CheckPage(pageIndex);
        var normalized = ((degrees / 90 % 4) + 4) % 4 * 90;
        Pdf.pdf_lookup_page_obj(pageIndex).pdf_dict_puts("Rotate", Mu.pdf_new_int(normalized));
    });

    public void DeletePage(int pageIndex) => Run(() =>
    {
        CheckPage(pageIndex);
        Pdf.pdf_delete_page(pageIndex);
    });

    public void MovePage(int fromIndex, int toIndex) => Run(() =>
    {
        CheckPage(fromIndex);
        CheckPage(toIndex);
        if (fromIndex == toIndex) return;
        var page = Pdf.pdf_lookup_page_obj(fromIndex);
        Pdf.pdf_delete_page(fromIndex);
        Pdf.pdf_insert_page(toIndex, page);
    });

    public void InsertPageFrom(IPdfDocument source, int sourcePageIndex, int destinationIndex)
    {
        var src = source as MuPdfDocument ?? throw new ArgumentException("Source must be a MuPDF document.", nameof(source));
        var sourcePdf = src.PdfForGraft;
        Run(() =>
        {
            var count = Document.fz_count_pages();
            ArgumentOutOfRangeException.ThrowIfNegative(destinationIndex);
            ArgumentOutOfRangeException.ThrowIfGreaterThan(destinationIndex, count);
            lock (src._gate) Pdf.pdf_graft_page(destinationIndex == count ? -1 : destinationIndex, sourcePdf, sourcePageIndex);
        });
    }

    // --- content -----------------------------------------------------------------------------

    public void AddText(int pageIndex, string text, double x, double y, double fontSize, PdfColor color, double opacity = 1) => Run(() =>
    {
        CheckPage(pageIndex);
        var pdf = Pdf;
        var pageObj = pdf.pdf_lookup_page_obj(pageIndex);

        // Map the top-left page-space point to PDF user space (handles MediaBox origin and /Rotate).
        using var pdfPage = pdf.pdf_load_page(pageIndex);
        using var mediabox = new FzRect();
        using var ctm = new FzMatrix();
        Mu.pdf_page_transform(pdfPage, mediabox, ctm);
        using var inverse = ctm.fz_invert_matrix();
        using var origin = new FzPoint((float)x, (float)y).transform(inverse);

        var resources = Mu.pdf_dict_gets_inheritable(pageObj, "Resources");
        if (resources.pdf_is_null() != 0) resources = pdf.pdf_new_dict(4);
        pageObj.pdf_dict_puts("Resources", resources);

        var id = Interlocked.Increment(ref _resourceCounter);
        var fontName = $"SalF{id}";
        var gsName = $"SalGS{id}";
        var font = pdf.pdf_add_new_dict(4);
        font.pdf_dict_puts("Type", Mu.pdf_new_name("Font"));
        font.pdf_dict_puts("Subtype", Mu.pdf_new_name("Type1"));
        font.pdf_dict_puts("BaseFont", Mu.pdf_new_name("Helvetica"));
        font.pdf_dict_puts("Encoding", Mu.pdf_new_name("WinAnsiEncoding"));
        SubDict(pdf, resources, "Font").pdf_dict_puts(fontName, font);

        var gs = pdf.pdf_new_dict(2);
        gs.pdf_dict_puts("ca", Mu.pdf_new_real((float)opacity));
        gs.pdf_dict_puts("CA", Mu.pdf_new_real((float)opacity));
        SubDict(pdf, resources, "ExtGState").pdf_dict_puts(gsName, gs);

        var ops = string.Create(CultureInfo.InvariantCulture,
            $"Q q /{gsName} gs {color.R / 255.0:0.###} {color.G / 255.0:0.###} {color.B / 255.0:0.###} rg BT /{fontName} {fontSize:0.###} Tf {origin.x:0.###} {origin.y:0.###} Td ({EscapeWinAnsi(text)}) Tj ET Q\n");
        var contents = pageObj.pdf_dict_gets("Contents");
        var array = pdf.pdf_new_array(4);
        array.pdf_array_push(AddStream(pdf, "q\n"));
        if (contents.pdf_is_array() != 0)
            for (var i = 0; i < contents.pdf_array_len(); i++) array.pdf_array_push(contents.pdf_array_get(i));
        else if (contents.pdf_is_null() == 0)
            array.pdf_array_push(contents);
        array.pdf_array_push(AddStream(pdf, ops));
        pageObj.pdf_dict_puts("Contents", array);
    });

    private static PdfObj SubDict(PdfDocument pdf, PdfObj parent, string key)
    {
        var dict = parent.pdf_dict_gets(key);
        if (dict.pdf_is_null() == 0) return dict;
        dict = pdf.pdf_new_dict(2);
        parent.pdf_dict_puts(key, dict);
        return dict;
    }

    private static PdfObj AddStream(PdfDocument pdf, string asciiContent)
    {
        // Note: the FzBuffer(string, size) constructor maps to fz_new_buffer_from_base64, so append instead.
        using var buffer = new FzBuffer((uint)asciiContent.Length);
        buffer.fz_append_string(asciiContent);
        using var none = new PdfObj();
        return pdf.pdf_add_stream(buffer, none, 0);
    }

    /// <summary>PDF literal string in WinAnsi (Latin-1 subset) with octal escapes, so the content stream stays ASCII.</summary>
    private static string EscapeWinAnsi(string text)
    {
        var sb = new StringBuilder(text.Length + 8);
        foreach (var c in text)
        {
            if (c is '(' or ')' or '\\') sb.Append('\\').Append(c);
            else if (c is >= ' ' and <= '~') sb.Append(c);
            else if (c <= 'ÿ') sb.Append('\\').Append(Convert.ToString(c, 8).PadLeft(3, '0'));
            else sb.Append('?');
        }
        return sb.ToString();
    }

    public void Redact(int pageIndex, PdfRect area) => Run(() =>
    {
        CheckPage(pageIndex);
        using var page = Pdf.pdf_load_page(pageIndex);
        using var annot = page.pdf_create_annot(pdf_annot_type.PDF_ANNOT_REDACT);
        using var rect = new FzRect(area.X, area.Y, area.Right, area.Bottom);
        annot.pdf_set_annot_rect(rect);
        using var options = new PdfRedactOptions
        {
            black_boxes = 1,
            image_method = Mu.PDF_REDACT_IMAGE_PIXELS,
            line_art = Mu.PDF_REDACT_LINE_ART_NONE,
            text = Mu.PDF_REDACT_TEXT_REMOVE,
        };
        _ = Pdf.pdf_redact_page(page, options);
    });

    // --- metadata & save ---------------------------------------------------------------------

    public string? GetMetadata(string key) => Run(() =>
    {
        var value = Document.fz_lookup_metadata2("info:" + key);
        return string.IsNullOrEmpty(value) ? null : value;
    });

    public void SetMetadata(string key, string value) => Run(() => Document.fz_set_metadata("info:" + key, value));

    public string? GetPageDictionaryString(int pageIndex, string key) => Run(() =>
    {
        CheckPage(pageIndex);
        var value = Pdf.pdf_lookup_page_obj(pageIndex).pdf_dict_gets(key);
        return value.pdf_is_null() != 0 ? null : value.pdf_to_text_string();
    });

    public void Save(string path, PdfSaveOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        var full = Path.GetFullPath(path);
        var temporary = full + ".tmp";
        Run(() =>
        {
            using var write = new PdfWriteOptions
            {
                do_compress = options.Compress ? 1 : 0,
                do_compress_images = options.Compress ? 1 : 0,
                do_compress_fonts = options.Compress ? 1 : 0,
                do_use_objstms = options.Compress ? 1 : 0,
                do_garbage = options.GarbageCollect ? 3 : 0,
            };
            if (options.Encryption is { } encryption)
            {
                write.do_encrypt = Mu.PDF_ENCRYPT_AES_256;
                write.permissions = ToPdfPermissions(encryption.Permissions);
                write.upwd_utf8_set_value(encryption.UserPassword);
                write.opwd_utf8_set_value(encryption.OwnerPassword);
            }
            Pdf.pdf_save_document(temporary, write);
        });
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
            _pdf?.Dispose();
            _document?.Dispose();
            _document = null;
        }
    }
}
#else
namespace SalPDF.Engine.MuPdf;

/// <summary>Stub used when the MuPDF build is not present; see <see cref="MuPdfNative.UnavailableReason"/>.</summary>
public sealed class MuPdfEngine : IPdfEngine
{
    public MuPdfEngine() => throw new PlatformNotSupportedException(MuPdfNative.UnavailableReason);
    public string Name => "mupdf";
    public string Version => "";
    public PdfEngineCapabilities Capabilities => PdfEngineCapabilities.None;
    public IPdfDocument Open(string path, string? password = null) => throw new PlatformNotSupportedException();
    public IPdfDocument CreateEmpty() => throw new PlatformNotSupportedException();
    public void Dispose() { }
}
#endif
