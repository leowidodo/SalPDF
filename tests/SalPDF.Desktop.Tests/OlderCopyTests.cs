// Copyright (C) 2026 SalSoftware
// SPDX-License-Identifier: AGPL-3.0-or-later

using System.Runtime.Versioning;
using Microsoft.Win32;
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
        Assert.Null(OlderCopy.Installed(root));
        using (var entry = root.CreateSubKey(WindowsRegistration.UninstallKey))
        {
            entry.SetValue("InstallLocation", _folder);
            entry.SetValue("DisplayVersion", "0.29.3");
        }
        Assert.Equal("0.29.3", OlderCopy.Installed(root));
        Directory.Delete(_folder); // an entry left behind
        Assert.Null(OlderCopy.Installed(root));
    }

    /// <summary>The whole search, with Windows Installer, on the computer as it is.</summary>
    [Fact]
    public void Find_WorksOnThisComputer()
    {
        var expected = OlderCopy.Installed(Registry.CurrentUser) ?? OlderCopy.Installed(Registry.LocalMachine);
        if (expected is null) Assert.NotEqual("", OlderCopy.Find());
        else Assert.Equal(expected, OlderCopy.Find());
    }

    /// <summary>Else a start of the Store copy would open its file in the older SalPDF that is running, and end.</summary>
    [Fact]
    public void TheStoreCopy_RunsBesideAnOlderOne() => Assert.NotEqual(SingleInstance.Name(fromStore: false), SingleInstance.Name(fromStore: true));
}
