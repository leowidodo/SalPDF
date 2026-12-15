// Copyright (C) 2026 Leo R Widodo
// SPDX-License-Identifier: AGPL-3.0-or-later

using SalPDF.Core.Imaging;
using SalPDF.Engine;

namespace SalPDF.Core.Restructuring;

/// <summary>A rectangle of pixels; <see cref="Right"/> and <see cref="Bottom"/> are exclusive.</summary>
internal readonly record struct Box(int Left, int Top, int Right, int Bottom)
{
    public int Width => Right - Left;
    public int Height => Bottom - Top;
    public long Area => (long)Math.Max(0, Width) * Math.Max(0, Height);

    public Box Union(Box o) => new(Math.Min(Left, o.Left), Math.Min(Top, o.Top), Math.Max(Right, o.Right), Math.Max(Bottom, o.Bottom));

    public Box Grow(int by) => new(Left - by, Top - by, Right + by, Bottom + by);

    public long Overlap(Box o)
    {
        var common = new Box(Math.Max(Left, o.Left), Math.Max(Top, o.Top), Math.Min(Right, o.Right), Math.Min(Bottom, o.Bottom));
        return common is { Width: > 0, Height: > 0 } ? common.Area : 0;
    }

    public Box Clip(int width, int height) =>
        new(Math.Clamp(Left, 0, width), Math.Clamp(Top, 0, height), Math.Clamp(Right, 0, width), Math.Clamp(Bottom, 0, height));
}

/// <summary>Connected ink: its box and number of pixels.</summary>
internal sealed record Blob(Box Box, int Pixels);

/// <summary>A straightened page: colours with the paper made white, and a black-and-white mask of the ink.</summary>
internal sealed class PageRaster
{
    private PageRaster(int width, int height, double scale, byte[] rgb, bool[] ink, bool[] faint)
    {
        Width = width;
        Height = height;
        Scale = scale;
        Rgb = rgb;
        Ink = ink;
        Faint = faint;
    }

    public int Width { get; }

    public int Height { get; }

    /// <summary>Pixels per point.</summary>
    public double Scale { get; }

    /// <summary>Three bytes per pixel.</summary>
    public byte[] Rgb { get; }

    public bool[] Ink { get; }

    /// <summary>The ink and everything else that is not quite white: pale lines show only here.</summary>
    public bool[] Faint { get; }

    /// <param name="straight">The page in colour (<see cref="ScanImage.Channels"/> 3), already straightened.</param>
    public static PageRaster From(ScanImage straight, double dpi)
    {
        int width = straight.Width, height = straight.Height;
        var rgb = (byte[])straight.Pixels.Clone();
        var paperColor = Paper(rgb);
        for (var c = 0; c < 3; c++)
        {
            var paper = c == 0 ? paperColor.R : c == 1 ? paperColor.G : paperColor.B;
            for (var i = c; i < rgb.Length; i += 3) rgb[i] = (byte)Math.Min(255, (rgb[i] * 255 + paper / 2) / paper);
        }
        // What is nearly white in every channel is paper; in one channel only it is a light colour.
        for (var i = 0; i < rgb.Length; i += 3)
            if (rgb[i] >= 246 && rgb[i + 1] >= 246 && rgb[i + 2] >= 246) (rgb[i], rgb[i + 1], rgb[i + 2]) = (255, 255, 255);
        var gray = new byte[width * height];
        for (int i = 0, p = 0; i < gray.Length; i++, p += 3) gray[i] = (byte)((rgb[p] * 77 + rgb[p + 1] * 150 + rgb[p + 2] * 29) >> 8);
        var bw = ScanFilter.Sauvola(gray, width, height, Math.Max(7, (int)Math.Round(dpi / 300 * 41)) | 1, 0.25);
        var ink = new bool[gray.Length];
        var faint = new bool[gray.Length];
        for (var i = 0; i < ink.Length; i++)
        {
            ink[i] = bw[i] == 0 && gray[i] < 225;
            faint[i] = ink[i] || gray[i] < 238;
        }
        return new PageRaster(width, height, dpi / 72, rgb, ink, faint);
    }

    /// <summary>The colour of the paper: the brightest shade that covers a good part of the page. Not simply the most common
    /// one, which on a page with a large coloured area is the colour of that area.</summary>
    private static PdfColor Paper(byte[] rgb)
    {
        const int Window = 6;
        static int Luma(byte[] pixels, int i) => (pixels[i] * 77 + pixels[i + 1] * 150 + pixels[i + 2] * 29) >> 8;
        var histogram = new int[256];
        for (var i = 0; i < rgb.Length; i += 3) histogram[Luma(rgb, i)]++;
        var needed = rgb.Length / 3 * 0.12;
        for (var top = 255; top >= 160; top--)
        {
            var near = 0;
            for (var v = Math.Max(0, top - 2 * Window); v <= top; v++) near += histogram[v];
            if (near < needed) continue;
            var channels = new int[3, 256];
            for (var i = 0; i < rgb.Length; i += 3)
                if (Luma(rgb, i) is var luma && luma <= top && luma >= top - 2 * Window)
                    for (var c = 0; c < 3; c++) channels[c, rgb[i + c]]++;
            byte Middle(int c)
            {
                var half = near / 2;
                for (var v = 0; v < 256; v++)
                    if ((half -= channels[c, v]) < 0) return (byte)v;
                return 255;
            }
            return new PdfColor(Middle(0), Middle(1), Middle(2));
        }
        return Inks.White;
    }

