// Copyright (C) 2026 SalSoftware
// SPDX-License-Identifier: AGPL-3.0-or-later

using System.Runtime.Versioning;
using Microsoft.Win32;
using SalPDF.Conversion;
using SalPDF.UI.Resources;
using SalPDF.UI.Services;

namespace SalPDF.Desktop;

/// <summary>
/// The "SalPDF" menu on a right click in Explorer, whichever program opens those files: combine, split, convert and
/// compress PDF files; Office files and pictures become PDF. Windows 11 has it under "Show more options"; its own short menu
/// only takes entries of packaged applications: the copy from the Microsoft Store has the same menu from native/explorer.
/// <para>
/// Plain registry verbs, without code of SalPDF inside Explorer. For several files Windows starts the command once for each
/// ("Player": up to 100 files; with more the menu is not shown), see <see cref="QuickRequest"/>.
/// </para>
/// </summary>
[SupportedOSPlatform("windows")]
internal static class ExplorerMenu
{
    internal const string Types = @"Software\Classes\SystemFileAssociations";
    private const string Verb = "SalPDF";
    private const string SeveralFiles = "Player";

    /// <summary>ECF_SEPARATORBEFORE: a line above the entry.</summary>
    private const int LineAbove = 0x20;

    private sealed record Entry(QuickAction Action, string Text, bool NewGroup = false);

    private static Entry[] ForPdf =>
    [
        new(QuickAction.Combine, Strings.MenuCombine),
        new(QuickAction.Split, Strings.MenuSplit),
        new(QuickAction.ToWord, Strings.MenuToWord, NewGroup: true),
        new(QuickAction.ToExcel, Strings.MenuToExcel),
        new(QuickAction.ToPowerPoint, Strings.MenuToPowerPoint),
        new(QuickAction.Compress, Strings.MenuCompress, NewGroup: true),
    ];

    private static Entry[] ForOffice => [new(QuickAction.ToPdf, Strings.MenuToPdf)];

    private static Entry[] ForImages => [new(QuickAction.ToPdf, Strings.MenuToPdf), new(QuickAction.Combine, Strings.MenuCombineToPdf)];

    private static IEnumerable<(string Extension, Entry[] Entries)> All =>
        [(".pdf", ForPdf), .. OfficeToPdf.Extensions.Select(e => (e, ForOffice)), .. QuickRequest.ImageExtensions.Select(e => (e, ForImages))];

    /// <summary>The entries of each file type, for the test that compares them with the Store copy's menu (native/explorer).</summary>
    internal static IEnumerable<(string Extension, (string Action, string Text, bool LineAbove)[] Entries)> Entries =>
        All.Select(t => (t.Extension, t.Entries.Select(e => (QuickRequest.NameOf(e.Action), e.Text, e.NewGroup)).ToArray()));

    public static void Register(RegistryKey root, string executable)
    {
        foreach (var (extension, entries) in All) Write(root, extension, executable, entries);
    }

    /// <summary>The menu of PDF files for another file type, so a test leaves the real ones alone.</summary>
    internal static void RegisterAsPdf(RegistryKey root, string extension, string executable) => Write(root, extension, executable, ForPdf);

    private static void Write(RegistryKey root, string extension, string executable, Entry[] entries)
    {
        Remove(root, extension); // entries of an earlier version too
        foreach (var (key, name, value) in Values(extension, executable, entries))
        {
            using var opened = root.CreateSubKey(key);
            opened.SetValue(name, value);
        }
    }

    /// <summary>Whether all entries are there and start <paramref name="executable"/>, with the texts of the language in use
    /// unless <paramref name="anyLanguage"/>.</summary>
    public static bool IsRegistered(RegistryKey root, string executable, bool anyLanguage = false) => All.All(type =>
        Values(type.Extension, executable, type.Entries).All(expected =>
        {
            using var key = root.OpenSubKey(expected.Key);
            var value = key?.GetValue(expected.Name);
            return Equals(value, expected.Value) || (anyLanguage && expected.Name == "MUIVerb" && value is string);
        }));

    public static void Unregister(RegistryKey root)
    {
        foreach (var (extension, _) in All) Remove(root, extension);
    }

    internal static void Remove(RegistryKey root, string extension) =>
        root.DeleteSubKeyTree($@"{Types}\{extension}\shell\{Verb}", throwOnMissingSubKey: false);

    private static IEnumerable<(string Key, string Name, object Value)> Values(string extension, string executable, Entry[] entries)
    {
        var menu = $@"{Types}\{extension}\shell\{Verb}";
        yield return (menu, "MUIVerb", "SalPDF");
        yield return (menu, "Icon", $"\"{executable}\",0");
        yield return (menu, "SubCommands", ""); // the entries are in "shell" below
        yield return (menu, "MultiSelectModel", SeveralFiles);
        for (var i = 0; i < entries.Length; i++)
        {
            var (action, text, newGroup) = entries[i];
            // Windows lists them in order of their key names.
            var key = $@"{menu}\shell\{i + 1}-{QuickRequest.NameOf(action)}";
            yield return (key, "MUIVerb", text);
            yield return (key, "MultiSelectModel", SeveralFiles);
            if (newGroup) yield return (key, "CommandFlags", LineAbove);
            yield return ($@"{key}\command", "", $"\"{executable}\" {QuickRequest.CommandName} {QuickRequest.NameOf(action)} \"%1\"");
        }
    }
}
