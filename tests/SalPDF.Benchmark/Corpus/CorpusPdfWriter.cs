// Copyright (C) 2026 Leo R Widodo
// SPDX-License-Identifier: AGPL-3.0-or-later

using System.Globalization;
using System.IO.Compression;
using System.Text;
using SalPDF.Engine;

namespace SalPDF.Benchmark.Corpus;

/// <summary>The standard-14 faces the corpus writer uses (WinAnsi encoded, not embedded).</summary>
public enum CorpusFont
{
    Helvetica,
    HelveticaBold,
    HelveticaOblique,
    HelveticaBoldOblique,
    Courier,
    TimesRoman,
    TimesBold,
    TimesItalic,
    TimesBoldItalic,
}

/// <summary>
/// Writes the synthetic corpus PDFs by hand, independent of any PDF engine, so the bytes are fully deterministic (no
/// dates, no IDs). Coordinates are points from the top-left corner. Text must be WinAnsi without the 0x80–0x9F range,
/// which is checked.
/// </summary>
public sealed class CorpusPdfWriter
{
    private static readonly string[] BaseFonts = ["Helvetica", "Helvetica-Bold", "Helvetica-Oblique", "Helvetica-BoldOblique", "Courier",
        "Times-Roman", "Times-Bold", "Times-Italic", "Times-BoldItalic"];

    /// <summary>Faces every document declares; the later ones only when its text uses them, so older documents keep their bytes.</summary>
    private const int AlwaysDeclared = 5;

    private readonly List<Page> _pages = [];

    private readonly List<OutlineItem> _outline = [];

    /// <summary>Title and author for the document information; nothing is written without them.</summary>
    public string? Title { get; set; }

    public string? Author { get; set; }

    /// <summary>A bookmark to a place on a page (level 0 is the top). Only documents that have one declare an outline.</summary>
    public void Bookmark(string title, int level, int page, double y) => _outline.Add(new(title, level, page, y));

    public Page AddPage(double width, double height)
    {
        var page = new Page(width, height);
        _pages.Add(page);
        return page;
    }

    public static bool CanEncode(string text) =>
        text.All(c => c is >= ' ' and <= '~' || c is >= ' ' and <= 'ÿ');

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
        var lastFont = _pages.SelectMany(p => p.Texts).Select(t => (int)t.Font + 1).Append(AlwaysDeclared).Max();
        var fonts = BaseFonts.Take(lastFont).Select(_ => Reserve()).ToArray();
        for (var f = 0; f < fonts.Length; f++)
            Set(fonts[f], $"<< /Type /Font /Subtype /Type1 /BaseFont /{BaseFonts[f]} /Encoding /WinAnsiEncoding >>");
        var fontResources = string.Join(" ", fonts.Select((id, f) => $"/F{f + 1} {id} 0 R"));

