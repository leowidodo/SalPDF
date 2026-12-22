// Copyright (C) 2026 SalSoftware
// SPDX-License-Identifier: AGPL-3.0-or-later

using System.Globalization;
using System.Text.RegularExpressions;

namespace SalPDF.UI.Services;

/// <summary>
/// The few points an update package carries about what is new in it (packaging/release-notes.py --short): a list per
/// language, each after a line such as <c>&lt;!-- id --&gt;</c>. They are shown as plain text only.
/// </summary>
public static partial class ReleaseNotes
{
    private const int MaxPoints = 8;
    private const int MaxLength = 300;

    /// <summary>The points in the language of the menus, else in English; empty when the package says nothing.</summary>
    public static IReadOnlyList<string> Points(string? notes, CultureInfo language)
    {
        ArgumentNullException.ThrowIfNull(language);
        var lists = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
        var name = "en"; // notes without a language line
        foreach (var raw in (notes ?? "").Split('\n'))
        {
            var line = raw.Trim();
            if (LanguageLine().Match(line) is { Success: true } marker)
            {
                name = marker.Groups[1].Value;
                continue;
            }
            if (line is not (['-' or '*', ' ', ..])) continue;
            if (!lists.TryGetValue(name, out var points)) lists[name] = points = [];
            var point = line[2..].Trim();
            if (point.Length > 0 && points.Count < MaxPoints) points.Add(point.Length > MaxLength ? point[..MaxLength] + "…" : point);
        }
        for (var culture = language; culture.Name.Length > 0; culture = culture.Parent)
            if (lists.TryGetValue(culture.Name, out var own)) return own;
        return lists.GetValueOrDefault("en") ?? [];
    }

    [GeneratedRegex("^<!--\\s*([A-Za-z]{2,3}(?:-[A-Za-z0-9]+)*)\\s*-->$")]
    private static partial Regex LanguageLine();
}
