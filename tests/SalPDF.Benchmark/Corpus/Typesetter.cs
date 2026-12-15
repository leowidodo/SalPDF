// Copyright (C) 2026 Leo R Widodo
// SPDX-License-Identifier: AGPL-3.0-or-later

using SalPDF.Benchmark.Scoring;
using SalPDF.Engine;

namespace SalPDF.Benchmark.Corpus;

/// <summary>A piece of text in one face and colour. Runs are separated by a space when set.</summary>
public readonly record struct Run(string Text, CorpusFont Font = CorpusFont.Helvetica, PdfColor? Color = null);

public enum Align { Left, Right, Center }

/// <summary>A table cell of the synthetic corpus; <paramref name="Font"/> applies to the whole cell.</summary>
public sealed record CellSpec(string Text, int ColSpan = 1, CorpusFont Font = CorpusFont.Helvetica);

/// <summary>Returns the advance width in points of a text in a face at a size.</summary>
public delegate double TextMeasure(string text, CorpusFont font, double size);

/// <summary>
/// Sets text into a <see cref="CorpusPdfWriter"/> and records, from the same decisions, the golden output of the
/// document: paragraphs in reading order, a layout block per paragraph / table / image, table structure and the style of
/// every span. The golden is therefore exact by construction. A text box runs from 0.75 em above the first baseline to
/// 0.25 em below the last one.
/// </summary>
public sealed class Typesetter
{
    public const double Ascent = 0.75;
    public const double Descent = 0.25;

    private readonly TextMeasure _measure;
    private readonly List<List<LayoutBlock>> _blocks = [];
    private readonly List<string> _paragraphs = [];
    private readonly List<TextSpan> _spans = [];
    private readonly List<BenchTable> _tables = [];
    private CorpusPdfWriter.Page? _page;

    public Typesetter(TextMeasure measure, double pageWidth = 595, double pageHeight = 842)
    {
        _measure = measure;
        PageWidth = pageWidth;
        PageHeight = pageHeight;
    }

    public CorpusPdfWriter Pdf { get; } = new();

    /// <summary>Sets the text in Times instead of Helvetica (Courier stays).</summary>
    public bool Serif { get; init; }

    private CorpusFont Face(CorpusFont font) => Serif && font < CorpusFont.Courier ? font + (int)CorpusFont.TimesRoman : font;

    public double PageWidth { get; }

    public double PageHeight { get; }

    public int PageIndex => _blocks.Count - 1;

    private CorpusPdfWriter.Page Page => _page ?? throw new InvalidOperationException("Call NewPage first.");

    public void NewPage()
    {
        _page = Pdf.AddPage(PageWidth, PageHeight);
        _blocks.Add([]);
    }

    /// <summary>Height a paragraph would take, without setting it.</summary>
    public double Height(IReadOnlyList<Run> runs, double width, double size, double leading = 1.3) =>
        Height(Lines(runs, width, size).Count, size, leading);

    /// <summary>Sets a paragraph whose box starts at <paramref name="top"/> and returns the box bottom.</summary>
    public double Paragraph(IReadOnlyList<Run> runs, double x, double top, double width, double size,
        Align align = Align.Left, double leading = 1.3) => Set(runs, x, top, width, size, align, leading, addBlock: true);

    public double Paragraph(string text, double x, double top, double width, double size, CorpusFont font = CorpusFont.Helvetica,
        Align align = Align.Left, PdfColor? color = null) => Paragraph([new Run(text, font, color)], x, top, width, size, align);

    /// <summary>Sets a ruled table; cell texts become paragraphs in row-major order. Returns the table bottom.</summary>
    public double Table(IReadOnlyList<IReadOnlyList<CellSpec>> rows, double x, double top, IReadOnlyList<double> columnWidths,
        double size, IReadOnlyList<Align>? columnAligns = null, double padding = 4)
    {
        ArgumentNullException.ThrowIfNull(rows);
        ArgumentNullException.ThrowIfNull(columnWidths);
        var columnX = new double[columnWidths.Count + 1];
        columnX[0] = x;
        for (var c = 0; c < columnWidths.Count; c++) columnX[c + 1] = columnX[c] + columnWidths[c];
        var y = top;
        var benchRows = new List<IReadOnlyList<BenchCell>>();
        Page.Line(x, y, columnX[^1], y);
        foreach (var row in rows)
        {
            if (row.Sum(c => c.ColSpan) != columnWidths.Count) throw new ArgumentException("Row spans do not match the columns.", nameof(rows));
            var rowHeight = 0.0;
            var column = 0;
            foreach (var cell in row)
            {
                var width = columnX[column + cell.ColSpan] - columnX[column] - 2 * padding;
                rowHeight = Math.Max(rowHeight, Height([new Run(cell.Text, cell.Font)], width, size));
                column += cell.ColSpan;
            }
            rowHeight += 2 * padding;
            column = 0;
            Page.Line(x, y, x, y + rowHeight);
            foreach (var cell in row)
            {
                var left = columnX[column];
                var right = columnX[column + cell.ColSpan];
                var align = cell.ColSpan == 1 && columnAligns is not null ? columnAligns[column] : Align.Left;
                Set([new Run(cell.Text, cell.Font)], left + padding, y + padding, right - left - 2 * padding, size, align, 1.3, addBlock: false);
                Page.Line(right, y, right, y + rowHeight);
                column += cell.ColSpan;
            }
            y += rowHeight;
            Page.Line(x, y, columnX[^1], y);
            benchRows.Add([.. row.Select(c => new BenchCell(c.Text, 1, c.ColSpan))]);
        }
        _tables.Add(new BenchTable(PageIndex, benchRows));
        _blocks[PageIndex].Add(Block(BlockType.Table, x, top, columnX[^1] - x, y - top));
        return y;
    }

