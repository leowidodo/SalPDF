// Copyright (C) 2026 Leo R Widodo
// SPDX-License-Identifier: AGPL-3.0-or-later

using System.Buffers.Binary;
using System.Globalization;
using System.IO.Compression;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml.Linq;

namespace SalPDF.Benchmark.Readers;

/// <summary>
/// The ink of each page of a Word document as Word draws a fixed-layout conversion: the page background picture, the
/// anchored pictures over it, white-filled text boxes over both, and the borders of tables placed in text boxes. Text
/// itself is not drawn: the metrics that use this look at lines and graphics, and editable text is scored elsewhere.
/// Flowing body content has no fixed position and is ignored.
/// </summary>
public static partial class DocxComposite
{
    private static readonly XNamespace W = "http://schemas.openxmlformats.org/wordprocessingml/2006/main";
    private static readonly XNamespace WP = "http://schemas.openxmlformats.org/drawingml/2006/wordprocessingDrawing";
    private static readonly XNamespace A = "http://schemas.openxmlformats.org/drawingml/2006/main";
    private static readonly XNamespace R = "http://schemas.openxmlformats.org/officeDocument/2006/relationships";
    private static readonly XNamespace V = "urn:schemas-microsoft-com:vml";
    private static readonly XNamespace MC = "http://schemas.openxmlformats.org/markup-compatibility/2006";
    private static readonly XNamespace Rel = "http://schemas.openxmlformats.org/package/2006/relationships";

    /// <summary>One page: <c>true</c> where something visibly darker than paper is drawn.</summary>
    public sealed record InkPage(int Width, int Height, bool[] Ink);

    private sealed record Picture(double X, double Y, double Width, double Height, string Target, bool Behind);

    private sealed record Box(double X, double Y, double Width, double Height);

    private sealed class Page
    {
        public List<Picture> Pictures { get; } = [];
        public List<Box> Covers { get; } = [];
        public List<(double X, double Y, double X2, double Y2)> Borders { get; } = [];
    }

    public static IReadOnlyList<InkPage> Read(string path, double pixelsPerPoint)
    {
        using var zip = ZipFile.OpenRead(path);
        var body = OfficeReader.Part(zip, "word/document.xml").Root?.Element(W + "body") ?? throw new FormatException("No w:body.");
        var relations = zip.GetEntry("word/_rels/document.xml.rels") is { } rels
            ? XDocument.Load(rels.Open()).Root!.Elements(Rel + "Relationship")
                .ToDictionary(r => (string)r.Attribute("Id")!, r => PartName((string)r.Attribute("Target")!))
            : [];
        var sizes = body.Descendants(W + "sectPr").Select(s => s.Element(W + "pgSz"))
            .Select(s => (Width: OfficeReader.Number((string?)s?.Attribute(W + "w")) / 20, Height: OfficeReader.Number((string?)s?.Attribute(W + "h")) / 20))
            .Select(s => s.Width > 0 && s.Height > 0 ? s : (595.3, 841.9)).ToList();
        if (sizes.Count == 0) sizes.Add((595.3, 841.9));

        var pages = new List<Page> { new() };
        foreach (var paragraph in body.Elements(W + "p"))
        {
            var page = pages[^1];
            foreach (var anchor in paragraph.Descendants(WP + "anchor").Where(Primary))
                if (AnchorPicture(anchor, relations) is { } picture) page.Pictures.Add(picture);
            foreach (var shape in paragraph.Descendants(V + "shape").Where(Primary))
            {
                if (ShapeBox((string?)shape.Attribute("style")) is not { } box) continue;
                if ((string?)shape.Attribute("filled") is not ("f" or "false")) page.Covers.Add(box);
                foreach (var table in shape.Descendants(W + "tbl")) TableBorders(table, box, page.Borders);
            }
            if (paragraph.Element(W + "pPr")?.Element(W + "sectPr") is not null ||
                paragraph.Descendants(W + "br").Any(b => (string?)b.Attribute(W + "type") == "page"))
                pages.Add(new Page());
        }
        if (pages.Count > 1 && pages[^1] is { Pictures.Count: 0, Covers.Count: 0, Borders.Count: 0 }) pages.RemoveAt(pages.Count - 1);

        var result = new List<InkPage>();
        for (var i = 0; i < pages.Count; i++)
        {
            var (widthPt, heightPt) = sizes[Math.Min(i, sizes.Count - 1)];
            int width = (int)Math.Round(widthPt * pixelsPerPoint), height = (int)Math.Round(heightPt * pixelsPerPoint);
            var rgb = new byte[width * height * 3];
            Array.Fill(rgb, (byte)255);
            foreach (var picture in pages[i].Pictures.OrderBy(p => p.Behind ? 0 : 1))
                if (zip.GetEntry(picture.Target) is { } entry && picture.Target.EndsWith(".png", StringComparison.OrdinalIgnoreCase))
                    Paste(rgb, width, height, Png.Decode(entry), picture, pixelsPerPoint);
            foreach (var cover in pages[i].Covers)
                Fill(rgb, width, height, cover.X * pixelsPerPoint, cover.Y * pixelsPerPoint,
                    (cover.X + cover.Width) * pixelsPerPoint, (cover.Y + cover.Height) * pixelsPerPoint, 255);
            foreach (var (x1, y1, x2, y2) in pages[i].Borders)
                Fill(rgb, width, height, x1 * pixelsPerPoint, y1 * pixelsPerPoint,
                    Math.Max(x2 * pixelsPerPoint, x1 * pixelsPerPoint + 1), Math.Max(y2 * pixelsPerPoint, y1 * pixelsPerPoint + 1), 0);
            var ink = new bool[width * height];
            for (var p = 0; p < ink.Length; p++) ink[p] = rgb[p * 3] + rgb[p * 3 + 1] + rgb[p * 3 + 2] < 660;
            result.Add(new InkPage(width, height, ink));
        }
        return result;
    }

