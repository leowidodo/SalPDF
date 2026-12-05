// Copyright (C) 2026 Leo R Widodo
// SPDX-License-Identifier: AGPL-3.0-or-later

using System.Text.Json;
using System.Text.Json.Serialization;
using SalPDF.Benchmark.Scoring;

namespace SalPDF.Benchmark.Gate;

/// <summary>
/// Scores per document × format × metric, the toolchain that produced them and the per-category means
/// (docs/MIGRATION_PLAN.md §10.2). The same shape is used for <c>tests/corpus/baseline.json</c> and for the results of a
/// benchmark run, which additionally lists the conversions that failed. Keys are kept sorted so the file diffs cleanly.
/// </summary>
public sealed class ScoreSheet
{
    public int Schema { get; set; } = 1;

    public SortedDictionary<string, string> Toolchain { get; set; } = new(StringComparer.Ordinal);

    /// <summary>"category/doc-id" → format → metric → score.</summary>
    public SortedDictionary<string, SortedDictionary<string, SortedDictionary<string, double>>> Documents { get; set; } = new(StringComparer.Ordinal);

    /// <summary>category → format → mean composite of the category's documents.</summary>
    public SortedDictionary<string, SortedDictionary<string, double>> Categories { get; set; } = new(StringComparer.Ordinal);

    /// <summary>Results only: "category/doc-id" → format → error. Never present in a baseline.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public SortedDictionary<string, SortedDictionary<string, string>>? Failures { get; set; }

    private static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = true,
    };

    public static ScoreSheet Load(string path) =>
        JsonSerializer.Deserialize<ScoreSheet>(File.ReadAllText(path), Json) ?? throw new FormatException($"{path} is empty.");

    public void Save(string path)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
        File.WriteAllText(path, JsonSerializer.Serialize(this, Json).ReplaceLineEndings("\n") + "\n");
    }

    public static string CategoryOf(string documentId) =>
        documentId.Split('/') is [var category, _] ? category : throw new FormatException($"Document id '{documentId}' is not category/doc-id.");

    public void SetScores(string documentId, string format, IReadOnlyDictionary<string, double> scores)
    {
        ArgumentNullException.ThrowIfNull(scores);
        CategoryOf(documentId);
        if (!Documents.TryGetValue(documentId, out var formats))
            Documents[documentId] = formats = new(StringComparer.Ordinal);
        formats[format] = new SortedDictionary<string, double>(scores.ToDictionary(), StringComparer.Ordinal);
    }

    public void AddFailure(string documentId, string format, string error)
    {
        Failures ??= new(StringComparer.Ordinal);
        if (!Failures.TryGetValue(documentId, out var formats))
            Failures[documentId] = formats = new(StringComparer.Ordinal);
        formats[format] = error;
    }

    /// <summary>Recomputes <see cref="Categories"/> as the mean composite per category × format. Entries that only hold
    /// the legacy reference (a format SalPDF does not produce yet) have no composite and are left out.</summary>
    public void RecomputeCategories()
    {
        Categories = new(StringComparer.Ordinal);
        foreach (var group in Documents
            .SelectMany(d => d.Value.Where(f => f.Value.ContainsKey(Metrics.Composite))
                .Select(f => (Category: CategoryOf(d.Key), Format: f.Key, Score: f.Value[Metrics.Composite])))
            .GroupBy(x => (x.Category, x.Format)))
        {
            if (!Categories.TryGetValue(group.Key.Category, out var formats))
                Categories[group.Key.Category] = formats = new(StringComparer.Ordinal);
            formats[group.Key.Format] = Math.Round(group.Average(x => x.Score), 6);
        }
    }
}
