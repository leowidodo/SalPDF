// Copyright (C) 2026 Leo R Widodo
// SPDX-License-Identifier: AGPL-3.0-or-later
// Frozen copy of SalPDF 0.28.0 (Core/PdfRenderService.cs); see tools/SalPDF.LegacyBaseline/README.md. Do not change behaviour.

using Docnet.Core;
using Docnet.Core.Models;
using SalPDF.Legacy.Core.Models;

namespace SalPDF.Legacy.Core;

public sealed class PdfRenderService
{
    // PDFium is process-global and is not safe to enter concurrently through Docnet.
    // A cancellation-aware gate also prevents obsolete page requests from building an
    // unbounded native render queue when the user scrolls or opens another document.
    private static readonly SemaphoreSlim RenderGate = new(1, 1);

    public RenderedPage Render(PageReference page, int targetWidth) =>
        Render(page, targetWidth, CancellationToken.None);

    public RenderedPage Render(PageReference page, int targetWidth, CancellationToken cancellationToken)
    {
        if (targetWidth < 32) throw new ArgumentOutOfRangeException(nameof(targetWidth));
        if (targetWidth > 6000) throw new ArgumentOutOfRangeException(nameof(targetWidth));
        cancellationToken.ThrowIfCancellationRequested();
        RenderGate.Wait(cancellationToken);
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            using var reader = string.IsNullOrEmpty(page.SourcePassword)
                ? DocLib.Instance.GetDocReader(page.SourcePath, new PageDimensions(targetWidth, targetWidth * 2))
                : DocLib.Instance.GetDocReader(page.SourcePath, page.SourcePassword, new PageDimensions(targetWidth, targetWidth * 2));
            using var pageReader = reader.GetPageReader(page.SourcePageIndex);
            var width = pageReader.GetPageWidth();
            var height = pageReader.GetPageHeight();
            if (width <= 0 || height <= 0 || width > 12000 || height > 12000)
                throw new InvalidDataException($"PDFium returned invalid page dimensions: {width} x {height}.");
            // PDFium does not paint annotations by default. Stamps, signatures and review
            // graphics would therefore disappear from previews and converted documents.
            var pixels = pageReader.GetImage(RenderFlags.RenderAnnotations);
            var expectedLength = checked(width * height * 4);
            if (pixels.Length < expectedLength)
                throw new InvalidDataException("PDFium returned an incomplete page bitmap.");
            cancellationToken.ThrowIfCancellationRequested();
            return new RenderedPage(pixels, width, height, width * 4);
        }
        finally { RenderGate.Release(); }
    }

    public static async Task WaitForIdleAsync(CancellationToken cancellationToken = default)
    {
        await RenderGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        RenderGate.Release();
    }
}
