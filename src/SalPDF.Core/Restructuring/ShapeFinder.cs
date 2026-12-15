// Copyright (C) 2026 Leo R Widodo
// SPDX-License-Identifier: AGPL-3.0-or-later

using SalPDF.Engine;

namespace SalPDF.Core.Restructuring;

/// <summary>Finds what is drawn on a page besides its text: ruled lines, evenly coloured areas and photos.</summary>
internal static class ShapeFinder
{
    /// <summary>Shortest line and thickest line kept, in points.</summary>
    private const double MinimumLength = 22, MaximumThickness = 4;

    /// <summary>
    /// Ruled lines. A line on a scan is never quite straight, so it is followed in pieces: runs of ink that are long and
    /// thin enough, joined with the next piece when that starts where this one ends, a pixel or two higher or lower.
    /// The ink of the lines found is taken out of <paramref name="ink"/>, so letters touching a line come apart from it;
    /// <c>Pixels</c> tells where it was.
    /// </summary>
    public static (List<NativeRule> Rules, bool[] Pixels) TakeRules(PageRaster page, bool[] ink, IReadOnlyList<Box> pictures)
    {
        var taken = new bool[ink.Length];
        var rules = Solid(page, ink, pictures, taken);
        // Thin strokes standing alone, taller than a letter's could be: the column lines of a table drawn row by row.
        foreach (var blob in PageRaster.Blobs(ink, page.Width, page.Height))
            if (blob.Box is var b && b.Height >= 8 * page.Scale && b.Width <= 1.3 * page.Scale && b.Height >= 11 * b.Width && blob.Pixels >= 0.8 * b.Area
                && !taken[(b.Top + b.Height / 2) * page.Width + b.Left] && !pictures.Any(p => p.Overlap(b) > 0)
                && Rule(page, new Line(new Box(b.Top, b.Left, b.Bottom, b.Right), [], 0), false, ink, taken) is { } stroke) rules.Add(stroke);
        // Lines too pale to count as ink (the light grey frame of a box): looked for where there is no ink.
        var pale = new bool[ink.Length];
        const int Halo = 3; // next to ink there is always something pale
        for (var y = Halo; y < page.Height - Halo; y++)
            for (var x = Halo; x < page.Width - Halo; x++)
            {
                var i = y * page.Width + x;
                if (!page.Faint[i]) continue;
                var free = true;
                for (var d = -Halo; d <= Halo && free; d++) free = !page.Ink[i + d] && !page.Ink[i + d * page.Width];
                pale[i] = free;
            }
        rules.AddRange(Solid(page, pale, pictures, taken));
        Erase(page, ink, taken);
        return (Snap(rules), taken);
    }

    /// <summary>The lines in a mask: long ones, dashed ones lying flat, and short ones that join two others (the side of a
    /// low table cell).</summary>
    private static List<NativeRule> Solid(PageRaster page, bool[] mask, IReadOnlyList<Box> pictures, bool[] taken)
    {
        int thick = (int)Math.Ceiling(MaximumThickness * page.Scale), piece = (int)Math.Round(5 * page.Scale), near = (int)Math.Ceiling(2 * page.Scale);
        bool[] across = MarkThinRuns(mask, page.Width, page.Height, piece, thick, (along, line) => line * page.Width + along);
        bool[] down = MarkThinRuns(mask, page.Height, page.Width, piece, thick, (along, line) => along * page.Width + line);
        List<Line> horizontal = Lines(across, true), vertical = Lines(down, false);
        bool Long(Line line) => line.Box.Width >= MinimumLength * page.Scale;
        bool Joins(Line line, List<Line> others)
        {
            bool Touches(int end) => others.Any(o => Long(o) && Math.Abs((o.Box.Top + o.Box.Bottom) / 2 - end) <= near
                && line.Box.Top >= o.Box.Left - near && line.Box.Bottom <= o.Box.Right + near);
            return Touches(line.Box.Left) && Touches(line.Box.Right);
        }
        return [.. horizontal.Where(l => Long(l) || Joins(l, vertical)).Select(l => Rule(page, l, true, across, taken)).OfType<NativeRule>(),
            .. vertical.Where(l => Long(l) || Joins(l, horizontal)).Select(l => Rule(page, l, false, down, taken)).OfType<NativeRule>()];

        List<Line> Lines(bool[] marked, bool flat) => [.. Join(PageRaster.Blobs(marked, page.Width, page.Height)
                .Select(b => flat ? b.Box : Turn(b.Box)), (int)Math.Round(4 * page.Scale))
            .Where(l => l.Box.Height <= thick + l.Box.Width * 0.006 && l.Box.Width >= 3 * l.Box.Height)
            // Standing dashes are not looked for: the stems of letters in lines of text one below the other look the same.
            .Where(l => l.Gaps <= l.Box.Width * 0.03 || (flat && IsDashed(l, page.Scale)))
            .Where(l => (flat ? l.Box : Turn(l.Box)) is var real && !pictures.Any(p => p.Overlap(real) > real.Area / 2))];
    }

