// Copyright (C) 2026 Leo R Widodo
// SPDX-License-Identifier: AGPL-3.0-or-later

using SalPDF.Core;
using SalPDF.Core.Editing;
using SalPDF.Engine;

namespace SalPDF.Conversion.Text;

/// <summary>
/// The command <c>SalPDF extract-text</c> for scripts and automation (the desktop application runs it without its window):
/// <code>
/// SalPDF extract-text &lt;file.pdf&gt; [--format json|md|txt] [--output &lt;file&gt;] [--ocr auto|always|never]
///                     [--pages 1-3,5] [--password &lt;password&gt;]
/// </code>
/// Without <c>--output</c> the result goes to <c>standardOutput</c> (UTF-8). Returns 0: done, 1: failed, 2: wrong arguments.
/// </summary>
public static class ExtractTextCommand
{
    public const string Name = "extract-text";

    /// <param name="args">The arguments after the command name.</param>
    /// <param name="findOcr">The verified OCR settings, or null when the language files are missing.</param>
    public static int Run(string[] args, TextWriter output, TextWriter error, Stream standardOutput, Func<IPdfEngine> createEngine,
        Func<OcrOptions?> findOcr)
    {
        ArgumentNullException.ThrowIfNull(args);
        ArgumentNullException.ThrowIfNull(output);
        ArgumentNullException.ThrowIfNull(error);
        ArgumentNullException.ThrowIfNull(standardOutput);
        ArgumentNullException.ThrowIfNull(createEngine);
        ArgumentNullException.ThrowIfNull(findOcr);
        try
        {
            return RunExtractText(args, output, error, standardOutput, createEngine, findOcr);
        }
        catch (ArgumentException ex)
        {
            return Usage(error, ex.Message);
        }
#pragma warning disable CA1031 // A command reports every failure as a message and exit code 1, never a crash dialog.
        catch (Exception ex) when (ex is not OutOfMemoryException)
#pragma warning restore CA1031
        {
            error.WriteLine("salpdf: " + ex.Message);
            return 1;
        }
    }

    private static int RunExtractText(string[] args, TextWriter output, TextWriter error, Stream standardOutput,
        Func<IPdfEngine> createEngine, Func<OcrOptions?> findOcr)
    {
        string? input = null, destination = null, pagesText = null, password = null;
        var format = TextExtractFormat.Json;
        var ocr = OcrMode.Auto;
        for (var i = 0; i < args.Length; i++)
        {
            var arg = args[i];
            string Next() => ++i < args.Length ? args[i] : throw new ArgumentException($"{arg} needs a value.");
            switch (arg)
            {
                case "-h" or "--help":
                    output.WriteLine(Help);
                    return 0;
                case "-f" or "--format":
                    format = Next().ToLowerInvariant() switch
                    {
                        "json" => TextExtractFormat.Json,
                        "md" or "markdown" => TextExtractFormat.Markdown,
                        "txt" or "text" => TextExtractFormat.PlainText,
                        var other => throw new ArgumentException($"Unknown format '{other}' (json, md, txt)."),
                    };
                    break;
                case "-o" or "--output":
                    destination = Next();
                    break;
                case "--ocr":
                    ocr = Next().ToLowerInvariant() switch
                    {
                        "auto" => OcrMode.Auto,
                        "always" => OcrMode.Always,
                        "never" => OcrMode.Never,
                        var other => throw new ArgumentException($"Unknown OCR mode '{other}' (auto, always, never)."),
                    };
                    break;
                case "-p" or "--pages":
                    pagesText = Next();
                    break;
                case "--password":
                    password = Next();
                    break;
                default:
                    if (arg.StartsWith('-') || input is not null) return Usage(error, $"Unexpected argument '{arg}'.");
                    input = arg;
                    break;
            }
        }
        if (input is null) return Usage(error, "No PDF file given.");
        if (!File.Exists(input)) return Usage(error, $"File not found: {input}");

        using var engine = createEngine();
        var source = new PdfSource(input, password);
        var pages = PdfComposer.ReadPagesAsync(engine, source).GetAwaiter().GetResult();
        if (pagesText is not null)
        {
            var chosen = PageRangeParser.ParseGroups(pagesText, pages.Count).SelectMany(g => g).Distinct().ToList();
            pages = [.. chosen.Select(i => pages[i])];
        }
        var ocrOptions = ocr == OcrMode.Never ? null : findOcr();
        if (ocr == OcrMode.Always && ocrOptions is null)
            error.WriteLine("salpdf: OCR language files not found; pages are read from their text layer only.");
        var options = new TextExtractOptions(ocr, ocrOptions);
        var info = new TextExtractSource(Path.GetFileName(input), pages.Count, PdfConverter.Sha256Async(input).GetAwaiter().GetResult());

        TextExtractSummary summary;
        if (destination is null)
        {
            summary = PdfConverter.ExtractTextAsync(engine, pages, standardOutput, format, options, info).GetAwaiter().GetResult();
            standardOutput.Flush();
        }
        else
        {
            summary = PdfConverter.ExtractTextAsync(engine, pages, destination, format, options, info).GetAwaiter().GetResult();
            output.WriteLine(string.Create(System.Globalization.CultureInfo.InvariantCulture, $"{Path.GetFullPath(destination)}: {summary.Pages} page(s), {summary.OcrPages} with OCR, {summary.Tables} table(s), {summary.KeyValues} key-value pair(s)."));
        }
        return 0;
    }

    private static int Usage(TextWriter error, string? problem = null)
    {
        if (problem is not null) error.WriteLine("salpdf: " + problem);
        error.WriteLine(Help);
        return 2;
    }

    public const string Help = """
        Usage: SalPDF extract-text <file.pdf> [options]

        Extracts the text of a PDF for AI tools and automation: words with positions, tables and
        key-value pairs (invoice number, date, total), with OCR for scanned pages.

          -f, --format json|md|txt   json (default): pages, blocks, words, tables, keyValues
                                     md: Markdown with tables, for language models
                                     txt: plain text, pages separated by a form feed
          -o, --output <file>        write to a file; standard output (UTF-8) otherwise
              --ocr auto|always|never  auto (default): OCR only pages without text
          -p, --pages <ranges>       only these pages, e.g. 1-3,5
              --password <password>  password of a protected PDF
          -h, --help                 this help

        Exit code: 0 done, 1 failed, 2 wrong arguments.
        """;
}
