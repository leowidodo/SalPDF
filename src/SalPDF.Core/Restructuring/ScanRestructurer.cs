// Copyright (C) 2026 Leo R Widodo
// SPDX-License-Identifier: AGPL-3.0-or-later

using SalPDF.Core.Editing;
using SalPDF.Core.Imaging;
using SalPDF.Core.Reading;
using SalPDF.Engine;

namespace SalPDF.Core.Restructuring;

/// <summary>How scanned pages are rebuilt.</summary>
/// <param name="Ocr">The language files the text is read with.</param>
/// <param name="KeepPictures">Logos, photos, stamps and signatures stay, each as a picture of its own.</param>
/// <param name="OnlyChosenPages">The new file holds only the chosen pages; otherwise the others are copied unchanged.</param>
public sealed record ScanRestructureOptions(OcrOptions Ocr, bool KeepPictures = true, bool OnlyChosenPages = false);

/// <param name="Rebuilt">Pages rebuilt from their scan.</param>
/// <param name="Unchanged">Chosen pages copied as they were: they already have text, or no text could be read on them.</param>
public sealed record ScanRestructureResult(int Rebuilt, int Unchanged);

/// <summary>A page before and after, for the preview. <paramref name="After"/> is null when the page would stay as it is.</summary>
public sealed record ScanRestructurePreview(PdfBitmap Before, PdfBitmap? After);

/// <summary>
/// "Rebuild scan": a new PDF in which scanned pages are native ones. The picture of the page is straightened and read
/// with OCR, and the page is set again: real text in the standard font that looks most like the print, ruled lines,
/// coloured areas, and what cannot be text (logos, stamps, signatures) as small pictures. The scan itself is not kept,
/// so the result is small, sharp and can be edited and converted like any PDF. One page at a time is in memory.
/// </summary>
public static class ScanRestructurer
{
    private const double Dpi = 300;

    /// <summary>On an area darker than this the text is lighter than the area.</summary>
    internal const int DarkGround = 130;

    private static readonly ScanEnhanceOptions Straighten = new(ScanColorMode.Color, CleanBackground: false, Despeckle: false,
        Sharpen: false, Contrast: ScanContrast.Off);

    private static readonly ScanEnhanceOptions ForReading = new(ScanColorMode.Grayscale, Deskew: false, Despeckle: false, Sharpen: false);

    /// <param name="pages">The document as shown (edits, rotation and watermarks are applied first).</param>
    /// <param name="selected">Zero-based indices of the pages to rebuild.</param>
    public static async Task<ScanRestructureResult> RestructureAsync(IPdfEngine engine, IReadOnlyList<PageReference> pages, IReadOnlyCollection<int> selected,
        ScanRestructureOptions options, string destination, IProgress<double>? progress = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(engine);
        ArgumentNullException.ThrowIfNull(pages);
        ArgumentNullException.ThrowIfNull(selected);
        ArgumentNullException.ThrowIfNull(options);
        ArgumentException.ThrowIfNullOrWhiteSpace(destination);
        if (selected.Count == 0) throw new ArgumentException("Choose at least one page.", nameof(selected));
        foreach (var index in selected)
            if ((uint)index >= (uint)pages.Count) throw new ArgumentOutOfRangeException(nameof(selected), index, "Page index is outside the document.");
        var chosen = selected.ToHashSet();
        var used = options.OnlyChosenPages ? pages.Where((_, i) => chosen.Contains(i)).ToArray() : [.. pages];
        if (options.OnlyChosenPages) chosen = [.. Enumerable.Range(0, used.Length)];

        var work = Directory.CreateTempSubdirectory("salpdf-rebuild-").FullName;
        try
        {
            var flat = Path.Combine(work, "source.pdf");
            await PdfComposer.WriteAsync(engine, used, flat, null, null, cancellationToken).ConfigureAwait(false);
            return await Task.Run(() =>
            {
                int rebuilt = 0, unchanged = 0;
                using var source = engine.Open(flat);
                using var output = engine.CreateEmpty();
                for (var i = 0; i < source.PageCount; i++)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    var path = chosen.Contains(i) ? Rebuild(engine, source, i, options, work, cancellationToken) : null;
                    if (path is null)
                    {
                        output.InsertPageFrom(source, i, i);
                        if (chosen.Contains(i)) unchanged++;
                    }
                    else
                    {
                        using (var page = engine.Open(path)) output.InsertPageFrom(page, 0, i);
                        File.Delete(path);
                        rebuilt++;
                    }
                    progress?.Report(0.95 * (i + 1) / source.PageCount);
                }
                foreach (var key in (string[])["Title", "Author", "Subject", "Keywords"])
                    if (source.GetMetadata(key) is { Length: > 0 } value) output.SetMetadata(key, value);
                EbookToPdf.WriteSafely(destination, temporary => output.Save(temporary, new PdfSaveOptions { DeduplicateStreams = true }));
                progress?.Report(1);
                return new ScanRestructureResult(rebuilt, unchanged);
            }, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            Directory.Delete(work, recursive: true);
        }
    }

