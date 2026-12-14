// Copyright (C) 2026 Leo R Widodo
// SPDX-License-Identifier: AGPL-3.0-or-later

using SalPDF.Engine;

namespace SalPDF.Core.Editing;

/// <summary>
/// Paints a rectangle of a page anew, as a photo editor pastes a layer: with a plain colour (erasing what was there) or
/// with a picture (a piece of a page copied elsewhere, such as a signature). Positions are in points of the source page
/// as the engine shows it, like <see cref="TextEdit"/>.
/// <para>What lay under the area is removed from the content (text, image pixels, line art), not only covered, so it
/// can no longer be copied or found.</para>
/// </summary>
public sealed record AreaEdit
{
    /// <summary>The rectangle painted anew.</summary>
    public required PdfRect Area { get; init; }

    /// <summary>The colour the area is filled with when there is no <see cref="Image"/>.</summary>
    public PdfColor Fill { get; init; } = new(255, 255, 255);

    /// <summary>The picture stretched over the area (BGRA, as <see cref="IPdfDocument.Render"/> gives it), or null
    /// to fill it with <see cref="Fill"/>.</summary>
    public PdfBitmap? Image { get; init; }
}

/// <summary>Writes <see cref="AreaEdit"/>s into a page: the same code for saving and for the on-screen preview.</summary>
public static class AreaEditor
{
    /// <summary>Resolution of the preview copy: sharp at the usual zoom, quick enough to redo on every edit.</summary>
    public const double PreviewDpi = 200;

    /// <summary>Extra points kept around an area, so the picture drawn over it ends where nothing changed.</summary>
    private const double Margin = 2;

    /// <summary>The resolution an area edit is saved at: about 300 DPI (<see cref="TextEditor.ScanDpi"/>).</summary>
    public static double SaveDpi(PdfSize size) => TextEditor.ScanDpi(size);

