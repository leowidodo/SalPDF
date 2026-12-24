// Copyright (C) 2026 SalSoftware
// SPDX-License-Identifier: AGPL-3.0-or-later

using SalPDF.Conversion;

namespace SalPDF.UI.Services;

/// <summary>What the "SalPDF" menu of Explorer does with the files picked there.</summary>
public enum QuickAction
{
    Combine,
    Split,
    ToWord,
    ToExcel,
    ToPowerPoint,
    Compress,
    ToPdf,
}

/// <summary>
/// Work on files without opening them: <c>SalPDF quick combine a.pdf b.pdf</c>. Explorer starts SalPDF once for each file
/// picked, so the files of one selection may come in several requests, one after the other.
/// </summary>
public sealed record QuickRequest(QuickAction Action, IReadOnlyList<string> Files)
{
    /// <summary>The first word on the command line.</summary>
    public const string CommandName = "quick";

    private static readonly (string Name, QuickAction Action)[] s_actions =
    [
        ("combine", QuickAction.Combine), ("split", QuickAction.Split), ("to-word", QuickAction.ToWord), ("to-excel", QuickAction.ToExcel),
        ("to-powerpoint", QuickAction.ToPowerPoint), ("compress", QuickAction.Compress), ("to-pdf", QuickAction.ToPdf),
    ];

    private static readonly string[] s_images = [".png", ".jpg", ".jpeg", ".bmp", ".tif", ".tiff", ".gif"];

    /// <summary>The pictures SalPDF makes pages of.</summary>
    public static IReadOnlyList<string> ImageExtensions => s_images;

    public static string NameOf(QuickAction action) => s_actions.First(a => a.Action == action).Name;

    public static QuickAction? ActionOf(string? name) => s_actions.Where(a => a.Name == name).Select(a => (QuickAction?)a.Action).FirstOrDefault();

    public static bool IsImage(string path) => s_images.Contains(Path.GetExtension(path), StringComparer.OrdinalIgnoreCase);

    /// <summary>The request in <paramref name="args"/>, or <c>null</c> when they are something else (files to open).</summary>
    public static QuickRequest? Parse(IReadOnlyList<string> args)
    {
        ArgumentNullException.ThrowIfNull(args);
        return args.Count >= 2 && args[0] == CommandName && ActionOf(args[1]) is { } action
            ? new QuickRequest(action, [.. args.Skip(2).Where(File.Exists).Select(Path.GetFullPath)])
            : null;
    }

    /// <summary>Whether <paramref name="action"/> can be done with this kind of file.</summary>
    public static bool Takes(QuickAction action, string path)
    {
        var pdf = string.Equals(Path.GetExtension(path), ".pdf", StringComparison.OrdinalIgnoreCase);
        return action switch
        {
            QuickAction.Combine => pdf || IsImage(path),
            QuickAction.ToPdf => IsImage(path) || OfficeToPdf.IsOfficeFile(path),
            _ => pdf,
        };
    }
}
