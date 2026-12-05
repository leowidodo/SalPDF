// Copyright (C) 2026 Leo R Widodo
// SPDX-License-Identifier: AGPL-3.0-or-later
// Ported from SalPDF 0.28.0 (Excel/ExcelLayoutAnalyzer.cs): the "Exact" conversion. Parsing via PdfPig/PDFsharp, rendering via IPdfEngine (ADR-0002).

using SalPDF.Conversion.Exact.Support;
using UglyToad.PdfPig.Content;

namespace SalPDF.Conversion.Exact.Excel;

internal static class ExcelLayoutAnalyzer
{
    public static IReadOnlyList<ExcelTable> DetectTables(Page page, RenderedPage rendered)
    {
        var vector = GetVectorSegments(page);
        var tables = BuildTables(vector);
        if (tables.Count == 0 || tables.Max(table => table.Width) < 0.65)
            tables.AddRange(BuildTables(GetRasterSegments(rendered)));
        return RemoveDuplicates(tables);
    }

    private static IReadOnlyList<LineSegment> GetVectorSegments(Page page)
    {
        var segments = new List<LineSegment>();
        foreach (var path in page.Paths.Where(path => !path.IsClipping))
        {
            var value = path.GetBoundingRectangle();
            if (value is null) continue;
            var box = value.Value;
            var left = Math.Clamp(box.Left / page.Width, 0, 1);
            var right = Math.Clamp(box.Right / page.Width, 0, 1);
            var top = Math.Clamp(1 - box.Top / page.Height, 0, 1);
            var bottom = Math.Clamp(1 - box.Bottom / page.Height, 0, 1);
            if (box.Height <= 2.2 && box.Width >= 18)
                segments.Add(new LineSegment(true, (top + bottom) / 2, left, right));
            else if (box.Width <= 2.2 && box.Height >= 8)
                segments.Add(new LineSegment(false, (left + right) / 2, top, bottom));
            else if (path.IsStroked && box.Width >= 18 && box.Height >= 8)
            {
                segments.Add(new LineSegment(true, top, left, right));
                segments.Add(new LineSegment(true, bottom, left, right));
                segments.Add(new LineSegment(false, left, top, bottom));
                segments.Add(new LineSegment(false, right, top, bottom));
            }
        }
        return MergeSegments(segments, 0.0025);
    }

    private static IReadOnlyList<LineSegment> GetRasterSegments(RenderedPage page)
    {
        var segments = new List<LineSegment>();
        Scan(true, Math.Max(80, page.Width / 8));
        Scan(false, Math.Max(45, page.Height / 35));
        return MergeSegments(segments, 4.0 / Math.Max(page.Width, page.Height));

        void Scan(bool horizontal, int minimumRun)
        {
            var primaryLength = horizontal ? page.Height : page.Width;
            var secondaryLength = horizontal ? page.Width : page.Height;
            for (var primary = 0; primary < primaryLength; primary++)
            {
                var start = -1;
                var lastDark = -1;
                for (var secondary = 0; secondary < secondaryLength; secondary++)
                {
                    var x = horizontal ? secondary : primary;
                    var y = horizontal ? primary : secondary;
                    if (IsDark(page, x, y))
                    {
                        if (start < 0) start = secondary;
                        lastDark = secondary;
                    }
                    else if (start >= 0 && secondary - lastDark > 4)
                    {
                        AddRun(start, lastDark);
                        start = lastDark = -1;
                    }
                }
                if (start >= 0) AddRun(start, lastDark);

                void AddRun(int first, int last)
                {
                    if (last - first + 1 < minimumRun) return;
                    var primaryScale = horizontal ? page.Height : page.Width;
                    var secondaryScale = horizontal ? page.Width : page.Height;
                    segments.Add(new LineSegment(horizontal, primary / (double)primaryScale,
                        first / (double)secondaryScale, last / (double)secondaryScale));
                }
            }
        }
    }