    /// <summary>A line lying flat: for a vertical one the axes are exchanged. <paramref name="Parts"/> are the lengths of the
    /// pieces it was joined from, <paramref name="Gaps"/> the space between them in all.</summary>
    private sealed record Line(Box Box, List<int> Parts, int Gaps);

    /// <summary>Many pieces of one length: dashes. Letters that happen to stand in a row have pieces of every length.</summary>
    private static bool IsDashed(Line line, double scale)
    {
        if (line.Parts.Count < 6 || line.Gaps < line.Parts.Count * 0.8 * scale || line.Box.Height > 2 * scale + line.Box.Width * 0.006) return false;
        var length = line.Parts.Order().ElementAt(line.Parts.Count / 2);
        return line.Parts.Count(p => Math.Abs(p - length) <= Math.Max(2, length * 0.2)) >= line.Parts.Count * 0.8;
    }

    private static Box Turn(Box box) => new(box.Top, box.Left, box.Bottom, box.Right);

    private static NativeRule? Rule(PageRaster page, Line line, bool horizontal, bool[] marked, bool[] taken)
    {
        var box = line.Box;
        var real = horizontal ? box : Turn(box);
        var colors = new List<PdfColor>();
        for (var y = real.Top; y < real.Bottom; y++)
            for (var x = real.Left; x < real.Right; x++)
            {
                var i = y * page.Width + x;
                if (!marked[i]) continue;
                taken[i] = true;
                colors.Add(page.Color(x, y));
            }
        if (colors.Count == 0) return null;
        // The edges of a line are blurred: it is thinner than its ink by about a pixel, and its heart has its colour.
        var thickness = Math.Clamp(Math.Round((colors.Count / (double)(box.Width - line.Gaps) - 1) / page.Scale * 4) / 4, 0.5, MaximumThickness);
        colors.Sort((a, b) => Inks.Luma(a).CompareTo(Inks.Luma(b)));
        var color = Inks.Snap(Inks.Middle(colors[..Math.Max(1, colors.Count / 5)]));
        double from = box.Left / page.Scale, to = box.Right / page.Scale, at = (box.Top + box.Bottom) / 2.0 / page.Scale;
        double dash = 0, gap = 0;
        if (IsDashed(line, page.Scale))
        {
            dash = line.Parts.Order().ElementAt(line.Parts.Count / 2) / page.Scale;
            gap = line.Gaps / (line.Parts.Count - 1.0) / page.Scale;
        }
        return horizontal ? new NativeRule(from, at, to, at, thickness, color, dash, gap) : new NativeRule(at, from, at, to, thickness, color, dash, gap);
    }

    private static bool[] MarkThinRuns(bool[] ink, int length, int across, int piece, int thick, Func<int, int, int> at)
    {
        var marked = new bool[ink.Length];
        for (var line = 0; line < across; line++)
            for (var i = 0; i < length; i++)
            {
                if (!ink[at(i, line)]) continue;
                var start = i;
                while (i < length && ink[at(i, line)]) i++;
                if (i - start < piece) continue;
                int thin = 0, samples = 0;
                for (var j = start; j < i; j += 2, samples++)
                {
                    var run = 1;
                    for (var d = 1; d <= thick && line - d >= 0 && ink[at(j, line - d)]; d++) run++;
                    for (var d = 1; d <= thick && line + d < across && ink[at(j, line + d)]; d++) run++;
                    if (run <= thick) thin++;
                }
                if (thin < 0.7 * samples) continue;
                for (var j = start; j < i; j++) marked[at(j, line)] = true;
            }
        return marked;
    }

    private static List<Line> Join(IEnumerable<Box> pieces, int gap)
    {
        var joined = new List<Line>();
        foreach (var next in pieces.OrderBy(b => b.Left))
        {
            var middle = (next.Top + next.Bottom) / 2.0;
            var at = joined.FindIndex(l => next.Left - l.Box.Right <= gap && middle >= l.Box.Top - 2 && middle <= l.Box.Bottom + 2);
            if (at < 0)
            {
                joined.Add(new Line(next, [next.Width], 0));
                continue;
            }
            var line = joined[at];
            var space = next.Left - line.Box.Right;
            // A piece a pixel higher or lower goes on without a gap: the same stroke.
            if (space > 1) line.Parts.Add(next.Width);
            else line.Parts[^1] += next.Width;
            joined[at] = line with { Box = line.Box.Union(next), Gaps = line.Gaps + Math.Max(0, space) };
        }
        return joined;
    }