        var pageIds = new List<int>();
        var linkIds = new List<int[]>();
        foreach (var page in _pages)
        {
            var pageId = Reserve();
            var contentId = Reserve();
            pageIds.Add(pageId);
            var content = new StringBuilder();
            var xobjects = new StringBuilder();

            foreach (var r in page.Rects)
                content.Append(Inv($"{C(r.Color.R)} {C(r.Color.G)} {C(r.Color.B)} rg {r.X:0.###} {page.Height - r.Y - r.H:0.###} {r.W:0.###} {r.H:0.###} re f\n"));
            foreach (var l in page.Lines)
                content.Append(Inv($"0 0 0 RG {l.Width:0.###} w {l.X1:0.###} {page.Height - l.Y1:0.###} m {l.X2:0.###} {page.Height - l.Y2:0.###} l S\n"));
            for (var i = 0; i < page.Images.Count; i++)
            {
                var image = page.Images[i];
                var imageId = Reserve();
                SetStream(imageId, Inv($"/Type /XObject /Subtype /Image /Width {image.PixelWidth} /Height {image.PixelHeight} /ColorSpace /DeviceGray /BitsPerComponent 8 /Filter /FlateDecode"),
                    Deflate(image.Pixels));
                xobjects.Append(Inv($"/Im{i} {imageId} 0 R "));
                content.Append(Inv($"q {image.W:0.###} 0 0 {image.H:0.###} {image.X:0.###} {page.Height - image.Y - image.H:0.###} cm /Im{i} Do Q\n"));
            }
            foreach (var t in page.Texts)
                content.Append(Inv($"BT {C(t.Color.R)} {C(t.Color.G)} {C(t.Color.B)} rg /F{(int)t.Font + 1} {t.Size:0.###} Tf {t.X:0.###} {page.Height - t.BaselineY:0.###} Td ({Escape(t.Text)}) Tj ET\n"));

            SetStream(contentId, "", Latin1(content.ToString()));
            var links = page.Links.Select(_ => Reserve()).ToArray();
            var annotations = links.Length == 0 ? "" : $" /Annots [{string.Join(" ", links.Select(id => $"{id} 0 R"))}]";
            Set(pageId, Inv($"<< /Type /Page /Parent {pages} 0 R /MediaBox [0 0 {page.Width:0.###} {page.Height:0.###}] /Resources << /Font << {fontResources} >> /XObject << {xobjects}>> >> /Contents {contentId} 0 R{annotations} >>"));
            linkIds.Add(links);
        }
        for (var p = 0; p < _pages.Count; p++)
            for (var i = 0; i < linkIds[p].Length; i++)
            {
                var link = _pages[p].Links[i];
                var action = link.Uri is not null ? $"/A << /S /URI /URI ({Escape(link.Uri)}) >>" : $"/Dest {Destination(link.Page, link.TargetY)}";
                Set(linkIds[p][i], Inv($"<< /Type /Annot /Subtype /Link /Border [0 0 0] /Rect [{link.X:0.###} {_pages[p].Height - link.Y - link.H:0.###} {link.X + link.W:0.###} {_pages[p].Height - link.Y:0.###}] {action} >>"));
            }
        var outline = WriteOutline();
        var information = 0;
        if (Title is not null || Author is not null)
        {
            information = Reserve();
            Set(information, $"<< /Title ({Escape(Title ?? "")}) /Author ({Escape(Author ?? "")}) >>");
        }

        Set(pages, $"<< /Type /Pages /Kids [{string.Join(" ", pageIds.Select(p => $"{p} 0 R"))}] /Count {pageIds.Count} >>");
        Set(catalog, $"<< /Type /Catalog /Pages {pages} 0 R{(outline > 0 ? $" /Outlines {outline} 0 R" : "")} >>");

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
        foreach (var offset in offsets) sb.Append(Inv($"{offset:0000000000} 00000 n \n"));
        sb.Append(Inv($"trailer\n<< /Size {objects.Count + 1} /Root {catalog} 0 R{(information > 0 ? $" /Info {information} 0 R" : "")} >>\nstartxref\n{xref}\n%%EOF\n"));
        output.Write(Latin1(sb.ToString()));
        return output.ToArray();

        string Destination(int page, double y) => Inv($"[{pageIds[page]} 0 R /XYZ 0 {_pages[page].Height - y:0.###} null]");