    private static List<ExcelTable> BuildTables(IReadOnlyList<LineSegment> segments)
    {
        var horizontal = segments.Where(segment => segment.Horizontal).ToArray();
        var vertical = segments.Where(segment => !segment.Horizontal).ToArray();
        if (horizontal.Length < 2 || vertical.Length < 2) return [];
        var parent = Enumerable.Range(0, horizontal.Length + vertical.Length).ToArray();

        for (var h = 0; h < horizontal.Length; h++)
        for (var v = 0; v < vertical.Length; v++)
            if (vertical[v].Coordinate >= horizontal[h].Start - 0.004 &&
                vertical[v].Coordinate <= horizontal[h].End + 0.004 &&
                horizontal[h].Coordinate >= vertical[v].Start - 0.004 &&
                horizontal[h].Coordinate <= vertical[v].End + 0.004)
                Union(h, horizontal.Length + v);

        var components = new Dictionary<int, (List<LineSegment> H, List<LineSegment> V)>();
        for (var i = 0; i < horizontal.Length; i++) Add(Find(i), horizontal[i], true);
        for (var i = 0; i < vertical.Length; i++) Add(Find(horizontal.Length + i), vertical[i], false);
        var tables = new List<ExcelTable>();
        foreach (var component in components.Values)
        {
            if (component.H.Count < 2 || component.V.Count < 2) continue;
            var xs = Cluster(component.V.Select(line => line.Coordinate), 0.004).Order().ToArray();
            var ys = Cluster(component.H.Select(line => line.Coordinate), 0.004).Order().ToArray();
            if (xs.Length < 2 || ys.Length < 2) continue;
            var width = xs[^1] - xs[0];
            var height = ys[^1] - ys[0];
            if (width < 0.12 || height < 0.018 || width * height < 0.006) continue;
            xs = xs.Where(x => component.V.Any(line => Math.Abs(line.Coordinate - x) <= 0.005 &&
                line.End - line.Start >= height * 0.08)).ToArray();
            ys = ys.Where(y => component.H.Any(line => Math.Abs(line.Coordinate - y) <= 0.005 &&
                line.End - line.Start >= width * 0.28)).ToArray();
            if (xs.Length < 2 || ys.Length < 2) continue;
            tables.Add(new ExcelTable(xs[0], ys[0], xs[^1] - xs[0], ys[^1] - ys[0], xs, ys));
        }
        return tables;

        int Find(int value)
        {
            while (parent[value] != value)
            {
                parent[value] = parent[parent[value]];
                value = parent[value];
            }
            return value;
        }

        void Union(int first, int second)
        {
            var a = Find(first);
            var b = Find(second);
            if (a != b) parent[b] = a;
        }

        void Add(int root, LineSegment line, bool isHorizontal)
        {
            if (!components.TryGetValue(root, out var value)) value = ([], []);
            if (isHorizontal) value.H.Add(line); else value.V.Add(line);
            components[root] = value;
        }
    }

    private static IReadOnlyList<ExcelTable> RemoveDuplicates(IEnumerable<ExcelTable> source)
    {
        var result = new List<ExcelTable>();
        foreach (var table in source.OrderByDescending(table => table.Width * table.Height))
        {
            if (result.Any(existing => Overlap(existing, table) > table.Width * table.Height * 0.84)) continue;
            result.Add(table);
        }
        return result.OrderBy(table => table.Y).ThenBy(table => table.X).ToArray();
    }

    private static IReadOnlyList<LineSegment> MergeSegments(IEnumerable<LineSegment> source, double tolerance)
    {
        var result = new List<LineSegment>();
        foreach (var segment in source.OrderBy(segment => segment.Horizontal).ThenBy(segment => segment.Coordinate))
        {
            var index = result.FindLastIndex(candidate => candidate.Horizontal == segment.Horizontal &&
                Math.Abs(candidate.Coordinate - segment.Coordinate) <= tolerance &&
                Math.Min(candidate.End, segment.End) >= Math.Max(candidate.Start, segment.Start) - tolerance * 3);
            if (index < 0) { result.Add(segment); continue; }
            var match = result[index];
            result[index] = new LineSegment(segment.Horizontal, (match.Coordinate + segment.Coordinate) / 2,
                Math.Min(match.Start, segment.Start), Math.Max(match.End, segment.End));
        }
        return result;
    }

    private static IReadOnlyList<double> Cluster(IEnumerable<double> source, double tolerance)
    {
        var groups = new List<List<double>>();
        foreach (var value in source.Order())
        {
            var group = groups.LastOrDefault(candidate => Math.Abs(candidate.Average() - value) <= tolerance);
            if (group is null) { group = []; groups.Add(group); }
            group.Add(value);
        }
        return groups.Select(group => group.Average()).ToArray();
    }

    private static bool IsDark(RenderedPage page, int x, int y)
    {
        var offset = y * page.Stride + x * 4;
        var alpha = page.Pixels[offset + 3];
        if (alpha < 64) return false;
        var luminance = (page.Pixels[offset + 2] * 299 + page.Pixels[offset + 1] * 587 +
                         page.Pixels[offset] * 114) / 1000;
        return luminance < 105;
    }

    private static double Overlap(ExcelTable a, ExcelTable b)
    {
        var width = Math.Max(0, Math.Min(a.X + a.Width, b.X + b.Width) - Math.Max(a.X, b.X));
        var height = Math.Max(0, Math.Min(a.Y + a.Height, b.Y + b.Height) - Math.Max(a.Y, b.Y));
        return width * height;
    }
}