    public PdfColor Color(int x, int y)
    {
        var i = (y * Width + x) * 3;
        return new PdfColor(Rgb[i], Rgb[i + 1], Rgb[i + 2]);
    }

    public PdfRect ToPoints(Box box) => new(box.Left / Scale, box.Top / Scale, box.Width / Scale, box.Height / Scale);

    public Box ToPixels(PdfRect rect) => new Box((int)Math.Floor(rect.X * Scale), (int)Math.Floor(rect.Y * Scale),
        (int)Math.Ceiling(rect.Right * Scale), (int)Math.Ceiling(rect.Bottom * Scale)).Clip(Width, Height);

    public PdfBitmap Crop(Box box)
    {
        var bgra = new byte[box.Width * box.Height * 4];
        for (int y = box.Top, o = 0; y < box.Bottom; y++)
            for (int x = box.Left, i = (y * Width + box.Left) * 3; x < box.Right; x++, i += 3, o += 4)
                (bgra[o], bgra[o + 1], bgra[o + 2], bgra[o + 3]) = (Rgb[i + 2], Rgb[i + 1], Rgb[i], 255);
        return new PdfBitmap(box.Width, box.Height, box.Width * 4, bgra);
    }

    /// <summary>The connected parts (8 neighbours) of a mask, by runs along the rows.</summary>
    public static List<Blob> Blobs(bool[] mask, int width, int height) => Blobs(mask, width, height, null);

    /// <param name="labels">When given, receives for each pixel of the mask the number of its part in the list plus one.</param>
    public static List<Blob> Blobs(bool[] mask, int width, int height, int[]? labels)
    {
        var runs = labels is null ? null : new List<(int Row, int Start, int End, int Label)>();
        var parent = new List<int>();
        var boxes = new List<(Box Box, int Pixels)>();
        int Find(int i)
        {
            while (parent[i] != i) i = parent[i] = parent[parent[i]];
            return i;
        }
        var above = new List<(int Start, int End, int Label)>();
        for (var y = 0; y < height; y++)
        {
            var current = new List<(int Start, int End, int Label)>();
            var first = 0;
            var row = y * width;
            for (var x = 0; x < width; x++)
            {
                if (!mask[row + x]) continue;
                var start = x;
                while (x < width && mask[row + x]) x++;
                var label = parent.Count;
                parent.Add(label);
                boxes.Add((new Box(start, y, x, y + 1), x - start));
                while (first < above.Count && above[first].End < start) first++;
                for (var a = first; a < above.Count && above[a].Start <= x; a++)
                {
                    int from = Find(above[a].Label), to = Find(label);
                    if (from == to) continue;
                    parent[to] = from;
                    boxes[from] = (boxes[from].Box.Union(boxes[to].Box), boxes[from].Pixels + boxes[to].Pixels);
                }
                current.Add((start, x, label));
                runs?.Add((y, start, x, label));
            }
            above = current;
        }
        var blobs = new List<Blob>();
        var numbers = new int[parent.Count];
        for (var i = 0; i < parent.Count; i++)
        {
            if (parent[i] != i) continue;
            blobs.Add(new Blob(boxes[i].Box, boxes[i].Pixels));
            numbers[i] = blobs.Count;
        }
        if (runs is not null)
            foreach (var (row, start, end, label) in runs) Array.Fill(labels!, numbers[Find(label)], row * width + start, end - start);
        return blobs;
    }
}

/// <summary>Colours read from a scan.</summary>
internal static class Inks
{
    public static PdfColor White => new(255, 255, 255);

    public static int Distance(PdfColor a, PdfColor b) => Math.Max(Math.Abs(a.R - b.R), Math.Max(Math.Abs(a.G - b.G), Math.Abs(a.B - b.B)));

    public static int Luma(PdfColor c) => (c.R * 77 + c.G * 150 + c.B * 29) >> 8;

    /// <summary>Printed black is dark grey on a scan and printed grey has a tint: both become neutral again.</summary>
    public static PdfColor Snap(PdfColor c)
    {
        if (Math.Max(c.R, Math.Max(c.G, c.B)) - Math.Min(c.R, Math.Min(c.G, c.B)) >= 34) return c;
        var luma = (byte)Luma(c);
        return luma < 88 ? PdfColor.Black : luma > 244 ? White : new PdfColor(luma, luma, luma);
    }

    public static PdfColor Middle(IReadOnlyList<PdfColor> colors)
    {
        if (colors.Count == 0) return White;
        byte Of(Func<PdfColor, byte> channel)
        {
            var values = colors.Select(channel).ToArray();
            Array.Sort(values);
            return values[values.Length / 2];
        }
        return new PdfColor(Of(c => c.R), Of(c => c.G), Of(c => c.B));
    }
}
