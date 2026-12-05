// Copyright (C) 2026 Leo R Widodo
// SPDX-License-Identifier: AGPL-3.0-or-later

using SalPDF.Engine;

namespace SalPDF.Benchmark.Report;

/// <summary>An 8-bit RGB raster with the few drawing operations the report renders need.</summary>
public sealed class Canvas
{
    public Canvas(int width, int height)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(width);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(height);
        Width = width;
        Height = height;
        Pixels = new byte[width * height * 3];
        Array.Fill(Pixels, (byte)255);
    }

    public int Width { get; }
    public int Height { get; }

#pragma warning disable CA1819 // Raw pixel buffer, row-major RGB.
    public byte[] Pixels { get; }
#pragma warning restore CA1819

    public static Canvas FromBitmap(PdfBitmap bitmap)
    {
        ArgumentNullException.ThrowIfNull(bitmap);
        var canvas = new Canvas(bitmap.Width, bitmap.Height);
        for (var y = 0; y < bitmap.Height; y++)
            for (var x = 0; x < bitmap.Width; x++)
            {
                var s = y * bitmap.Stride + x * 4;
                var d = (y * bitmap.Width + x) * 3;
                canvas.Pixels[d] = bitmap.Pixels[s + 2];
                canvas.Pixels[d + 1] = bitmap.Pixels[s + 1];
                canvas.Pixels[d + 2] = bitmap.Pixels[s];
            }
        return canvas;
    }

    public Canvas Clone()
    {
        var copy = new Canvas(Width, Height);
        Pixels.CopyTo(copy.Pixels, 0);
        return copy;
    }

    public (byte R, byte G, byte B) this[int x, int y]
    {
        get
        {
            var i = (y * Width + x) * 3;
            return (Pixels[i], Pixels[i + 1], Pixels[i + 2]);
        }
    }

    /// <summary>Greys the page and blends it towards white, so boxes drawn on top stand out.</summary>
    public void Fade(double toWhite)
    {
        for (var i = 0; i < Pixels.Length; i += 3)
        {
            var grey = (Pixels[i] * 299 + Pixels[i + 1] * 587 + Pixels[i + 2] * 114) / 1000.0;
            var value = (byte)Math.Round(grey + (255 - grey) * toWhite);
            Pixels[i] = Pixels[i + 1] = Pixels[i + 2] = value;
        }
    }

    public void Blend(int x, int y, Rgb color, double alpha)
    {
        if ((uint)x >= (uint)Width || (uint)y >= (uint)Height) return;
        var i = (y * Width + x) * 3;
        Pixels[i] = Mix(Pixels[i], color.R, alpha);
        Pixels[i + 1] = Mix(Pixels[i + 1], color.G, alpha);
        Pixels[i + 2] = Mix(Pixels[i + 2], color.B, alpha);
    }

    public void FillRect(PixelRect r, Rgb color, double alpha)
    {
        var c = r.Clip(Width, Height);
        for (var y = c.Y; y < c.Bottom; y++)
            for (var x = c.X; x < c.Right; x++) Blend(x, y, color, alpha);
    }

    public void StrokeRect(PixelRect r, Rgb color, int thickness)
    {
        FillRect(r with { Height = Math.Min(thickness, r.Height) }, color, 1);
        FillRect(r with { Y = r.Bottom - Math.Min(thickness, r.Height), Height = Math.Min(thickness, r.Height) }, color, 1);
        FillRect(r with { Width = Math.Min(thickness, r.Width) }, color, 1);
        FillRect(r with { X = r.Right - Math.Min(thickness, r.Width), Width = Math.Min(thickness, r.Width) }, color, 1);
    }

    private static byte Mix(byte under, byte over, double alpha) => (byte)Math.Round(under + (over - under) * alpha);
}

public readonly record struct Rgb(byte R, byte G, byte B);

public readonly record struct PixelRect(int X, int Y, int Width, int Height)
{
    public int Right => X + Width;
    public int Bottom => Y + Height;

    public PixelRect Clip(int width, int height)
    {
        var x = Math.Clamp(X, 0, width);
        var y = Math.Clamp(Y, 0, height);
        return new(x, y, Math.Clamp(Right, 0, width) - x, Math.Clamp(Bottom, 0, height) - y);
    }
}
