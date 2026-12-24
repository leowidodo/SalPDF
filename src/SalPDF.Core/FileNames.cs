// Copyright (C) 2026 SalSoftware
// SPDX-License-Identifier: AGPL-3.0-or-later

using System.Globalization;

namespace SalPDF.Core;

/// <summary>Files in the order people expect, and names for results that never replace a file.</summary>
public static class FileNames
{
    /// <summary>By name with numbers as numbers, as Explorer lists files: "Chapter 2" comes before "Chapter 10".</summary>
    public static IReadOnlyList<string> InOrder(IEnumerable<string> paths, CultureInfo? culture = null)
    {
        ArgumentNullException.ThrowIfNull(paths);
        var names = StringComparer.Create(culture ?? CultureInfo.CurrentCulture, CompareOptions.IgnoreCase | CompareOptions.NumericOrdering);
        // Without the extension: "Report.pdf" comes before "Report 2.pdf".
        return [.. paths.OrderBy(Path.GetFileNameWithoutExtension, names).ThenBy(p => p, names)];
    }

    /// <summary>
    /// A path in <paramref name="folder"/> where nothing is yet: <c>name.ext</c>, otherwise <c>name (2).ext</c> and so on.
    /// <paramref name="extension"/> has its dot; empty for a folder.
    /// </summary>
    public static string Free(string folder, string name, string extension)
    {
        for (var number = 1; ; number++)
        {
            var path = Path.Combine(folder, number == 1 ? name + extension : string.Create(CultureInfo.InvariantCulture, $"{name} ({number}){extension}"));
            if (!Path.Exists(path)) return path;
        }
    }
}
