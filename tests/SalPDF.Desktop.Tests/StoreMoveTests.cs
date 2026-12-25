// Copyright (C) 2026 SalSoftware
// SPDX-License-Identifier: AGPL-3.0-or-later

using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Microsoft.Win32;
using Xunit;

namespace SalPDF.Desktop.Tests;

/// <summary>When a copy from the installer leads to the Microsoft Store.</summary>
[SupportedOSPlatform("windows")]
public sealed class StoreMoveTests
{
    /// <summary>A part of what the catalogue answers (2026-12-25), and a newer version for one kind of computer.</summary>
    private const string Catalog = """
        {"Products":[{"DisplaySkuAvailabilities":[{"Sku":{"Properties":{"Packages":[
        {"Architectures":["arm64"],"PackageFullName":"SalSoftware.SalPDF_1.29.3.0_arm64__0m63b2dp1cmyr","Version":"0"},
        {"PackageFullName": "SalSoftware.SalPDF_1.29.10.0_x64__0m63b2dp1cmyr"},{"PackageFullName":"SalSoftware.SalPDF_1.29.4.0_x64__0m63b2dp1cmyr"},
        {"PackageFullName":"Somebody.Else_9.0.0.0_x64__0m63b2dp1cmyr"}]}}}]}]}
        """;

    [Fact]
    public void Catalog_GivesTheNewestVersionForThisKindOfComputer()
    {
        Assert.Equal(new Version(0, 29, 10), StoreMove.Newest(Catalog, Architecture.X64));
        Assert.Equal(new Version(0, 29, 3), StoreMove.Newest(Catalog, Architecture.Arm64));
        Assert.Null(StoreMove.Newest("{}", Architecture.X64));
        Assert.Null(StoreMove.Newest("<html>", Architecture.X64));
    }

    [Fact]
    public void Store_IsOffered_UnlessItHasAnOlderVersion()
    {
        Assert.Equal("0.29.4", StoreMove.NotOlder(new Version(0, 29, 4), "0.29.4"));
        Assert.Equal("0.29.4", StoreMove.NotOlder(new Version(0, 29, 4), "0.29.4-ci.73+abc"));
        Assert.Equal("0.30.0", StoreMove.NotOlder(new Version(0, 30, 0), "0.29.4"));
        Assert.Null(StoreMove.NotOlder(new Version(0, 29, 3), "0.29.4")); // no way back to an older one
        Assert.Null(StoreMove.NotOlder(null, "0.29.4"));
    }

    [Fact]
    public void Store_BlockedByTheOrganisation_IsNotOffered()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "The Microsoft Store exists on Windows only.");
        var branch = $@"Software\SalPDF-test-{Guid.NewGuid():N}";
        try
        {
            using var root = Registry.CurrentUser.CreateSubKey(branch);
            Assert.False(StoreMove.IsBlocked(root));
            using var policy = root.CreateSubKey(@"Software\Policies\Microsoft\WindowsStore");
            policy.SetValue("RemoveWindowsStore", 0);
            Assert.False(StoreMove.IsBlocked(root));
            policy.SetValue("RemoveWindowsStore", 1);
            Assert.True(StoreMove.IsBlocked(root));
        }
        finally
        {
            Registry.CurrentUser.DeleteSubKeyTree(branch, throwOnMissingSubKey: false);
        }
    }

    [Fact]
    public void Uninstaller_NeedsAnAdministrator_OnlyForAllUsers()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "The Microsoft Store exists on Windows only.");
        var mine = StoreMove.Uninstaller(@"C:\x", forAllUsers: false, silent: true);
        Assert.Equal((@"C:\x\Update.exe", "", "--uninstall --silent"), (mine.FileName, mine.Verb, string.Join(' ', mine.ArgumentList)));
        Assert.Equal("runas", StoreMove.Uninstaller(@"C:\x", forAllUsers: true, silent: true).Verb);
    }
}
