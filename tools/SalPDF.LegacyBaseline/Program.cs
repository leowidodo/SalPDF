// Copyright (C) 2026 Leo R Widodo
// SPDX-License-Identifier: AGPL-3.0-or-later

using System.Text.Json;
using SalPDF.Legacy.Conversion;
using SalPDF.Legacy.Core;
using SalPDF.Legacy.Excel;

// Writes the SalPDF 0.28.0 output of every corpus document to <doc>/legacy/: output.docx, output.xlsx, output.pptx.
// Usage: dotnet run --project tools/SalPDF.LegacyBaseline -c Release -- <corpus folder> [docx,xlsx,pptx]
if (args.Length is < 1 or > 2)
{
    Console.Error.WriteLine("Usage: SalPDF.LegacyBaseline <corpus folder> [docx,xlsx,pptx]");
    return 2;
}
var corpus = Path.GetFullPath(args[0]);
var formats = (args.Length == 2 ? args[1] : "docx,xlsx,pptx").Split(',', StringSplitOptions.RemoveEmptyEntries);
var files = new PdfFileService();
var renderer = new PdfRenderService();
var conversion = new PdfConversionService(files, renderer);
var excel = new PdfExcelConversionService(files, renderer);
var failed = 0;

foreach (var category in Directory.EnumerateDirectories(corpus).Where(d => !Path.GetFileName(d).StartsWith('_')).Order(StringComparer.Ordinal))
    foreach (var document in Directory.EnumerateDirectories(category).Where(d => File.Exists(Path.Combine(d, "source.pdf"))).Order(StringComparer.Ordinal))
    {
        var id = $"{Path.GetFileName(category)}/{Path.GetFileName(document)}";
        var legacy = Directory.CreateDirectory(Path.Combine(document, "legacy")).FullName;
        var session = new PdfDocumentSession(files);
        session.Open(Path.Combine(document, "source.pdf"));
        var errors = new SortedDictionary<string, string>(StringComparer.Ordinal);
        foreach (var format in formats)
        {
            var output = Path.Combine(legacy, $"output.{format}");
            try
            {
                switch (format)
                {
                    case "docx": conversion.ConvertToWord(session.Pages, output); break;
                    case "pptx": conversion.ConvertToPowerPoint(session.Pages, output); break;
                    case "xlsx": excel.Convert(session.Pages, output); break;
                    default: throw new ArgumentException($"Unknown format '{format}'.");
                }
                Console.WriteLine($"{id,-28} {format} ok");
            }
            catch (Exception e) when (e is not OutOfMemoryException)
            {
                // A 0.28 failure is part of the reference: recorded, and the benchmark scores it as 0.
                errors[format] = $"{e.GetType().Name}: {e.Message}";
                if (File.Exists(output)) File.Delete(output);
                failed++;
                Console.WriteLine($"{id,-28} {format} FAILED {errors[format]}");
            }
        }
        var info = new { tool = "SalPDF 0.28.0 conversion, frozen copy in tools/SalPDF.LegacyBaseline", formats, errors };
        File.WriteAllText(Path.Combine(legacy, "legacy.json"),
            JsonSerializer.Serialize(info, new JsonSerializerOptions { WriteIndented = true }).ReplaceLineEndings("\n") + "\n");
    }
Console.WriteLine(failed == 0 ? "Done." : $"Done; {failed} conversion(s) failed (recorded in legacy.json).");
return 0;
