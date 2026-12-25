// Copyright (C) 2026 SalSoftware
// SPDX-License-Identifier: AGPL-3.0-or-later

using SalPDF.Engine;

namespace SalPDF.Core.Imaging;

/// <summary>The colours of an enhanced scan.</summary>
public enum ScanColorMode
{
    /// <summary>Colour kept (stamps, logos, signatures).</summary>
    Color,

    /// <summary>Shades of grey: smaller, colour stains gone.</summary>
    Grayscale,

    /// <summary>Black text on white (adaptive threshold): the clearest for OCR and the smallest file.</summary>
    BlackAndWhite,
}

public enum ScanContrast
{
    Off,
    Normal,
    Strong,
}

/// <summary>What "Enhance scan" does to each page image.</summary>
/// <param name="Deskew">Straightens a page scanned at a slant (up to 5°).</param>
/// <param name="CleanBackground">Makes the paper white: yellowed paper, shadows and colour stains disappear.</param>
/// <param name="Despeckle">Removes dust and specks.</param>
/// <param name="Sharpen">Makes the edges of letters crisper.</param>
public sealed record ScanEnhanceOptions(
    ScanColorMode ColorMode = ScanColorMode.BlackAndWhite,
    bool Deskew = true,
    bool CleanBackground = true,
    bool Despeckle = true,
    bool Sharpen = true,
    ScanContrast Contrast = ScanContrast.Normal,
    int Dpi = 300)
{
    /// <summary>Text documents: black and white, everything on. The best input for OCR.</summary>
    public static ScanEnhanceOptions Text { get; } = new();

    /// <summary>Grey: photos and shading kept, paper white.</summary>
    public static ScanEnhanceOptions Gray { get; } = new(ScanColorMode.Grayscale);

    /// <summary>Colour: stamps and logos kept, paper white, gentle contrast.</summary>
    public static ScanEnhanceOptions Color { get; } = new(ScanColorMode.Color, Despeckle: false);
}

/// <summary>An enhanced page image: one byte per pixel (grey or 0/255) or three (RGB), rows without padding.</summary>
public sealed class ScanImage
{
    public ScanImage(int width, int height, int channels, byte[] pixels)
    {
        ArgumentNullException.ThrowIfNull(pixels);
        if (channels is not (1 or 3)) throw new ArgumentOutOfRangeException(nameof(channels));
        if (pixels.Length != width * height * channels) throw new ArgumentException("Pixel buffer size does not match.", nameof(pixels));
        Width = width;
        Height = height;
        Channels = channels;
        Pixels = pixels;
    }

    public int Width { get; }

    public int Height { get; }

    /// <summary>1: grey (black-and-white images only hold 0 and 255), 3: RGB.</summary>
    public int Channels { get; }

    /// <summary>Whether every pixel is 0 or 255 (stored as a 1-bit image).</summary>
    public bool IsBilevel { get; init; }

#pragma warning disable CA1819 // Raw pixel buffers are intentionally exposed without copying.
    public byte[] Pixels { get; }
#pragma warning restore CA1819

    /// <summary>Straight BGRA, for showing the image (preview).</summary>
    public PdfBitmap ToBitmap()
    {
        var bgra = new byte[Width * Height * 4];
        for (int i = 0, o = 0; i < Width * Height; i++, o += 4)
        {
            if (Channels == 1) bgra[o] = bgra[o + 1] = bgra[o + 2] = Pixels[i];
            else
            {
                bgra[o] = Pixels[i * 3 + 2];
                bgra[o + 1] = Pixels[i * 3 + 1];
                bgra[o + 2] = Pixels[i * 3];
            }
            bgra[o + 3] = 255;
        }
        return new PdfBitmap(Width, Height, Width * 4, bgra);
    }
}

/// <summary>
/// "Enhance scan" on one page image, in plain managed code (no OS API, no native library): straighten, white paper,
/// no specks, crisper letters, more contrast and, for black and white, an adaptive (Sauvola) threshold that keeps faint
/// text and ignores shading. Sizes (filter windows, speck size) follow the resolution, so a preview at low resolution
/// looks like the result.
/// </summary>
public static class ScanFilter
{
    /// <summary>Largest slant corrected, in degrees.</summary>
    public const double MaxSkew = 5;

