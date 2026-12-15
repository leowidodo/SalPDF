// Copyright (C) 2026 Leo R Widodo
// SPDX-License-Identifier: AGPL-3.0-or-later

using SalPDF.Engine;

namespace SalPDF.Core.Restructuring;

/// <summary>How well a word of a scan fits one face: <paramref name="Score"/> (1 = the same shape), the font size in
/// pixels and, in ems, how far the ink reaches below the baseline, where it starts after the pen and how wide it is.
/// <paramref name="Weight"/> is how much ink the scan has for the ink of the face (above 1 = heavier).</summary>
internal readonly record struct FaceFit(double Score, double SizePixels, double Descent, double Bearing, double InkWidth, double Weight);

/// <summary>
/// The glyphs of the twelve standard faces as small pictures, drawn once by the engine, to find which face a scanned
/// word is set in: the word is set in each face and compared with the scan, shape against shape. Immutable, so it is
/// shared by every page and thread.
/// </summary>
internal sealed class FontAtlas
{
    public const int FaceCount = 12;

    private const int Em = 64, Cell = 112, Columns = 16, Origin = 24, BaselineAt = 76;

    /// <summary>Rows a word is compared at.</summary>
    private const int Rows = 24;

    private sealed record Glyph(byte[] Ink, int Left, int Top, int Width, int Height, double Advance);

    private static readonly Dictionary<string, FontAtlas> s_atlases = new(StringComparer.Ordinal);
    private static readonly Lock s_gate = new();

    private readonly Glyph?[][] _glyphs;

    private FontAtlas(Glyph?[][] glyphs) => _glyphs = glyphs;

    public static FontAtlas Get(IPdfEngine engine)
    {
        var key = engine.Name + " " + engine.Version;
        lock (s_gate) return s_atlases.TryGetValue(key, out var atlas) ? atlas : s_atlases[key] = Build(engine);
    }

    private static FontAtlas Build(IPdfEngine engine)
    {
        var characters = Enumerable.Range(0x20, 0xE0).Select(c => (char)c).Where(c => c is < '\u007F' or > '\u009F')
            .Concat(NativePageWriter.High.Where(c => c != '\0')).ToArray();
        var rows = (characters.Length + Columns - 1) / Columns;
        var size = new PdfSize(Columns * Cell, rows * Cell);
        var pages = new List<NativePage>();
        for (var face = 0; face < FaceCount; face++)
        {
            var (font, style) = Face(face);
            pages.Add(new NativePage(size, [], [], [], [.. characters.Select((c, i) => new NativeText(
                [new NativeWord(i % Columns * Cell + Origin, c.ToString())], i / Columns * Cell + BaselineAt, Em, font, style, PdfColor.Black))]));
        }
        var path = Path.Combine(Path.GetTempPath(), $"salpdf-{Guid.NewGuid():N}.tmp.pdf");
        var glyphs = new Glyph?[FaceCount][];
        try
        {
            using (var file = File.Create(path)) NativePageWriter.Write(pages, null, file);
            using var document = engine.Open(path);
            for (var face = 0; face < FaceCount; face++)
            {
                var (font, style) = Face(face);
                glyphs[face] = new Glyph?[256];
                var bitmap = document.Render(face, 72);
                for (var i = 0; i < characters.Length; i++)
                    glyphs[face][NativePageWriter.Code(characters[i])] = Cut(bitmap, i % Columns * Cell, i / Columns * Cell,
                        font == StandardFont.Courier ? 0.6 : document.MeasureText(characters[i].ToString(), 1000, font, style) / 1000);
            }
        }
        finally
        {
            File.Delete(path);
        }
        return new FontAtlas(glyphs);
    }

    public static (StandardFont Font, TextStyle Style) Face(int face) => ((StandardFont)(face / 4),
        ((face & 1) != 0 ? TextStyle.Bold : TextStyle.None) | ((face & 2) != 0 ? TextStyle.Italic : TextStyle.None));

    private static Glyph Cut(PdfBitmap bitmap, int left, int top, double advance)
    {
        byte Ink(int x, int y) => (byte)(255 - bitmap.Pixels[(top + y) * bitmap.Stride + (left + x) * 4]);
        int x0 = Cell, y0 = Cell, x1 = -1, y1 = -1;
        for (var y = 0; y < Cell; y++)
            for (var x = 0; x < Cell; x++)
                if (Ink(x, y) > 100) (x0, y0, x1, y1) = (Math.Min(x0, x), Math.Min(y0, y), Math.Max(x1, x), Math.Max(y1, y));
        if (x1 < 0) return new Glyph([], 0, 0, 0, 0, advance);
        var ink = new byte[(x1 - x0 + 1) * (y1 - y0 + 1)];
        for (var y = y0; y <= y1; y++)
            for (var x = x0; x <= x1; x++) ink[(y - y0) * (x1 - x0 + 1) + x - x0] = Ink(x, y);
        return new Glyph(ink, x0 - Origin, y0 - BaselineAt, x1 - x0 + 1, y1 - y0 + 1, advance);
    }

    /// <summary>Advance width of <paramref name="text"/> in ems.</summary>
    public double Advance(int face, string text)
    {
        var width = 0.0;
        foreach (var c in text) width += Of(face, c)?.Advance ?? 0.5;
        return width;
    }

    private Glyph? Of(int face, char c) => NativePageWriter.Code(c) is >= 0 and var code ? _glyphs[face][code] : null;

