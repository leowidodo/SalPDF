// Copyright (C) 2026 Leo R Widodo
// SPDX-License-Identifier: AGPL-3.0-or-later

using SalPDF.Conversion.Exact.Excel;

namespace SalPDF.Conversion.Epub;

/// <summary>A figure of a page as fractions of it, with the words drawn in it.</summary>
internal sealed record BookFigure(double X, double Y, double Width, double Height, IReadOnlyList<ExcelText> Words);

/// <summary>
/// Finds the figures of a page whole: photos, and drawings made of shapes (charts, diagrams) with their axes and labels.
/// Shapes that stand close together are one figure. Not a figure: a frame or a coloured area behind text, the fill of
/// table cells, and anything with running text in it, which stays text.
/// </summary>
internal static class BookFigures
{
    private sealed class Cluster(double left, double top, double right, double bottom)
    {
        public double Left = left, Top = top, Right = right, Bottom = bottom;
        public int Photos, Shapes, Frames, Bars;

        public bool Near(Cluster other, double gap) => other.Left < Right + gap && other.Right > Left - gap && other.Top < Bottom + gap && other.Bottom > Top - gap;

        public void Add(Cluster other)
        {
            (Left, Top) = (Math.Min(Left, other.Left), Math.Min(Top, other.Top));
            (Right, Bottom) = (Math.Max(Right, other.Right), Math.Max(Bottom, other.Bottom));
            (Photos, Shapes, Frames, Bars) = (Photos + other.Photos, Shapes + other.Shapes, Frames + other.Frames, Bars + other.Bars);
        }
    }

    /// <param name="photos">The pictures placed on the page, as fractions of it.</param>
    public static IReadOnlyList<BookFigure> Find(ExcelPageLayout layout, IReadOnlyList<ExcelText> words, IReadOnlyList<(double X, double Y, double Width, double Height)> photos)
    {
        ArgumentNullException.ThrowIfNull(layout);
        ArgumentNullException.ThrowIfNull(words);
        ArgumentNullException.ThrowIfNull(photos);
        double width = layout.Width, height = layout.Height;
        var boxes = words.Select(word => (Word: word, X: (word.X + word.Width / 2) * width, Y: (word.Y + word.Height / 2) * height)).ToList();
        int Inside(double left, double top, double right, double bottom) => boxes.Count(word => word.X > left && word.X < right && word.Y > top && word.Y < bottom);

        var clusters = new List<Cluster>();
        foreach (var photo in photos)
        {
            var cluster = new Cluster(Math.Max(0, photo.X * width), Math.Max(0, photo.Y * height),
                Math.Min(width, (photo.X + photo.Width) * width), Math.Min(height, (photo.Y + photo.Height) * height)) { Photos = 1 };
            // A hair line or a texture behind the whole page.
            if (cluster.Right - cluster.Left < 6 || cluster.Bottom - cluster.Top < 6) continue;
            if ((cluster.Right - cluster.Left) * (cluster.Bottom - cluster.Top) > 0.72 * width * height && words.Count > 30) continue;
            clusters.Add(cluster);
        }
        foreach (var drawing in layout.Drawings)
        {
            var cluster = new Cluster(drawing.X * width, drawing.Y * height, (drawing.X + drawing.Width) * width, (drawing.Y + drawing.Height) * height);
            double w = cluster.Right - cluster.Left, h = cluster.Bottom - cluster.Top;
            if (w * h > 0.6 * width * height) continue;
            var holds = Inside(cluster.Left, cluster.Top, cluster.Right, cluster.Bottom);
            if (holds > 0) cluster.Frames = 1;
            else if (drawing.Curved) cluster.Shapes = 1;
            else if (drawing.Filled && w > 2.2 && h > 2.2) cluster.Bars = 1;
            else continue;
            clusters.Add(cluster);
        }
        Merge(clusters, 10);

        var figures = new List<BookFigure>();
        foreach (var cluster in clusters)
        {
            if (cluster.Photos == 0)
            {
                // A frame around text, a table with coloured cells, a bar beside a paragraph.
                if (cluster.Shapes == 0 && (cluster.Bars < 3 || cluster.Frames >= cluster.Bars)) continue;
                if (cluster.Shapes > 0 && cluster.Frames > 0 && cluster.Shapes + cluster.Frames < 4) continue;
                // Axes and grid lines that run through the drawing belong to it.
                var grown = new Cluster(cluster.Left, cluster.Top, cluster.Right, cluster.Bottom);
                foreach (var line in layout.Rulings)
                {
                    var part = line.Horizontal
                        ? new Cluster(line.Start * width, line.Coordinate * height, line.End * width, line.Coordinate * height)
                        : new Cluster(line.Coordinate * width, line.Start * height, line.Coordinate * width, line.End * height);
                    if (part.Near(cluster, 4)) grown.Add(part);
                }
                // The lines of a table around a small drawing reach much further.
                if (Area(grown) <= 3 * Area(cluster) + 400) cluster.Add(grown);
            }
            if (cluster.Right - cluster.Left < 14 || cluster.Bottom - cluster.Top < 14) continue;
            var inside = boxes.Where(word => word.X > cluster.Left && word.X < cluster.Right && word.Y > cluster.Top && word.Y < cluster.Bottom).Select(word => word.Word).ToList();
            if (HasProse(inside, width, height))
            {
                // Text on a photo stays text, and the photo goes with it as it looks without; a drawing behind text is decoration.
                if (cluster.Photos > 0) figures.Add(new BookFigure(cluster.Left / width, cluster.Top / height,
                    (cluster.Right - cluster.Left) / width, (cluster.Bottom - cluster.Top) / height, []));
                continue;
            }
            if (cluster.Photos == 0) AddLabels(cluster, inside, words, width, height);
            figures.Add(new BookFigure(Math.Max(0, cluster.Left / width), Math.Max(0, cluster.Top / height),
                Math.Min(width, cluster.Right) / width - Math.Max(0, cluster.Left / width), Math.Min(height, cluster.Bottom) / height - Math.Max(0, cluster.Top / height), inside));
        }
        return figures;

        static double Area(Cluster cluster) => (cluster.Right - cluster.Left) * (cluster.Bottom - cluster.Top);
    }