    public static ScanImage Enhance(PdfBitmap page, ScanEnhanceOptions options, double dpi, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(page);
        ArgumentNullException.ThrowIfNull(options);
        var scale = dpi / 300.0;
        int width = page.Width, height = page.Height;
        var color = options.ColorMode == ScanColorMode.Color;
        var planes = color ? Split(page) : [Luminance(page)];
        var paperRadius = Math.Max(2, (int)Math.Round(24 * scale));
        cancellationToken.ThrowIfCancellationRequested();

        if (options.Deskew)
        {
            var angle = SkewAngle(color ? Gray(planes) : planes[0], width, height, dpi);
            if (Math.Abs(angle) >= 0.1)
                for (var c = 0; c < planes.Length; c++) planes[c] = Rotate(planes[c], width, height, angle, paperRadius);
        }
        cancellationToken.ThrowIfCancellationRequested();
        if (options.CleanBackground)
        {
            for (var c = 0; c < planes.Length; c++) planes[c] = FlattenBackground(planes[c], width, height, paperRadius);
            if (color) RemoveColorCast(planes);
        }
        cancellationToken.ThrowIfCancellationRequested();
        if (options.Despeckle && options.ColorMode != ScanColorMode.BlackAndWhite)
            for (var c = 0; c < planes.Length; c++) planes[c] = Median3(planes[c], width, height);
        if (options.Contrast != ScanContrast.Off) Stretch(planes, options.Contrast);
        cancellationToken.ThrowIfCancellationRequested();
        if (options.Sharpen)
        {
            var amount = options.ColorMode == ScanColorMode.BlackAndWhite ? 0.8 : 0.6;
            var radius = Math.Max(1, (int)Math.Round(scale));
            for (var c = 0; c < planes.Length; c++) planes[c] = Unsharp(planes[c], width, height, radius, amount);
        }
        cancellationToken.ThrowIfCancellationRequested();

        if (options.ColorMode == ScanColorMode.BlackAndWhite)
        {
            var window = Math.Max(7, (int)Math.Round(31 * scale)) | 1;
            var bw = Sauvola(planes[0], width, height, window, 0.2);
            if (options.Despeckle) RemoveSpecks(bw, width, height, Math.Max(2, (int)Math.Round(6 * scale * scale)));
            return new ScanImage(width, height, 1, bw) { IsBilevel = true };
        }
        if (!color) return new ScanImage(width, height, 1, planes[0]);
        var rgb = new byte[width * height * 3];
        for (int i = 0, o = 0; i < width * height; i++, o += 3)
        {
            rgb[o] = planes[0][i];
            rgb[o + 1] = planes[1][i];
            rgb[o + 2] = planes[2][i];
        }
        return new ScanImage(width, height, 3, rgb);
    }

    // ------------------------------------------------------------------------------------------------- planes

    private static byte[] Luminance(PdfBitmap page)
    {
        var gray = new byte[page.Width * page.Height];
        for (var y = 0; y < page.Height; y++)
        {
            var row = y * page.Stride;
            for (var x = 0; x < page.Width; x++)
            {
                var p = row + x * 4;
                // Rec. 601 luma in integers: (77 R + 150 G + 29 B) / 256.
                gray[y * page.Width + x] = (byte)((page.Pixels[p + 2] * 77 + page.Pixels[p + 1] * 150 + page.Pixels[p] * 29) >> 8);
            }
        }
        return gray;
    }

    private static byte[][] Split(PdfBitmap page)
    {
        var n = page.Width * page.Height;
        byte[] r = new byte[n], g = new byte[n], b = new byte[n];
        for (var y = 0; y < page.Height; y++)
            for (var x = 0; x < page.Width; x++)
            {
                var p = y * page.Stride + x * 4;
                var i = y * page.Width + x;
                b[i] = page.Pixels[p];
                g[i] = page.Pixels[p + 1];
                r[i] = page.Pixels[p + 2];
            }
        return [r, g, b];
    }

    private static byte[] Gray(byte[][] rgb)
    {
        var gray = new byte[rgb[0].Length];
        for (var i = 0; i < gray.Length; i++) gray[i] = (byte)((rgb[0][i] * 77 + rgb[1][i] * 150 + rgb[2][i] * 29) >> 8);
        return gray;
    }

    // --------------------------------------------------------------------------------------------------- deskew

