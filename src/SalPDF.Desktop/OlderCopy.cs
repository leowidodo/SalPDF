// Copyright (C) 2026 SalSoftware
// SPDX-License-Identifier: AGPL-3.0-or-later

using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Microsoft.Win32;

namespace SalPDF.Desktop;

/// <summary>
/// Another SalPDF beside the copy from the Microsoft Store: from the installer (for this user or for all users) or 0.28
/// (MSI). Windows takes them for different applications, so the Store neither replaces nor removes them.
/// </summary>
[SupportedOSPlatform("windows")]
internal static partial class OlderCopy
{
    /// <summary>UpgradeCode of the MSI of SalPDF 0.28, as in the setup wizard.</summary>
    private const string LegacyUpgradeCode = "{DCEAC370-7B07-4CA0-8398-784E4A6D442A}";

    private const int GuidLength = 38;

    /// <summary>The version of the other SalPDF as Settings › Apps shows it, or <c>null</c> when there is none.</summary>
    public static string? Find() => Installed(Registry.CurrentUser) ?? Installed(Registry.LocalMachine) ?? Legacy();

    /// <summary>An entry whose folder is gone is left over from a copy that no longer works, and not worth a word.</summary>
    internal static string? Installed(RegistryKey hive)
    {
        using var key = hive.OpenSubKey(WindowsRegistration.UninstallKey);
        return key?.GetValue("InstallLocation") is string folder && Directory.Exists(folder) ? key.GetValue("DisplayVersion") as string : null;
    }

    private static string? Legacy()
    {
        var product = new char[GuidLength + 1];
        if (MsiEnumRelatedProducts(LegacyUpgradeCode, 0, 0, product) != 0) return null;
        var version = new char[64];
        var length = (uint)version.Length;
        return MsiGetProductInfo(new string(product, 0, GuidLength), "VersionString", version, ref length) == 0
            ? new string(version, 0, (int)length)
            : "0.28";
    }

    [LibraryImport("msi.dll", EntryPoint = "MsiEnumRelatedProductsW", StringMarshalling = StringMarshalling.Utf16)]
    private static partial uint MsiEnumRelatedProducts(string upgradeCode, uint reserved, uint index, [Out] char[] productCode);

    [LibraryImport("msi.dll", EntryPoint = "MsiGetProductInfoW", StringMarshalling = StringMarshalling.Utf16)]
    private static partial uint MsiGetProductInfo(string product, string property, [Out] char[] value, ref uint length);
}
