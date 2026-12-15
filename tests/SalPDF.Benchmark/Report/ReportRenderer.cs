// Copyright (C) 2026 Leo R Widodo
// SPDX-License-Identifier: AGPL-3.0-or-later

using SalPDF.Benchmark.Corpus;
using SalPDF.Benchmark.Readers;
using SalPDF.Benchmark.Scoring;
using SalPDF.Engine;

namespace SalPDF.Benchmark.Report;

/// <summary>One image of a comparison row. <see cref="Path"/> is relative to the report folder, with forward slashes.</summary>
public sealed record RenderPanel(string Caption, string Path);

public sealed record RenderPage(int Page, IReadOnlyList<RenderPanel> Panels);

/// <summary>The side-by-side renders of one document × format (plan §10.6).</summary>
public sealed record RenderSet(string DocumentId, string Format, string Kind, IReadOnlyList<RenderPage> Pages, string? Note = null);

/// <summary>A document × format to draw, with the gate's verdict on it (improved, regressed, new, …).</summary>
public sealed record RenderSubject(string DocumentId, string Format, string Kind);

/// <summary>
/// Draws, per page, the source PDF next to the layout blocks of the golden, SalPDF 0.28 (Office formats), the baseline
/// run (when the base branch was run too), the current run, and a diff heatmap of the blocks: magenta where only the
/// reference (baseline, else golden) has a block, blue where only the current run has one. Blocks are drawn on the faded
/// source page, so a reviewer sees where text was lost, split or merged without opening the output.
/// </summary>
public sealed class ReportRenderer(IPdfEngine engine, string reportDirectory, double dpi = 72, int maxPages = 5)
{
    public const string RendersFolder = "renders";

    private static readonly Rgb ParagraphColor = new(0x1c, 0x7e, 0xd6);
    private static readonly Rgb TableColor = new(0x2f, 0x9e, 0x44);
    private static readonly Rgb ImageColor = new(0xf0, 0x8c, 0x00);
    private static readonly Rgb OnlyReference = new(0xd6, 0x33, 0x6c);
    private static readonly Rgb OnlyNow = new(0x1c, 0x7e, 0xd6);

    public IReadOnlyList<RenderSet> Render(IEnumerable<RenderSubject> subjects, IReadOnlyList<CorpusDocument> corpus, string outputsRoot,
        string? baseOutputsRoot, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(subjects);
        ArgumentNullException.ThrowIfNull(corpus);
        var sets = new List<RenderSet>();
        foreach (var group in subjects.GroupBy(s => s.DocumentId, StringComparer.Ordinal).OrderBy(g => g.Key, StringComparer.Ordinal))
        {
            var document = corpus.FirstOrDefault(d => d.Id == group.Key);
            if (document is null)
            {
                sets.AddRange(group.Select(s => new RenderSet(s.DocumentId, s.Format, s.Kind, [], "Not in the corpus any more.")));
                continue;
            }
            sets.AddRange(RenderDocument(document, [.. group.OrderBy(s => s.Format, StringComparer.Ordinal)], outputsRoot, baseOutputsRoot, cancellationToken));
        }
        return sets;
    }

    private List<RenderSet> RenderDocument(CorpusDocument document, IReadOnlyList<RenderSubject> subjects, string outputsRoot, string? baseOutputsRoot,
        CancellationToken cancellationToken)
    {
        var golden = CorpusStore.ReadGolden(document);
        // An e-book is drawn as the benchmark lays it out, so its pages line up with the PDF made of it.
        using var pdf = Converters.EbookPdfConverter.Takes(document.SourcePath)
            ? engine.Open(document.SourcePath, null, Converters.EbookPdfConverter.Layout)
            : engine.Open(document.SourcePath);
        var pageCount = Math.Min(pdf.PageCount, maxPages);
        var docFolder = $"{RendersFolder}/{document.Category}/{Path.GetFileName(document.Directory)}";
        var sources = new Canvas[pageCount];
        for (var p = 0; p < pageCount; p++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            sources[p] = Canvas.FromBitmap(pdf.Render(p, dpi, cancellationToken));
            Save($"{docFolder}/p{p + 1}-source.png", sources[p]);
            Save($"{docFolder}/p{p + 1}-golden.png", Boxes(sources[p], Page(golden, p)));
        }

        var sets = new List<RenderSet>();
        foreach (var subject in subjects)
        {
            var now = ReadCandidate(outputsRoot, subject);
            var baseline = baseOutputsRoot is null ? null : ReadCandidate(baseOutputsRoot, subject);
            var legacy = ReadLegacy(document, subject.Format);
            var folder = $"{docFolder}/{subject.Format}";
            var pages = new List<RenderPage>();
            for (var p = 0; p < pageCount; p++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var panels = new List<RenderPanel> { new("Source", $"{docFolder}/p{p + 1}-source.png"), new("Golden", $"{docFolder}/p{p + 1}-golden.png") };
                if (legacy?.Layout is not null) panels.Add(Panel("SalPDF 0.28", $"{folder}/p{p + 1}-legacy.png", Boxes(sources[p], Page(legacy, p))));
                if (baseline?.Layout is not null) panels.Add(Panel("Baseline", $"{folder}/p{p + 1}-baseline.png", Boxes(sources[p], Page(baseline, p))));
                if (now?.Layout is not null)
                {
                    panels.Add(Panel("Now", $"{folder}/p{p + 1}-now.png", Boxes(sources[p], Page(now, p))));
                    var fromBaseline = baseline?.Layout is not null;
                    panels.Add(Panel(fromBaseline ? "Diff baseline → now" : "Diff golden → now", $"{folder}/p{p + 1}-diff.png",
                        Diff(sources[p], Page(fromBaseline ? baseline! : golden, p), Page(now, p))));
                }
                pages.Add(new RenderPage(p + 1, panels));
            }
            var notes = new List<string>();
            if (now is null) notes.Add("No output of this run (conversion failed or format not run).");
            else if (now.Layout is null) notes.Add("This format has no layout to draw.");
            if (baseOutputsRoot is not null && baseline is null) notes.Add("No output of the base-branch run for this document.");
            if (pdf.PageCount > pageCount) notes.Add($"First {pageCount} of {pdf.PageCount} pages.");
            sets.Add(new RenderSet(subject.DocumentId, subject.Format, subject.Kind, pages, notes.Count == 0 ? null : string.Join(" ", notes)));
        }
        return sets;
    }