    /// <summary>A relationship target of word/document.xml as a zip entry name: absolute from the package root, else
    /// relative to word/.</summary>
    internal static string PartName(string target)
    {
        if (target.StartsWith('/')) return target[1..];
        var parts = new List<string> { "word" };
        foreach (var part in target.Split('/'))
        {
            if (part == "..") { if (parts.Count > 0) parts.RemoveAt(parts.Count - 1); }
            else if (part is not ("." or "")) parts.Add(part);
        }
        return string.Join('/', parts);
    }

    /// <summary>mc:AlternateContent repeats a shape as a fallback: only the choice counts.</summary>
    private static bool Primary(XElement element) => !element.Ancestors(MC + "Fallback").Any();

    private static Picture? AnchorPicture(XElement anchor, Dictionary<string, string> relations)
    {
        var embed = (string?)anchor.Descendants(A + "blip").FirstOrDefault()?.Attribute(R + "embed");
        if (embed is null || !relations.TryGetValue(embed, out var target)) return null;
        double Emu(XName name) => OfficeReader.Number(anchor.Element(name)?.Element(WP + "posOffset")?.Value) / 12_700;
        var extent = anchor.Element(WP + "extent");
        return new Picture(Emu(WP + "positionH"), Emu(WP + "positionV"),
            OfficeReader.Number((string?)extent?.Attribute("cx")) / 12_700, OfficeReader.Number((string?)extent?.Attribute("cy")) / 12_700,
            target, (string?)anchor.Attribute("behindDoc") is "1" or "true");
    }

    private static Box? ShapeBox(string? style)
    {
        if (style is null) return null;
        var values = StyleValue().Matches(style).ToDictionary(m => m.Groups[1].Value, m => double.Parse(m.Groups[2].Value, CultureInfo.InvariantCulture));
        return values.TryGetValue("margin-left", out var x) && values.TryGetValue("margin-top", out var y) &&
               values.TryGetValue("width", out var w) && values.TryGetValue("height", out var h)
            ? new Box(x, y, w, h) : null;
    }

    [GeneratedRegex(@"(margin-left|margin-top|width|height):(-?[0-9.]+)pt")]
    private static partial Regex StyleValue();

    /// <summary>Cell outlines of a fixed-layout table at the top left of its text box (twips → points).</summary>
    private static void TableBorders(XElement table, Box box, List<(double, double, double, double)> borders)
    {
        static bool Drawn(XElement? element) =>
            element?.Elements().Any(b => (string?)b.Attribute(W + "val") is { } v && v is not ("nil" or "none")) == true;
        var tableBorders = Drawn(table.Element(W + "tblPr")?.Element(W + "tblBorders"));
        var columns = table.Element(W + "tblGrid")?.Elements(W + "gridCol").Select(c => OfficeReader.Number((string?)c.Attribute(W + "w")) / 20).ToArray() ?? [];
        var y = box.Y;
        foreach (var row in table.Elements(W + "tr"))
        {
            var rowHeight = OfficeReader.Number((string?)row.Element(W + "trPr")?.Element(W + "trHeight")?.Attribute(W + "val")) / 20;
            if (rowHeight <= 0) rowHeight = 14;
            var column = 0;
            foreach (var cell in row.Elements(W + "tc"))
            {
                var properties = cell.Element(W + "tcPr");
                var span = Math.Max(1, (int)OfficeReader.Number((string?)properties?.Element(W + "gridSpan")?.Attribute(W + "val")));
                var left = box.X + columns.Take(column).Sum();
                var right = left + columns.Skip(column).Take(span).Sum();
                if (tableBorders || Drawn(properties?.Element(W + "tcBorders")))
                {
                    var continued = (string?)properties?.Element(W + "vMerge")?.Attribute(W + "val") is null && properties?.Element(W + "vMerge") is not null
                        || (string?)properties?.Element(W + "vMerge")?.Attribute(W + "val") == "continue";
                    if (!continued) borders.Add((left, y, right, y));
                    borders.Add((left, y + rowHeight, right, y + rowHeight));
                    borders.Add((left, y, left, y + rowHeight));
                    borders.Add((right, y, right, y + rowHeight));
                }
                column += span;
            }
            y += rowHeight;
        }
    }

