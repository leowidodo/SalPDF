// Copyright (C) 2026 Leo R Widodo
// SPDX-License-Identifier: AGPL-3.0-or-later
// Ported from SalPDF 0.28.0 (Conversion/NativeWordPage.cs): the "Exact" conversion. Parsing via PdfPig/PDFsharp, rendering via IPdfEngine (ADR-0002).

using PdfSharp.Pdf.IO;
using UglyToad.PdfPig.Content;
using UglyToad.PdfPig.Graphics.Operations.TextShowing;
using UglyToad.PdfPig.Graphics.Operations.TextState;

using SalPDF.Conversion.Exact.Support;

namespace SalPDF.Conversion.Exact;

internal sealed partial class PdfConversionService
{
    // Browser-generated PDFs can use a reflected Type 3 font whose extracted box ends at
    // the baseline. Erasing that box leaves visible letters in the page background.
    private ConversionPage? TryCreateNativeWordPage(string snapshot, int index, Page page, IReadOnlyList<Word> words)
    {
        if (page.Rotation.Value != 0 || page.NumberOfImages != 0 || words.Count == 0) return null;
        var rules = FindCellRules(page);
        var hasReflectedText = words.Any(w => w.FontName == "Type3" &&
            w.BoundingBox.Top <= w.Letters[0].StartBaseLine.Y + .25);
        if (rules.Count < 3 && !hasReflectedText) return null;
        // Drop only ordinary text painting. Forms, optional content, images containing text,
        // rotated lettering and text clipping need the existing composite reconstruction.
        if (page.GetAnnotations().Any() || page.Letters.Any(l => (int)l.RenderingMode > 2 ||
            Math.Abs(l.StartBaseLine.Y - l.EndBaseLine.Y) > .01 || l.EndBaseLine.X < l.StartBaseLine.X) ||
            page.Operations.Any(op => op.Operator is "Do" or "BI" or "ID" or "Tr" or "sh" or "TJ" or "'" or "\""))
            return null;
        using var input = PdfReader.Open(snapshot, PdfDocumentOpenMode.Import);
        using var artwork = new PdfSharp.Pdf.PdfDocument();
        var background = artwork.AddPage(input.Pages[index]);
        var fonts = background.Resources.Elements.GetDictionary("/Font");
        using var stream = new MemoryStream();
        var faces = new Dictionary<Letter, string>(ReferenceEqualityComparer.Instance);
        int cursor = 0;
        string face = "";
        bool inText = false;
        foreach (var op in page.Operations)
        {
            if (op.Operator == "BT") inText = true;
            if (op is SetFontAndSize select)
            {
                var font = fonts?.Elements.GetDictionary("/" + select.Font.Data);
                if (font == null || font.Elements.GetName("/Subtype") is not ("/Type1" or "/TrueType" or "/Type3")) return null;
                face = font.Elements.GetDictionary("/FontDescriptor")?.Elements.GetName("/FontName") ??
                    font.Elements.GetName("/BaseFont");
            }
            if (op is ShowText show)
            {
                int count = show.Bytes.IsEmpty ? show.Text?.Length ?? 0 : show.Bytes.Length;
                if (!inText || cursor + count > page.Letters.Count) return null;
                for (int i = 0; i < count; i++) faces[page.Letters[cursor++]] = face;
            }
            // Marked-content wrappers within a text object (e.g. ActualText for a ligature)
            // concern only the removed letters. Keep graphics-state changes inside BT/ET.
            else if (op.Operator is "BMC" or "BDC" or "EMC")
            {
                if (!inText) return null;
            }
            else op.Write(stream);
            if (op.Operator == "ET") inText = false;
        }
        if (cursor != page.Letters.Count || inText) return null;
        var text = words.Select(w =>
        {
            var first = w.Letters[0];
            var item = CreateConversionText(w, page.Width, page.Height);
            var size = first.PointSize;
            var baseline = 1 - first.StartBaseLine.Y / page.Height;
            var name = faces[first];
            return item with { Y = baseline - .88 * size / page.Height, Height = size / page.Height,
                X = first.StartBaseLine.X / page.Width, Width = (w.Letters[^1].EndBaseLine.X - first.StartBaseLine.X) / page.Width,
                Baseline = baseline, FontSize = size, FontFamily = NormalizeFontFamily(name),
                Bold = name.Contains("Bold", StringComparison.OrdinalIgnoreCase),
                Italic = name.Contains("Italic", StringComparison.OrdinalIgnoreCase) || name.Contains("Oblique", StringComparison.OrdinalIgnoreCase)
            };
        }).ToArray();
        var tables = TablesFromCellRules(rules, text, page.Width, page.Height);
        if (tables.Count == 0 && !hasReflectedText) return null;
        var inCells = tables.SelectMany(t => t.Cells).SelectMany(c => c.Text).ToHashSet();
        background.Contents.Elements.Clear();
        background.Contents.AppendContent().CreateStream(stream.ToArray());
        var path = Path.Combine(Path.GetTempPath(), $"SalPDF-word-art-{Guid.NewGuid():N}.pdf");
        try
        {
            artwork.Save(path);
            var render = _renderer.Render(new PageReference(path, 0), 1800);
            return new ConversionPage(page.Width, page.Height, PngEncoder.EncodeOpaque(render, 0),
                [], text.Where(w => !inCells.Contains(w)).ToArray(), [], tables, []);
        }
        finally
        {
            _renderer.Release(path);
            File.Delete(path);
        }
    }

