// Copyright (C) 2026 SalSoftware
// SPDX-License-Identifier: AGPL-3.0-or-later

using System.Drawing.Printing;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using PdfSharp.Drawing;
using PdfSharp.Pdf;
using PdfSharp.Pdf.IO;
using SalPDF.Conversion;
using SalPDF.Core.Printing;
using SalPDF.Engine;
using SalPDF.Engine.MuPdf;
using SalPDF.UI.Services;
using Xunit;

namespace SalPDF.Desktop.Tests;

/// <summary>
/// Printing measured on what comes out: Windows' own "Microsoft Print to PDF" writes a file instead of paper. No other
/// printer is ever used.
/// </summary>
public sealed partial class PrintingTests : IDisposable
{
    private const string FilePrinter = "Microsoft Print to PDF";
    private const double Mm = PrintLayout.PointsPerMillimetre;

    private readonly string _temp = Directory.CreateTempSubdirectory("salpdf-print-test-").FullName;

    public void Dispose()
    {
        try { Directory.Delete(_temp, recursive: true); }
        catch (IOException) { }
    }

    /// <summary>One page per size, each with a red box from 40 mm left and 30 mm top to 30 mm before the other edges, like a thesis.</summary>
    private string Document(params (double Width, double Height)[] pages)
    {
        var path = Path.Combine(_temp, "in.pdf");
        using var document = new PdfDocument();
        foreach (var (width, height) in pages)
        {
            var page = document.AddPage();
            page.Width = XUnit.FromMillimeter(width);
            page.Height = XUnit.FromMillimeter(height);
            using var graphics = XGraphics.FromPdfPage(page);
            graphics.DrawRectangle(XBrushes.Red, 40 * Mm, 30 * Mm, (width - 70) * Mm, (height - 60) * Mm);
        }
        document.Save(path);
        return path;
    }

    /// <summary>The box on a page, in millimetres from its left and top edge, and its colour.</summary>
    private static (double Left, double Top, double Width, double Height, PdfColor Color) Box(IPdfDocument document, int page)
    {
        const double Dpi = 150;
        var bitmap = document.Render(page, Dpi, TestContext.Current.CancellationToken);
        int left = int.MaxValue, top = int.MaxValue, right = -1, bottom = -1;
        for (var y = 0; y < bitmap.Height; y++)
        for (var x = 0; x < bitmap.Width; x++)
        {
            if (bitmap.Pixels[y * bitmap.Stride + x * 4 + 1] > 160) continue; // green: white paper
            (left, top, right, bottom) = (Math.Min(left, x), Math.Min(top, y), Math.Max(right, x), Math.Max(bottom, y));
        }
        Assert.True(right >= 0, "nothing was printed");
        var middle = (top + bottom) / 2 * bitmap.Stride + (left + right) / 2 * 4;
        const double Unit = 25.4 / Dpi;
        return (left * Unit, top * Unit, (right - left + 1) * Unit, (bottom - top + 1) * Unit,
            new PdfColor(bitmap.Pixels[middle + 2], bitmap.Pixels[middle + 1], bitmap.Pixels[middle]));
    }

    private static void NeedsEngine()
    {
        if (MuPdfEngine.IsAvailable) return;
        Assert.False(Environment.GetEnvironmentVariable("SALPDF_REQUIRE_MUPDF") == "1", "salpdf_mupdf missing");
        Assert.Skip("Native salpdf_mupdf library not found.");
    }

    [SupportedOSPlatformGuard("windows6.1")]
    private static bool HasFilePrinter()
    {
        NeedsEngine();
        if (OperatingSystem.IsWindowsVersionAtLeast(6, 1) && PrinterSettings.InstalledPrinters.Cast<string>().Contains(FilePrinter)) return true;
        Assert.Skip($"Needs the Windows printer {FilePrinter}.");
        return false;
    }

