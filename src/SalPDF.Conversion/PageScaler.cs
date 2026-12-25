// Copyright (C) 2026 SalSoftware
// SPDX-License-Identifier: AGPL-3.0-or-later

using PdfSharp.Drawing;
using PdfSharp.Pdf;
using PdfSharp.Pdf.IO;
using SalPDF.Engine;

namespace SalPDF.Conversion;

/// <summary>Makes every page of a PDF larger or smaller, page and content alike, for print systems without a scale of their own.</summary>
public static class PageScaler
{
    /// <param name="scale">1 is the size the pages have.</param>
    public static void Write(IPdfEngine engine, string source, string destination, double scale, CancellationToken cancellationToken = default)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(scale);
        Write(engine, source, destination, _ => scale, cancellationToken);
    }

    /// <param name="scaleOf">The scale of each page, by its index.</param>
    internal static void Write(IPdfEngine engine, string source, string destination, Func<int, double> scaleOf, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(engine);
        // Pages are placed as drawings, which leaves annotations behind: they become part of the page first.
        var flat = destination + ".flat";
        try
        {
            // The drawing of a page knows neither its rotation nor its crop box: both are put on the new page.
            var rotations = new List<int>();
            using (var document = engine.Open(source))
            {
                document.FlattenAnnotations();
                for (var i = 0; i < document.PageCount; i++)
                {
                    rotations.Add(document.GetPageRotation(i));
                    if (rotations[i] != 0) document.SetPageRotation(i, 0);
                }
                document.Save(flat, new PdfSaveOptions());
            }
            using var boxes = PdfReader.Open(flat, PdfDocumentOpenMode.Import);
            using var form = XPdfForm.FromFile(flat);
            using var output = new PdfDocument();
            for (var i = 0; i < form.PageCount; i++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                form.PageIndex = i;
                var scale = scaleOf(i);
                var media = boxes.Pages[i].MediaBox;
                var shown = boxes.Pages[i].Elements.ContainsKey("/CropBox") ? Overlap(boxes.Pages[i].CropBox, media) : media;
                var page = output.AddPage();
                page.Width = XUnit.FromPoint(shown.Width * scale);
                page.Height = XUnit.FromPoint(shown.Height * scale);
                using (var graphics = XGraphics.FromPdfPage(page))
                    graphics.DrawImage(form, (media.X1 - shown.X1) * scale, (shown.Y2 - media.Y2) * scale, media.Width * scale, media.Height * scale);
                page.Rotate = rotations[i];
            }
            output.Save(destination);
        }
        finally
        {
            File.Delete(flat);
        }
    }

    private static PdfRectangle Overlap(PdfRectangle crop, PdfRectangle media)
    {
        double left = Math.Max(crop.X1, media.X1), bottom = Math.Max(crop.Y1, media.Y1);
        double right = Math.Min(crop.X2, media.X2), top = Math.Min(crop.Y2, media.Y2);
        return right > left && top > bottom ? new PdfRectangle(new XPoint(left, bottom), new XPoint(right, top)) : media;
    }
}