    /// <summary>The fit of <paramref name="text"/>, seen as <paramref name="ink"/> (0 paper – 1 ink, cut to the ink), in each
    /// face; null when it has no shape to compare.</summary>
    public FaceFit[]? Fit(string text, float[] ink, int width, int height)
    {
        if (width < 2 || height < 2) return null;
        var columns = Math.Clamp((int)Math.Round((double)Rows * width / height), 4, 600);
        var scan = Resample(ink, width, height, columns);
        var fits = new FaceFit[FaceCount];
        for (var face = 0; face < FaceCount; face++)
        {
            if (Compare(face, text, scan, columns, width, height) is not { } fit) return null;
            fits[face] = fit;
        }
        return fits;
    }

    /// <summary>
    /// Whether a digit of <paramref name="text"/> looks more like another digit: then the number may have been misread
    /// (a slashed zero taken for a nine).
    /// </summary>
    public bool HasDoubtfulDigit(string text, int face, float[] ink, int width, int height)
    {
        var columns = Math.Clamp((int)Math.Round((double)Rows * width / height), 4, 600);
        var scan = Resample(ink, width, height, columns);
        if (Compare(face, text, scan, columns, width, height) is not { } read) return false;
        for (var i = 0; i < text.Length; i++)
        {
            if (!char.IsAsciiDigit(text[i])) continue;
            for (var digit = '0'; digit <= '9'; digit++)
                if (digit != text[i] && Compare(face, string.Concat(text.AsSpan(0, i), [digit], text.AsSpan(i + 1)), scan, columns, width, height) is { } other
                    && other.Score > read.Score) return true;
        }
        return false;
    }

    private FaceFit? Compare(int face, string text, float[] scan, int columns, int width, int height)
    {
        if (Compose(face, text) is not { } set) return null;
        var print = Resample(set.Ink, set.Width, set.Height, columns);
        var shape = Correlation(scan, print);
        double across = (double)width / set.Width, down = (double)height / set.Height;
        // The same shape in another width is another face. In the same face, the width of a word tells its size best.
        var stretch = Math.Abs(Math.Log(across / down));
        return new FaceFit(shape - Math.Min(0.6, 1.5 * stretch), (stretch < 0.06 && width > 2 * height ? across : Math.Sqrt(across * down)) * Em,
            (double)set.Below / Em, (double)set.Left / Em, (double)set.Width / Em, scan.Sum() / Math.Max(1e-3, print.Sum()));
    }

    /// <summary>The word set in a face: its ink cut to its own box, the box's left edge from the pen and how far it
    /// reaches below the baseline.</summary>
    private (float[] Ink, int Width, int Height, int Left, int Below)? Compose(int face, string text)
    {
        var placed = new List<(Glyph Glyph, int X)>();
        var pen = 0.0;
        foreach (var c in text)
        {
            if (Of(face, c) is not { } glyph) return null;
            if (glyph.Width > 0) placed.Add((glyph, (int)Math.Round(pen) + glyph.Left));
            pen += glyph.Advance * Em;
        }
        if (placed.Count == 0) return null;
        int left = placed.Min(p => p.X), right = placed.Max(p => p.X + p.Glyph.Width);
        int top = placed.Min(p => p.Glyph.Top), bottom = placed.Max(p => p.Glyph.Top + p.Glyph.Height);
        int width = right - left, height = bottom - top;
        var ink = new float[width * height];
        foreach (var (glyph, x) in placed)
            for (var gy = 0; gy < glyph.Height; gy++)
                for (var gx = 0; gx < glyph.Width; gx++)
                {
                    var i = (glyph.Top - top + gy) * width + x - left + gx;
                    ink[i] = Math.Max(ink[i], glyph.Ink[gy * glyph.Width + gx] / 255f);
                }
        return (ink, width, height, left, bottom);
    }

    /// <summary>Averages (or repeats) pixels into <see cref="Rows"/> × <paramref name="columns"/>.</summary>
    private static float[] Resample(float[] ink, int width, int height, int columns)
    {
        var result = new float[Rows * columns];
        for (var row = 0; row < Rows; row++)
        {
            double y0 = (double)row * height / Rows, y1 = (double)(row + 1) * height / Rows;
            for (var column = 0; column < columns; column++)
            {
                double x0 = (double)column * width / columns, x1 = (double)(column + 1) * width / columns;
                double sum = 0;
                for (var y = (int)y0; y < height && y < y1; y++)
                {
                    var down = Math.Min(y1, y + 1) - Math.Max(y0, y);
                    for (var x = (int)x0; x < width && x < x1; x++)
                        sum += down * (Math.Min(x1, x + 1) - Math.Max(x0, x)) * ink[y * width + x];
                }
                result[row * columns + column] = (float)(sum / ((y1 - y0) * (x1 - x0)));
            }
        }
        return result;
    }

    private static double Correlation(float[] a, float[] b)
    {
        double ma = 0, mb = 0;
        for (var i = 0; i < a.Length; i++) { ma += a[i]; mb += b[i]; }
        ma /= a.Length;
        mb /= a.Length;
        double ab = 0, aa = 0, bb = 0;
        for (var i = 0; i < a.Length; i++)
        {
            double x = a[i] - ma, y = b[i] - mb;
            ab += x * y;
            aa += x * x;
            bb += y * y;
        }
        return aa <= 1e-9 || bb <= 1e-9 ? 0 : ab / Math.Sqrt(aa * bb);
    }
}
