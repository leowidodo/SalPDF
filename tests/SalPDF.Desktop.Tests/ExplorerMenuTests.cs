// Copyright (C) 2026 SalSoftware
// SPDX-License-Identifier: AGPL-3.0-or-later

using System.Diagnostics;
using System.Globalization;
using System.Runtime.Versioning;
using Microsoft.Win32;
using SalPDF.UI.Resources;
using SalPDF.UI.Services;
using Xunit;

namespace SalPDF.Desktop.Tests;

/// <summary>The "SalPDF" menu of Explorer, in a registry branch of its own and in the menu Windows really makes.</summary>
[SupportedOSPlatform("windows")]
public sealed class ExplorerMenuTests : IDisposable
{
    private const string Program = @"C:\Programs\SalPDF\SalPDF.exe";
    private readonly string _branch = $@"Software\SalPDF-test-{Guid.NewGuid():N}";
    private readonly string _folder = Path.Combine(Path.GetTempPath(), $"salpdf-menu-{Guid.NewGuid():N}");
    private readonly CultureInfo? _language = Strings.Culture;

    public ExplorerMenuTests()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "The menu of Explorer exists on Windows only.");
        Strings.Culture = CultureInfo.GetCultureInfo("en");
        Directory.CreateDirectory(_folder);
    }

    public void Dispose()
    {
        Strings.Culture = _language;
        if (!OperatingSystem.IsWindows()) return;
        Registry.CurrentUser.DeleteSubKeyTree(_branch, throwOnMissingSubKey: false);
        if (Directory.Exists(_folder)) Directory.Delete(_folder, recursive: true);
    }

    [Fact]
    public void Register_WritesEveryType_AndUnregisterLeavesNothing()
    {
        using var root = Registry.CurrentUser.CreateSubKey(_branch);
        Assert.False(ExplorerMenu.IsRegistered(root, Program));
        ExplorerMenu.Register(root, Program);
        Assert.True(ExplorerMenu.IsRegistered(root, Program));
        Assert.False(ExplorerMenu.IsRegistered(root, @"D:\Elsewhere\SalPDF.exe")); // SalPDF was moved

        using (var command = root.OpenSubKey($@"{ExplorerMenu.Types}\.pdf\shell\SalPDF\shell\1-combine\command"))
            Assert.Equal($"\"{Program}\" quick combine \"%1\"", command?.GetValue(""));
        using (var menu = root.OpenSubKey($@"{ExplorerMenu.Types}\.pdf\shell\SalPDF"))
            Assert.Equal($"\"{Program}\",0", menu?.GetValue("Icon"));
        using (var types = root.OpenSubKey(ExplorerMenu.Types))
            Assert.Equal([".bmp", ".docx", ".gif", ".jpeg", ".jpg", ".pdf", ".png", ".pptx", ".tif", ".tiff", ".xlsx"], types!.GetSubKeyNames().Order(StringComparer.Ordinal));

        ExplorerMenu.Unregister(root);
        using var left = root.OpenSubKey($@"{ExplorerMenu.Types}\.pdf\shell");
        Assert.Empty(left!.GetSubKeyNames());
    }

    [Fact]
    public void AnotherLanguage_IsRegisteredAgain_ExceptForAllUsers()
    {
        using var root = Registry.CurrentUser.CreateSubKey(_branch);
        ExplorerMenu.Register(root, Program);
        Strings.Culture = CultureInfo.GetCultureInfo("id");
        Assert.False(ExplorerMenu.IsRegistered(root, Program));
        Assert.True(ExplorerMenu.IsRegistered(root, Program, anyLanguage: true));
        ExplorerMenu.Register(root, Program);
        using var key = root.OpenSubKey($@"{ExplorerMenu.Types}\.pdf\shell\SalPDF\shell\1-combine");
        Assert.Equal("Gabungkan…", key?.GetValue("MUIVerb"));
    }

    /// <summary>Every command of the menu is one SalPDF understands.</summary>
    [Fact]
    public void Commands_AreUnderstood()
    {
        var file = Path.Combine(_folder, "a.pdf");
        File.WriteAllText(file, "x");
        foreach (var action in Enum.GetValues<QuickAction>())
        {
            var request = QuickRequest.Parse([QuickRequest.CommandName, QuickRequest.NameOf(action), file]);
            Assert.Equal(action, request?.Action);
            Assert.Equal([file], request?.Files);
        }
        Assert.Null(QuickRequest.Parse([file]));
        Assert.Null(QuickRequest.Parse([QuickRequest.CommandName, "unknown", file]));
    }

    /// <summary>
    /// What Windows makes of the entries: for one PDF and for several, and a click starts SalPDF once for each file. Under a made-up file type; the commands leave a mark beside the file instead of starting SalPDF.
    /// </summary>
    [Fact]
    public async Task WindowsShowsTheMenu_AndStartsItForEachFile()
    {
        var extension = $".salpdf{Guid.NewGuid().ToString("N")[..8]}";
        try
        {
            ExplorerMenu.RegisterAsPdf(Registry.CurrentUser, extension, Program);
            // Windows takes pictures from the icon cache of the account, which can be locked where tests run (seen in a packaged
            // terminal: even Notepad's icon never came). The icon's value is checked in the first test.
            using (var menu = Registry.CurrentUser.OpenSubKey($@"{ExplorerMenu.Types}\{extension}\shell\SalPDF", writable: true)!) menu.DeleteValue("Icon");
            using (var entries = Registry.CurrentUser.OpenSubKey($@"{ExplorerMenu.Types}\{extension}\shell\SalPDF\shell")!)
                foreach (var name in entries.GetSubKeyNames())
                {
                    using var command = entries.OpenSubKey($@"{name}\command", writable: true)!;
                    command.SetValue("", $"\"{Environment.SystemDirectory}\\cmd.exe\" /d /c copy nul \"%1.{name}\"");
                }
            using var type = Registry.CurrentUser.OpenSubKey($@"{ExplorerMenu.Types}\{extension}")!;
            var files = Enumerable.Range(1, 101).Select(i => Path.Combine(_folder, $"File {i}{extension}")).ToList();
            foreach (var file in files) File.WriteAllText(file, "x");

            string[] all = [Strings.MenuCombine, Strings.MenuSplit, Strings.MenuToWord, Strings.MenuToExcel, Strings.MenuToPowerPoint, Strings.MenuCompress];
            foreach (var count in new[] { 1, 2, 16, 100 }) Assert.Equal(all, ShellMenu.Entries(files[..count], type, "SalPDF"));
            Assert.Empty(ShellMenu.Entries(files, type, "SalPDF")); // more than Windows allows

            ShellMenu.Entries(files[..20], type, "SalPDF", Strings.MenuCombine);
            var clock = Stopwatch.StartNew();
            while (Marks() < 20 && clock.Elapsed < TimeSpan.FromSeconds(30)) await Task.Delay(50, TestContext.Current.CancellationToken);
            Assert.Equal(20, Marks());
        }
        finally
        {
            ExplorerMenu.Remove(Registry.CurrentUser, extension);
            Registry.CurrentUser.DeleteSubKeyTree($@"{ExplorerMenu.Types}\{extension}", throwOnMissingSubKey: false);
        }

        int Marks() => Directory.GetFiles(_folder, "*.1-combine").Length;
    }
}