    private static void Paste(byte[] rgb, int width, int height, Png.Image image, Picture at, double scale)
    {
        int left = (int)Math.Round(at.X * scale), top = (int)Math.Round(at.Y * scale);
        int w = Math.Max(1, (int)Math.Round(at.Width * scale)), h = Math.Max(1, (int)Math.Round(at.Height * scale));
        for (var y = Math.Max(0, top); y < Math.Min(height, top + h); y++)
        {
            var sy = Math.Min(image.Height - 1, (y - top) * image.Height / h);
            for (var x = Math.Max(0, left); x < Math.Min(width, left + w); x++)
            {
                var sx = Math.Min(image.Width - 1, (x - left) * image.Width / w);
                var s = (sy * image.Width + sx) * 4;
                var alpha = image.Rgba[s + 3];
                var d = (y * width + x) * 3;
                for (var c = 0; c < 3; c++) rgb[d + c] = (byte)((image.Rgba[s + c] * alpha + rgb[d + c] * (255 - alpha)) / 255);
            }
        }
    }

    private static void Fill(byte[] rgb, int width, int height, double x1, double y1, double x2, double y2, byte value)
    {
        for (var y = Math.Max(0, (int)Math.Floor(y1)); y < Math.Min(height, (int)Math.Ceiling(y2)); y++)
            for (var x = Math.Max(0, (int)Math.Floor(x1)); x < Math.Min(width, (int)Math.Ceiling(x2)); x++)
                rgb.AsSpan((y * width + x) * 3, 3).Fill(value);
    }
}

/// <summary>A small PNG decoder (8-bit grey, RGB, palette-free RGBA, grey+alpha; all five row filters; no interlace).</summary>
public static class Png
{
    public sealed record Image(int Width, int Height, byte[] Rgba);

    public static Image Decode(ZipArchiveEntry entry)
    {
        ArgumentNullException.ThrowIfNull(entry);
        using var stream = entry.Open();
        using var bytes = new MemoryStream();
        stream.CopyTo(bytes);
        return Decode(bytes.ToArray());
    }

    public static Image Decode(byte[] png)
    {
        ArgumentNullException.ThrowIfNull(png);
        int width = 0, height = 0, channels = 0;
        using var idat = new MemoryStream();
        for (var at = 8; at + 8 <= png.Length;)
        {
            var length = BinaryPrimitives.ReadInt32BigEndian(png.AsSpan(at));
            var type = Encoding.ASCII.GetString(png, at + 4, 4);
            var data = png.AsSpan(at + 8, length);
            if (type == "IHDR")
            {
                width = BinaryPrimitives.ReadInt32BigEndian(data);
                height = BinaryPrimitives.ReadInt32BigEndian(data[4..]);
                if (data[8] != 8 || data[12] != 0) throw new NotSupportedException("Only 8-bit, non-interlaced PNG.");
                channels = data[9] switch { 0 => 1, 2 => 3, 4 => 2, 6 => 4, _ => throw new NotSupportedException($"PNG colour type {data[9]}.") };
            }
            else if (type == "IDAT") idat.Write(data);
            at += 12 + length;
        }
        idat.Position = 0;
        using var inflate = new ZLibStream(idat, CompressionMode.Decompress);
        using var raw = new MemoryStream();
        inflate.CopyTo(raw);
        var bytesIn = raw.ToArray();
        var stride = width * channels;
        var previous = new byte[stride];
        var current = new byte[stride];
        var rgba = new byte[width * height * 4];
        for (var y = 0; y < height; y++)
        {
            var row = y * (stride + 1);
            var filter = bytesIn[row];
            for (var i = 0; i < stride; i++)
            {
                int a = i >= channels ? current[i - channels] : 0, b = previous[i], c = i >= channels ? previous[i - channels] : 0;
                var value = bytesIn[row + 1 + i];
                current[i] = filter switch
                {
                    0 => value,
                    1 => (byte)(value + a),
                    2 => (byte)(value + b),
                    3 => (byte)(value + (a + b) / 2),
                    4 => (byte)(value + Paeth(a, b, c)),
                    _ => throw new FormatException($"PNG filter {filter}."),
                };
            }
            for (var x = 0; x < width; x++)
            {
                var s = x * channels;
                var d = (y * width + x) * 4;
                (byte r, byte g, byte bl, byte al) = channels switch
                {
                    1 => (current[s], current[s], current[s], (byte)255),
                    2 => (current[s], current[s], current[s], current[s + 1]),
                    3 => (current[s], current[s + 1], current[s + 2], (byte)255),
                    _ => (current[s], current[s + 1], current[s + 2], current[s + 3]),
                };
                rgba[d] = r;
                rgba[d + 1] = g;
                rgba[d + 2] = bl;
                rgba[d + 3] = al;
            }
            (previous, current) = (current, previous);
        }
        return new Image(width, height, rgba);

        static int Paeth(int a, int b, int c)
        {
            int p = a + b - c, pa = Math.Abs(p - a), pb = Math.Abs(p - b), pc = Math.Abs(p - c);
            return pa <= pb && pa <= pc ? a : pb <= pc ? b : c;
        }
    }
}
