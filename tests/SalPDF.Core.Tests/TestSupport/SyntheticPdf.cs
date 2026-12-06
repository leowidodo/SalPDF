// Copyright (C) 2026 Leo R Widodo
// SPDX-License-Identifier: AGPL-3.0-or-later

using System.Globalization;
using System.IO.Compression;
using System.Text;

using SalPDF.Engine;

namespace SalPDF.Core.Tests;

#pragma warning disable CA1812

/// <summary>
/// Writes small, fully deterministic PDF files by hand, independent of any PDF engine, so every engine
/// adapter is tested against the same bytes. Coordinates are points from the top-left corner.
/// </summary>
internal sealed class SyntheticPdf
{
    private readonly List<PageSpec> _pages = [];
    private readonly Dictionary<string, string> _info = [];

    public bool BreakXref { get; set; }

    public PageSpec AddPage(double width = 595, double height = 842)
    {
        var page = new PageSpec(width, height);
        _pages.Add(page);
        return page;
    }

    public SyntheticPdf WithInfo(string key, string value) { _info[key] = value; return this; }

    public byte[] Build()
    {
        var objects = new List<byte[]>();
        int Reserve() { objects.Add([]); return objects.Count; }
        void Set(int id, string body) => objects[id - 1] = Latin1($"{id} 0 obj\n{body}\nendobj\n");
        void SetStream(int id, string dict, byte[] data)
        {
            using var ms = new MemoryStream();
            ms.Write(Latin1($"{id} 0 obj\n<< {dict} /Length {data.Length} >>\nstream\n"));
            ms.Write(data);
            ms.Write(Latin1("\nendstream\nendobj\n"));
            objects[id - 1] = ms.ToArray();
        }

        var catalog = Reserve();
        var pages = Reserve();
        var font = Reserve();
        var fontBold = Reserve();
        Set(font, "<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica /Encoding /WinAnsiEncoding >>");
        Set(fontBold, "<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica-Bold /Encoding /WinAnsiEncoding >>");

        var pageIds = new List<int>();
        foreach (var page in _pages)
        {
            var pageId = Reserve();
            var contentId = Reserve();
            pageIds.Add(pageId);
            var content = new StringBuilder();
            var xobjects = new StringBuilder();
            var annots = new List<int>();

            foreach (var rect in page.FilledRects)
                content.Append(Inv($"{rect.Color.R / 255.0:0.###} {rect.Color.G / 255.0:0.###} {rect.Color.B / 255.0:0.###} rg {rect.X:0.###} {page.Height - rect.Y - rect.H:0.###} {rect.W:0.###} {rect.H:0.###} re f\n"));
            foreach (var line in page.Lines)
                content.Append(Inv($"0 0 0 RG 1 w {line.X1:0.###} {page.Height - line.Y1:0.###} m {line.X2:0.###} {page.Height - line.Y2:0.###} l S\n"));
            for (var i = 0; i < page.Images.Count; i++)
            {
                var image = page.Images[i];
                var imageId = Reserve();
                SetStream(imageId, Inv($"/Type /XObject /Subtype /Image /Width {image.PixelWidth} /Height {image.PixelHeight} /ColorSpace /DeviceGray /BitsPerComponent 8 /Filter /FlateDecode"),
                    Deflate(image.Pixels));
                xobjects.Append(Inv($"/Im{i} {imageId} 0 R "));
                content.Append(Inv($"q {image.W:0.###} 0 0 {image.H:0.###} {image.X:0.###} {page.Height - image.Y - image.H:0.###} cm /Im{i} Do Q\n"));
            }
            foreach (var text in page.Texts)
                content.Append(Inv($"BT {text.Color.R / 255.0:0.###} {text.Color.G / 255.0:0.###} {text.Color.B / 255.0:0.###} rg /{(text.Bold ? "F2" : "F1")} {text.Size:0.###} Tf {text.X:0.###} {page.Height - text.BaselineY:0.###} Td ({Escape(text.Text)}) Tj ET\n"));
            foreach (var annot in page.SquareAnnotations)
            {
                var apId = Reserve();
                var annotId = Reserve();
                SetStream(apId, Inv($"/Type /XObject /Subtype /Form /BBox [0 0 {annot.W:0.###} {annot.H:0.###}]"),
                    Latin1(Inv($"0 0 1 rg 0 0 {annot.W:0.###} {annot.H:0.###} re f")));
                Set(annotId, Inv($"<< /Type /Annot /Subtype /Square /F 4 /Rect [{annot.X:0.###} {page.Height - annot.Y - annot.H:0.###} {annot.X + annot.W:0.###} {page.Height - annot.Y:0.###}] /C [0 0 1] /AP << /N {apId} 0 R >> >>"));
                annots.Add(annotId);
            }

            SetStream(contentId, "", Latin1(content.ToString()));
            var extra = new StringBuilder();
            if (annots.Count > 0) extra.Append(" /Annots [").Append(string.Join(" ", annots.Select(a => $"{a} 0 R"))).Append(']');
            if (page.Rotation != 0) extra.Append(Inv($" /Rotate {page.Rotation}"));
            foreach (var (key, value) in page.ExtraStrings) extra.Append(Inv($" /{key} ({Escape(value)})"));
            Set(pageId, Inv($"<< /Type /Page /Parent {pages} 0 R /MediaBox [0 0 {page.Width:0.###} {page.Height:0.###}] /Resources << /Font << /F1 {font} 0 R /F2 {fontBold} 0 R >> /XObject << {xobjects}>> >> /Contents {contentId} 0 R{extra} >>"));
        }

        Set(pages, $"<< /Type /Pages /Kids [{string.Join(" ", pageIds.Select(p => $"{p} 0 R"))}] /Count {pageIds.Count} >>");
        Set(catalog, $"<< /Type /Catalog /Pages {pages} 0 R >>");
        int? infoId = null;
        if (_info.Count > 0)
        {
            infoId = Reserve();
            Set(infoId.Value, "<< " + string.Join(" ", _info.Select(kv => $"/{kv.Key} ({Escape(kv.Value)})")) + " >>");
        }

        using var output = new MemoryStream();
        output.Write(Latin1("%PDF-1.7\n%âãÏÓ\n"));
        var offsets = new long[objects.Count];
        for (var i = 0; i < objects.Count; i++)
        {
            offsets[i] = output.Position;
            output.Write(objects[i]);
        }
        var xref = output.Position;
        var sb = new StringBuilder();
        sb.Append(Inv($"xref\n0 {objects.Count + 1}\n0000000000 65535 f \n"));
        foreach (var offset in offsets)
            sb.Append(Inv($"{(BreakXref ? 0 : offset):0000000000} 00000 n \n"));
        sb.Append(Inv($"trailer\n<< /Size {objects.Count + 1} /Root {catalog} 0 R{(infoId is { } id ? $" /Info {id} 0 R" : "")} >>\nstartxref\n{(BreakXref ? 9999999 : xref)}\n%%EOF\n"));
        output.Write(Latin1(sb.ToString()));
        return output.ToArray();
    }

