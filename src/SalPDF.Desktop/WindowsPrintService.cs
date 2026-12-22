// Copyright (C) 2026 Leo R Widodo
// SPDX-License-Identifier: AGPL-3.0-or-later

using System.Drawing;
using System.Drawing.Imaging;
using System.Drawing.Printing;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using SalPDF.Engine;
using SalPDF.UI.Services;

namespace SalPDF.Desktop;

/// <summary>
/// Printing through the Windows spooler (decision Q9): each page is rendered by the PDF engine at the printer's
/// resolution (capped) and drawn with <see cref="PrintDocument"/>, one page at a time, so memory stays at one page.
/// </summary>
[SupportedOSPlatform("windows")]
internal sealed class WindowsPrintService(Func<IPdfEngine> createEngine) : IPrintService
{
    /// <summary>Highest render resolution; 300 DPI is sharp on paper and keeps a full A4 page under 35 MB.</summary>
    private const double MaxDpi = 300;

    public bool IsSupported => true;

    public Task<IReadOnlyList<PrinterInfo>> GetPrintersAsync(CancellationToken cancellationToken = default) => Task.Run<IReadOnlyList<PrinterInfo>>(() =>
    {
        var defaultName = new PrinterSettings().PrinterName;
        var printers = new List<PrinterInfo>();
        foreach (string name in PrinterSettings.InstalledPrinters)
            printers.Add(new PrinterInfo(name, string.Equals(name, defaultName, StringComparison.OrdinalIgnoreCase)));
        return printers;
    }, cancellationToken);

    public Task PrintAsync(PrintRequest request, IProgress<double>? progress = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        return Task.Run(() => Print(request, progress, cancellationToken), cancellationToken);
    }

    public bool HasProperties => true;

    public Task<PrinterSetup?> ShowPropertiesAsync(string printerName, PrinterSetup? current, int copies, nint owner) =>
        PrinterProperties.ShowAsync(printerName, current, copies, owner);

    /// <summary>
    /// Uses what was chosen in the driver's window. The orientation follows each page, unless the one chosen differs from
    /// the printer's default: then it was picked on purpose and is returned.
    /// </summary>
    internal static bool? Apply(PrinterSetup setup, PrintDocument document)
    {
        var settings = setup.Settings;
        if (!PrinterProperties.IsValid(settings)) return null;
        var handle = Marshal.AllocHGlobal(settings.Length); // GMEM_FIXED: the handle is the address
        try
        {
            Marshal.Copy(settings, 0, handle, settings.Length);
            document.PrinterSettings.SetHdevmode(handle);
            document.DefaultPageSettings.SetHdevmode(handle);
        }
        finally
        {
            Marshal.FreeHGlobal(handle);
        }
        var landscape = PrinterProperties.IsLandscape(settings);
        return landscape == PrinterProperties.IsLandscape(PrinterProperties.Defaults(document.PrinterSettings.PrinterName)) ? null : landscape;
    }

    private void Print(PrintRequest request, IProgress<double>? progress, CancellationToken cancellationToken)
    {
        using var engine = createEngine();
        using var pdf = engine.Open(request.PdfPath);
        using var printDocument = new PrintDocument
        {
            DocumentName = Path.GetFileName(request.PdfPath),
            PrintController = new StandardPrintController(), // no "Printing page n" window
        };
        printDocument.PrinterSettings.PrinterName = request.PrinterName;
        if (!printDocument.PrinterSettings.IsValid) throw new InvalidOperationException($"Printer not found: {request.PrinterName}");
        var landscape = request.Setup is { } setup ? Apply(setup, printDocument) : null;
        printDocument.PrinterSettings.Copies = (short)Math.Clamp(request.Copies, 1, short.MaxValue);
        printDocument.PrinterSettings.Collate = true;

        var next = 0;
        printDocument.BeginPrint += (_, _) => next = 0;
        printDocument.QueryPageSettings += (_, e) =>
        {
            if (next >= request.Pages.Count) return;
            var size = pdf.GetPageSize(request.Pages[next] - 1);
            e.PageSettings.Landscape = landscape ?? size.Width > size.Height;
        };
        printDocument.PrintPage += (_, e) =>
        {
            if (cancellationToken.IsCancellationRequested)
            {
                e.Cancel = true;
                return;
            }
            var pageIndex = request.Pages[next] - 1;
            DrawPage(e, pdf, pageIndex, request.FitToPage, cancellationToken);
            next++;
            progress?.Report((double)next / request.Pages.Count);
            e.HasMorePages = next < request.Pages.Count;
        };
        printDocument.Print();
        cancellationToken.ThrowIfCancellationRequested();
    }

    private static void DrawPage(PrintPageEventArgs e, IPdfDocument pdf, int pageIndex, bool fit, CancellationToken cancellationToken)
    {
        var graphics = e.Graphics ?? throw new InvalidOperationException("The printer gave no drawing surface.");
        graphics.PageUnit = GraphicsUnit.Display; // 1/100 inch, like the page and margin bounds
        var size = pdf.GetPageSize(pageIndex);
        double width = size.Width / 72 * 100, height = size.Height / 72 * 100;

        // The origin is the printable area's corner (hard margins); paper coordinates start at (-hardX, -hardY).
        var printable = e.PageSettings.PrintableArea;
        RectangleF area = fit
            ? new RectangleF(0, 0, printable.Width, printable.Height)
            : new RectangleF(-e.PageSettings.HardMarginX, -e.PageSettings.HardMarginY, e.PageBounds.Width, e.PageBounds.Height);
        var scale = fit ? Math.Min(area.Width / width, area.Height / height) : 1;
        var target = new RectangleF(
            (float)(area.X + (area.Width - width * scale) / 2),
            (float)(area.Y + (area.Height - height * scale) / 2),
            (float)(width * scale),
            (float)(height * scale));

        var printerDpi = Math.Max(graphics.DpiX, graphics.DpiY);
        var dpi = Math.Min(MaxDpi, Math.Max(72, printerDpi * scale));
        var bitmap = pdf.Render(pageIndex, dpi, cancellationToken);
        var handle = GCHandle.Alloc(bitmap.Pixels, GCHandleType.Pinned);
        try
        {
            using var image = new Bitmap(bitmap.Width, bitmap.Height, bitmap.Stride, PixelFormat.Format32bppRgb, handle.AddrOfPinnedObject());
            graphics.InterpolationMode = System.Drawing.Drawing2D.InterpolationMode.HighQualityBicubic;
            graphics.DrawImage(image, target);
        }
        finally
        {
            handle.Free();
        }
    }
}