    /// <summary>One page before and after, at <paramref name="dpi"/>.</summary>
    public static async Task<ScanRestructurePreview> PreviewAsync(IPdfEngine engine, PageReference page, ScanRestructureOptions options, double dpi,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(engine);
        ArgumentNullException.ThrowIfNull(page);
        ArgumentNullException.ThrowIfNull(options);
        var work = Directory.CreateTempSubdirectory("salpdf-rebuild-").FullName;
        try
        {
            var flat = Path.Combine(work, "source.pdf");
            await PdfComposer.WriteAsync(engine, [page], flat, null, null, cancellationToken).ConfigureAwait(false);
            return await Task.Run(() =>
            {
                using var source = engine.Open(flat);
                var before = source.Render(0, dpi, cancellationToken);
                if (Rebuild(engine, source, 0, options, work, cancellationToken) is not { } path) return new ScanRestructurePreview(before, null);
                using var after = engine.Open(path);
                return new ScanRestructurePreview(before, after.Render(0, dpi, cancellationToken));
            }, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            Directory.Delete(work, recursive: true);
        }
    }

    /// <summary>Whether a page is a scan: it has no text, or a picture covers most of it (a scan may carry a hidden layer
    /// of OCR text).</summary>
    public static bool IsScan(IPdfDocument document, int pageIndex)
    {
        ArgumentNullException.ThrowIfNull(document);
        var size = document.GetPageSize(pageIndex);
        if (document.ExtractImages(pageIndex).Any(i => i.Bounds.Width * i.Bounds.Height >= 0.7 * size.Width * size.Height)) return true;
        return !document.ExtractText(pageIndex).Blocks.Any(b => b.Lines.Any(l => l.Text.Any(char.IsLetterOrDigit)));
    }

    /// <summary>Writes the rebuilt page to a file in <paramref name="work"/>; null when the page stays as it is.</summary>
    private static string? Rebuild(IPdfEngine engine, IPdfDocument source, int index, ScanRestructureOptions options, string work,
        CancellationToken cancellationToken)
    {
        if (!IsScan(source, index)) return null;
        var straight = ScanFilter.Enhance(source.Render(index, Dpi, cancellationToken), Straighten, Dpi, cancellationToken);
        var atlas = FontAtlas.Get(engine);
        if (Analyze(engine, straight, source.GetPageSize(index), atlas, options, Path.Combine(work, $"read-{index}.png"), cancellationToken) is not { } page) return null;
        var path = Path.Combine(work, $"page-{index}.pdf");
        using (var file = File.Create(path)) NativePageWriter.Write([page], atlas, file);
        return path;
    }

    /// <summary>The native page for a straightened scan; null when no text can be read on it.</summary>
    private static NativePage? Analyze(IPdfEngine engine, ScanImage straight, PdfSize size, FontAtlas atlas, ScanRestructureOptions options, string picture,
        CancellationToken cancellationToken)
    {
        var page = PageRaster.From(straight, Dpi);
        var (fills, photos) = ShapeFinder.FindAreas(page);
        cancellationToken.ThrowIfCancellationRequested();
        var ink = (bool[])page.Ink.Clone();
        var (rules, lines) = ShapeFinder.TakeRules(page, ink, photos);
        cancellationToken.ThrowIfCancellationRequested();
        var (texts, words) = TextRebuilder.Rebuild(page, Read(engine, straight, page, lines, fills, photos, options.Ocr, picture, cancellationToken),
            atlas, ink, rules, fills, photos);
        if (texts.Count == 0) return null;
        cancellationToken.ThrowIfCancellationRequested();
        var pictures = options.KeepPictures ? Pictures(page, ink, words, fills, photos) : [];
        return new NativePage(size, fills, [.. pictures.Select(p => new NativePicture(page.ToPoints(p), page.Crop(p)))], rules, texts);
    }

    /// <summary>Reads the text, without the ruled lines and photos (the lines of a table are easily taken for letters) and with
    /// coloured areas turned into white paper, so light text on a dark area is read too.</summary>
    private static StructuredTextPage Read(IPdfEngine engine, ScanImage straight, PageRaster page, bool[] lines, List<NativeFill> fills, List<Box> photos,
        OcrOptions ocr, string picture, CancellationToken cancellationToken)
    {
        var clean = ScanFilter.Enhance(straight.ToBitmap(), ForReading, Dpi, cancellationToken);
        foreach (var fill in fills)
        {
            var area = page.ToPixels(fill.Area);
            var ground = Inks.Luma(fill.Color);
            for (var y = area.Top; y < area.Bottom; y++)
                for (var x = area.Left; x < area.Right; x++)
                {
                    var luma = Inks.Luma(page.Color(x, y));
                    var light = ground > DarkGround ? luma * 255 / ground : 255 - Math.Max(0, luma - ground) * 255 / (255 - ground);
                    clean.Pixels[y * page.Width + x] = (byte)(light >= 235 ? 255 : light);
                }
        }
        const int Edge = 2; // the soft edge of a line
        for (var y = 0; y < page.Height; y++)
            for (var x = 0; x < page.Width; x++)
            {
                if (!lines[y * page.Width + x]) continue;
                for (var yy = Math.Max(0, y - Edge); yy <= Math.Min(page.Height - 1, y + Edge); yy++)
                    for (var xx = Math.Max(0, x - Edge); xx <= Math.Min(page.Width - 1, x + Edge); xx++) clean.Pixels[yy * page.Width + xx] = 255;
            }
        foreach (var photo in photos)
            for (var y = photo.Top; y < photo.Bottom; y++) Array.Fill(clean.Pixels, (byte)255, y * page.Width + photo.Left, photo.Width);
        try
        {
            using (var file = File.Create(picture)) PngWriter.Write(clean, Dpi, file);
            using var image = engine.Open(picture);
            return image.RecognizeText(0, ocr with { Dpi = Dpi }, cancellationToken);
        }
        finally
        {
            File.Delete(picture);
        }
    }

    /// <summary>What is left on the page once text, lines and coloured areas are taken away, gathered into pictures.</summary>
    private static List<Box> Pictures(PageRaster page, bool[] ink, List<Box> words, IReadOnlyList<NativeFill> fills, List<Box> photos)
    {
        var text = words.Select(w => w.Grow((int)Math.Round(0.8 * page.Scale))).ToList();
        ink = (bool[])ink.Clone();
        foreach (var fill in fills)
        {
            // The area itself is drawn as such; what is on it is not. On a dark one the ink is what is lighter.
            var area = page.ToPixels(fill.Area);
            var inner = area.Grow(-3);
            var dark = Inks.Luma(fill.Color) <= DarkGround;
            for (var y = Math.Max(0, area.Top - 3); y < Math.Min(page.Height, area.Bottom + 3); y++)
                for (var x = Math.Max(0, area.Left - 3); x < Math.Min(page.Width, area.Right + 3); x++)
                    if (x < inner.Left || y < inner.Top || x >= inner.Right || y >= inner.Bottom) ink[y * page.Width + x] = false;
                    else if (dark) ink[y * page.Width + x] = Inks.Distance(page.Color(x, y), fill.Color) > 50;
        }
        var rim = (int)(0.7 * page.Scale); // what touches the edge is the shadow of the sheet
        // A mark between the words of a line (a dash OCR passed over) is kept even when tiny; elsewhere that is dirt.
        bool InLine(Box mark) => words.Any(w => mark.Top >= w.Top - 2 && mark.Bottom <= w.Bottom + 2 && Math.Min(Math.Abs(mark.Left - w.Right), Math.Abs(w.Left - mark.Right)) <= 1.5 * w.Height);
        var left = PageRaster.Blobs(ink, page.Width, page.Height).Where(b =>
            b.Pixels >= (InLine(b.Box) ? 0.4 : 1.2) * page.Scale * page.Scale
            && !text.Any(t => t.Overlap(b.Box) >= b.Box.Area * 0.5)
            && !(b.Box.Left < rim || b.Box.Top < rim || b.Box.Right > page.Width - rim || b.Box.Bottom > page.Height - rim)).Select(b => b.Box);
        // Parts close together are one picture (the strokes of a signature, the letters of a stamp).
        var groups = photos.Concat(left).ToList();
        var reach = (int)(5 * page.Scale);
        for (var merged = true; merged;)
        {
            merged = false;
            for (var i = 0; i < groups.Count; i++)
                for (var j = groups.Count - 1; j > i; j--)
                    if (groups[i].Grow(reach).Overlap(groups[j]) > 0)
                    {
                        groups[i] = groups[i].Union(groups[j]);
                        groups.RemoveAt(j);
                        merged = true;
                    }
        }
        var smallest = 2 * page.Scale;
        return [.. groups.Where(g => Math.Max(g.Width, g.Height) >= (InLine(g) ? smallest / 4 : smallest) && Math.Min(g.Width, g.Height) >= smallest / 4)
            .Select(g => g.Grow(photos.Contains(g) ? 0 : 2).Clip(page.Width, page.Height)).OrderBy(g => g.Top)];
    }
}