    /// <summary>Takes the ink of the lines, with their blurred edge.</summary>
    private static void Erase(PageRaster page, bool[] ink, bool[] taken)
    {
        for (var y = 0; y < page.Height; y++)
            for (var x = 0; x < page.Width; x++)
            {
                if (!taken[y * page.Width + x]) continue;
                for (var dy = -2; dy <= 2; dy++)
                    for (var dx = -2; dx <= 2; dx++)
                        if (Math.Abs(dx) + Math.Abs(dy) <= 2 && x + dx >= 0 && y + dy >= 0 && x + dx < page.Width && y + dy < page.Height)
                            ink[(y + dy) * page.Width + x + dx] = false;
            }
    }

    /// <summary>Lines of one table meet exactly: ends near a crossing line are moved onto it, and lines at almost the same
    /// height (or place across) are put at the same one.</summary>
    private static List<NativeRule> Snap(List<NativeRule> rules)
    {
        const double Near = 3, Same = 1.2;
        static double[] Places(IEnumerable<double> values)
        {
            var groups = new List<List<double>>();
            foreach (var v in values.Order())
                if (groups.Count > 0 && v - groups[^1][^1] <= Same) groups[^1].Add(v);
                else groups.Add([v]);
            return [.. groups.Select(g => Math.Round(g.Average(), 2))];
        }
        static double Nearest(double[] places, double value) => places.MinBy(p => Math.Abs(p - value));
        double[] ys = Places(rules.Where(r => r.IsHorizontal).Select(r => r.Y1)), xs = Places(rules.Where(r => !r.IsHorizontal).Select(r => r.X1));
        var placed = rules.Select(r => r.IsHorizontal ? r with { Y1 = Nearest(ys, r.Y1), Y2 = Nearest(ys, r.Y1) }
            : r with { X1 = Nearest(xs, r.X1), X2 = Nearest(xs, r.X1) }).ToList();
        double End(double end, double at, bool horizontal)
        {
            var crossing = placed.Where(o => o.IsHorizontal != horizontal
                    && at >= (horizontal ? o.Y1 : o.X1) - Near && at <= (horizontal ? o.Y2 : o.X2) + Near)
                .Select(o => horizontal ? o.X1 : o.Y1).Where(p => Math.Abs(p - end) <= Near).ToArray();
            return crossing.Length == 0 ? end : Nearest(crossing, end);
        }
        return [.. placed.Select(r => r.IsHorizontal
            ? r with { X1 = End(r.X1, r.Y1, true), X2 = End(r.X2, r.Y1, true) }
            : r with { Y1 = End(r.Y1, r.X1, false), Y2 = End(r.Y2, r.X1, false) })];
    }

    /// <summary>
    /// Areas that are not paper: evenly coloured rectangles (the shading of a table header) and everything else (photos,
    /// solid drawings). Looked for on a coarse grid of the middle colour of each 2-point square, where text disappears.
    /// </summary>
    public static (List<NativeFill> Fills, List<Box> Pictures) FindAreas(PageRaster page)
    {
        var cell = Math.Max(4, (int)Math.Round(2 * page.Scale));
        int columns = page.Width / cell, rows = page.Height / cell;
        var colors = new PdfColor[columns * rows];
        var filled = new bool[columns * rows];
        var channel = new byte[cell * cell];
        var middle = new byte[3];
        for (var row = 0; row < rows; row++)
            for (var column = 0; column < columns; column++)
            {
                for (var c = 0; c < 3; c++)
                {
                    for (int y = 0, n = 0; y < cell; y++)
                        for (var x = 0; x < cell; x++, n++)
                            channel[n] = page.Rgb[((row * cell + y) * page.Width + column * cell + x) * 3 + c];
                    Array.Sort(channel);
                    middle[c] = channel[channel.Length / 2];
                }
                var color = new PdfColor(middle[0], middle[1], middle[2]);
                colors[row * columns + column] = color;
                filled[row * columns + column] = Inks.Distance(color, Inks.White) > 14;
            }
        var fills = new List<NativeFill>();
        var pictures = new List<Box>();
        TakeEvenAreas(page, colors, filled, columns, rows, cell, fills);
        foreach (var blob in PageRaster.Blobs(filled, columns, rows))
        {
            var b = blob.Box;
            double width = b.Width * cell / page.Scale, height = b.Height * cell / page.Scale;
            if (width < 12 || height < 7) continue;
            var inside = new List<PdfColor>();
            for (var y = b.Top; y < b.Bottom; y++)
                for (var x = b.Left; x < b.Right; x++)
                    if (filled[y * columns + x]) inside.Add(colors[y * columns + x]);
            var main = Inks.Middle(inside);
            var even = inside.Count(c => Inks.Distance(c, main) < 20) / (double)inside.Count;
            var full = blob.Pixels / (double)b.Area;
            var box = new Box(b.Left * cell, b.Top * cell, b.Right * cell, b.Bottom * cell);
            // The dark rim a scanner leaves at the edge of the glass is not part of the page.
            var edge = box.Left <= cell || box.Top <= cell || box.Right >= page.Width - 2 * cell || box.Bottom >= page.Height - 2 * cell;
            if (edge && Math.Min(width, height) < 18) continue;
            if (even >= 0.75 && full >= 0.7) fills.Add(new NativeFill(page.ToPoints(Exact(page, box, main, cell)), main));
            else if (full >= 0.35 && width >= 20 && height >= 14 && HasBody(filled, columns, b)) pictures.Add(box);
        }
        // An even part of a photo belongs to the photo.
        fills.RemoveAll(f => page.ToPixels(f.Area) is var area && pictures.Any(p => p.Overlap(area) >= 0.8 * area.Area));
        return (fills, [.. pictures.Where(p => !pictures.Any(o => o != p && o.Overlap(p) == p.Area))]);
    }

