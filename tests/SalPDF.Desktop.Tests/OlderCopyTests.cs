// Copyright (C) 2026 SalSoftware
// SPDX-License-Identifier: AGPL-3.0-or-later

using System.Runtime.Versioning;
using Microsoft.Win32;
using SalPDF.UI.Services;
using Xunit;

namespace SalPDF.Desktop.Tests;

/// <summary>A SalPDF installed beside the copy from the Microsoft Store, in a registry branch of the test's own.</summary>
[SupportedOSPlatform("windows")]
public sealed class OlderCopyTests : IDisposable
{
    private readonly string _branch = $@"Software\SalPDF-test-{Guid.NewGuid():N}";
    private readonly string _folder = Path.Combine(Path.GetTempPath(), $"salpdf-older-{Guid.NewGuid():N}");

    public OlderCopyTests()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "The Microsoft Store exists on Windows only.");
        Directory.CreateDirectory(_folder);
    }

    public void Dispose()
    {
        if (!OperatingSystem.IsWindows()) return;
        Registry.CurrentUser.DeleteSubKeyTree(_branch, throwOnMissingSubKey: false);
        if (Directory.Exists(_folder)) Directory.Delete(_folder, recursive: true);
    }

    [Fact]
    public void AnInstalledCopy_IsFoundWithTheVersionSettingsShows_UntilItIsGone()
    {
        using var root = Registry.CurrentUser.CreateSubKey(_branch);
        Assert.Null(OlderCopy.Installed(root, forAllUsers: false));
        using (var entry = root.CreateSubKey(WindowsRegistration.UninstallKey))
        {
            entry.SetValue("InstallLocation", _folder);
            entry.SetValue("DisplayVersion", "0.29.3");
        }
        Assert.Equal(new OlderCopy.Copy("0.29.3", _folder, null, ForAllUsers: false), OlderCopy.Installed(root, forAllUsers: false));
        Directory.Delete(_folder); // an entry left behind
        Assert.Null(OlderCopy.Installed(root, forAllUsers: false));
    }

    /// <summary>The whole search, with Windows Installer, on the computer as it is.</summary>
    [Fact]
    public void Find_WorksOnThisComputer()
    {
        var expected = OlderCopy.Installed(Registry.CurrentUser, forAllUsers: false) ?? OlderCopy.Installed(Registry.LocalMachine, forAllUsers: true);
        var found = new OlderCopy().Find();
        if (expected is null) Assert.NotEqual("", found?.Version);
        else Assert.Equal(new OlderCopyInfo(expected.Version, expected.ForAllUsers), found);
    }

    /// <summary>Else a start of the Store copy would open its file in the older SalPDF that is running, and end.</summary>
    [Fact]
    public void TheStoreCopy_RunsBesideAnOlderOne() => Assert.NotEqual(SingleInstance.Name(fromStore: false), SingleInstance.Name(fromStore: true));

    /// <summary>The program runs to its end outside any package, with its arguments and its exit code.</summary>
    [Fact]
    public void OutsidePackage_RunsAProgram()
    {
        var file = Path.Combine(_folder, "a b.txt");
        var code = OutsidePackage.Run(Path.Combine(Environment.SystemDirectory, "cmd.exe"), $"/d /c \"echo x> \"{file}\" & exit 7\"", TimeSpan.FromSeconds(30), out var way);
        Assert.Equal(7, code);
        Assert.True(File.Exists(file), way);
        Assert.Throws<System.ComponentModel.Win32Exception>(() => OutsidePackage.Run(Path.Combine(_folder, "none.exe"), "", TimeSpan.FromSeconds(5), out _));
    }

    [Fact]
    public void Keys_AreTakenOver_ButNeverReplaced()
    {
        string from = Path.Combine(_folder, "old"), to = Path.Combine(_folder, "new");
        SecretStores.TakeOver(from, to); // nothing there
        var old = SecretStores.Create(from);
        old.Write("openai", "sk-old");
        old.Write("gemini", "g-old");
        var mine = SecretStores.Create(to);
        mine.Write("gemini", "g-new");
        SecretStores.TakeOver(from, to);
        Assert.Equal("sk-old", mine.Read("openai"));
        Assert.Equal("g-new", mine.Read("gemini"));
    }
}
