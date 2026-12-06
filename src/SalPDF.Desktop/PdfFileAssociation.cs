// Copyright (C) 2026 Leo R Widodo
// SPDX-License-Identifier: AGPL-3.0-or-later

using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Microsoft.Win32;

namespace SalPDF.Desktop;

/// <summary>
/// Registers SalPDF for the current user as an application that opens PDF files: a ProgID, an "Open with" entry and
/// the capabilities Windows lists under Settings > Apps > Default apps. Windows 10 and 11 do not let an application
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
    private const string CapabilitiesKey = @"Software\SalPDF\Capabilities";

    /// <summary>Registers <paramref name="executable"/> (the Velopack launcher in the install folder) for .pdf files.</summary>
    public static void Register(string executable, string description)
    {
        var command = $"\"{executable}\" \"%1\"";
        using var root = Registry.CurrentUser;
        using (var progId = root.CreateSubKey($@"{Classes}\{ProgId}"))
        {
            progId.SetValue("", description);
            progId.SetValue("FriendlyTypeName", description);
            using (var icon = progId.CreateSubKey("DefaultIcon")) icon.SetValue("", $"\"{executable}\",0");
            using (var open = progId.CreateSubKey(@"shell\open\command")) open.SetValue("", command);
        }
        using (var openWith = root.CreateSubKey($@"{Classes}\.pdf\OpenWithProgids"))
            openWith.SetValue(ProgId, Array.Empty<byte>(), RegistryValueKind.None);
        var exeName = Path.GetFileName(executable);
        using (var application = root.CreateSubKey($@"{Classes}\Applications\{exeName}"))
        {
            application.SetValue("FriendlyAppName", "SalPDF");
            using (var types = application.CreateSubKey("SupportedTypes")) types.SetValue(".pdf", "");
            using (var open = application.CreateSubKey(@"shell\open\command")) open.SetValue("", command);
        }
        using (var capabilities = root.CreateSubKey(CapabilitiesKey))
        {
            capabilities.SetValue("ApplicationName", "SalPDF");
            capabilities.SetValue("ApplicationDescription", description);
            capabilities.SetValue("ApplicationIcon", $"\"{executable}\",0");
            using var associations = capabilities.CreateSubKey("FileAssociations");
            associations.SetValue(".pdf", ProgId);
        }
        using (var registered = root.CreateSubKey(@"Software\RegisteredApplications"))
            registered.SetValue(RegisteredName, CapabilitiesKey);
        NotifyShell();
    }

    /// <summary>Removes everything <see cref="Register"/> wrote; a missing entry is not an error.</summary>
    public static void Unregister(string executable)
    {
        using var root = Registry.CurrentUser;
        root.DeleteSubKeyTree($@"{Classes}\{ProgId}", throwOnMissingSubKey: false);
        using (var openWith = root.OpenSubKey($@"{Classes}\.pdf\OpenWithProgids", writable: true))
            openWith?.DeleteValue(ProgId, throwOnMissingValue: false);
        root.DeleteSubKeyTree($@"{Classes}\Applications\{Path.GetFileName(executable)}", throwOnMissingSubKey: false);
        root.DeleteSubKeyTree(@"Software\SalPDF", throwOnMissingSubKey: false);
        using (var registered = root.OpenSubKey(@"Software\RegisteredApplications", writable: true))
            registered?.DeleteValue(RegisteredName, throwOnMissingValue: false);
        NotifyShell();
    }

    /// <summary>
    /// The program the association starts: the launcher Velopack keeps in the install folder (its path stays the same
    /// across updates), or this executable when it is not a Velopack install (development).
    /// </summary>
    public static string LauncherPath()
    {
        var current = Environment.ProcessPath ?? Path.Combine(AppContext.BaseDirectory, "SalPDF.exe");
        var directory = Path.GetDirectoryName(current);
        if (directory is not null && string.Equals(Path.GetFileName(directory), "current", StringComparison.OrdinalIgnoreCase)
            && Path.GetDirectoryName(directory) is { } root)
        {
            var launcher = Path.Combine(root, Path.GetFileName(current));
            if (File.Exists(launcher)) return launcher;
        }
        return current;
    }

    private static void NotifyShell()
    {
        const int assocChanged = 0x08000000;
        SHChangeNotify(assocChanged, 0, IntPtr.Zero, IntPtr.Zero);
    }

    [LibraryImport("shell32.dll")]
    private static partial void SHChangeNotify(int eventId, uint flags, IntPtr item1, IntPtr item2);
}
