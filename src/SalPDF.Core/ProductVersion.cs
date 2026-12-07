// Copyright (C) 2026 Leo R Widodo
// SPDX-License-Identifier: AGPL-3.0-or-later

using System.Globalization;
using System.Reflection;

namespace SalPDF.Core;

/// <summary>
/// The version as people read it, continuing 0.28: "0.29" for a release (a patch only when it is not 0: "0.29.1"),
/// "0.29 (build 26)" for a test build "0.29.0-ci.26", and "0.29 (beta.1)" for another pre-release. The commit hash after
/// '+' is left out. Shared with the setup wizard (linked into SalPDF.Setup).
/// </summary>
public static class ProductVersion
{
    /// <summary>The version of the assembly given, as <see cref="Display(string?)"/> shows it.</summary>
    public static string Of(Assembly assembly)
    {
        ArgumentNullException.ThrowIfNull(assembly);
        return Display(assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion);
    }

    public static string Display(string? informational)
    {
        if (string.IsNullOrWhiteSpace(informational)) return "?";
        var text = informational.Split('+')[0].Trim();
        var dash = text.IndexOf('-', StringComparison.Ordinal);
        var core = dash < 0 ? text : text[..dash];
        var pre = dash < 0 ? "" : text[(dash + 1)..];
        var parts = core.Split('.');
        if (parts.Length == 3 && parts[2] == "0") core = parts[0] + "." + parts[1];
        if (pre.Length == 0) return core;
        if (pre.StartsWith("ci.", StringComparison.OrdinalIgnoreCase) && int.TryParse(pre[3..], NumberStyles.None, CultureInfo.InvariantCulture, out var build))
            return string.Create(CultureInfo.InvariantCulture, $"{core} (build {build})");
        return $"{core} ({pre})";
    }
}
