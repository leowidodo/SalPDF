// Copyright (C) 2026 Leo R Widodo
// SPDX-License-Identifier: AGPL-3.0-or-later

using System.Globalization;
using System.Text.Json;
using SalPDF.Benchmark.Converters;
using SalPDF.Benchmark.Report;
using SalPDF.Conversion;
using SalPDF.Core.Editing;
using SalPDF.Engine;

namespace SalPDF.Benchmark.WordReview;

/// <param name="Input">A PDF, or a folder searched with its subfolders.</param>
/// <param name="Output">Folder of the rounds: every run writes a new <c>ronde-N</c> in it.</param>
internal sealed record WordReviewOptions(string Input, string Output)
{
    /// <summary>Only documents with this in their name.</summary>
    public string? Filter { get; init; }

    public IReadOnlyList<string> Layouts { get; init; } = ["flow", "exact"];

    /// <summary>Let the installed Word draw the results; without it only the text is compared.</summary>
    public bool Print { get; init; } = true;

    /// <summary>Pages per document drawn side by side; every page is measured.</summary>
    public int MaxDrawn { get; init; } = 30;

    /// <summary>Time Word gets for one document.</summary>
    public TimeSpan PrintLimit { get; init; } = TimeSpan.FromMinutes(3);
}

/// <summary>
/// One round of work on the PDF → Word engine without SalPDF: converts every PDF of a folder, lets Word draw the results
/// without a window, compares them with the PDFs and writes a report next to the Word files.
/// </summary>
internal static class WordReviewCommand
{
    private const double DrawnDpi = 110;
    private static readonly JsonSerializerOptions Indented = new() { WriteIndented = true };

