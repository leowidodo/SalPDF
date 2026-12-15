// Copyright (C) 2026 Leo R Widodo
// SPDX-License-Identifier: AGPL-3.0-or-later

using System.Globalization;
using System.IO.Compression;
using System.Text;
using SalPDF.Engine;

namespace SalPDF.Core.Restructuring;

/// <summary>A word of a text run: where the pen starts (points from the left) and its text.</summary>
internal sealed record NativeWord(double X, string Text);

/// <summary>Words on one baseline in one face, size and colour. <paramref name="Spacing"/> is added after every
/// character (points, negative = tighter) so the run is as wide as on the scan.</summary>
internal sealed record NativeText(IReadOnlyList<NativeWord> Words, double Baseline, double Size, StandardFont Font, TextStyle Style,
    PdfColor Color, double Spacing = 0);

internal sealed record NativeFill(PdfRect Area, PdfColor Color);

/// <summary>A straight horizontal or vertical line; <paramref name="Dash"/> and <paramref name="Gap"/> (points) when it is dashed.</summary>
internal sealed record NativeRule(double X1, double Y1, double X2, double Y2, double Width, PdfColor Color, double Dash = 0, double Gap = 0)
{
    public bool IsHorizontal => Math.Abs(Y2 - Y1) < Math.Abs(X2 - X1);
}

internal sealed record NativePicture(PdfRect Area, PdfBitmap Image);

/// <summary>A page rebuilt from a scan; points, top-left origin. Drawn in the order fills, pictures, rules, text.</summary>
internal sealed record NativePage(PdfSize Size, IReadOnlyList<NativeFill> Fills, IReadOnlyList<NativePicture> Pictures,
    IReadOnlyList<NativeRule> Rules, IReadOnlyList<NativeText> Texts);

/// <summary>
/// Writes <see cref="NativePage"/>s as a small PDF: real text in the standard fonts (nothing to embed), lines, filled
/// areas and pictures. The engine opens the file and copies its pages, so no native code is involved.
/// </summary>
internal static class NativePageWriter
{
    private static readonly string[] Faces =
    [
        "Helvetica", "Helvetica-Bold", "Helvetica-Oblique", "Helvetica-BoldOblique",
        "Times-Roman", "Times-Bold", "Times-Italic", "Times-BoldItalic",
        "Courier", "Courier-Bold", "Courier-Oblique", "Courier-BoldOblique",
    ];

    /// <summary>The characters of Windows-1252 at 0x80–0x9F ('\0' = unused).</summary>
    public const string High = "€\0‚ƒ„…†‡ˆ‰Š‹Œ\0Ž\0"
                               + "\0‘’“”•–—˜™š›œ\0žŸ";

    /// <summary>The Windows-1252 code of a character, or -1 when the standard fonts cannot set it.</summary>
    public static int Code(char c)
    {
        if (c is (>= ' ' and <= '~') or (>= ' ' and <= 'ÿ')) return c;
        var high = c == '\0' ? -1 : High.IndexOf(c, StringComparison.Ordinal);
        return high < 0 ? -1 : 0x80 + high;
    }

    public static int FaceIndex(StandardFont font, TextStyle style) =>
        (int)font * 4 + (style.HasFlag(TextStyle.Bold) ? 1 : 0) + (style.HasFlag(TextStyle.Italic) ? 2 : 0);