        int WriteOutline()
        {
            if (_outline.Count == 0) return 0;
            var root = Reserve();
            var ids = _outline.Select(_ => Reserve()).ToArray();
            for (var i = 0; i < ids.Length; i++)
            {
                var item = _outline[i];
                var parent = Enumerable.Range(0, i).Reverse().FirstOrDefault(j => _outline[j].Level < item.Level, -1);
                var siblings = Siblings(parent);
                var at = siblings.IndexOf(i);
                var body = new StringBuilder($"<< /Title ({Escape(item.Title)}) /Parent {(parent < 0 ? root : ids[parent])} 0 R /Dest {Destination(item.Page, item.Y)}");
                if (at > 0) body.Append(CultureInfo.InvariantCulture, $" /Prev {ids[siblings[at - 1]]} 0 R");
                if (at + 1 < siblings.Count) body.Append(CultureInfo.InvariantCulture, $" /Next {ids[siblings[at + 1]]} 0 R");
                if (Siblings(i) is { Count: > 0 } children) body.Append(CultureInfo.InvariantCulture, $" /First {ids[children[0]]} 0 R /Last {ids[children[^1]]} 0 R /Count {children.Count}");
                Set(ids[i], body.Append(" >>").ToString());
            }
            var top = Siblings(-1);
            Set(root, $"<< /Type /Outlines /First {ids[top[0]]} 0 R /Last {ids[top[^1]]} 0 R /Count {top.Count} >>");
            return root;
        }

        List<int> Siblings(int parent)
        {
            var level = parent < 0 ? _outline.Min(item => item.Level) : _outline[parent].Level + 1;
            return [.. Enumerable.Range(parent + 1, _outline.Count - parent - 1)
                .TakeWhile(i => parent < 0 || _outline[i].Level > _outline[parent].Level).Where(i => _outline[i].Level == level)];
        }
    }

    private static string C(byte value) => (value / 255.0).ToString("0.###", CultureInfo.InvariantCulture);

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

    public sealed class Page(double width, double height)
    {
        public double Width { get; } = width;
        public double Height { get; } = height;
        internal List<TextItem> Texts { get; } = [];
        internal List<LineItem> Lines { get; } = [];
        internal List<RectItem> Rects { get; } = [];
        internal List<ImageItem> Images { get; } = [];
        internal List<LinkItem> Links { get; } = [];

        /// <summary>A clickable area that opens a web address.</summary>
        public void Link(double x, double y, double w, double h, string uri) => Links.Add(new(x, y, w, h, uri, 0, 0));

        /// <summary>A clickable area that leads to a place in the document.</summary>
        public void Link(double x, double y, double w, double h, int page, double targetY) => Links.Add(new(x, y, w, h, null, page, targetY));

        public void Text(string text, double x, double baselineY, CorpusFont font, double size, PdfColor color)
        {
            if (!CanEncode(text)) throw new ArgumentException($"Text is not WinAnsi-encodable: '{text}'.", nameof(text));
            Texts.Add(new(text, x, baselineY, font, size, color));
        }

        public void Line(double x1, double y1, double x2, double y2, double width = 0.75) => Lines.Add(new(x1, y1, x2, y2, width));

        public void Rect(double x, double y, double w, double h, PdfColor color) => Rects.Add(new(x, y, w, h, color));

        /// <summary>A deterministic grey pattern image (the content does not matter, only its box).</summary>
        public void Image(double x, double y, double w, double h, int pixelWidth, int pixelHeight, int seed)
        {
            var pixels = new byte[pixelWidth * pixelHeight];
            for (var py = 0; py < pixelHeight; py++)
                for (var px = 0; px < pixelWidth; px++)
                    pixels[py * pixelWidth + px] = (byte)((px * (7 + seed % 5) + py * 13 + seed) % 256);
            Images.Add(new(x, y, w, h, pixelWidth, pixelHeight, pixels));
        }
    }

    internal sealed record OutlineItem(string Title, int Level, int Page, double Y);
    internal sealed record LinkItem(double X, double Y, double W, double H, string? Uri, int Page, double TargetY);
    internal sealed record TextItem(string Text, double X, double BaselineY, CorpusFont Font, double Size, PdfColor Color);
    internal sealed record LineItem(double X1, double Y1, double X2, double Y2, double Width);
    internal sealed record RectItem(double X, double Y, double W, double H, PdfColor Color);
    internal sealed record ImageItem(double X, double Y, double W, double H, int PixelWidth, int PixelHeight, byte[] Pixels);
}
