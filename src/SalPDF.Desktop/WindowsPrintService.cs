// Copyright (C) 2026 SalSoftware
// SPDX-License-Identifier: AGPL-3.0-or-later

using System.Drawing;
using System.Drawing.Imaging;
using System.Drawing.Printing;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using SalPDF.Core.Printing;
using SalPDF.Engine;
using SalPDF.UI.Services;

namespace SalPDF.Desktop;

/// <summary>
/// Printing through the Windows spooler (decision Q9): each page is rendered by the PDF engine at the printer's
/// resolution (capped) and drawn with <see cref="PrintDocument"/>, one page at a time, so memory stays at one page.
/// </summary>
[SupportedOSPlatform("windows")]
internal sealed partial class WindowsPrintService(Func<IPdfEngine> createEngine) : IPrintService
{
    /// <summary>Highest render resolution; 300 DPI is sharp on paper and keeps a full A4 page under 35 MB.</summary>
    private const double MaxDpi = 300;

    /// <summary>Highest number of pixels of one page (160 MB), for pages far larger than the paper.</summary>
    private const double MaxPixels = 40e6;

    /// <summary>Prints into this file instead of asking for one or using paper (tests, with a printer that writes files).</summary>
    internal string? OutputFile { get; init; }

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

    public bool HasSystemDialog => true;

    public Task<SystemPrintChoice?> ShowSystemDialogAsync(SystemPrintStart start, nint owner)
    {
        ArgumentNullException.ThrowIfNull(start);
        return SystemPrintDialog.ShowAsync(start, owner);
    }

    public Task<PrinterPaper?> GetPaperAsync(string printerName, PrinterSetup? setup, CancellationToken cancellationToken = default) => Task.Run(() =>
    {
        using var document = new PrintDocument();
        document.PrinterSettings.PrinterName = printerName;
        if (!document.PrinterSettings.IsValid) return null;
        var landscape = setup is null ? null : Apply(setup, document);
        return new PrinterPaper(Measure(document, landscape: false), Measure(document, landscape: true))
        {
            CanDuplex = document.PrinterSettings.CanDuplex,
            FixedLandscape = landscape,
        };
    }, cancellationToken);

    private static PaperInfo Measure(PrintDocument document, bool landscape)
    {
        var page = (PageSettings)document.DefaultPageSettings.Clone();
        page.Landscape = landscape;
        using var graphics = document.PrinterSettings.CreateMeasurementGraphics(page);
        return PaperOf(graphics);
    }

    /// <summary>
    /// The sheet as the driver sees it, turned with the page. Not from <see cref="PageSettings.PrintableArea"/>: that one is
    /// always upright, so a landscape page was fitted into the area of an upright one.
    /// </summary>
    private static PaperInfo PaperOf(Graphics graphics)
    {
        var device = graphics.GetHdc();
        try
        {
            double x = 72.0 / GetDeviceCaps(device, DotsPerInchX), y = 72.0 / GetDeviceCaps(device, DotsPerInchY);
            return new PaperInfo(GetDeviceCaps(device, PaperWidth) * x, GetDeviceCaps(device, PaperHeight) * y,
                new PdfRect(GetDeviceCaps(device, PrintableLeft) * x, GetDeviceCaps(device, PrintableTop) * y,
                    GetDeviceCaps(device, PrintableWidth) * x, GetDeviceCaps(device, PrintableHeight) * y));
        }
        finally
        {
            graphics.ReleaseHdc(device);
        }
    }

    // GetDeviceCaps: HORZRES, VERTRES, LOGPIXELSX, LOGPIXELSY, PHYSICALWIDTH, PHYSICALHEIGHT, PHYSICALOFFSETX, PHYSICALOFFSETY.
    private const int PrintableWidth = 8, PrintableHeight = 10, DotsPerInchX = 88, DotsPerInchY = 90,
        PaperWidth = 110, PaperHeight = 111, PrintableLeft = 112, PrintableTop = 113;

    [LibraryImport("gdi32.dll")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static partial int GetDeviceCaps(nint device, int index);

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
        printDocument.PrinterSettings.Collate = request.Collate;
        if (request.Sides != PrintSides.Printer)
        {
            printDocument.PrinterSettings.Duplex = request.Sides switch
            {
                PrintSides.LongEdge => Duplex.Vertical,
                PrintSides.ShortEdge => Duplex.Horizontal,
                _ => Duplex.Simplex,
            };
        }
        if (request.Color != PrintColor.Printer) printDocument.DefaultPageSettings.Color = request.Color == PrintColor.Color;
        if (OutputFile is not null)
        {
            printDocument.PrinterSettings.PrintToFile = true;
            printDocument.PrinterSettings.PrintFileName = OutputFile;
        }

        var next = 0;
        printDocument.BeginPrint += (_, _) => next = 0;
        printDocument.QueryPageSettings += (_, e) =>
        {
            if (next >= pdf.PageCount) return;
            var size = pdf.GetPageSize(next);
            e.PageSettings.Landscape = landscape ?? size.Width > size.Height;
        };
        printDocument.PrintPage += (_, e) =>
        {
            if (cancellationToken.IsCancellationRequested)
            {
                e.Cancel = true;
                return;
            }
            DrawPage(e, pdf, next, request, cancellationToken);
            next++;
            progress?.Report((double)next / pdf.PageCount);
            e.HasMorePages = next < pdf.PageCount;
        };
        printDocument.Print();
        cancellationToken.ThrowIfCancellationRequested();
    }

    private static void DrawPage(PrintPageEventArgs e, IPdfDocument pdf, int pageIndex, PrintRequest request, CancellationToken cancellationToken)
    {
        var graphics = e.Graphics ?? throw new InvalidOperationException("The printer gave no drawing surface.");
        graphics.PageUnit = GraphicsUnit.Display; // 1/100 inch
        var size = pdf.GetPageSize(pageIndex);
        var paper = PaperOf(graphics);
        var place = PrintLayout.Place(size, paper, request.Sizing, request.Percent);

        // The origin is the corner of the printable area, not of the paper.
        const double Unit = 100.0 / 72;
        var target = new RectangleF((float)((place.X - paper.Printable.X) * Unit), (float)((place.Y - paper.Printable.Y) * Unit),
            (float)(place.Width * Unit), (float)(place.Height * Unit));

        var printerDpi = Math.Min(MaxDpi, Math.Max(graphics.DpiX, graphics.DpiY));
        var dpi = Math.Max(72, printerDpi * place.Width / size.Width);
        dpi = Math.Min(dpi, 72 * Math.Sqrt(MaxPixels / (size.Width * size.Height)));
        var bitmap = pdf.Render(pageIndex, dpi, cancellationToken);
        if (request.Color == PrintColor.Grayscale) bitmap = PrintLayout.ToGray(bitmap); // not every driver obeys the setting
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