    /// <summary>
    /// The slant of the text lines in degrees (positive: clockwise), from a projection profile: rotated a little at a
    /// time, the dark pixels of straight lines fall into fewer rows, so the row sums vary the most at the right angle.
    /// </summary>
    public static double SkewAngle(byte[] gray, int width, int height, double dpi)
    {
        // Work at about 150 dpi: fast and still precise to a tenth of a degree.
        var step = Math.Max(1, (int)Math.Round(dpi / 150));
        int w = width / step, h = height / step;
        if (w < 32 || h < 32) return 0;
        var threshold = Otsu(gray);
        var points = new List<(float X, float Y)>();
        for (var y = 0; y < h; y++)
            for (var x = 0; x < w; x++)
                if (gray[y * step * width + x * step] < threshold) points.Add((x - w / 2f, y - h / 2f));
        if (points.Count < 50 || points.Count > w * h / 3) return 0; // empty, or a photo

        double Score(double degrees)
        {
            var rows = new int[h * 2 + 1];
            var (sin, cos) = Math.SinCos(-degrees * Math.PI / 180);
            foreach (var (x, y) in points)
            {
                var row = (int)Math.Round(x * sin + y * cos) + h;
                if ((uint)row < (uint)rows.Length) rows[row]++;
            }
            double sum = 0;
            foreach (var count in rows) sum += (double)count * count;
            return sum;
        }

        double best = 0, bestScore = Score(0);
        for (var a = -MaxSkew; a <= MaxSkew + 1e-9; a += 0.25)
        {
            var score = Score(a);
            if (score > bestScore) (best, bestScore) = (a, score);
        }
        var coarse = best;
        for (var a = coarse - 0.25; a <= coarse + 0.25 + 1e-9; a += 0.05)
        {
            var score = Score(a);
            if (score > bestScore) (best, bestScore) = (a, score);
        }
        return Math.Round(best, 2);
    }

    /// <summary>
    /// Turns the image by <paramref name="degrees"/> counter to the slant (bilinear). Where nothing comes in, the paper at the
    /// nearest edge goes on: next to plain white, the later steps would take darker paper for ink and leave a black line.
    /// </summary>
    internal static byte[] Rotate(byte[] plane, int width, int height, double degrees, int paperRadius)
    {
        var (paper, paperWidth, _) = Paper(plane, width, height, paperRadius);
        // Much darker than the page itself: the bed of the scanner beside the sheet, which should not grow.
        var usual = Median(paper);
        for (var i = 0; i < paper.Length; i++)
            if (paper[i] < usual / 2) paper[i] = usual;
        var output = new byte[plane.Length];
        var (sin, cos) = Math.SinCos(degrees * Math.PI / 180);
        double cx = width / 2.0, cy = height / 2.0;
        for (var y = 0; y < height; y++)
        {
            var dy = y - cy;
            for (var x = 0; x < width; x++)
            {
                var dx = x - cx;
                var sx = dx * cos - dy * sin + cx;
                var sy = dx * sin + dy * cos + cy;
                int x0 = (int)Math.Floor(sx), y0 = (int)Math.Floor(sy);
                if (x0 < 0 || y0 < 0 || x0 >= width - 1 || y0 >= height - 1)
                {
                    int px = Math.Clamp(x0, 0, width - 1) / PaperFactor, py = Math.Clamp(y0, 0, height - 1) / PaperFactor;
                    output[y * width + x] = paper[py * paperWidth + px];
                    continue;
                }
                double fx = sx - x0, fy = sy - y0;
                var i = y0 * width + x0;
                var top = plane[i] + (plane[i + 1] - plane[i]) * fx;
                var bottom = plane[i + width] + (plane[i + width + 1] - plane[i + width]) * fx;
                output[y * width + x] = (byte)Math.Clamp(top + (bottom - top) * fy + 0.5, 0, 255);
            }
        }
        return output;
    }

    // ----------------------------------------------------------------------------------------------- background

    /// <summary>The paper is looked for on a copy this many times smaller.</summary>
    private const int PaperFactor = 4;

