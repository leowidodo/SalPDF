// Copyright (C) 2026 SalSoftware
// SPDX-License-Identifier: AGPL-3.0-or-later

using System.Diagnostics;
using System.Globalization;
using SalPDF.Conversion;
using SalPDF.Core.Printing;
using SalPDF.Engine;
using SalPDF.UI.Services;

namespace SalPDF.Desktop;

/// <summary>
/// Printing through CUPS on Linux and macOS (decision Q9): printers from <c>lpstat</c>, jobs through <c>lp</c>, which
/// copies the PDF to the spooler before it returns. Arguments go through <see cref="ProcessStartInfo.ArgumentList"/>,
/// never a shell.
/// </summary>
internal sealed class CupsPrintService(Func<IPdfEngine> createEngine) : IPrintService
{
    private static readonly string[] SearchPath = ["/usr/bin", "/usr/local/bin", "/opt/homebrew/bin", "/bin"];

    private readonly string? _lp = Find("lp");
    private readonly string? _lpstat = Find("lpstat");
    private readonly string? _lpoptions = Find("lpoptions");

    public bool IsSupported => _lp is not null && _lpstat is not null;

    public async Task<IReadOnlyList<PrinterInfo>> GetPrintersAsync(CancellationToken cancellationToken = default)
    {
        if (_lpstat is null) return [];
        var (_, names) = await RunAsync(_lpstat, ["-e"], cancellationToken).ConfigureAwait(false);
        var (_, defaultLine) = await RunAsync(_lpstat, ["-d"], cancellationToken).ConfigureAwait(false);
        return ParsePrinters(names, defaultLine);
    }

    public async Task PrintAsync(PrintRequest request, IProgress<double>? progress = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (_lp is null) throw new NotSupportedException("CUPS (lp) is not installed.");
        progress?.Report(0);
        string? scaled = null;
        try
        {
            if (request.Sizing == PrintSizing.Percent)
            {
                // CUPS has no percentage for PDFs: the pages are made that size first.
                scaled = Path.Combine(Path.GetTempPath(), $"salpdf-print-{Guid.NewGuid():N}.pdf");
                await Task.Run(() =>
                {
                    using var engine = createEngine();
                    PageScaler.Write(engine, request.PdfPath, scaled, request.Percent / 100, cancellationToken);
                }, cancellationToken).ConfigureAwait(false);
            }
            var (exitCode, output) = await RunAsync(_lp, Arguments(request, scaled ?? request.PdfPath), cancellationToken).ConfigureAwait(false);
            if (exitCode != 0) throw new IOException(output.Trim().Length > 0 ? output.Trim() : $"lp exited with code {exitCode}.");
        }
        finally
        {
            if (scaled is not null) try { File.Delete(scaled); } catch (IOException) { }
        }
        progress?.Report(1);
    }

    /// <summary>
    /// The arguments of <c>lp</c>. Options go by their IPP names, and by the older ones of printers with a PPD file where
    /// those differ; CUPS ignores what a printer does not know.
    /// </summary>
    internal static IReadOnlyList<string> Arguments(PrintRequest request, string file)
    {
        var arguments = new List<string>
        {
            "-d", request.PrinterName,
            "-n", Math.Max(1, request.Copies).ToString(CultureInfo.InvariantCulture),
            "-t", Path.GetFileName(request.PdfPath),
            "-o", request.Collate ? "collate=true" : "collate=false",
        };
        // Without "none" CUPS shrinks a page that does not fit into the printable area.
        if (request.Sizing == PrintSizing.Fit) arguments.AddRange(["-o", "print-scaling=fit", "-o", "fit-to-page"]);
        else arguments.AddRange(["-o", "print-scaling=none"]);
        if (request.Sides != PrintSides.Printer)
        {
            arguments.AddRange(["-o", request.Sides switch
            {
                PrintSides.LongEdge => "sides=two-sided-long-edge",
                PrintSides.ShortEdge => "sides=two-sided-short-edge",
                _ => "sides=one-sided",
            }]);
        }
        if (request.Color == PrintColor.Grayscale) arguments.AddRange(["-o", "print-color-mode=monochrome", "-o", "ColorModel=Gray"]);
        else if (request.Color == PrintColor.Color) arguments.AddRange(["-o", "print-color-mode=color"]);
        arguments.AddRange(["--", file]);
        return arguments;
    }

