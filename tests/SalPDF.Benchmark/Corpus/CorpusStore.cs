// Copyright (C) 2026 Leo R Widodo
// SPDX-License-Identifier: AGPL-3.0-or-later

using System.Text.Json;
using System.Text.Json.Serialization;
using SalPDF.Benchmark.Scoring;

namespace SalPDF.Benchmark.Corpus;

/// <summary>Provenance of a corpus document (<c>meta.json</c>, see tests/corpus/README.md); checked by <see cref="CorpusStore.Validate"/>.</summary>
public sealed record CorpusMeta(string Id, string Category, string Language, string Source, string License, bool ContainsPersonalData, string? Notes = null);

/// <summary>A corpus document: <c>tests/corpus/&lt;category&gt;/&lt;doc-id&gt;/</c> with its source (<c>source.pdf</c>, or
/// <c>source.epub</c> for an e-book, <see cref="ScanName"/> for a scan, <see cref="BookName"/> for a book), <c>meta.json</c> and <c>golden/</c>.</summary>
public sealed record CorpusDocument(string Id, string Directory)
{
    /// <summary>The source file names a corpus document may have, PDF first.</summary>
    public static IReadOnlyList<string> SourceNames { get; } = ["source.pdf", "source.epub", ScanName, BookName];

    /// <summary>A scanned document (pages that are pictures), taken only by the formats that read scans.</summary>
    public const string ScanName = "source.scan.pdf";

    /// <summary>A whole book as PDF, taken only by the format that makes e-books.</summary>
    public const string BookName = "source.book.pdf";

    /// <summary>What an e-book of it holds besides text and tables (<see cref="BookGolden"/>), in the golden folder.</summary>
    public const string BookGoldenName = "book.json";

    public string Category => Id.Split('/')[0];

    public string SourcePath => SourceNames.Select(name => Path.Combine(Directory, name)).FirstOrDefault(File.Exists)
                                ?? Path.Combine(Directory, SourceNames[0]);
    public string GoldenDirectory => Path.Combine(Directory, "golden");
}

/// <summary>
/// Reads and writes corpus documents and their golden files (docs/MIGRATION_PLAN.md §9.4):
/// <c>text.txt</c> (paragraphs separated by a blank line), <c>layout.json</c>, <c>tables.json</c>, <c>fonts.json</c>.
/// Files are written with LF line endings and stable formatting so the golden diffs are reviewable.
/// </summary>
public static class CorpusStore
{
    /// <summary>Folders under the corpus root that are not categories.</summary>
    private static readonly HashSet<string> Reserved = ["_quarantine"];

