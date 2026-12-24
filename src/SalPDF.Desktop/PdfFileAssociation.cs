// Copyright (C) 2026 SalSoftware
// SPDX-License-Identifier: AGPL-3.0-or-later

using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Microsoft.Win32;

namespace SalPDF.Desktop;

/// <summary>
/// Registers SalPDF as an application that opens PDF files, for the current user (HKCU) or, for an installation for all
/// users, for the computer (HKLM, administrator rights needed): a ProgID, an "Open with" entry and the capabilities
/// Windows lists under Settings > Apps > Default apps. Windows 10 and 11 do not let an application
/// make itself the default; the setup wizard opens that settings page so the user confirms it there. Run from the
/// Velopack install and update hooks, and removed again before uninstall.
/// </summary>
[SupportedOSPlatform("windows")]
internal static partial class PdfFileAssociation
{
    /// <summary>Name in RegisteredApplications; the setup wizard opens <c>ms-settings:defaultapps?registeredAppUser=SalPDF</c>.</summary>
    internal const string RegisteredName = "SalPDF";

    internal const string ProgId = "SalPDF.Document";

    private const string Classes = @"Software\Classes";

    /// <summary>The file types SalPDF opens: PDF documents, and e-books (EPUB) for reading.</summary>
    internal static readonly string[] Extensions = [".pdf", ".epub"];
    private const string CapabilitiesKey = @"Software\SalPDF\Capabilities";

    /// <summary>Registers <paramref name="executable"/> (SalPDF.exe in the "current" folder) for .pdf and .epub files.</summary>
    public static void Register(string executable, string description, bool allUsers = false)
    {
        var command = $"\"{executable}\" \"%1\"";
        using var root = WindowsRegistration.Hive(allUsers);
        using (var progId = root.CreateSubKey($@"{Classes}\{ProgId}"))
        {
            progId.SetValue("", description);
            progId.SetValue("FriendlyTypeName", description);
            using (var icon = progId.CreateSubKey("DefaultIcon")) icon.SetValue("", $"\"{executable}\",0");
            using (var open = progId.CreateSubKey(@"shell\open\command")) open.SetValue("", command);
        }
        foreach (var extension in Extensions)
        {
            using var openWith = root.CreateSubKey($@"{Classes}\{extension}\OpenWithProgids");
            openWith.SetValue(ProgId, Array.Empty<byte>(), RegistryValueKind.None);
        }
        var exeName = Path.GetFileName(executable);
        using (var application = root.CreateSubKey($@"{Classes}\Applications\{exeName}"))
        {
            application.SetValue("FriendlyAppName", "SalPDF");
            using (var types = application.CreateSubKey("SupportedTypes"))
                foreach (var extension in Extensions) types.SetValue(extension, "");
            using (var open = application.CreateSubKey(@"shell\open\command")) open.SetValue("", command);
        }
        using (var capabilities = root.CreateSubKey(CapabilitiesKey))
        {
            capabilities.SetValue("ApplicationName", "SalPDF");
            capabilities.SetValue("ApplicationDescription", description);
            capabilities.SetValue("ApplicationIcon", $"\"{executable}\",0");
            using var associations = capabilities.CreateSubKey("FileAssociations");
            foreach (var extension in Extensions) associations.SetValue(extension, ProgId);
        }
        using (var registered = root.CreateSubKey(@"Software\RegisteredApplications"))
            registered.SetValue(RegisteredName, CapabilitiesKey);
        NotifyShell();
    }

    /// <summary>Removes everything <see cref="Register"/> wrote; a missing entry is not an error.</summary>
    public static void Unregister(string executable, bool allUsers = false)
    {
        using var root = WindowsRegistration.Hive(allUsers);
        root.DeleteSubKeyTree($@"{Classes}\{ProgId}", throwOnMissingSubKey: false);
        foreach (var extension in Extensions)
        {
            using var openWith = root.OpenSubKey($@"{Classes}\{extension}\OpenWithProgids", writable: true);
            openWith?.DeleteValue(ProgId, throwOnMissingValue: false);
        }
        root.DeleteSubKeyTree($@"{Classes}\Applications\{Path.GetFileName(executable)}", throwOnMissingSubKey: false);
        root.DeleteSubKeyTree(@"Software\SalPDF", throwOnMissingSubKey: false);
        using (var registered = root.OpenSubKey(@"Software\RegisteredApplications", writable: true))
            registered?.DeleteValue(RegisteredName, throwOnMissingValue: false);
        NotifyShell();
    }

    /// <summary>
    /// The program the association starts: this executable, in Velopack's "current" folder (its path stays the same
    /// across updates, and the Start menu shortcut Velopack makes points to it too). Not the small launcher Velopack
    /// puts beside "current": policies on managed computers (AppLocker, Smart App Control) may block that one with
    /// "This app has been blocked by your administrator" while the program itself runs.
    /// </summary>
    public static string ExecutablePath() => Environment.ProcessPath ?? Path.Combine(AppContext.BaseDirectory, "SalPDF.exe");

    /// <summary>Tells Explorer that what it knows about file types has changed.</summary>
    internal static void NotifyShell()
    {
        const int assocChanged = 0x08000000;
        SHChangeNotify(assocChanged, 0, IntPtr.Zero, IntPtr.Zero);
    }

    [LibraryImport("shell32.dll")]
    private static partial void SHChangeNotify(int eventId, uint flags, IntPtr item1, IntPtr item2);
}