    private sealed record CellRule(double Y, double[] Edges);

    // HTML print engines often paint one thin rectangle under each cell. The repeated
    // endpoints identify column boundaries even on tables without vertical borders.
    private static List<CellRule> FindCellRules(Page page)
    {
        var strips = page.Paths.Where(p => p.IsFilled && !p.IsClipping).Select(p => p.GetBoundingRectangle())
            .Where(b => b.HasValue && b.Value.Height is > 0 and <= 1.5 && b.Value.Width > 8)
            .Select(b => b!.Value).GroupBy(b => Math.Round(page.Height - b.Top, 1));
        var rules = new List<CellRule>();
        foreach (var row in strips.OrderBy(g => g.Key))
        {
            var cells = row.OrderBy(b => b.Left).ToArray();
            if (cells.Length < 2 || cells.Zip(cells.Skip(1)).Any(pair => Math.Abs(pair.First.Right - pair.Second.Left) > 1)) continue;
            rules.Add(new CellRule(row.Key, cells.Select(b => b.Left).Append(cells[^1].Right).ToArray()));
        }
        return rules;
    }

    private static List<ConversionTable> TablesFromCellRules(List<CellRule> rules, ConversionText[] words,
        double width, double height)
    {
        var tables = new List<ConversionTable>();
        for (int start = 0; start + 2 < rules.Count;)
        {
            var edges = rules[start].Edges;
            int end = start + 1;
            while (end < rules.Count && rules[end].Edges.Length == edges.Length &&
                edges.Zip(rules[end].Edges).All(pair => Math.Abs(pair.First - pair.Second) <= 1) &&
                rules[end].Y - rules[end - 1].Y <= 96) end++;
            if (end - start >= 3)
            {
                var bottoms = rules.GetRange(start, end - start).Select(r => r.Y).ToArray();
                var top = Math.Max(0, bottoms[0] - (bottoms[1] - bottoms[0]));
                var bounds = bottoms.Prepend(top).ToArray();
                var cells = new List<ConversionTableCell>();
                for (int r = 0; r < bottoms.Length; r++)
                for (int c = 0; c + 1 < edges.Length; c++)
                {
                    var content = words.Where(w => w.Baseline * height > bounds[r] && w.Baseline * height <= bounds[r + 1] &&
                        (w.X + w.Width / 2) * width >= edges[c] && (w.X + w.Width / 2) * width < edges[c + 1]).ToArray();
                    cells.Add(new ConversionTableCell(r, c, 1, content));
                }
                if (cells.Where(c => c.Text.Count > 0).Select(c => c.Row).Distinct().Count() == bottoms.Length)
                    tables.Add(new ConversionTable(edges[0] / width, top / height, (edges[^1] - edges[0]) / width,
                        (bottoms[^1] - top) / height, edges.Zip(edges.Skip(1), (a,b) => b-a).ToArray(),
                        bounds.Zip(bounds.Skip(1), (a,b) => b-a).ToArray(), cells, false, true, true));
            }
            start = end;
        }
        return tables;
    }
}