    public string Save(string path)
    {
        File.WriteAllBytes(path, Build());
        return path;
    }

    private static byte[] Deflate(byte[] data)
    {
        using var ms = new MemoryStream();
        using (var z = new ZLibStream(ms, CompressionLevel.Optimal, leaveOpen: true)) z.Write(data);
        return ms.ToArray();
    }

    private static string Escape(string text) =>
        text.Replace("\\", "\\\\", StringComparison.Ordinal).Replace("(", "\\(", StringComparison.Ordinal).Replace(")", "\\)", StringComparison.Ordinal);

    private static string Inv(FormattableString value) => value.ToString(CultureInfo.InvariantCulture);

    private static byte[] Latin1(string value) => Encoding.Latin1.GetBytes(value);

    internal sealed class PageSpec(double width, double height)
    {
        public double Width { get; } = width;
        public double Height { get; } = height;
        public int Rotation { get; set; }
        public List<TextSpec> Texts { get; } = [];
        public List<LineSpec> Lines { get; } = [];
        public List<RectSpec> FilledRects { get; } = [];
        public List<ImageSpec> Images { get; } = [];
        public List<RectSpec> SquareAnnotations { get; } = [];
        public Dictionary<string, string> ExtraStrings { get; } = [];

        public PageSpec Text(string text, double x, double baselineY, double size = 12, bool bold = false, PdfColor? color = null)
        { Texts.Add(new TextSpec(text, x, baselineY, size, bold, color ?? PdfColor.Black)); return this; }

        public PageSpec Line(double x1, double y1, double x2, double y2) { Lines.Add(new LineSpec(x1, y1, x2, y2)); return this; }

        public PageSpec Rect(double x, double y, double w, double h, PdfColor color) { FilledRects.Add(new RectSpec(x, y, w, h, color)); return this; }

        public PageSpec Annotation(double x, double y, double w, double h) { SquareAnnotations.Add(new RectSpec(x, y, w, h, new PdfColor(0, 0, 255))); return this; }

        public PageSpec Image(double x, double y, double w, double h, int pixelWidth, int pixelHeight) =>
            Image(x, y, w, h, pixelWidth, pixelHeight, (px, py) => (byte)((px * 7 + py * 13) % 256));

        /// <summary>A grey image whose pixel (<c>px</c>, <c>py</c>) is <paramref name="pixel"/>.</summary>
        public PageSpec Image(double x, double y, double w, double h, int pixelWidth, int pixelHeight, Func<int, int, byte> pixel)
        {
            var pixels = new byte[pixelWidth * pixelHeight];
            for (var py = 0; py < pixelHeight; py++)
            for (var px = 0; px < pixelWidth; px++)
                pixels[py * pixelWidth + px] = pixel(px, py);
            Images.Add(new ImageSpec(x, y, w, h, pixelWidth, pixelHeight, pixels));
            return this;
        }
    }

    internal sealed record TextSpec(string Text, double X, double BaselineY, double Size, bool Bold, PdfColor Color);
    internal sealed record LineSpec(double X1, double Y1, double X2, double Y2);
    internal sealed record RectSpec(double X, double Y, double W, double H, PdfColor Color);
    internal sealed record ImageSpec(double X, double Y, double W, double H, int PixelWidth, int PixelHeight, byte[] Pixels);
}