    /// <summary>
    /// Applies <paramref name="edits"/> to page <paramref name="pageIndex"/>, in order.
    /// <para>The page is rendered once and each edit painted into that picture. Then, per edit, what lies under its area
    /// is removed and the picture is drawn back over a slightly larger rectangle: removal takes whole glyphs and whole
    /// image pixels that only touch the area, and the larger rectangle puts back how they looked outside it.</para>
    /// </summary>
    public static void Apply(IPdfDocument document, int pageIndex, IReadOnlyList<AreaEdit> edits, double dpi,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(document);
        ArgumentNullException.ThrowIfNull(edits);
        if (edits.Count == 0) return;
        var size = document.GetPageSize(pageIndex);
        // The page's own content: annotations (comments, objects) stay where they are, above it.
        var canvas = document.RenderContent(pageIndex, dpi, cancellationToken);
        var text = document.ExtractText(pageIndex);
        var images = document.ExtractImages(pageIndex);
        var scaleX = canvas.Width / size.Width;
        var scaleY = canvas.Height / size.Height;
        foreach (var edit in edits)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (Clip(edit.Area, size) is not { } area) continue;
            Paint(canvas, scaleX, scaleY, area, edit);
            var (x0, y0, x1, y1) = Pixels(Reach(area, text, images, size), scaleX, scaleY, canvas);
            var stamp = Crop(canvas, x0, y0, x1 - x0, y1 - y0);
            document.RemoveContent(pageIndex, area);
            document.AddImage(pageIndex, new PdfRect(x0 / scaleX, y0 / scaleY, (x1 - x0) / scaleX, (y1 - y0) / scaleY), stamp);
        }
    }

    /// <summary>The pixels of <paramref name="area"/> (points) in <paramref name="page"/>, a render of a page of
    /// <paramref name="size"/>: what copying an area takes.</summary>
    public static PdfBitmap Crop(PdfBitmap page, PdfSize size, PdfRect area)
    {
        ArgumentNullException.ThrowIfNull(page);
        var clipped = Clip(area, size) ?? throw new ArgumentException("The area is outside the page.", nameof(area));
        var (x0, y0, x1, y1) = Pixels(clipped, page.Width / size.Width, page.Height / size.Height, page);
        return Crop(page, x0, y0, x1 - x0, y1 - y0);
    }

    /// <summary>
    /// The colour around <paramref name="area"/> in <paramref name="page"/> (a render of a page of <paramref name="size"/>):
    /// the median of a thin ring just outside it, so a few dark marks do not change it. What erasing fills with.
    /// </summary>
    public static PdfColor Surrounding(PdfBitmap page, PdfSize size, PdfRect area)
    {
        ArgumentNullException.ThrowIfNull(page);
        var scaleX = page.Width / size.Width;
        var scaleY = page.Height / size.Height;
        var (x0, y0, x1, y1) = Pixels(Clip(area, size) ?? area, scaleX, scaleY, page);
        var ring = Math.Max(2, (int)Math.Round(scaleX * 1.5));
        var blue = new List<byte>();
        var green = new List<byte>();
        var red = new List<byte>();
        for (var y = Math.Max(0, y0 - ring); y < Math.Min(page.Height, y1 + ring); y++)
        for (var x = Math.Max(0, x0 - ring); x < Math.Min(page.Width, x1 + ring); x++)
        {
            if (x >= x0 && x < x1 && y >= y0 && y < y1) continue;
            var at = y * page.Stride + x * 4;
            blue.Add(page.Pixels[at]);
            green.Add(page.Pixels[at + 1]);
            red.Add(page.Pixels[at + 2]);
        }
        if (blue.Count == 0) return new PdfColor(255, 255, 255);
        static byte Median(List<byte> values)
        {
            values.Sort();
            return values[values.Count / 2];
        }
        return new PdfColor(Median(red), Median(green), Median(blue));
    }

    /// <summary>The part of <paramref name="area"/> on the page, or null when nothing of it is.</summary>
    public static PdfRect? Clip(PdfRect area, PdfSize size)
    {
        var x0 = Math.Max(0, Math.Min(area.X, area.Right));
        var y0 = Math.Max(0, Math.Min(area.Y, area.Bottom));
        var x1 = Math.Min(size.Width, Math.Max(area.X, area.Right));
        var y1 = Math.Min(size.Height, Math.Max(area.Y, area.Bottom));
        return x1 - x0 < 0.5 || y1 - y0 < 0.5 ? null : new PdfRect(x0, y0, x1 - x0, y1 - y0);
    }

    /// <summary>The area grown to every glyph that touches it and by one pixel of every image under it (what removal
    /// takes away), plus a small margin, on the page.</summary>
    private static PdfRect Reach(PdfRect area, StructuredTextPage text, IReadOnlyList<PdfImageInfo> images, PdfSize size)
    {
        double x0 = area.X, y0 = area.Y, x1 = area.Right, y1 = area.Bottom;
        foreach (var line in text.Blocks.SelectMany(b => b.Lines))
        {
            if (!Intersects(line.Bounds, area)) continue;
            foreach (var c in line.Chars)
            {
                if (!Intersects(c.Bounds, area)) continue;
                x0 = Math.Min(x0, c.Bounds.X);
                y0 = Math.Min(y0, c.Bounds.Y);
                x1 = Math.Max(x1, c.Bounds.Right);
                y1 = Math.Max(y1, c.Bounds.Bottom);
            }
        }
        var pixel = 0.0;
        foreach (var image in images)
        {
            if (!Intersects(image.Bounds, area) || image.PixelWidth <= 0 || image.PixelHeight <= 0) continue;
            pixel = Math.Max(pixel, Math.Max(image.Bounds.Width / image.PixelWidth, image.Bounds.Height / image.PixelHeight));
        }
        var grow = Margin + Math.Min(pixel, 72);
        x0 = Math.Min(x0, area.X - grow);
        y0 = Math.Min(y0, area.Y - grow);
        x1 = Math.Max(x1, area.Right + grow);
        y1 = Math.Max(y1, area.Bottom + grow);
        return Clip(new PdfRect(x0, y0, x1 - x0, y1 - y0), size) ?? area;
    }

    private static bool Intersects(PdfRect a, PdfRect b) => a.X < b.Right && b.X < a.Right && a.Y < b.Bottom && b.Y < a.Bottom;

    /// <summary>Whole pixels covering <paramref name="area"/>, inside the bitmap.</summary>
    private static (int X0, int Y0, int X1, int Y1) Pixels(PdfRect area, double scaleX, double scaleY, PdfBitmap bitmap)
    {
        var x0 = Math.Clamp((int)Math.Floor(area.X * scaleX), 0, bitmap.Width - 1);
        var y0 = Math.Clamp((int)Math.Floor(area.Y * scaleY), 0, bitmap.Height - 1);
        var x1 = Math.Clamp((int)Math.Ceiling(area.Right * scaleX), x0 + 1, bitmap.Width);
        var y1 = Math.Clamp((int)Math.Ceiling(area.Bottom * scaleY), y0 + 1, bitmap.Height);
        return (x0, y0, x1, y1);
    }

    private static PdfBitmap Crop(PdfBitmap source, int x, int y, int width, int height)
    {
        var pixels = new byte[width * height * 4];
        for (var row = 0; row < height; row++)
            Buffer.BlockCopy(source.Pixels, (y + row) * source.Stride + x * 4, pixels, row * width * 4, width * 4);
        return new PdfBitmap(width, height, width * 4, pixels);
    }

    /// <summary>Paints the pixels whose centre lies in <paramref name="area"/>: the edit's colour, or its picture
    /// stretched over the area (bilinear).</summary>
    private static void Paint(PdfBitmap canvas, double scaleX, double scaleY, PdfRect area, AreaEdit edit)
    {
        double left = area.X * scaleX, top = area.Y * scaleY, width = area.Width * scaleX, height = area.Height * scaleY;
        var x0 = Math.Max(0, (int)Math.Ceiling(left - 0.5));
        var y0 = Math.Max(0, (int)Math.Ceiling(top - 0.5));
        var x1 = Math.Min(canvas.Width, (int)Math.Ceiling(left + width - 0.5));
        var y1 = Math.Min(canvas.Height, (int)Math.Ceiling(top + height - 0.5));
        var image = edit.Image;
        for (var y = y0; y < y1; y++)
        for (var x = x0; x < x1; x++)
        {
            var at = y * canvas.Stride + x * 4;
            if (image is null)
            {
                canvas.Pixels[at] = edit.Fill.B;
                canvas.Pixels[at + 1] = edit.Fill.G;
                canvas.Pixels[at + 2] = edit.Fill.R;
            }
            else
            {
                // Centre of this pixel in the picture's pixels.
                var u = Math.Clamp((x + 0.5 - left) / width * image.Width - 0.5, 0, image.Width - 1);
                var v = Math.Clamp((y + 0.5 - top) / height * image.Height - 0.5, 0, image.Height - 1);
                int u0 = (int)u, v0 = (int)v;
                int u1 = Math.Min(u0 + 1, image.Width - 1), v1 = Math.Min(v0 + 1, image.Height - 1);
                double fu = u - u0, fv = v - v0;
                for (var channel = 0; channel < 3; channel++)
                {
                    double P(int px, int py) => image.Pixels[py * image.Stride + px * 4 + channel];
                    var value = (P(u0, v0) * (1 - fu) + P(u1, v0) * fu) * (1 - fv) + (P(u0, v1) * (1 - fu) + P(u1, v1) * fu) * fv;
                    canvas.Pixels[at + channel] = (byte)Math.Round(value);
                }
            }
            canvas.Pixels[at + 3] = 255;
        }
    }
}