    /// <summary>
    /// The paper's brightness around each pixel, without the ink: the brightest value in a wide window, on a copy
    /// <see cref="PaperFactor"/> times smaller, smoothed.
    /// </summary>
    private static (byte[] Values, int Width, int Height) Paper(byte[] plane, int width, int height, int radius)
    {
        int w = Math.Max(1, (width + PaperFactor - 1) / PaperFactor), h = Math.Max(1, (height + PaperFactor - 1) / PaperFactor);
        var small = new byte[w * h];
        for (var y = 0; y < h; y++)
            for (var x = 0; x < w; x++)
            {
                var max = 0;
                for (var yy = y * PaperFactor; yy < Math.Min(height, y * PaperFactor + PaperFactor); yy++)
                    for (var xx = x * PaperFactor; xx < Math.Min(width, x * PaperFactor + PaperFactor); xx++)
                        max = Math.Max(max, plane[yy * width + xx]);
                small[y * w + x] = (byte)max;
            }
        var r = Math.Max(1, radius / PaperFactor);
        return (BoxBlur(MaxFilter(small, w, h, r), w, h, r), w, h);
    }

    /// <summary>
    /// White paper: the paper's brightness around each pixel is divided out, so yellowed paper, shadows near the binding and
    /// stains become white while ink stays dark.
    /// </summary>
    internal static byte[] FlattenBackground(byte[] plane, int width, int height, int radius)
    {
        var (background, w, h) = Paper(plane, width, height, radius);
        var output = new byte[plane.Length];
        for (var y = 0; y < height; y++)
        {
            var sy = Math.Min(h - 1, y / PaperFactor);
            for (var x = 0; x < width; x++)
            {
                var paper = Math.Max((int)background[sy * w + Math.Min(w - 1, x / PaperFactor)], 24);
                var value = plane[y * width + x] * 255 / paper;
                output[y * width + x] = (byte)Math.Min(255, value);
            }
        }
        return output;
    }

    /// <summary>Colour: pale tints left on the paper (a nearly grey pixel that is light) become neutral.</summary>
    private static void RemoveColorCast(byte[][] rgb)
    {
        for (var i = 0; i < rgb[0].Length; i++)
        {
            int r = rgb[0][i], g = rgb[1][i], b = rgb[2][i];
            int max = Math.Max(r, Math.Max(g, b)), min = Math.Min(r, Math.Min(g, b));
            if (max > 200 && max - min < 40)
            {
                var gray = (byte)((r * 77 + g * 150 + b * 29) >> 8);
                rgb[0][i] = rgb[1][i] = rgb[2][i] = gray;
            }
        }
    }

    private static byte[] MaxFilter(byte[] plane, int width, int height, int radius)
    {
        var temp = new byte[plane.Length];
        var output = new byte[plane.Length];
        for (var y = 0; y < height; y++)
            for (var x = 0; x < width; x++)
            {
                var max = 0;
                for (var k = Math.Max(0, x - radius); k <= Math.Min(width - 1, x + radius); k++) max = Math.Max(max, plane[y * width + k]);
                temp[y * width + x] = (byte)max;
            }
        for (var y = 0; y < height; y++)
            for (var x = 0; x < width; x++)
            {
                var max = 0;
                for (var k = Math.Max(0, y - radius); k <= Math.Min(height - 1, y + radius); k++) max = Math.Max(max, temp[k * width + x]);
                output[y * width + x] = (byte)max;
            }
        return output;
    }

    /// <summary>Mean of a (2r+1)² window, edges clamped; running sums, so the cost does not grow with the radius.</summary>
    internal static byte[] BoxBlur(byte[] plane, int width, int height, int radius)
    {
        var temp = new int[plane.Length];
        var output = new byte[plane.Length];
        for (var y = 0; y < height; y++)
        {
            var row = y * width;
            var sum = 0;
            for (var k = -radius; k <= radius; k++) sum += plane[row + Math.Clamp(k, 0, width - 1)];
            for (var x = 0; x < width; x++)
            {
                temp[row + x] = sum;
                sum += plane[row + Math.Min(width - 1, x + radius + 1)] - plane[row + Math.Max(0, x - radius)];
            }
        }
        var area = (2 * radius + 1) * (2 * radius + 1);
        for (var x = 0; x < width; x++)
        {
            var sum = 0;
            for (var k = -radius; k <= radius; k++) sum += temp[Math.Clamp(k, 0, height - 1) * width + x];
            for (var y = 0; y < height; y++)
            {
                output[y * width + x] = (byte)((sum + area / 2) / area);
                sum += temp[Math.Min(height - 1, y + radius + 1) * width + x] - temp[Math.Max(0, y - radius) * width + x];
            }
        }
        return output;
    }

