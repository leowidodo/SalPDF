// Copyright (C) 2026 SalSoftware
// SPDX-License-Identifier: AGPL-3.0-or-later

using SalPDF.Core.Editing;
using SalPDF.Engine;

namespace SalPDF.Conversion;

/// <summary>
/// Pictures → PDF: one page for each, exactly as large as the picture, whose data is kept as it is. A scan says how large its
/// paper was; a photo or a screenshot does not, and would become a page more than a metre wide: its page fits A4.
/// </summary>
public static class PicturesToPdf
{
    private const double A4Short = 595.28, A4Long = 841.89, A3Short = A4Long, A3Long = 1190.55;

    /// <summary>What programs assume for a picture that says nothing (72 or 96): no size anybody chose.</summary>
    private const double AssumedDpi = 97;

    private static readonly string[] s_extensions = [".png", ".jpg", ".jpeg", ".bmp", ".tif", ".tiff", ".gif"];

    public static IReadOnlyList<string> Extensions => s_extensions;

    public static bool IsPicture(string path) => s_extensions.Contains(Path.GetExtension(path), StringComparer.OrdinalIgnoreCase);

    /// <summary>As <see cref="PdfComposer.MergeAsync"/>; the pictures among <paramref name="sources"/> get pages of a sensible size.</summary>
    public static async Task MergeAsync(IPdfEngine engine, IReadOnlyList<PdfSource> sources, string destination,
        IProgress<double>? progress = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(engine);
        ArgumentNullException.ThrowIfNull(sources);
        string? work = null;
        try
        {
            var ready = new List<PdfSource>(sources.Count);
            foreach (var source in sources)
            {
                var scales = IsPicture(source.Path) ? await Task.Run(() => Scales(engine, source.Path), cancellationToken).ConfigureAwait(false) : [];
                if (scales.All(scale => scale == 1))
                {
                    ready.Add(source);
                    continue;
                }
                work ??= Directory.CreateTempSubdirectory("SalPDF-pictures-").FullName;
                var (full, fitted) = (Path.Combine(work, $"{ready.Count}-full.pdf"), Path.Combine(work, $"{ready.Count}.pdf"));
                await PdfComposer.MergeAsync(engine, [source], full, null, cancellationToken).ConfigureAwait(false);
                await Task.Run(() => PageScaler.Write(engine, full, fitted, page => scales[page], cancellationToken), cancellationToken).ConfigureAwait(false);
                File.Delete(full);
                ready.Add(new PdfSource(fitted));
            }
            await PdfComposer.MergeAsync(engine, ready, destination, progress, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            try { if (work is not null) Directory.Delete(work, recursive: true); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }

    private static double[] Scales(IPdfEngine engine, string path)
    {
        using var picture = engine.Open(path);
        var tiff = Path.GetExtension(path).StartsWith(".tif", StringComparison.OrdinalIgnoreCase);
        var scales = new double[picture.PageCount];
        for (var page = 0; page < scales.Length; page++)
        {
            var size = picture.GetPageSize(page);
            var pixels = picture.ExtractImages(page).Select(image => Math.Max(image.PixelWidth, image.PixelHeight)).DefaultIfEmpty(0).Max();
            scales[page] = Scale(size.Width, size.Height, pixels, tiff);
        }
        return scales;
    }

    /// <param name="width">Width in points the picture has by its own resolution.</param>
    /// <param name="height">Height in points.</param>
    /// <param name="pixels">Its longer side in pixels.</param>
    /// <param name="scanner">A file of a scanner or a drawing office, where even a very large size is meant.</param>
    internal static double Scale(double width, double height, int pixels, bool scanner)
    {
        var (longer, shorter) = (Math.Max(width, height), Math.Min(width, height));
        if (shorter <= 0) return 1;
        var chosen = pixels / longer * 72 > AssumedDpi;
        if (chosen && scanner) return 1;
        // Cameras write 180, 240 or 300 dpi without meaning a size: beyond A3 it is a photo.
        var (longLimit, shortLimit) = chosen ? (A3Long, A3Short) : (A4Long, A4Short);
        const double Rounding = 1.02;
        if (longer <= longLimit * Rounding && shorter <= shortLimit * Rounding) return 1;
        return Math.Min(A4Long / longer, A4Short / shorter);
    }
}