    /// <param name="metrics">Advance widths, to place each word of a run exactly; null when every run is one word.</param>
    public static void Write(IReadOnlyList<NativePage> pages, FontAtlas? metrics, Stream output)
    {
        var objects = new List<byte[]>();
        int Reserve() { objects.Add([]); return objects.Count; }
        void Set(int id, string body) => objects[id - 1] = Latin1($"{id} 0 obj\n{body}\nendobj\n");
        void SetStream(int id, string dictionary, byte[] data)
        {
            using var zipped = new MemoryStream();
            using (var z = new ZLibStream(zipped, CompressionLevel.Optimal, leaveOpen: true)) z.Write(data);
            objects[id - 1] = [.. Latin1($"{id} 0 obj\n<< {dictionary} /Filter /FlateDecode /Length {zipped.Length} >>\nstream\n"), .. zipped.ToArray(), .. Latin1("\nendstream\nendobj\n")];
        }

        int catalog = Reserve(), tree = Reserve();
        var faces = pages.SelectMany(p => p.Texts).Select(t => FaceIndex(t.Font, t.Style)).Distinct().Order().ToDictionary(f => f, _ => Reserve());
        foreach (var (face, id) in faces)
            Set(id, $"<< /Type /Font /Subtype /Type1 /BaseFont /{Faces[face]} /Encoding /WinAnsiEncoding >>");
        var fonts = string.Join(" ", faces.Select(f => $"/F{f.Key} {f.Value} 0 R"));
        var pageIds = new List<int>();
        foreach (var page in pages)
        {
            int pageId = Reserve(), contentId = Reserve();
            pageIds.Add(pageId);
            var images = new StringBuilder();
            var content = new StringBuilder();
            var height = page.Size.Height;
            foreach (var fill in page.Fills)
                content.Append(Inv($"{Rgb(fill.Color)} rg {fill.Area.X:0.##} {height - fill.Area.Bottom:0.##} {fill.Area.Width:0.##} {fill.Area.Height:0.##} re f\n"));
            for (var i = 0; i < page.Pictures.Count; i++)
            {
                var (area, image) = page.Pictures[i];
                var id = Reserve();
                SetStream(id, $"/Type /XObject /Subtype /Image /Width {image.Width} /Height {image.Height} /ColorSpace /DeviceRGB /BitsPerComponent 8", Pixels(image));
                images.Append(Inv($"/Im{i} {id} 0 R "));
                content.Append(Inv($"q {area.Width:0.##} 0 0 {area.Height:0.##} {area.X:0.##} {height - area.Bottom:0.##} cm /Im{i} Do Q\n"));
            }
            foreach (var rule in page.Rules)
                content.Append(rule.Dash > 0 ? Inv($"[{rule.Dash:0.##} {rule.Gap:0.##}] 0 d ") : "[] 0 d ").Append(Inv($"{Rgb(rule.Color)} RG {rule.Width:0.##} w {rule.X1:0.##} {height - rule.Y1:0.##} m {rule.X2:0.##} {height - rule.Y2:0.##} l S\n"));
            foreach (var text in page.Texts) AppendText(content, text, height, metrics);
            SetStream(contentId, "", Latin1(content.ToString()));
            Set(pageId, Inv($"<< /Type /Page /Parent {tree} 0 R /MediaBox [0 0 {page.Size.Width:0.##} {height:0.##}] /Resources << /Font << {fonts} >> /XObject << {images}>> >> /Contents {contentId} 0 R >>"));
        }
        Set(tree, $"<< /Type /Pages /Kids [{string.Join(" ", pageIds.Select(p => $"{p} 0 R"))}] /Count {pageIds.Count} >>");
        Set(catalog, $"<< /Type /Catalog /Pages {tree} 0 R >>");

        long position = 0;
        void Put(byte[] bytes)
        {
            output.Write(bytes);
            position += bytes.Length;
        }
        Put(Latin1("%PDF-1.7\n%âãÏÓ\n"));
        var xref = new StringBuilder(Inv($"xref\n0 {objects.Count + 1}\n0000000000 65535 f \n"));
        foreach (var item in objects)
        {
            xref.Append(Inv($"{position:0000000000} 00000 n \n"));
            Put(item);
        }
        Put(Latin1(Inv($"{xref}trailer\n<< /Size {objects.Count + 1} /Root {catalog} 0 R >>\nstartxref\n{position}\n%%EOF\n")));
    }

    /// <summary>One text object per run. The spaces between words are real characters, widened or narrowed (TJ) so every
    /// word starts where it does on the scan: the run selects, edits and converts as one line.</summary>
    private static void AppendText(StringBuilder content, NativeText text, double pageHeight, FontAtlas? metrics)
    {
        var face = FaceIndex(text.Font, text.Style);
        content.Append(Inv($"BT {Rgb(text.Color)} rg /F{face} {text.Size:0.##} Tf {text.Spacing:0.###} Tc 1 0 0 1 {text.Words[0].X:0.##} {pageHeight - text.Baseline:0.##} Tm ["));
        var pen = text.Words[0].X;
        for (var i = 0; i < text.Words.Count; i++)
        {
            var word = text.Words[i];
            if (i > 0 && metrics is not null)
            {
                content.Append(Inv($"( ) {-(word.X - pen - metrics.Advance(face, " ") * text.Size - text.Spacing) / text.Size * 1000:0} "));
                pen = word.X;
            }
            content.Append('(');
            foreach (var c in word.Text)
            {
                var code = Code(c);
                if (code < 0) code = '?';
                if (code is '(' or ')' or '\\') content.Append('\\');
                content.Append((char)code);
            }
            content.Append(')');
            if (metrics is not null) pen += metrics.Advance(face, word.Text) * text.Size + word.Text.Length * text.Spacing;
        }
        content.Append("] TJ ET\n");
    }

    private static byte[] Pixels(PdfBitmap image)
    {
        var rgb = new byte[image.Width * image.Height * 3];
        for (int y = 0, o = 0; y < image.Height; y++)
            for (int x = 0, i = y * image.Stride; x < image.Width; x++, i += 4, o += 3)
                (rgb[o], rgb[o + 1], rgb[o + 2]) = (image.Pixels[i + 2], image.Pixels[i + 1], image.Pixels[i]);
        return rgb;
    }

    private static string Rgb(PdfColor c) => Inv($"{c.R / 255.0:0.###} {c.G / 255.0:0.###} {c.B / 255.0:0.###}");

    private static string Inv(FormattableString value) => value.ToString(CultureInfo.InvariantCulture);

    private static byte[] Latin1(string value) => Encoding.Latin1.GetBytes(value);
}