    private async Task<IPdfDocument> PrintAsync(MuPdfEngine engine, PrintRequest request)
    {
        Assert.Equal(FilePrinter, request.PrinterName);
        var output = Path.Combine(_temp, $"{Guid.NewGuid():N}.pdf");
        if (!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException();
        await new WindowsPrintService(() => new MuPdfEngine()) { OutputFile = output }.PrintAsync(request, null, TestContext.Current.CancellationToken);
        // The spooler writes the file after the job was handed over.
        for (var i = 0; ; i++)
        {
            try
            {
                using (File.Open(output, FileMode.Open, FileAccess.Read, FileShare.None)) { }
                return engine.Open(output);
            }
            catch (Exception ex) when (i < 150 && ex is IOException or PdfEngineException)
            {
                await Task.Delay(100, TestContext.Current.CancellationToken);
            }
        }
    }

    [Fact]
    public async Task ActualSize_KeepsEveryMeasure_UprightAndOnItsSide()
    {
        if (!HasFilePrinter()) return;
        using var engine = new MuPdfEngine();
        using var printed = await PrintAsync(engine, new PrintRequest(Document((210, 297), (297, 210)), FilePrinter, 1));
        Assert.Equal(2, printed.PageCount);
        for (var i = 0; i < 2; i++)
        {
            var (width, height) = i == 0 ? (210.0, 297.0) : (297.0, 210.0);
            var paper = printed.GetPageSize(i);
            Assert.Equal(i == 1, paper.Width > paper.Height);
            var box = Box(printed, i);
            Assert.Equal(width - 70, box.Width, 0.6);
            Assert.Equal(height - 60, box.Height, 0.6);
            // Centred on whatever paper the printer is set to; on A4 that is 40 and 30 mm from the edges.
            Assert.Equal(40 + (paper.Width / Mm - width) / 2, box.Left, 0.8);
            Assert.Equal(30 + (paper.Height / Mm - height) / 2, box.Top, 0.8);
            Assert.True(box.Color.R > 200 && box.Color.G < 60, $"red, not {box.Color}");
        }
    }

    [Fact]
    public async Task Percent_Fit_AndBlackAndWhite()
    {
        if (!HasFilePrinter()) return;
        using var engine = new MuPdfEngine();
        var a4 = Document((210, 297));
        using (var half = await PrintAsync(engine, new PrintRequest(a4, FilePrinter, 1) { Sizing = PrintSizing.Percent, Percent = 50, Color = PrintColor.Grayscale }))
        {
            var box = Box(half, 0);
            Assert.Equal(70, box.Width, 0.6);
            Assert.Equal(118.5, box.Height, 0.6);
            Assert.Equal(box.Color.R, box.Color.G);
            Assert.Equal(box.Color.R, box.Color.B);
        }
        // Twice the paper in both directions, on its side: comes out as large as the paper.
        var large = Document((594, 420));
        using var fitted = await PrintAsync(engine, new PrintRequest(large, FilePrinter, 1) { Sizing = PrintSizing.Fit });
        var paper = fitted.GetPageSize(0);
        Assert.True(paper.Width > paper.Height);
        var scale = Math.Min(paper.Width / Mm / 594, paper.Height / Mm / 420);
        var whole = Box(fitted, 0);
        Assert.InRange(whole.Width, 524 * scale * 0.94, 524 * scale + 0.6);
        Assert.InRange(whole.Height, 360 * scale * 0.94, 360 * scale + 0.6);
    }

    [Fact]
    public async Task Paper_IsTurnedWithThePage_AndThePrintableAreaWithIt()
    {
        if (!HasFilePrinter() || !OperatingSystem.IsWindowsVersionAtLeast(6, 1)) return;
        var service = new WindowsPrintService(() => new MuPdfEngine());
        // Only asks for measures: safe with every installed printer, and those with real margins are the interesting ones.
        foreach (string printer in PrinterSettings.InstalledPrinters)
        {
            if (printer != FilePrinter && Environment.GetEnvironmentVariable("SALPDF_TEST_PRINTERS") != "1") continue;
            var paper = await service.GetPaperAsync(printer, null, TestContext.Current.CancellationToken);
            Assert.NotNull(paper);
            TestContext.Current.TestOutputHelper?.WriteLine($"{paper.Portrait} | {paper.Landscape} | duplex {paper.CanDuplex}");
            Assert.True(paper.Portrait.Height > paper.Portrait.Width);
            Assert.True(paper.Landscape.Width > paper.Landscape.Height);
            Assert.True(paper.Landscape.Printable.Width > paper.Landscape.Printable.Height);
            Assert.InRange(paper.Portrait.Printable.Right, 1, paper.Portrait.Width + 1);
            Assert.InRange(paper.Landscape.Printable.Bottom, 1, paper.Landscape.Height + 1);
            Assert.Null(paper.FixedLandscape);
        }
        Assert.Null(await service.GetPaperAsync("no such printer", null, TestContext.Current.CancellationToken));
    }

    /// <summary>Opens Windows' print dialog on the desktop for a moment and answers it, so only when asked for.</summary>
    [Fact]
    public async Task SystemDialog_GivesBackWhatWasChosen()
    {
        if (!HasFilePrinter() || !OperatingSystem.IsWindowsVersionAtLeast(6, 1)) return;
        if (Environment.GetEnvironmentVariable("SALPDF_TEST_DIALOGS") != "1") Assert.Skip("Set SALPDF_TEST_DIALOGS=1 to open the dialog.");
        var service = new WindowsPrintService(() => new MuPdfEngine());
        foreach (var accept in new[] { false, true })
        {
            var shown = service.ShowSystemDialogAsync(new SystemPrintStart(FilePrinter, null, 1, 20, [(2, 4), (7, 7)]), 0);
            for (var i = 0; i < 100 && !shown.IsCompleted; i++)
            {
                await Task.Delay(100, TestContext.Current.CancellationToken);
                if (i >= 10 && OwnDialog() is var dialog and not 0) SendMessage(dialog, 0x0111, accept ? 1 : 2, 0); // WM_COMMAND: IDOK or IDCANCEL
            }
            var choice = await shown.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
            if (!accept)
            {
                Assert.Null(choice);
                continue;
            }
            Assert.NotNull(choice);
            Assert.Equal(FilePrinter, choice.PrinterName);
            Assert.Equal(1, choice.Copies);
            Assert.False(choice.CurrentPage);
            Assert.Equal([(2, 4), (7, 7)], choice.Ranges);
            Assert.NotNull(await service.GetPaperAsync(choice.PrinterName, choice.Setup, TestContext.Current.CancellationToken));
        }
    }

    private static unsafe nint OwnDialog()
    {
        nint after = 0;
        while ((after = FindWindowEx(0, after, "#32770", null)) != 0)
        {
            uint process;
            _ = GetWindowThreadProcessId(after, &process);
            if (process == Environment.ProcessId && IsWindowVisible(after) != 0) return after;
        }
        return 0;
    }

    [LibraryImport("user32.dll", EntryPoint = "FindWindowExW", StringMarshalling = StringMarshalling.Utf16)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static partial nint FindWindowEx(nint parent, nint after, string className, string? title);

    [LibraryImport("user32.dll")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static unsafe partial uint GetWindowThreadProcessId(nint window, uint* process);

    [LibraryImport("user32.dll")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static partial int IsWindowVisible(nint window);

    [LibraryImport("user32.dll", EntryPoint = "SendMessageW")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static partial nint SendMessage(nint window, uint message, nint wParam, nint lParam);

    [Fact]
    public void Cups_Arguments()
    {
        var request = new PrintRequest("/tmp/a.pdf", "Office", 2);
        Assert.Equal(["-d", "Office", "-n", "2", "-t", "a.pdf", "-o", "collate=true", "-o", "print-scaling=none", "--", "/tmp/a.pdf"],
            CupsPrintService.Arguments(request, "/tmp/a.pdf"));
        var options = CupsPrintService.Arguments(request with
        {
            Sizing = PrintSizing.Fit, Sides = PrintSides.LongEdge, Color = PrintColor.Grayscale, Collate = false,
        }, "/tmp/b.pdf");
        Assert.Equal(["collate=false", "print-scaling=fit", "fit-to-page", "sides=two-sided-long-edge", "print-color-mode=monochrome", "ColorModel=Gray"],
            options.Where((_, i) => i > 0 && options[i - 1] == "-o"));
        Assert.Equal("/tmp/b.pdf", options[^1]);
    }

    [Theory]
    [InlineData("PageSize/Media Size: Letter *A4 A5\nDuplex/2-Sided Printing: *None DuplexNoTumble DuplexTumble", 210, 297, true)]
    [InlineData("InputSlot/Source: *Auto\nPageSize/Media Size: A4 *Letter.Borderless", 215.9, 279.4, false)]
    [InlineData("PageSize/Media Size: *w612h936 A4", 215.9, 330.2, false)]
    public void Cups_Paper(string options, double width, double height, bool duplex)
    {
        var paper = CupsPrintService.ParsePaper(options)!;
        Assert.Equal(width, paper.Portrait.Width / Mm, 0.1);
        Assert.Equal(height, paper.Portrait.Height / Mm, 0.1);
        Assert.Equal(height, paper.Landscape.Width / Mm, 0.1);
        Assert.Equal(duplex, paper.CanDuplex);
        Assert.False(paper.MarginsKnown);
    }

    [Theory]
    [InlineData("")]
    [InlineData("PageSize/Media Size: A4 Letter")]
    [InlineData("PageSize/Media Size: *Custom.WIDTHxHEIGHT A4")]
    public void Cups_UnknownPaper(string options) => Assert.Null(CupsPrintService.ParsePaper(options));

    /// <summary>The percentage of CUPS prints: page and content alike, also of pages that are turned or cropped.</summary>
    [Fact]
    public void PageScaler_ScalesPageAndContent()
    {
        NeedsEngine();
        using var engine = new MuPdfEngine();
        var source = Document((210, 297), (210, 297), (210, 297));
        using (var cropped = PdfReader.Open(source, PdfDocumentOpenMode.Modify))
        {
            cropped.Pages[2].CropBox = new PdfRectangle(new XPoint(20 * Mm, 30 * Mm), new XPoint(200 * Mm, 290 * Mm));
            cropped.Save(source);
        }
        var turned = Path.Combine(_temp, "turned.pdf");
        using (var document = engine.Open(source))
        {
            document.SetPageRotation(1, 90);
            document.Save(turned, new PdfSaveOptions());
        }
        var scaled = Path.Combine(_temp, "scaled.pdf");
        PageScaler.Write(engine, turned, scaled, 0.5, TestContext.Current.CancellationToken);
        using var before = engine.Open(turned);
        using var after = engine.Open(scaled);
        Assert.Equal(180 * Mm, before.GetPageSize(2).Width, 0.5);
        Assert.Equal(3, after.PageCount);
        for (var i = 0; i < 3; i++)
        {
            Assert.Equal(before.GetPageSize(i).Width / 2, after.GetPageSize(i).Width, 0.5);
            Assert.Equal(before.GetPageSize(i).Height / 2, after.GetPageSize(i).Height, 0.5);
            var (old, now) = (Box(before, i), Box(after, i));
            Assert.Equal(old.Left / 2, now.Left, 0.4);
            Assert.Equal(old.Top / 2, now.Top, 0.4);
            Assert.Equal(old.Width / 2, now.Width, 0.4);
            Assert.Equal(old.Height / 2, now.Height, 0.4);
        }
        Assert.False(File.Exists(scaled + ".flat"));
    }
}