    // ---------------------------------------------------------------------------------------- noise, contrast, edges

    /// <summary>3 × 3 median: removes single-pixel noise and keeps edges.</summary>
    internal static byte[] Median3(byte[] plane, int width, int height)
    {
        var output = (byte[])plane.Clone();
        Span<byte> v = stackalloc byte[9];
        for (var y = 1; y < height - 1; y++)
            for (var x = 1; x < width - 1; x++)
            {
                var i = y * width + x;
                v[0] = plane[i - width - 1]; v[1] = plane[i - width]; v[2] = plane[i - width + 1];
                v[3] = plane[i - 1]; v[4] = plane[i]; v[5] = plane[i + 1];
                v[6] = plane[i + width - 1]; v[7] = plane[i + width]; v[8] = plane[i + width + 1];
                v.Sort();
                output[i] = v[4];
            }
        return output;
    }

    /// <summary>Stretches the tones so the darkest ink is black and the paper white (strong: also darker mid-tones).</summary>
    private static void Stretch(byte[][] planes, ScanContrast contrast)
    {
        var histogram = new long[256];
        var gray = planes.Length == 1 ? planes[0] : Gray(planes);
        foreach (var value in gray) histogram[value]++;
        var (lowShare, highShare, gamma) = contrast == ScanContrast.Strong ? (0.01, 0.95, 1.4) : (0.002, 0.98, 1.15);
        int low = Percentile(histogram, gray.Length, lowShare), high = Percentile(histogram, gray.Length, highShare);
        if (high - low < 16) return;
        var map = new byte[256];
        for (var v = 0; v < 256; v++)
        {
            var t = Math.Clamp((v - low) / (double)(high - low), 0, 1);
            map[v] = (byte)Math.Round(Math.Pow(t, gamma) * 255);
        }
        foreach (var plane in planes)
            for (var i = 0; i < plane.Length; i++) plane[i] = map[plane[i]];
    }

    private static byte Median(byte[] values)
    {
        var histogram = new long[256];
        foreach (var value in values) histogram[value]++;
        return (byte)Percentile(histogram, values.Length, 0.5);
    }

    private static int Percentile(long[] histogram, long count, double share)
    {
        var target = (long)(count * share);
        long seen = 0;
        for (var v = 0; v < 256; v++)
        {
            seen += histogram[v];
            if (seen > target) return v;
        }
        return 255;
    }

    /// <summary>Unsharp mask: adds back the difference to a blurred copy.</summary>
    internal static byte[] Unsharp(byte[] plane, int width, int height, int radius, double amount)
    {
        var blurred = BoxBlur(plane, width, height, radius);
        var output = new byte[plane.Length];
        var a = (int)Math.Round(amount * 256);
        for (var i = 0; i < plane.Length; i++)
            output[i] = (byte)Math.Clamp(plane[i] + ((plane[i] - blurred[i]) * a >> 8), 0, 255);
        return output;
    }

    // ---------------------------------------------------------------------------------------------- black & white

    /// <summary>Otsu's threshold: the grey level that best separates ink from paper.</summary>
    internal static int Otsu(byte[] gray)
    {
        var histogram = new long[256];
        foreach (var value in gray) histogram[value]++;
        double total = gray.Length, sum = 0;
        for (var v = 0; v < 256; v++) sum += v * histogram[v];
        double sumBackground = 0, weightBackground = 0, best = -1;
        var threshold = 128;
        for (var t = 0; t < 256; t++)
        {
            weightBackground += histogram[t];
            if (weightBackground == 0) continue;
            var weightForeground = total - weightBackground;
            if (weightForeground == 0) break;
            sumBackground += t * histogram[t];
            var meanBackground = sumBackground / weightBackground;
            var meanForeground = (sum - sumBackground) / weightForeground;
            var between = weightBackground * weightForeground * (meanBackground - meanForeground) * (meanBackground - meanForeground);
            if (between > best) (best, threshold) = (between, t + 1);
        }
        return threshold;
    }