    /// <summary>Rectangles of one colour, found by following neighbouring squares of the same colour, so lines that run into
    /// an area do not hide it. They are taken out of <paramref name="filled"/>.</summary>
    private static void TakeEvenAreas(PageRaster page, PdfColor[] colors, bool[] filled, int columns, int rows, int cell, List<NativeFill> fills)
    {
        var seen = new bool[filled.Length];
        var region = new List<int>();
        for (var start = 0; start < filled.Length; start++)
        {
            if (!filled[start] || seen[start]) continue;
            region.Clear();
            region.Add(start);
            seen[start] = true;
            int left = columns, top = rows, right = 0, bottom = 0;
            for (var next = 0; next < region.Count; next++)
            {
                int at = region[next], x = at % columns, y = at / columns;
                (left, top, right, bottom) = (Math.Min(left, x), Math.Min(top, y), Math.Max(right, x + 1), Math.Max(bottom, y + 1));
                void Visit(int nx, int ny)
                {
                    var to = ny * columns + nx;
                    if (nx < 0 || ny < 0 || nx >= columns || ny >= rows || seen[to] || !filled[to] || Inks.Distance(colors[to], colors[at]) > 8) return;
                    seen[to] = true;
                    region.Add(to);
                }
                Visit(x - 1, y);
                Visit(x + 1, y);
                Visit(x, y - 1);
                Visit(x, y + 1);
            }
            var box = new Box(left * cell, top * cell, right * cell, bottom * cell);
            double width = box.Width / page.Scale, height = box.Height / page.Scale, area = (right - left) * (bottom - top);
            if (Math.Min(width, height) < 18 || region.Count < 0.75 * area) continue;
            var main = Inks.Middle([.. region.Select(i => colors[i])]);
            if (region.Count(i => Inks.Distance(colors[i], main) <= 12) < 0.95 * region.Count) continue;
            fills.Add(new NativeFill(page.ToPoints(Exact(page, box, main, cell)), main));
            for (var y = top; y < bottom; y++) Array.Fill(filled, false, y * columns + left, right - left);
        }
    }

    /// <summary>A photo is solid somewhere (a square of 10 points); large bold letters are only strokes.</summary>
    private static bool HasBody(bool[] filled, int columns, Box box)
    {
        const int Side = 5;
        for (var y = box.Top; y + Side <= box.Bottom; y++)
            for (var x = box.Left; x + Side <= box.Right; x++)
            {
                var solid = 0;
                for (var i = 0; i < Side * Side; i++)
                    if (filled[(y + i / Side) * columns + x + i % Side]) solid++;
                if (solid >= Side * Side - 1) return true;
            }
        return false;
    }

    /// <summary>The edges of an even area to the pixel: each side of the coarse box is moved to where the colour starts.</summary>
    private static Box Exact(PageRaster page, Box box, PdfColor color, int cell)
    {
        bool Inside(int x, int y) => x >= 0 && y >= 0 && x < page.Width && y < page.Height
            && Inks.Distance(page.Color(x, y), color) < Inks.Distance(page.Color(x, y), Inks.White);
        bool Filled(int at, bool vertical)
        {
            var hits = 0;
            for (var i = 1; i < 40; i++)
                if (vertical ? Inside(at, box.Top + box.Height * i / 40) : Inside(box.Left + box.Width * i / 40, at)) hits++;
            return hits >= 20;
        }
        int left = box.Left - cell, right = box.Right + cell - 1, top = box.Top - cell, bottom = box.Bottom + cell - 1;
        while (left < box.Left + cell && !Filled(left, true)) left++;
        while (right > box.Right - cell && !Filled(right, true)) right--;
        while (top < box.Top + cell && !Filled(top, false)) top++;
        while (bottom > box.Bottom - cell && !Filled(bottom, false)) bottom--;
        return new Box(left, top, right + 1, bottom + 1).Clip(page.Width, page.Height);
    }
}
