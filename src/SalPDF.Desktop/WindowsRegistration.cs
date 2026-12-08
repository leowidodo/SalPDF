// Copyright (C) 2026 Leo R Widodo
// SPDX-License-Identifier: AGPL-3.0-or-later

using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;
using System.Runtime.Versioning;
using Microsoft.Win32;

namespace SalPDF.Desktop;

/// <summary>
/// What makes an installed SalPDF findable on Windows: the PDF association ("Open with", Default apps), the App Paths
/// entry (Run: "SalPDF") and the Start menu shortcut (Windows search lists the apps of the Start menu). Velopack's install
/// hook writes them, but a hook that was cut short, a cleanup tool or a profile copied from another computer can leave them
/// missing or pointing at an old folder; SalPDF then looked as if it were not installed. <see cref="Repair"/> puts back what
/// is missing; the setup wizard runs it after installing (<c>SalPDF register</c>) and the app checks it at every start.
/// </summary>
[SupportedOSPlatform("windows")]
internal static class WindowsRegistration
{
    /// <summary>The command: <c>SalPDF register</c>.</summary>
    public const string CommandName = "register";

    private const string AppPathsKey = @"Software\Microsoft\Windows\CurrentVersion\App Paths\SalPDF.exe";

    /// <summary>The Start menu shortcut, where Velopack makes it (StartMenuRoot): Start menu\Programs\SalPDF.lnk.</summary>
    public static string StartMenuShortcut() =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Programs), "SalPDF.lnk");

    /// <summary>
    /// Whether <paramref name="executable"/> is an installed copy: Velopack's "current" folder, with Update.exe beside it.
    /// A development build is never registered.
    /// </summary>
    public static bool IsInstalled(string executable)
    {
        var folder = Path.GetDirectoryName(executable);
        if (folder is null || !string.Equals(Path.GetFileName(folder), "current", StringComparison.OrdinalIgnoreCase)) return false;
        var root = Path.GetDirectoryName(folder);
        return root is not null && File.Exists(Path.Combine(root, "Update.exe"));
    }

    /// <summary>What is missing or points elsewhere (empty when everything is in place); for the log.</summary>
    public static IReadOnlyList<string> Check(string executable, string shortcut)
    {
        var missing = new List<string>();
        var command = $"\"{executable}\" \"%1\"";
        using var root = Registry.CurrentUser;
        if (!Same(Read(root, $@"Software\Classes\{PdfFileAssociation.ProgId}\shell\open\command"), command)) missing.Add("association");
        if (!Same(Read(root, $@"Software\Classes\Applications\{Path.GetFileName(executable)}\shell\open\command"), command)) missing.Add("open-with");
        using (var registered = root.OpenSubKey(@"Software\RegisteredApplications"))
            if (registered?.GetValue(PdfFileAssociation.RegisteredName) is not string) missing.Add("default-apps");
        if (!Same(Read(root, AppPathsKey), executable)) missing.Add("app-paths");
        if (!File.Exists(shortcut)) missing.Add("start-menu");
        return missing;
    }

    /// <summary>Puts back what <see cref="Check"/> found missing; returns what it repaired.</summary>
    public static IReadOnlyList<string> Repair(string executable, string description, string shortcut, bool shortcutToo = true)
    {
        var missing = Check(executable, shortcut).Where(m => shortcutToo || m != "start-menu").ToList();
        if (missing.Count == 0) return missing;
        if (missing.Any(m => m is "association" or "open-with" or "default-apps"))
            PdfFileAssociation.Register(executable, description);
        if (missing.Contains("app-paths")) RegisterAppPath(executable);
        if (missing.Contains("start-menu")) CreateShortcut(shortcut, executable, description);
        return missing;
    }

    /// <summary>Velopack's entry in Settings › Apps (HKCU, named after the package id).</summary>
    private const string UninstallKey = @"Software\Microsoft\Windows\CurrentVersion\Uninstall\SalPDF";

    /// <summary>
    /// Settings › Apps shows the version as people read it ("0.29"), not the package version Velopack writes
    /// ("0.29.0-ci.28"). Velopack only writes DisplayVersion, it never reads it. Returns whether it changed it.
    /// </summary>
    public static bool ShowVersion(string version)
    {
        using var key = Registry.CurrentUser.OpenSubKey(UninstallKey, writable: true);
        if (key is null || key.GetValue("DisplayVersion") as string == version) return false;
        key.SetValue("DisplayVersion", version);
        return true;
    }

    /// <summary>Removes the App Paths entry (the uninstall hook; Velopack removes its own shortcuts).</summary>
    public static void Unregister()
    {
        using var root = Registry.CurrentUser;
        root.DeleteSubKeyTree(AppPathsKey, throwOnMissingSubKey: false);
    }

    private static void RegisterAppPath(string executable)
    {
        using var key = Registry.CurrentUser.CreateSubKey(AppPathsKey);
        key.SetValue("", executable);
        key.SetValue("Path", Path.GetDirectoryName(executable) ?? "");
    }

    /// <summary>A shortcut to <paramref name="executable"/>, started in the user folder (not the install folder, which
    /// programs started from SalPDF would keep in use).</summary>
    internal static void CreateShortcut(string shortcut, string executable, string description)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(shortcut)!);
        var type = Type.GetTypeFromCLSID(new Guid("00021401-0000-0000-C000-000000000046"), throwOnError: true)!;
        var link = (IShellLinkW)Activator.CreateInstance(type)!;
        try
        {
            link.SetPath(executable);
            link.SetWorkingDirectory(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile));
            link.SetDescription(description);
            link.SetIconLocation(executable, 0);
            ((IPersistFile)link).Save(shortcut, true);
        }
        finally
        {
            Marshal.FinalReleaseComObject(link);
        }
    }

    private static string? Read(RegistryKey root, string path)
    {
        using var key = root.OpenSubKey(path);
        return key?.GetValue("") as string;
    }

    private static bool Same(string? a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);

    [ComImport]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    [Guid("000214F9-0000-0000-C000-000000000046")]
    private interface IShellLinkW
    {
        void GetPath([MarshalAs(UnmanagedType.LPWStr)] System.Text.StringBuilder file, int length, IntPtr findData, int flags);
        void GetIDList(out IntPtr list);
        void SetIDList(IntPtr list);
        void GetDescription([MarshalAs(UnmanagedType.LPWStr)] System.Text.StringBuilder name, int length);
        void SetDescription([MarshalAs(UnmanagedType.LPWStr)] string name);
        void GetWorkingDirectory([MarshalAs(UnmanagedType.LPWStr)] System.Text.StringBuilder directory, int length);
        void SetWorkingDirectory([MarshalAs(UnmanagedType.LPWStr)] string directory);
        void GetArguments([MarshalAs(UnmanagedType.LPWStr)] System.Text.StringBuilder arguments, int length);
        void SetArguments([MarshalAs(UnmanagedType.LPWStr)] string arguments);
        void GetHotkey(out short hotkey);
        void SetHotkey(short hotkey);
        void GetShowCmd(out int showCommand);
        void SetShowCmd(int showCommand);
        void GetIconLocation([MarshalAs(UnmanagedType.LPWStr)] System.Text.StringBuilder iconPath, int length, out int index);
        void SetIconLocation([MarshalAs(UnmanagedType.LPWStr)] string iconPath, int index);
        void SetRelativePath([MarshalAs(UnmanagedType.LPWStr)] string path, int reserved);
        void Resolve(IntPtr window, int flags);
        void SetPath([MarshalAs(UnmanagedType.LPWStr)] string file);
    }
}