    private RenderPanel Panel(string caption, string path, Canvas canvas)
    {
        Save(path, canvas);
        return new RenderPanel(caption, path);
    }

    private void Save(string relativePath, Canvas canvas) => PngWriter.Write(Path.Combine(reportDirectory, relativePath), canvas);

    private static BenchDocument? ReadCandidate(string outputsRoot, RenderSubject subject)
    {
        var folder = Path.Combine(BenchmarkRunner.OutputFolder(outputsRoot, subject.DocumentId, subject.Format), BenchmarkRunner.CandidateFolder);
        return File.Exists(Path.Combine(folder, "text.txt")) ? CorpusStore.ReadBench(folder) : null;
    }

    private static BenchDocument? ReadLegacy(CorpusDocument document, string format)
    {
        var path = Path.Combine(document.Directory, "legacy", $"output.{format}");
        return OfficeReader.Formats.Contains(format) && File.Exists(path) ? OfficeReader.Read(path) : null;
    }

    private static LayoutPage? Page(BenchDocument document, int index) =>
        document.Layout is { } layout && index < layout.Count ? layout[index] : null;

    /// <summary>The faded source with the page's blocks: translucent fill and an outline, coloured by block type.</summary>
    internal static Canvas Boxes(Canvas source, LayoutPage? page)
    {
        var canvas = source.Clone();
        canvas.Fade(0.6);
        foreach (var (block, rect) in Pixels(page, canvas))
        {
            var color = block.Type switch { BlockType.Table => TableColor, BlockType.Image => ImageColor, _ => ParagraphColor };
            canvas.FillRect(rect, color, 0.18);
            canvas.StrokeRect(rect, color, 2);
        }
        return canvas;
    }

    /// <summary>Block coverage compared pixel by pixel: magenta only in the reference, blue only now, grey in both.</summary>
    internal static Canvas Diff(Canvas source, LayoutPage? reference, LayoutPage? now)
    {
        var canvas = source.Clone();
        canvas.Fade(0.75);
        var referenceMask = Mask(reference, canvas);
        var nowMask = Mask(now, canvas);
        for (var y = 0; y < canvas.Height; y++)
            for (var x = 0; x < canvas.Width; x++)
            {
                var i = y * canvas.Width + x;
                if (referenceMask[i] && nowMask[i]) canvas.Blend(x, y, new Rgb(0x86, 0x8e, 0x96), 0.25);
                else if (referenceMask[i]) canvas.Blend(x, y, OnlyReference, 0.55);
                else if (nowMask[i]) canvas.Blend(x, y, OnlyNow, 0.55);
            }
        return canvas;
    }

    private static bool[] Mask(LayoutPage? page, Canvas canvas)
    {
        var mask = new bool[canvas.Width * canvas.Height];
        foreach (var (_, rect) in Pixels(page, canvas))
        {
            var c = rect.Clip(canvas.Width, canvas.Height);
            for (var y = c.Y; y < c.Bottom; y++) Array.Fill(mask, true, y * canvas.Width + c.X, c.Width);
        }
        return mask;
    }

    /// <summary>Blocks scaled from the layout page's points to the canvas (a converted page may differ in size from the source).</summary>
    private static IEnumerable<(LayoutBlock Block, PixelRect Rect)> Pixels(LayoutPage? page, Canvas canvas)
    {
        if (page is null || page.Width <= 0 || page.Height <= 0) yield break;
        var sx = canvas.Width / page.Width;
        var sy = canvas.Height / page.Height;
        foreach (var b in page.Blocks)
        {
            var x = (int)Math.Floor(b.X * sx);
            var y = (int)Math.Floor(b.Y * sy);
            yield return (b, new PixelRect(x, y, Math.Max(1, (int)Math.Ceiling((b.X + b.Width) * sx) - x), Math.Max(1, (int)Math.Ceiling((b.Y + b.Height) * sy) - y)));
        }
    }
}
