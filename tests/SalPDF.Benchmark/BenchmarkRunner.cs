// Copyright (C) 2026 Leo R Widodo
// SPDX-License-Identifier: AGPL-3.0-or-later

using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using SalPDF.Benchmark.Converters;
using SalPDF.Benchmark.Corpus;
using SalPDF.Benchmark.Gate;
using SalPDF.Benchmark.Scoring;
using SalPDF.Engine;

namespace SalPDF.Benchmark;

/// <summary>Runs every converter over every corpus document and scores the outputs against the goldens.</summary>
public sealed class BenchmarkRunner(IReadOnlyList<IBenchConverter> converters, MetricWeights weights)
{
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
                var output = Path.Combine(outputRoot, "outputs", document.Category, Path.GetFileName(document.Directory), converter.Format);
                try
                {
                    Directory.CreateDirectory(output);
                    var candidate = converter.Convert(document.SourcePath, output, cancellationToken);
                    var scores = Scorer.Score(golden, candidate, weights.For(converter.Format));
                    results.SetScores(document.Id, converter.Format, scores);
                    log.WriteLine($"{document.Id,-28} {converter.Format,-5} {RegressionGate.F(scores[Metrics.Composite])}");
                }
                catch (Exception e) when (e is not OperationCanceledException)
                {
                    results.AddFailure(document.Id, converter.Format, $"{e.GetType().Name}: {e.Message}");
                    log.WriteLine($"{document.Id,-28} {converter.Format,-5} FAILED {e.GetType().Name}: {e.Message}");
                }
            }
        }
        results.RecomputeCategories();
        return results;
    }
}

/// <summary>
/// The toolchain recorded next to the scores (CLAUDE.md §4 rule 2, plan §10.2). Every value that can change scores
/// without a code change in the converters belongs here; the gate fails when one differs from the baseline.
/// </summary>
public static class Toolchain
{
    /// <summary>Bump when a metric or the scoring changes; the PR then records the new toolchain.</summary>
    public const string ScoringVersion = "1";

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
            ["scoring"] = ScoringVersion,
        };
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
