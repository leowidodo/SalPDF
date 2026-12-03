// Copyright (C) 2026 Leo R Widodo
// SPDX-License-Identifier: AGPL-3.0-or-later

namespace SalPDF.Engine;

/// <summary>Size in PDF points (1/72 inch).</summary>
public readonly record struct PdfSize(double Width, double Height);

/// <summary>Rectangle in PDF points, origin at the top-left corner of the unrotated page.</summary>
public readonly record struct PdfRect(double X, double Y, double Width, double Height)
{
    public double Right => X + Width;
    public double Bottom => Y + Height;
}

public readonly record struct PdfColor(byte R, byte G, byte B)
{
    public static PdfColor Black => new(0, 0, 0);
}

/// <summary>Tightly packed BGRA pixels (premultiplication not applied; background is opaque white).</summary>
public sealed class PdfBitmap
{
    public PdfBitmap(int width, int height, int stride, byte[] pixels)
    {
        ArgumentNullException.ThrowIfNull(pixels);
        if (pixels.Length < (long)stride * height) throw new ArgumentException("Pixel buffer is too small.", nameof(pixels));
        Width = width;
        Height = height;
        Stride = stride;
        Pixels = pixels;
    }

    public int Width { get; }
    public int Height { get; }
    public int Stride { get; }
#pragma warning disable CA1819 // Raw pixel buffers are intentionally exposed without copying.
    public byte[] Pixels { get; }
#pragma warning restore CA1819
}

public sealed record StructuredTextPage(PdfSize PageSize, IReadOnlyList<TextBlock> Blocks)
{
    public string GetText() => string.Join("\n\n", Blocks.Select(b => string.Join("\n", b.Lines.Select(l => l.Text))));
}

public sealed record TextBlock(PdfRect Bounds, IReadOnlyList<TextLine> Lines);

public sealed record TextLine(PdfRect Bounds, IReadOnlyList<TextChar> Chars)
{
    public string Text => string.Concat(Chars.Select(c => c.Text));
}

[Flags]
public enum TextStyle
{
    None = 0,
    Bold = 1,
    Italic = 2,
    Monospace = 4,
    Serif = 8,
}

public sealed record TextChar(string Text, PdfRect Bounds, string FontName, double FontSize, TextStyle Style, PdfColor Color);

public sealed record PdfImageInfo(PdfRect Bounds, int PixelWidth, int PixelHeight);

/// <summary>A straight stroked or filled line segment (used for table rule detection).</summary>
public sealed record PdfPathSegment(double X1, double Y1, double X2, double Y2);