    internal static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) },
    };

    public static IReadOnlyList<CorpusDocument> List(string root)
    {
        if (!Directory.Exists(root)) return [];
        return [.. Directory.EnumerateDirectories(root)
            .Where(d => !Reserved.Contains(Path.GetFileName(d)))
            .SelectMany(category => Directory.EnumerateDirectories(category)
                .Where(d => CorpusDocument.SourceNames.Any(name => File.Exists(Path.Combine(d, name))))
                .Select(d => new CorpusDocument($"{Path.GetFileName(category)}/{Path.GetFileName(d)}", d)))
            .OrderBy(d => d.Id, StringComparer.Ordinal)];
    }

    public static BenchDocument ReadGolden(CorpusDocument document)
    {
        ArgumentNullException.ThrowIfNull(document);
        return ReadBench(document.GoldenDirectory);
    }

    /// <summary>Reads a document in golden form: a corpus golden folder or a candidate saved by the benchmark run.</summary>
    public static BenchDocument ReadBench(string dir)
    {
        var text = File.ReadAllText(Path.Combine(dir, "text.txt")).ReplaceLineEndings("\n");
        return new BenchDocument
        {
            Paragraphs = [.. text.Split("\n\n").Select(p => p.Trim()).Where(p => p.Length > 0)],
            Layout = ReadOptional<LayoutFile>(dir, "layout.json")?.Pages,
            Tables = ReadOptional<TablesFile>(dir, "tables.json")?.Tables,
            Spans = ReadOptional<FontsFile>(dir, "fonts.json")?.Spans,
        };
    }

    public static void WriteGolden(string goldenDirectory, BenchDocument golden)
    {
        ArgumentNullException.ThrowIfNull(golden);
        Directory.CreateDirectory(goldenDirectory);
        Write(Path.Combine(goldenDirectory, "text.txt"), string.Join("\n\n", golden.Paragraphs) + "\n");
        if (golden.Layout is { } layout) WriteJson(Path.Combine(goldenDirectory, "layout.json"), new LayoutFile(layout));
        if (golden.Tables is { } tables) WriteJson(Path.Combine(goldenDirectory, "tables.json"), new TablesFile(tables));
        if (golden.Spans is { } spans) WriteJson(Path.Combine(goldenDirectory, "fonts.json"), new FontsFile(spans));
    }

    public static void WriteMeta(string directory, CorpusMeta meta) => WriteJson(Path.Combine(directory, "meta.json"), meta);

    /// <summary>SPDX licences that allow a document in the public corpus (redistribution permitted).</summary>
    public static readonly IReadOnlySet<string> AllowedLicenses = new HashSet<string>(StringComparer.Ordinal)
    {
        "CC0-1.0", "PDDL-1.0", "CC-BY-4.0", "CC-BY-SA-4.0", "MIT", "Apache-2.0", "AGPL-3.0-or-later", "LicenseRef-PublicDomain",
    };

    /// <summary>Hygiene of a corpus (CLAUDE.md §3, plan §9.4): every document has a complete meta.json and a golden text.
    /// The public corpus also needs an allowed licence and no personal data; the private corpus (never committed) may
    /// hold real documents shared with permission, so it needs only a licence or permission note. Returns one message per
    /// problem.</summary>
    public static IReadOnlyList<string> Validate(string root, bool privateCorpus = false)
    {
        var problems = new List<string>();
        foreach (var document in List(root))
        {
            var path = Path.Combine(document.Directory, "meta.json");
            CorpusMeta? meta = null;
            try { meta = File.Exists(path) ? JsonSerializer.Deserialize<CorpusMeta>(File.ReadAllText(path), Json) : null; }
            catch (JsonException e) { problems.Add($"{document.Id}: meta.json is invalid ({e.Message})"); continue; }
            if (meta is null) { problems.Add($"{document.Id}: meta.json is missing"); continue; }
            if (meta.Id != document.Id) problems.Add($"{document.Id}: meta.json id is '{meta.Id}'");
            if (meta.Category != document.Category) problems.Add($"{document.Id}: meta.json category is '{meta.Category}'");
            if (string.IsNullOrWhiteSpace(meta.Source)) problems.Add($"{document.Id}: meta.json has no source");
            if (privateCorpus)
            {
                if (string.IsNullOrWhiteSpace(meta.License)) problems.Add($"{document.Id}: meta.json has no licence or permission");
            }
            else
            {
                if (!AllowedLicenses.Contains(meta.License ?? "")) problems.Add($"{document.Id}: licence '{meta.License}' is not in the allowlist");
                if (meta.ContainsPersonalData) problems.Add($"{document.Id}: contains personal data; it belongs in tests/corpus-private");
            }
            if (!File.Exists(Path.Combine(document.GoldenDirectory, "text.txt"))) problems.Add($"{document.Id}: golden/text.txt is missing");
        }
        return problems;
    }

    internal static void WriteJson<T>(string path, T value) => Write(path, JsonSerializer.Serialize(value, Json) + "\n");

    private static void Write(string path, string text) => File.WriteAllText(path, text.ReplaceLineEndings("\n"));

    private static T? ReadOptional<T>(string directory, string name) where T : class
    {
        var path = Path.Combine(directory, name);
        return File.Exists(path) ? JsonSerializer.Deserialize<T>(File.ReadAllText(path), Json) : null;
    }

    private sealed record LayoutFile(IReadOnlyList<LayoutPage> Pages);

    private sealed record TablesFile(IReadOnlyList<BenchTable> Tables);

    private sealed record FontsFile(IReadOnlyList<TextSpan> Spans);
}
