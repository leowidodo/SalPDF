// Copyright (C) 2026 Leo R Widodo
// SPDX-License-Identifier: AGPL-3.0-or-later

using System.Reflection;

namespace SalPDF.Core;

/// <summary>
/// The version as people read it, continuing 0.28: "0.29" for every build of 0.29 (a patch only when it is not 0:
/// "0.29.1"), test builds and pre-releases included (owner's decision 2026-12-08). The full version ("0.29.0-ci.28")
/// stays for the updater, error reports, logs and a small line in the About window. Shared with the setup wizard
/// (linked into SalPDF.Setup).
/// </summary>
public static class ProductVersion
{
    /// <summary>The version of the assembly given, as <see cref="Display(string?)"/> shows it.</summary>
    public static string Of(Assembly assembly) => Display(Informational(assembly));

    /// <summary>The full version of the assembly given, as <see cref="Full(string?)"/> gives it.</summary>
    public static string FullOf(Assembly assembly) => Full(Informational(assembly));

    /// <summary>"0.29" for "0.29.0", "0.29.0-ci.28" or "0.29.0-beta.1+3f2a9c1"; "0.29.1" for "0.29.1-ci.30".</summary>
    public static string Display(string? informational)
    {
        var full = Full(informational);
        if (full == "?") return full;
        var dash = full.IndexOf('-', StringComparison.Ordinal);
        var core = dash < 0 ? full : full[..dash];
        var parts = core.Split('.');
        return parts.Length == 3 && parts[2] == "0" ? parts[0] + "." + parts[1] : core;
    }

    /// <summary>The version without the commit hash after '+': "0.29.0-ci.28". For error reports and logs.</summary>
    public static string Full(string? informational) =>
        string.IsNullOrWhiteSpace(informational) ? "?" : informational.Split('+')[0].Trim();

    /// <summary>Whether a version is a test build or pre-release ("0.29.0-ci.28"), which people see as its release.</summary>
    public static bool IsPrerelease(string? informational) => Full(informational).Contains('-', StringComparison.Ordinal);

    private static string? Informational(Assembly assembly)
    {
        ArgumentNullException.ThrowIfNull(assembly);
        return assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
    }
}
