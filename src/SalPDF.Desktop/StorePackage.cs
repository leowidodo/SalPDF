// Copyright (C) 2026 SalSoftware
// SPDX-License-Identifier: AGPL-3.0-or-later

using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace SalPDF.Desktop;

/// <summary>
/// The copy of SalPDF from the Microsoft Store (packaging/msix.sh). The Store installs, updates and removes it, and Windows
/// knows its file types from the package manifest, so neither Velopack nor <see cref="WindowsRegistration"/> has a part in it.
/// <para>
/// Windows redirects what a packaged application writes under AppData to a private place only that application sees: Word
/// would not find the document SalPDF hands it in %TEMP%, and Explorer not the folder of a problem report. The package's own
/// folders are not redirected, so SalPDF keeps its settings, log and temporary files there; they go when SalPDF is removed.
/// </para>
/// </summary>
[SupportedOSPlatform("windows")]
internal static partial class StorePackage
{
    private const int Success = 0;

    /// <summary>PACKAGE_FAMILY_NAME_MAX_LENGTH (64) and the terminating zero.</summary>
    private const int LongestFamilyName = 65;

    /// <summary>The folder of this package below %LOCALAPPDATA%\Packages; <c>null</c> for a copy that is not from the Store.</summary>
    public static string? DataFolder()
    {
        var name = new char[LongestFamilyName];
        var length = (uint)name.Length;
        if (GetCurrentPackageFamilyName(ref length, name) != Success) return null; // APPMODEL_ERROR_NO_PACKAGE
        return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Packages", new string(name, 0, (int)length - 1));
    }

    /// <summary>Whether the package <paramref name="family"/> is installed for this user.</summary>
    public static bool IsInstalled(string family)
    {
        uint count = 0, length = 0;
        // ERROR_INSUFFICIENT_BUFFER when there are some; no buffer is given, as their names are not needed.
        return GetPackagesByPackageFamily(family, ref count, 0, ref length, 0) is Success or 122 && count > 0;
    }

    /// <summary>Settings and logs of the package in <paramref name="folder"/>.</summary>
    public static string Settings(string folder) => Directory.CreateDirectory(Path.Combine(folder, "LocalState")).FullName;

    /// <summary>Makes the temporary folder of the package the one of this process and of the programs it starts.</summary>
    public static void UseTemporaryFolder(string folder)
    {
        var temporary = Directory.CreateDirectory(Path.Combine(folder, "TempState")).FullName;
        Environment.SetEnvironmentVariable("TMP", temporary);
        Environment.SetEnvironmentVariable("TEMP", temporary);
    }

    [LibraryImport("kernel32.dll", StringMarshalling = StringMarshalling.Utf16)]
    private static partial int GetPackagesByPackageFamily(string family, ref uint count, nint names, ref uint length, nint buffer);

    [LibraryImport("kernel32.dll", StringMarshalling = StringMarshalling.Utf16)]
    private static partial int GetCurrentPackageFamilyName(ref uint length, [Out] char[] name);
}
