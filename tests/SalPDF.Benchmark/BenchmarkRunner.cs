// Copyright (C) 2026 Leo R Widodo
// SPDX-License-Identifier: AGPL-3.0-or-later

using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using SalPDF.Benchmark.Converters;
using SalPDF.Benchmark.Corpus;
using SalPDF.Benchmark.Gate;
using SalPDF.Benchmark.Readers;
using SalPDF.Benchmark.Scoring;
using SalPDF.Engine;

namespace SalPDF.Benchmark;

/// <summary>Runs every converter over every corpus document and scores the outputs against the goldens.</summary>
public sealed class BenchmarkRunner(IReadOnlyList<IBenchConverter> converters, MetricWeights weights)
{
    /// <summary>Folder in <c>outputs/&lt;category&gt;/&lt;doc&gt;/&lt;format&gt;/</c> with the converted result in golden form.</summary>
    public const string CandidateFolder = "candidate";

    /// <summary>Output folder of one document × format below <paramref name="outputsRoot"/> (the run's <c>outputs/</c>).</summary>
    public static string OutputFolder(string outputsRoot, string documentId, string format) =>
        Path.Combine(outputsRoot, ScoreSheet.CategoryOf(documentId), documentId[(documentId.IndexOf('/', StringComparison.Ordinal) + 1)..], format);

    public ScoreSheet Run(IReadOnlyList<CorpusDocument> documents, string outputRoot, IReadOnlyDictionary<string, string> toolchain,
        TextWriter log, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(documents);
        ArgumentNullException.ThrowIfNull(toolchain);
        ArgumentNullException.ThrowIfNull(log);
        var results = new ScoreSheet { Toolchain = new(toolchain.ToDictionary(), StringComparer.Ordinal) };
        foreach (var document in documents)
        {
            var golden = CorpusStore.ReadGolden(document);
            foreach (var converter in converters)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (!converter.Accepts(document.SourcePath)) continue;
                var output = OutputFolder(Path.Combine(outputRoot, "outputs"), document.Id, converter.Format);
                try
                {
                    Directory.CreateDirectory(output);
                    var candidate = converter.Convert(document.SourcePath, document.Category, output, cancellationToken);
                    // Kept in golden form so the report can draw it, also as the "baseline" of a later base-branch run.
                    CorpusStore.WriteGolden(Path.Combine(output, CandidateFolder), candidate);
                    var scores = Scorer.Score(golden, candidate, weights.For(converter.Format));
                    foreach (var (metric, value) in converter.Measure(document.SourcePath, output, cancellationToken)) scores[metric] = value;
                    results.SetScores(document.Id, converter.Format, scores);
                    log.WriteLine($"{document.Id,-28} {converter.Format,-5} {RegressionGate.F(scores[Metrics.Composite])}");
                }
                catch (Exception e) when (e is not OperationCanceledException)
                {
                    results.AddFailure(document.Id, converter.Format, $"{e.GetType().Name}: {e.Message}");
                    log.WriteLine($"{document.Id,-28} {converter.Format,-5} FAILED {e.GetType().Name}: {e.Message}");
                }
            }
            ScoreLegacy(document, golden, results, log);
        }
        results.RecomputeCategories();
        return results;
    }

    /// <summary>
    /// The SalPDF 0.28 reference (plan §9.4): <c>legacy/output.&lt;format&gt;</c>, written by tools/SalPDF.LegacyBaseline, is
    /// read back and scored with the format's weights; its composite is stored as the <see cref="Metrics.Legacy"/> metric
    /// next to the format's own scores. A conversion that failed in 0.28 (recorded in legacy.json) scores 0.
    /// </summary>
    private void ScoreLegacy(CorpusDocument document, BenchDocument golden, ScoreSheet results, TextWriter log)
    {
        var folder = Path.Combine(document.Directory, "legacy");
        var info = Path.Combine(folder, "legacy.json");
        if (!File.Exists(info)) return;
        using var json = JsonDocument.Parse(File.ReadAllText(info));
        var errors = json.RootElement.TryGetProperty("errors", out var e) ? e : default;
        foreach (var format in weights.Formats.Where(OfficeReader.Formats.Contains))
        {
            var output = Path.Combine(folder, $"output.{format}");
            double score;
            if (errors.ValueKind == JsonValueKind.Object && errors.TryGetProperty(format, out _)) score = 0;
            else if (File.Exists(output)) score = Scorer.Score(golden, OfficeReader.Read(output), weights.For(format))[Metrics.Composite];
            else continue;
            var scores = new Dictionary<string, double>(
                results.Documents.GetValueOrDefault(document.Id)?.GetValueOrDefault(format) ?? [], StringComparer.Ordinal)
            { [Metrics.Legacy] = score };
            results.SetScores(document.Id, format, scores);
            log.WriteLine($"{document.Id,-28} {format,-5} legacy {RegressionGate.F(score)}");
        }
    }
}

/// <summary>
/// The toolchain recorded next to the scores (CLAUDE.md §4 rule 2, plan §10.2). Every value that can change scores
/// without a code change in the converters belongs here; the gate fails when one differs from the baseline.
/// </summary>
public static class Toolchain
{
    /// <summary>Bump when a metric or the scoring changes; the PR then records the new toolchain.</summary>
    public const string ScoringVersion = "3";

    public static SortedDictionary<string, string> Describe(IPdfEngine engine, string repositoryRoot)
    {
        ArgumentNullException.ThrowIfNull(engine);
        using var globalJson = JsonDocument.Parse(File.ReadAllText(Path.Combine(repositoryRoot, "global.json")));
        return new(StringComparer.Ordinal)
        {
            ["sdk"] = globalJson.RootElement.GetProperty("sdk").GetProperty("version").GetString() ?? "",
            ["runtime"] = $"{Environment.Version.Major}.{Environment.Version.Minor}",
            ["engine"] = $"{engine.Name} {engine.Version}",
            ["shim"] = "sha256:" + HashText(Path.Combine(repositoryRoot, "native", "shim", "salpdf_mupdf.c")),
            ["patches"] = Patches(repositoryRoot),
            ["scoring"] = ScoringVersion,
            ["conversion"] = SalPDF.Conversion.PdfConverter.Toolchain,
            ["tessdata"] = Converters.ScanPdfConverter.TessdataToolchain,
        };
    }

    /// <summary>The fixes applied to the pinned MuPDF (<c>native/patches</c>): name and the start of its hash, or "none".</summary>
    private static string Patches(string repositoryRoot)
    {
        var directory = Path.Combine(repositoryRoot, "native", "patches");
        var patches = Directory.Exists(directory) ? Directory.GetFiles(directory, "*.patch").Order(StringComparer.Ordinal).ToArray() : [];
        return patches.Length == 0 ? "none"
            : string.Join(" ", patches.Select(patch => $"{Path.GetFileName(patch)}@{HashText(patch)[..12]}"));
    }

    /// <summary>SHA-256 of a text file with LF line endings, so a CRLF checkout hashes the same.</summary>
    internal static string HashText(string path) =>
        Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(File.ReadAllText(path).ReplaceLineEndings("\n"))));

    /// <summary>The folder with global.json, searched upwards from <paramref name="start"/>.</summary>
    public static string FindRepositoryRoot(string start)
    {
        for (var directory = new DirectoryInfo(start); directory is not null; directory = directory.Parent)
            if (File.Exists(Path.Combine(directory.FullName, "global.json")) && Directory.Exists(Path.Combine(directory.FullName, "tests")))
                return directory.FullName;
        throw new DirectoryNotFoundException($"No repository root (global.json) above {start}.");
    }
}
