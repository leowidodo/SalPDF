// Copyright (C) 2026 Leo R Widodo
// SPDX-License-Identifier: AGPL-3.0-or-later

using SalPDF.Conversion.Exact.Support;

namespace SalPDF.Conversion.Exact.Excel;

/// <summary>
/// Finds the pictures of a page (logos, stamps, signatures, drawings) for <see cref="ExcelWorksheetMode.DataTables"/> by
/// what the page shows: the rendered page without its text and its ruled lines, cut into the blots of ink that are left.
/// It works the same for raster images, vector drawings and pictures whose placement the PDF parser misreads. A blot of
/// one even colour is a coloured area (a cell fill), not a picture.
/// </summary>
internal static class ExcelPictureFinder
{
    /// <summary>Side of the blocks the page is scanned in, in pixels.</summary>
    private const int Block = 4;

    /// <param name="textFree">The rendered page with its text erased.</param>
    /// <param name="rulings">The ruled lines of the page; they are borders, not pictures.</param>
    public static IReadOnlyList<ExcelImage> Find(RenderedPage textFree, IReadOnlyList<LineSegment> rulings)
    {
        int width = textFree.Width, height = textFree.Height;
        if (width < Block * 4 || height < Block * 4) return [];
        var ignored = new bool[width * height];
        var pad = Math.Max(3, width / 600);
        foreach (var line in rulings)
        {
            int Px(double value, int size) => Math.Clamp((int)Math.Round(value * size), 0, size - 1);
            if (line.Horizontal)
                Mark(Px(line.Start, width) - pad, Px(line.Coordinate, height) - pad, Px(line.End, width) + pad, Px(line.Coordinate, height) + pad);
            else
                Mark(Px(line.Coordinate, width) - pad, Px(line.Start, height) - pad, Px(line.Coordinate, width) + pad, Px(line.End, height) + pad);
        }

        int columns = (width + Block - 1) / Block, rows = (height + Block - 1) / Block;
        var ink = new bool[columns * rows];
        for (var row = 0; row < rows; row++)
        for (var column = 0; column < columns; column++)
        {
            var count = 0;
            for (var y = row * Block; y < Math.Min(height, (row + 1) * Block); y++)
            for (var x = column * Block; x < Math.Min(width, (column + 1) * Block); x++)
                if (!ignored[y * width + x] && IsInk(x, y)) count++;
            ink[row * columns + column] = count >= 3;
        }

        // Blots: blocks of ink joined across gaps of up to two blocks (the letters of a logo, the strokes of a signature).
        var label = new int[ink.Length];
        var blots = new List<(int Left, int Top, int Right, int Bottom, int Blocks)>();
        var queue = new Queue<int>();
        for (var start = 0; start < ink.Length; start++)
        {
            if (!ink[start] || label[start] != 0) continue;
            label[start] = blots.Count + 1;
            queue.Enqueue(start);
            int left = int.MaxValue, top = int.MaxValue, right = -1, bottom = -1, blocks = 0;
            while (queue.Count > 0)
            {
                var current = queue.Dequeue();
                int cx = current % columns, cy = current / columns;
                (left, top, right, bottom) = (Math.Min(left, cx), Math.Min(top, cy), Math.Max(right, cx), Math.Max(bottom, cy));
                blocks++;
                for (var dy = -3; dy <= 3; dy++)
                for (var dx = -3; dx <= 3; dx++)
                {
                    int nx = cx + dx, ny = cy + dy;
                    if (nx < 0 || ny < 0 || nx >= columns || ny >= rows) continue;
                    var next = ny * columns + nx;
                    if (!ink[next] || label[next] != 0) continue;
                    label[next] = blots.Count + 1;
                    queue.Enqueue(next);
                }
            }
            blots.Add((left, top, right, bottom, blocks));
        }

        var pictures = new List<ExcelImage>();
        foreach (var (left, top, right, bottom, blocks) in blots)
        {
            int x0 = left * Block, y0 = top * Block;
            int x1 = Math.Min(width, (right + 1) * Block), y1 = Math.Min(height, (bottom + 1) * Block);
            int w = x1 - x0, h = y1 - y0;
            // Too small (specks left of the text), or a line: not a picture.
            if (w < width * 0.012 || h < width * 0.012 || blocks < 12) continue;
            if (Math.Min(w, h) < width * 0.006) continue;
            if (IsEvenArea(x0, y0, x1, y1)) continue;
            int cropLeft = Math.Max(0, x0 - 2), cropTop = Math.Max(0, y0 - 2);
            int cropRight = Math.Min(width, x1 + 2), cropBottom = Math.Min(height, y1 + 2);
            int cropWidth = cropRight - cropLeft, cropHeight = cropBottom - cropTop;
            var pixels = new byte[cropWidth * cropHeight * 4];
            for (var row = 0; row < cropHeight; row++)
                Buffer.BlockCopy(textFree.Pixels, (cropTop + row) * textFree.Stride + cropLeft * 4, pixels, row * cropWidth * 4, cropWidth * 4);
            pictures.Add(new ExcelImage(PngEncoder.EncodeOpaque(new RenderedPage(pixels, cropWidth, cropHeight, cropWidth * 4), 0),
                cropLeft / (double)width, cropTop / (double)height, cropWidth / (double)width, cropHeight / (double)height));
        }
        return pictures;

        void Mark(int left, int top, int right, int bottom)
        {
            for (var y = Math.Max(0, top); y <= Math.Min(height - 1, bottom); y++)
            for (var x = Math.Max(0, left); x <= Math.Min(width - 1, right); x++)
                ignored[y * width + x] = true;
        }

        (byte R, byte G, byte B) Color(int x, int y)
        {
            var offset = y * textFree.Stride + x * 4;
            var alpha = textFree.Pixels[offset + 3];
            static byte Composite(byte channel, byte a) => (byte)((channel * a + 255 * (255 - a) + 127) / 255);
            return (Composite(textFree.Pixels[offset + 2], alpha), Composite(textFree.Pixels[offset + 1], alpha), Composite(textFree.Pixels[offset], alpha));
        }

        bool IsInk(int x, int y)
        {
            var (r, g, b) = Color(x, y);
            return Math.Min(r, Math.Min(g, b)) < 215;
        }

        // A blot covering its box in one colour is a filled area.
        bool IsEvenArea(int left, int top, int right, int bottom)
        {
            var colours = new Dictionary<(int, int, int), int>();
            var samples = 0;
            var step = Math.Max(1, Math.Min(right - left, bottom - top) / 24);
            for (var y = top; y < bottom; y += step)
            for (var x = left; x < right; x += step)
            {
                var (r, g, b) = Color(x, y);
                var key = (r / 32, g / 32, b / 32);
                colours[key] = colours.GetValueOrDefault(key) + 1;
                samples++;
            }
            return samples > 0 && colours.Values.Max() >= samples * 0.85 && colours.Keys.First(key => colours[key] == colours.Values.Max()) != (7, 7, 7);
        }
    }
}