    public void Image(double x, double top, double width, double height, int seed)
    {
        Page.Image(x, top, width, height, 48, 32, seed);
        _blocks[PageIndex].Add(Block(BlockType.Image, x, top, width, height));
    }

    /// <summary>A decorative rule: drawn, not part of the golden.</summary>
    public void Rule(double x1, double y, double x2, double width = 0.75) => Page.Line(x1, y, x2, y, width);

    public BenchDocument Golden() => new()
    {
        Paragraphs = [.. _paragraphs],
        Layout = [.. _blocks.Select(b => new LayoutPage(PageWidth, PageHeight, [.. b]))],
        Tables = [.. _tables],
        Spans = [.. _spans],
    };

    private static double Height(int lines, double size, double leading) =>
        lines == 0 ? 0 : (Ascent + Descent) * size + (lines - 1) * size * leading;

    private double Set(IReadOnlyList<Run> runs, double x, double top, double width, double size, Align align, double leading, bool addBlock)
    {
        var lines = Lines(runs, width, size);
        if (lines.Count == 0) throw new ArgumentException("A paragraph needs text.", nameof(runs));
        var left = double.MaxValue;
        var right = double.MinValue;
        for (var i = 0; i < lines.Count; i++)
        {
            var baseline = top + Ascent * size + i * size * leading;
            var line = lines[i];
            var lineWidth = LineWidth(line, size);
            var cursor = align switch
            {
                Align.Right => x + width - lineWidth,
                Align.Center => x + (width - lineWidth) / 2,
                _ => x,
            };
            left = Math.Min(left, cursor);
            right = Math.Max(right, cursor + lineWidth);
            // One text object per run of words in the same face and colour; the separating space belongs to the
            // segment before it, so the PDF carries real space characters.
            var start = 0;
            while (start < line.Count)
            {
                var end = start;
                while (end + 1 < line.Count && line[end + 1].Font == line[start].Font && line[end + 1].Color == line[start].Color) end++;
                var text = string.Join(' ', line.Skip(start).Take(end - start + 1).Select(w => w.Text));
                var drawn = end + 1 < line.Count ? text + " " : text;
                Page.Text(drawn, cursor, baseline, line[start].Font, size, line[start].Color);
                _spans.Add(Span(text, line[start].Font, size, line[start].Color));
                cursor += _measure(drawn, line[start].Font, size);
                start = end + 1;
            }
        }
        _paragraphs.Add(string.Join(' ', lines.SelectMany(l => l).Select(w => w.Text)));
        var bottom = top + Height(lines.Count, size, leading);
        if (addBlock) _blocks[PageIndex].Add(Block(BlockType.Paragraph, left, top, right - left, bottom - top));
        return bottom;
    }

    private List<List<Word>> Lines(IReadOnlyList<Run> runs, double width, double size)
    {
        var words = runs.SelectMany(r => r.Text.Split(' ', StringSplitOptions.RemoveEmptyEntries)
            .Select(w => new Word(w, Face(r.Font), r.Color ?? PdfColor.Black))).ToList();
        var lines = new List<List<Word>>();
        var current = new List<Word>();
        foreach (var word in words)
        {
            if (current.Count > 0 && LineWidth([.. current, word], size) > width)
            {
                lines.Add(current);
                current = [];
            }
            current.Add(word);
        }
        if (current.Count > 0) lines.Add(current);
        return lines;
    }

    private double LineWidth(IReadOnlyList<Word> line, double size)
    {
        var width = 0.0;
        for (var i = 0; i < line.Count; i++)
            width += _measure(i + 1 < line.Count ? line[i].Text + " " : line[i].Text, line[i].Font, size);
        return width;
    }

    private static TextSpan Span(string text, CorpusFont font, double size, PdfColor color) => new(
        text,
        font == CorpusFont.Courier ? "Courier" : font >= CorpusFont.TimesRoman ? "Times" : "Helvetica",
        size,
        font is CorpusFont.HelveticaBold or CorpusFont.HelveticaBoldOblique or CorpusFont.TimesBold or CorpusFont.TimesBoldItalic,
        font is CorpusFont.HelveticaOblique or CorpusFont.HelveticaBoldOblique or CorpusFont.TimesItalic or CorpusFont.TimesBoldItalic,
        $"#{color.R:x2}{color.G:x2}{color.B:x2}");

    private static LayoutBlock Block(BlockType type, double x, double y, double width, double height) =>
        new(type, Math.Round(x, 2), Math.Round(y, 2), Math.Round(width, 2), Math.Round(height, 2));

    private readonly record struct Word(string Text, CorpusFont Font, PdfColor Color);
}