    /// <summary>
    /// Sauvola's threshold T = m · (1 + k · (s / 128 − 1)) from the mean m and standard deviation s of a window around each
    /// pixel: faint text on light paper stays, shading does not turn black. Window sums are kept per column and slid
    /// down the page, so memory stays at a few rows.
    /// </summary>
    internal static byte[] Sauvola(byte[] gray, int width, int height, int window, double k)
    {
        var r = window / 2;
        var output = new byte[gray.Length];
        var columnSum = new long[width];
        var columnSquares = new long[width];
        var rowSum = new long[width];
        var rowSquares = new long[width];

        void AddRow(int y, int sign)
        {
            HorizontalSums(gray, width, Math.Clamp(y, 0, height - 1), r, rowSum, rowSquares);
            for (var x = 0; x < width; x++)
            {
                columnSum[x] += sign * rowSum[x];
                columnSquares[x] += sign * rowSquares[x];
            }
        }

        for (var y = -r; y <= r; y++) AddRow(y, 1);
        double area = (2 * r + 1) * (2 * r + 1);
        for (var y = 0; y < height; y++)
        {
            for (var x = 0; x < width; x++)
            {
                var mean = columnSum[x] / area;
                var variance = Math.Max(0, columnSquares[x] / area - mean * mean);
                var threshold = mean * (1 + k * (Math.Sqrt(variance) / 128 - 1));
                output[y * width + x] = gray[y * width + x] > threshold ? (byte)255 : (byte)0;
            }
            if (y + 1 < height)
            {
                AddRow(y + r + 1, 1);
                AddRow(y - r, -1);
            }
        }
        return output;
    }

    private static void HorizontalSums(byte[] gray, int width, int y, int r, long[] sums, long[] squares)
    {
        var row = y * width;
        long sum = 0, square = 0;
        for (var k = -r; k <= r; k++)
        {
            int v = gray[row + Math.Clamp(k, 0, width - 1)];
            sum += v;
            square += v * v;
        }
        for (var x = 0; x < width; x++)
        {
            sums[x] = sum;
            squares[x] = square;
            int add = gray[row + Math.Min(width - 1, x + r + 1)], remove = gray[row + Math.Max(0, x - r)];
            sum += add - remove;
            square += add * add - remove * remove;
        }
    }

    /// <summary>Black specks smaller than <paramref name="maxPixels"/> (8-connected) become white.</summary>
    internal static void RemoveSpecks(byte[] bw, int width, int height, int maxPixels)
    {
        var seen = new bool[bw.Length];
        var stack = new Stack<int>();
        var component = new List<int>();
        for (var start = 0; start < bw.Length; start++)
        {
            if (bw[start] != 0 || seen[start]) continue;
            component.Clear();
            stack.Push(start);
            seen[start] = true;
            while (stack.Count > 0)
            {
                var i = stack.Pop();
                component.Add(i);
                if (component.Count > maxPixels)
                {
                    // Large enough to keep: mark the rest as seen without collecting it.
                    while (stack.Count > 0) Mark(stack.Pop());
                    break;
                }
                Neighbours(i);
            }
            if (component.Count <= maxPixels)
                foreach (var i in component) bw[i] = 255;
        }

        void Neighbours(int i)
        {
            int x = i % width, y = i / width;
            for (var dy = -1; dy <= 1; dy++)
                for (var dx = -1; dx <= 1; dx++)
                {
                    int nx = x + dx, ny = y + dy;
                    if ((dx == 0 && dy == 0) || nx < 0 || ny < 0 || nx >= width || ny >= height) continue;
                    var n = ny * width + nx;
                    if (bw[n] == 0 && !seen[n])
                    {
                        seen[n] = true;
                        stack.Push(n);
                    }
                }
        }

        void Mark(int i)
        {
            // Flood the rest of a large component so its pixels are not started again.
            var pending = new Stack<int>();
            pending.Push(i);
            while (pending.Count > 0)
            {
                var p = pending.Pop();
                int x = p % width, y = p / width;
                for (var dy = -1; dy <= 1; dy++)
                    for (var dx = -1; dx <= 1; dx++)
                    {
                        int nx = x + dx, ny = y + dy;
                        if (nx < 0 || ny < 0 || nx >= width || ny >= height) continue;
                        var n = ny * width + nx;
                        if (bw[n] == 0 && !seen[n])
                        {
                            seen[n] = true;
                            pending.Push(n);
                        }
                    }
            }
        }
    }
}
