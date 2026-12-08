// Copyright (C) 2026 Leo R Widodo
// SPDX-License-Identifier: AGPL-3.0-or-later

using SalPDF.Setup.Resources;

namespace SalPDF.Setup.Model;

/// <summary>Rules for the installation folder that need no file system: the wizard checks these as the user types.</summary>
public static class InstallFolder
{
    public const string AppFolderName = "SalPDF";

    /// <summary>
    /// The folder for a folder the user picked: a "SalPDF" folder inside it, unless it already is one. Velopack empties
    /// the installation folder, so SalPDF never goes straight into a folder such as Documents.
    /// </summary>
    public static string FromPicked(string picked)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(picked);
        var trimmed = picked.Trim().TrimEnd('\\', '/');
        if (trimmed.Length == 0) trimmed = picked.Trim();
        return string.Equals(Path.GetFileName(trimmed), AppFolderName, StringComparison.OrdinalIgnoreCase)
            ? trimmed
            : Path.Combine(trimmed, AppFolderName);
    }

    /// <summary>Why <paramref name="folder"/> is not a usable path, or <c>null</c>.</summary>
    public static string? Problem(string? folder)
    {
        if (string.IsNullOrWhiteSpace(folder)) return SetupStrings.FolderRequired;
        var value = folder.Trim();
        if (value.IndexOfAny(Path.GetInvalidPathChars()) >= 0 || value.IndexOfAny(['*', '?', '"', '<', '>', '|']) >= 0)
            return SetupStrings.FolderInvalid;
        if (!Path.IsPathFullyQualified(value)) return SetupStrings.FolderNotFull;
        var root = Path.GetPathRoot(value);
        if (root is null || string.Equals(Path.TrimEndingDirectorySeparator(value), Path.TrimEndingDirectorySeparator(root),
                StringComparison.OrdinalIgnoreCase))
            return SetupStrings.FolderIsDrive;
        return null;
    }

    /// <summary>True when <paramref name="a"/> and <paramref name="b"/> name the same folder (Windows: case-insensitive).</summary>
    public static bool Same(string a, string b) =>
        string.Equals(Path.TrimEndingDirectorySeparator(Path.GetFullPath(a)), Path.TrimEndingDirectorySeparator(Path.GetFullPath(b)),
            StringComparison.OrdinalIgnoreCase);

    /// <summary>True when <paramref name="folder"/> is <paramref name="parent"/> or inside it (Windows: case-insensitive).</summary>
    public static bool IsInside(string folder, string parent)
    {
        if (string.IsNullOrEmpty(parent)) return false;
        var inner = Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder));
        var outer = Path.TrimEndingDirectorySeparator(Path.GetFullPath(parent));
        return string.Equals(inner, outer, StringComparison.OrdinalIgnoreCase)
            || inner.StartsWith(outer + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
    }
}