    public static string Run(IPdfEngine engine, WordReviewOptions options, TextWriter output, CancellationToken cancellationToken = default)
    {
        var documents = Documents(options);
        var rounds = Rounds(options.Output);
        var round = rounds.DefaultIfEmpty(0).Max() + 1;
        var before = rounds.OrderDescending().Select(r => Scores(Path.Combine(options.Output, Folder(r)))).FirstOrDefault(scores => scores.Count > 0) ?? [];
        var folder = Path.Combine(options.Output, Folder(round));
        Directory.CreateDirectory(folder);
        var ocr = ScanPdfConverter.TessdataDirectory is { } data ? new OcrOptions(data) : null;
        output.WriteLine($"Ronde {round}: {documents.Count} PDF × {options.Layouts.Count} cara → {folder}");

        var entries = new List<(ReviewEntry Entry, string Pdf)>();
        foreach (var (name, pdf) in documents)
            foreach (var layout in options.Layouts)
            {
                var entry = new ReviewEntry(name, layout) { Docx = $"{name}-{layout}.docx", Before = before.TryGetValue($"{name}-{layout}", out var score) ? score : null };
                entries.Add((entry, pdf));
                Convert(engine, pdf, Path.Combine(folder, entry.Docx), entry, ocr, cancellationToken);
                output.WriteLine($"  konversi {entry.Id}: {(entry.Error is null ? $"{entry.Seconds:0.0} detik" : "GAGAL, " + entry.Error)}");
            }

        Print(folder, [.. entries.Select(e => e.Entry).Where(e => e.Error is null)], options, output, cancellationToken);
        foreach (var (entry, pdf) in entries.Where(e => e.Entry.Error is null))
        {
            Compare(engine, pdf, folder, entry, ocr, options.MaxDrawn, cancellationToken);
            output.WriteLine($"  banding {entry.Id}: {WordReviewReport.Percent(entry.Result!.Score)}");
        }

        var list = entries.Select(e => e.Entry).ToList();
        WordReviewReport.Write(folder, round, list, PdfConverter.Toolchain);
        File.WriteAllText(Path.Combine(folder, "ringkasan.md"), WordReviewReport.Summary(round, list));
        File.WriteAllText(Path.Combine(folder, "nilai.json"), JsonSerializer.Serialize(
            list.Where(e => e.Result is not null).ToDictionary(e => e.Id, e => Math.Round(e.Result!.Score, 6)), Indented));
        File.WriteAllText(Path.Combine(folder, "catatan.md"),
            $"# Catatan ronde {round}\n\nTulis per dokumen, misalnya `hal. 2: tabel terpecah jadi dua`.\n\n{string.Concat(documents.Select(d => $"## {d.Name}\n\n- \n\n"))}");
        output.WriteLine($"Laporan: {Path.Combine(folder, "report.html")}");
        return folder;
    }

    private static string Folder(int round) => string.Create(CultureInfo.InvariantCulture, $"ronde-{round}");

    private static List<int> Rounds(string output) => Directory.Exists(output)
        ? [.. Directory.EnumerateDirectories(output, "ronde-*").Select(d => int.TryParse(Path.GetFileName(d)["ronde-".Length..], NumberStyles.None, CultureInfo.InvariantCulture, out var n) ? n : 0).Where(n => n > 0)]
        : [];

    private static Dictionary<string, double> Scores(string folder) => Path.Combine(folder, "nilai.json") is var file && File.Exists(file)
        ? JsonSerializer.Deserialize<Dictionary<string, double>>(File.ReadAllText(file)) ?? []
        : [];

    /// <summary>The PDFs with a name each: the file name, with its folders where that is not enough.</summary>
    internal static IReadOnlyList<(string Name, string Pdf)> Documents(WordReviewOptions options)
    {
        if (File.Exists(options.Input)) return [(Path.GetFileNameWithoutExtension(options.Input), options.Input)];
        if (!Directory.Exists(options.Input)) throw new UsageException($"No file or folder {options.Input}.");
        var found = Directory.EnumerateFiles(options.Input, "*", SearchOption.AllDirectories)
            .Where(f => Path.GetExtension(f).Equals(".pdf", StringComparison.OrdinalIgnoreCase)).ToList();
        var documents = found.GroupBy(Path.GetFileName, StringComparer.OrdinalIgnoreCase)
            .SelectMany(group => group.Select(f => (Name: group.Count() == 1 ? Path.GetFileNameWithoutExtension(f) : WithFolders(f), Pdf: f)))
            .Where(d => options.Filter is null || d.Name.Contains(options.Filter, StringComparison.OrdinalIgnoreCase))
            .OrderBy(d => d.Name, StringComparer.Ordinal).ToList();
        return documents.Count > 0 ? documents : throw new UsageException($"No PDF in {options.Input}.");

        // A corpus keeps every document as source.pdf in a folder of its own: the folder is the name then.
        string WithFolders(string file)
        {
            var parent = Path.GetFileName(Path.GetDirectoryName(file)!);
            return found.Count(f => Path.GetFileName(Path.GetDirectoryName(f)) == parent) == 1
                ? parent
                : Path.ChangeExtension(Path.GetRelativePath(options.Input, file), null).Replace(Path.DirectorySeparatorChar, '-');
        }
    }

    private static void Convert(IPdfEngine engine, string pdf, string docx, ReviewEntry entry, OcrOptions? ocr, CancellationToken cancellationToken)
    {
        var watch = System.Diagnostics.Stopwatch.StartNew();
        try
        {
            var pages = PdfComposer.ReadPagesAsync(engine, new PdfSource(pdf), cancellationToken).GetAwaiter().GetResult();
            PdfConverter.ConvertAsync(engine, pages, OfficeFormat.Word, docx, ocr: ocr,
                wordLayout: entry.Layout == "flow" ? WordLayout.Flowing : WordLayout.Exact, cancellationToken: cancellationToken).GetAwaiter().GetResult();
        }
#pragma warning disable CA1031 // One bad document must not end the round; the report says what happened.
        catch (Exception e) when (e is not OperationCanceledException) { entry.Error = $"{e.GetType().Name}: {e.Message.ReplaceLineEndings(" ")}"; }
#pragma warning restore CA1031
        entry.Seconds = watch.Elapsed.TotalSeconds;
    }

    private static void Print(string folder, IReadOnlyList<ReviewEntry> entries, WordReviewOptions options, TextWriter output, CancellationToken cancellationToken)
    {
        if (!options.Print || entries.Count == 0) return;
        if (!OperatingSystem.IsWindows() || !WordPrinter.IsInstalled)
        {
            output.WriteLine("  Microsoft Word tidak ada di komputer ini: hanya teks yang dibandingkan.");
            return;
        }
        var jobs = entries.ToDictionary(entry => new PrintJob(Path.Combine(folder, entry.Docx), Path.Combine(folder, entry.Id + ".word.pdf")));
        new WordPrinter(options.PrintLimit).Print([.. jobs.Keys], job =>
        {
            jobs[job].PrintError = job.Error;
            output.WriteLine($"  Word {jobs[job].Id}: {job.Error ?? "ok"}");
        }, cancellationToken);
    }

    private static void Compare(IPdfEngine engine, string pdf, string folder, ReviewEntry entry, OcrOptions? ocr, int maxDrawn, CancellationToken cancellationToken)
    {
        entry.Facts = DocxFacts.Read(Path.Combine(folder, entry.Docx));
        if (Path.ChangeExtension(pdf, ".docx") is var original && File.Exists(original)) entry.Original = DocxFacts.Read(original);
        using var source = engine.Open(pdf);
        var printed = Path.Combine(folder, entry.Id + ".word.pdf");
        using var word = entry.PrintError is null && File.Exists(printed) ? engine.Open(printed) : null;
        entry.Result = WordComparer.Compare(source, word, entry.Facts.Text, (document, page) =>
        {
            var text = document.ExtractText(page);
            return ocr is null || text.Blocks.Any(block => block.Lines.Count > 0) ? text : document.RecognizeText(page, ocr, cancellationToken);
        }, cancellationToken);

        entry.Drawn = Math.Min(maxDrawn, source.PageCount);
        for (var page = 0; page < entry.Drawn; page++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var left = source.Render(page, DrawnDpi, cancellationToken);
            var right = word is not null && page < word.PageCount ? word.Render(page, DrawnDpi, cancellationToken) : null;
            Save("pdf", Canvas.FromBitmap(left));
            if (right is not null) Save("word", Canvas.FromBitmap(right));
            if (word is not null) Save("selisih", WordComparer.Overlay(left, right));

            void Save(string kind, Canvas canvas) => PngWriter.Write(Path.Combine(folder, WordReviewReport.Render(entry, kind, page + 1)), canvas);
        }
    }
}
