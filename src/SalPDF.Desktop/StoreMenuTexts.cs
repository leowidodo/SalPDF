// Copyright (C) 2026 SalSoftware
// SPDX-License-Identifier: AGPL-3.0-or-later

using System.Runtime.Versioning;
using SalPDF.UI;
using SalPDF.UI.Resources;

namespace SalPDF.Desktop;

/// <summary>
/// The texts of the menu of Explorer for the copy from the Microsoft Store, in the language chosen in SalPDF: that menu is
/// native code (native/explorer) without the texts of SalPDF, and reads them from this file.
/// </summary>
[SupportedOSPlatform("windows")]
internal static class StoreMenuTexts
{
    /// <summary>As in native/explorer/salpdf_explorer.c.</summary>
    public const string FileName = "explorer-menu.txt";

    internal static string Content() => string.Join('\n', new (string Key, string Text)[]
    {
        (nameof(Strings.MenuCombine), Strings.MenuCombine),
        (nameof(Strings.MenuSplit), Strings.MenuSplit),
        (nameof(Strings.MenuToWord), Strings.MenuToWord),
        (nameof(Strings.MenuToExcel), Strings.MenuToExcel),
        (nameof(Strings.MenuToPowerPoint), Strings.MenuToPowerPoint),
        (nameof(Strings.MenuCompress), Strings.MenuCompress),
        (nameof(Strings.MenuToPdf), Strings.MenuToPdf),
        (nameof(Strings.MenuCombineToPdf), Strings.MenuCombineToPdf),
    }.Select(entry => $"{entry.Key}={entry.Text}"));

    /// <summary>Writes them into the package's folder <paramref name="settings"/> unless they are there already.</summary>
    public static void Write(string settings)
    {
        var path = Path.Combine(settings, FileName);
        var content = Content();
        try
        {
            if (!File.Exists(path) || File.ReadAllText(path) != content) File.WriteAllText(path, content);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            App.Log.Warn($"The texts of the menu of Explorer were not written: {ex.Message}");
        }
    }
}