    private static void Merge(List<Cluster> clusters, double gap)
    {
        for (var changed = true; changed;)
        {
            changed = false;
            for (var i = 0; i < clusters.Count; i++)
                for (var j = clusters.Count - 1; j > i; j--)
                {
                    // Two photos side by side stay two; tiles of one photo touch.
                    var near = clusters[i].Photos > 0 || clusters[j].Photos > 0 ? 1.0 : gap;
                    if (!clusters[i].Near(clusters[j], near)) continue;
                    clusters[i].Add(clusters[j]);
                    clusters.RemoveAt(j);
                    changed = true;
                }
        }
    }

    /// <summary>The numbers beside an axis and the names under it: short texts close to the drawing that are no line of text
    /// of the page.</summary>
    private static void AddLabels(Cluster cluster, List<ExcelText> inside, IReadOnlyList<ExcelText> words, double width, double height)
    {
        var taken = inside.ToHashSet<ExcelText>(ReferenceEqualityComparer.Instance);
        foreach (var row in Rows(words.Where(word => !taken.Contains(word)), height))
        {
            double size = row[0].FontSize, left = row[0].X * width, right = (row[^1].X + row[^1].Width) * width;
            double top = row.Min(word => word.Y) * height, bottom = row.Max(word => word.Y + word.Height) * height;
            if (top > cluster.Bottom + size || bottom < cluster.Top - size || left > cluster.Right + 6 * size || right < cluster.Left - 6 * size) continue;
            var text = string.Join(' ', row.Select(word => word.Text));
            if (BookBuilder.IsCaption(text)) continue;
            var gaps = row.Zip(row.Skip(1), (a, b) => (b.X - a.X - a.Width) * width).ToList();
            var spread = gaps.Count > 0 && gaps.Average() > 1.2 * size;
            if (!spread && (row.Count > 4 || text.Length > 24)) continue;
            // Only what lies beside or under the drawing, within its width or a label's length from it.
            if (left < cluster.Left - 6 * size || right > cluster.Right + 6 * size) continue;
            inside.AddRange(row);
            cluster.Add(new Cluster(left, top, right, bottom));
        }
    }

    /// <summary>Running text: several lines of words that follow each other closely.</summary>
    private static bool HasProse(List<ExcelText> words, double width, double height)
    {
        if (words.Count < 20) return false;
        return Rows(words, height).Count(row => row.Zip(row.Skip(1), (a, b) => (b.X - a.X - a.Width) * width < 0.9 * a.FontSize).Count(close => close) >= 6) >= 3;
    }

    /// <summary>The words of each line of the page, across its whole width, from left to right.</summary>
    internal static List<List<ExcelText>> Rows(IEnumerable<ExcelText> words, double height)
    {
        var rows = new List<List<ExcelText>>();
        foreach (var word in words.OrderBy(word => word.Y + word.Height / 2))
        {
            if (rows.Count > 0 && Math.Abs(rows[^1][0].Y + rows[^1][0].Height / 2 - word.Y - word.Height / 2) * height < 0.4 * word.FontSize) rows[^1].Add(word);
            else rows.Add([word]);
        }
        foreach (var row in rows) row.Sort((a, b) => a.X.CompareTo(b.X));
        return rows;
    }
}