    public async Task<PrinterPaper?> GetPaperAsync(string printerName, PrinterSetup? setup, CancellationToken cancellationToken = default)
    {
        if (_lpoptions is null) return null;
        var (exitCode, options) = await RunAsync(_lpoptions, ["-p", printerName, "-l"], cancellationToken).ConfigureAwait(false);
        return exitCode == 0 ? ParsePaper(options) : null;
    }

    /// <summary>
    /// The chosen paper (marked with *) in the printer's options, one per line: <c>PageSize/Media Size: Letter *A4 A5</c>;
    /// <c>null</c> for a size SalPDF does not know.
    /// </summary>
    internal static PrinterPaper? ParsePaper(string options)
    {
        string? paper = null;
        var duplex = false;
        foreach (var line in options.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var colon = line.IndexOf(':', StringComparison.Ordinal);
            if (colon < 0) continue;
            var values = line[(colon + 1)..].Split(' ', StringSplitOptions.RemoveEmptyEntries);
            switch (line[..colon].Split('/')[0])
            {
                case "PageSize":
                    paper = values.FirstOrDefault(v => v.StartsWith('*'))?[1..];
                    break;
                case "Duplex":
                    duplex = values.Length > 1;
                    break;
            }
        }
        if (paper is null || SizeOf(paper.Split('.')[0]) is not { } size) return null;
        return new PrinterPaper(Sheet(size.Width, size.Height), Sheet(size.Height, size.Width)) { CanDuplex = duplex, MarginsKnown = false };

        static PaperInfo Sheet(double width, double height) =>
            new(width, height, new PdfRect(UsualMargin, UsualMargin, width - 2 * UsualMargin, height - 2 * UsualMargin));
    }

    /// <summary>What most printers cannot print on at each edge; only the preview uses it, the size comes from CUPS.</summary>
    private const double UsualMargin = 4.2 * PrintLayout.PointsPerMillimetre;

    /// <summary>PPD names of paper sizes, also the general form <c>w595h842</c> (points).</summary>
    private static PdfSize? SizeOf(string name)
    {
        const double Mm = PrintLayout.PointsPerMillimetre;
        if (name.StartsWith('w') && name.IndexOf('h', StringComparison.Ordinal) is > 0 and var h
            && double.TryParse(name.AsSpan(1, h - 1), NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var width)
            && double.TryParse(name.AsSpan(h + 1), NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var height))
            return new PdfSize(width, height);
        return name switch
        {
            "A3" => new PdfSize(297 * Mm, 420 * Mm),
            "A4" => new PdfSize(210 * Mm, 297 * Mm),
            "A5" => new PdfSize(148 * Mm, 210 * Mm),
            "A6" => new PdfSize(105 * Mm, 148 * Mm),
            "ISOB5" => new PdfSize(176 * Mm, 250 * Mm),
            "B5" => new PdfSize(182 * Mm, 257 * Mm), // JIS
            "Letter" => new PdfSize(612, 792),
            "Legal" => new PdfSize(612, 1008),
            "Executive" => new PdfSize(522, 756),
            "Tabloid" => new PdfSize(792, 1224),
            "FanFoldGermanLegal" or "Folio" => new PdfSize(612, 936),
            _ => null,
        };
    }

    /// <summary><c>lpstat -e</c> prints one destination per line; <c>lpstat -d</c> ends with the default's name.</summary>
    internal static IReadOnlyList<PrinterInfo> ParsePrinters(string names, string defaultLine)
    {
        var colon = defaultLine.LastIndexOf(':');
        var defaultName = colon >= 0 ? defaultLine[(colon + 1)..].Trim() : "";
        return names.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(name => new PrinterInfo(name, name == defaultName))
            .ToList();
    }

    private static string? Find(string tool) =>
        SearchPath.Select(dir => Path.Combine(dir, tool)).FirstOrDefault(File.Exists);

    private static async Task<(int ExitCode, string Output)> RunAsync(string tool, IEnumerable<string> arguments, CancellationToken cancellationToken)
    {
        var info = new ProcessStartInfo(tool)
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        foreach (var argument in arguments) info.ArgumentList.Add(argument);
        info.Environment["LC_ALL"] = "C"; // stable lpstat output
        using var process = Process.Start(info) ?? throw new IOException($"Cannot start {tool}.");
        var output = process.StandardOutput.ReadToEndAsync(cancellationToken);
        var error = process.StandardError.ReadToEndAsync(cancellationToken);
        await process.WaitForExitAsync(cancellationToken).ConfigureAwait(false);
        return (process.ExitCode, await output.ConfigureAwait(false) + await error.ConfigureAwait(false));
    }
}
