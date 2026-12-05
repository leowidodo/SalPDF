// Copyright (C) 2026 Leo R Widodo
// SPDX-License-Identifier: AGPL-3.0-or-later

using System.Diagnostics;
using System.Globalization;
using System.Text;
using SalPDF.UI.Services;

namespace SalPDF.Desktop;

/// <summary>
/// Printing through CUPS on Linux and macOS (decision Q9): printers from <c>lpstat</c>, jobs through <c>lp</c>, which
/// copies the PDF to the spooler before it returns. Arguments go through <see cref="ProcessStartInfo.ArgumentList"/>,
/// never a shell.
/// </summary>
internal sealed class CupsPrintService : IPrintService
{
    private static readonly string[] SearchPath = ["/usr/bin", "/usr/local/bin", "/opt/homebrew/bin", "/bin"];

    private readonly string? _lp = Find("lp");
    private readonly string? _lpstat = Find("lpstat");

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
        var arguments = new List<string>
        {
            "-d", request.PrinterName,
            "-n", Math.Max(1, request.Copies).ToString(CultureInfo.InvariantCulture),
            "-t", Path.GetFileName(request.PdfPath),
            "-P", PageRanges(request.Pages),
            "-o", "collate=true",
        };
        if (request.FitToPage) arguments.AddRange(["-o", "fit-to-page"]);
        arguments.AddRange(["--", request.PdfPath]);
        progress?.Report(0);
        var (exitCode, output) = await RunAsync(_lp, arguments, cancellationToken).ConfigureAwait(false);
        if (exitCode != 0) throw new IOException(output.Trim().Length > 0 ? output.Trim() : $"lp exited with code {exitCode}.");
        progress?.Report(1);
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

    /// <summary>One-based pages as CUPS ranges: [1, 2, 3, 5, 7, 8] → "1-3,5,7-8".</summary>
    internal static string PageRanges(IReadOnlyList<int> pages)
    {
        ArgumentNullException.ThrowIfNull(pages);
        var text = new StringBuilder();
        for (var i = 0; i < pages.Count; i++)
        {
            var start = pages[i];
            while (i + 1 < pages.Count && pages[i + 1] == pages[i] + 1) i++;
            if (text.Length > 0) text.Append(',');
            text.Append(start.ToString(CultureInfo.InvariantCulture));
            if (pages[i] != start) text.Append('-').Append(pages[i].ToString(CultureInfo.InvariantCulture));
        }
        return text.ToString();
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
