// Copyright (C) 2026 SalSoftware
// SPDX-License-Identifier: AGPL-3.0-or-later

using System.Runtime.InteropServices;
using System.Runtime.InteropServices.Marshalling;
using System.Runtime.Versioning;
using Microsoft.Win32;

namespace SalPDF.Desktop;

/// <summary>
/// What makes an installed SalPDF findable on Windows: the PDF association ("Open with", Default apps), the App Paths
/// entry (Run: "SalPDF") and the Start menu shortcut (Windows search lists the apps of the Start menu). Velopack's install
/// hook writes them, but a hook that was cut short, a cleanup tool or a profile copied from another computer can leave them
/// missing or pointing at an old folder; SalPDF then looked as if it were not installed. <see cref="Repair"/> puts back what
/// is missing; the setup wizard runs it after installing (<c>SalPDF register</c>) and the app checks it at every start.
/// <para>
/// An installation for all users (setup wizard, "All users": Velopack's Setup.exe run as administrator into Program Files)
/// is registered for the computer instead (HKLM, the common Start menu and desktop) by <see cref="RegisterForAllUsers"/>
/// (<c>SalPDF register --all-users</c>, as administrator). Its entry in Settings › Apps is SalPDF's own: Velopack only
/// writes one for the account that ran its Setup.exe, and its Update.exe cannot remove a folder in Program Files without
/// administrator rights. That entry runs <c>SalPDF uninstall</c>, which starts Update.exe as administrator.
/// </para>
/// </summary>
[SupportedOSPlatform("windows")]
internal static partial class WindowsRegistration
{
    /// <summary>The command: <c>SalPDF register</c> (and <c>SalPDF register --all-users</c>).</summary>
    public const string CommandName = "register";

    /// <summary>Option of <see cref="CommandName"/>: register an installation for all users (administrator rights needed).</summary>
    public const string AllUsersOption = "--all-users";

    /// <summary>The command in Settings › Apps for an installation for all users: <c>SalPDF uninstall</c>.</summary>
    public const string UninstallCommandName = "uninstall";

    private const string AppPathsKey = @"Software\Microsoft\Windows\CurrentVersion\App Paths\SalPDF.exe";

    /// <summary>
    /// The entry in Settings › Apps, named after the package id: Velopack's for an installation for the current user (HKCU),
    /// SalPDF's own for an installation for all users (HKLM).
    /// </summary>
    internal const string UninstallKey = @"Software\Microsoft\Windows\CurrentVersion\Uninstall\SalPDF";

    private const string Publisher = "SalSoftware";

    /// <summary>Where a registration goes: the current user (HKCU) or the computer (HKLM, for all users).</summary>
    internal static RegistryKey Hive(bool allUsers) => allUsers ? Registry.LocalMachine : Registry.CurrentUser;

    /// <summary>The Start menu shortcut, where Velopack makes it (StartMenuRoot): Start menu\Programs\SalPDF.lnk; for all
    /// users, the common Start menu.</summary>
    public static string StartMenuShortcut(bool allUsers = false) => Path.Combine(
        Environment.GetFolderPath(allUsers ? Environment.SpecialFolder.CommonPrograms : Environment.SpecialFolder.Programs), "SalPDF.lnk");

    /// <summary>The desktop shortcut: the user's desktop, or the public desktop for all users.</summary>
    public static string DesktopShortcut(bool allUsers = false) => Path.Combine(
        Environment.GetFolderPath(allUsers ? Environment.SpecialFolder.CommonDesktopDirectory : Environment.SpecialFolder.DesktopDirectory), "SalPDF.lnk");

    /// <summary>
    /// Whether <paramref name="executable"/> is an installed copy: Velopack's "current" folder, with Update.exe beside it.
    /// A development build is never registered.
    /// </summary>
    public static bool IsInstalled(string executable)
    {
        var root = InstallRoot(executable);
        return root is not null && File.Exists(Path.Combine(root, "Update.exe"));
    }

    /// <summary>The installation folder (the parent of "current"), or <c>null</c> for a copy that is not in "current".</summary>
    private static string? InstallRoot(string executable)
    {
        var folder = Path.GetDirectoryName(executable);
        if (folder is null || !string.Equals(Path.GetFileName(folder), "current", StringComparison.OrdinalIgnoreCase)) return null;
        return Path.GetDirectoryName(folder);
    }

    /// <summary>Whether <paramref name="executable"/> is the installation for all users: SalPDF's HKLM entry names its folder.</summary>
    public static bool IsForAllUsers(string executable)
    {
        if (InstallRoot(executable) is not { } root) return false;
        using var key = Registry.LocalMachine.OpenSubKey(UninstallKey);
        return key?.GetValue("InstallLocation") is string location && SamePath(location, root);
    }

    /// <summary>What is missing or points elsewhere (empty when everything is in place); for the log.</summary>
    public static IReadOnlyList<string> Check(string executable, string shortcut, bool allUsers = false)
    {
        var missing = new List<string>();
        var command = $"\"{executable}\" \"%1\"";
        using var root = Hive(allUsers);
        if (!Same(Read(root, $@"Software\Classes\{PdfFileAssociation.ProgId}\shell\open\command"), command)) missing.Add("association");
        if (!Same(Read(root, $@"Software\Classes\Applications\{Path.GetFileName(executable)}\shell\open\command"), command)) missing.Add("open-with");
        using (var registered = root.OpenSubKey(@"Software\RegisteredApplications"))
            if (registered?.GetValue(PdfFileAssociation.RegisteredName) is not string) missing.Add("default-apps");
        if (!Same(Read(root, AppPathsKey), executable)) missing.Add("app-paths");
        // For all users it stays in the language of whoever installed SalPDF; only an administrator can change it.
        if (!ExplorerMenu.IsRegistered(root, executable, anyLanguage: allUsers)) missing.Add("explorer-menu");
        if (!File.Exists(shortcut)) missing.Add("start-menu");
        return missing;
    }

    /// <summary>Puts back what <see cref="Check"/> found missing; returns what it repaired.</summary>
    public static IReadOnlyList<string> Repair(string executable, string description, string shortcut, bool shortcutToo = true, bool allUsers = false)
    {
        var missing = Check(executable, shortcut, allUsers).Where(m => shortcutToo || m != "start-menu").ToList();
        if (missing.Count == 0) return missing;
        if (missing.Any(m => m is "association" or "open-with" or "default-apps"))
            PdfFileAssociation.Register(executable, description, allUsers);
        if (missing.Contains("app-paths")) RegisterAppPath(executable, allUsers);
        if (missing.Contains("explorer-menu"))
        {
            using var root = Hive(allUsers);
            ExplorerMenu.Register(root, executable);
            PdfFileAssociation.NotifyShell();
        }
        if (missing.Contains("start-menu")) CreateShortcut(shortcut, executable, description);
        return missing;
    }

    /// <summary>
    /// Settings › Apps shows the version as people read it ("0.29"), not the package version Velopack writes
    /// ("0.29.0-ci.28"). Velopack only writes DisplayVersion, it never reads it. Returns whether it changed it; the entry of
    /// an installation for all users can only be changed with administrator rights.
    /// </summary>
    public static bool ShowVersion(string version, bool allUsers = false)
    {
        try
        {
            using var key = Hive(allUsers).OpenSubKey(UninstallKey, writable: true);
            if (key is null || key.GetValue("DisplayVersion") as string == version) return false;
            key.SetValue("DisplayVersion", version);
            return true;
        }
        catch (Exception ex) when (ex is System.Security.SecurityException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    /// <summary>Removes the App Paths entry and the menu of Explorer (the uninstall hook; Velopack removes its own shortcuts).</summary>
    public static void Unregister(bool allUsers = false)
    {
        using var root = Hive(allUsers);
        root.DeleteSubKeyTree(AppPathsKey, throwOnMissingSubKey: false);
        ExplorerMenu.Unregister(root);
        PdfFileAssociation.NotifyShell();
    }

    /// <summary>
    /// Registers the installation for all users of <paramref name="executable"/> (administrator rights needed): SalPDF's
    /// entry in Settings › Apps, the PDF association and App Paths for the computer, the common Start menu and desktop
    /// shortcuts. What Velopack's Setup.exe made for the administrator's own account (its entry in Settings › Apps,
    /// shortcuts, the association) is removed, so SalPDF is listed once. Returns what is still missing (empty: all done).
    /// </summary>
    public static IReadOnlyList<string> RegisterForAllUsers(string executable, string description, string version)
    {
        var root = InstallRoot(executable) ?? throw new InvalidOperationException($"{executable} is not an installed SalPDF.");
        WriteUninstallEntry(executable, root, version);
        Repair(executable, description, StartMenuShortcut(allUsers: true), shortcutToo: true, allUsers: true);
        if (!File.Exists(DesktopShortcut(allUsers: true))) CreateShortcut(DesktopShortcut(allUsers: true), executable, description);
        PdfFileAssociation.Unregister(executable);
        Unregister();
        RemoveUserCopies(executable);
        return Check(executable, StartMenuShortcut(allUsers: true), allUsers: true);
    }

    /// <summary>
    /// Removes what Velopack makes for one account from an installation for all users: its entry in Settings › Apps (an
    /// update writes it again for the account that confirmed it) and the user's shortcuts beside the common ones. Returns
    /// what it removed; for the log.
    /// </summary>
    public static IReadOnlyList<string> RemoveUserCopies(string executable)
    {
        var removed = new List<string>();
        if (InstallRoot(executable) is not { } root) return removed;
        bool velopackEntry;
        using (var key = Registry.CurrentUser.OpenSubKey(UninstallKey))
            velopackEntry = key?.GetValue("InstallLocation") is string location && SamePath(location, root);
        if (velopackEntry)
        {
            Registry.CurrentUser.DeleteSubKeyTree(UninstallKey, throwOnMissingSubKey: false);
            removed.Add("user-apps-entry");
        }
        foreach (var (mine, common, name) in new[]
                 {
                     (StartMenuShortcut(), StartMenuShortcut(allUsers: true), "user-start-menu"),
                     (DesktopShortcut(), DesktopShortcut(allUsers: true), "user-desktop"),
                 })
        {
            if (!File.Exists(mine) || !File.Exists(common) || !PointsInto(mine, root)) continue;
            File.Delete(mine);
            removed.Add(name);
        }
        return removed;
    }

    /// <summary>Removes what <see cref="RegisterForAllUsers"/> wrote (the uninstall hook, as administrator).</summary>
    public static void UnregisterForAllUsers(string executable)
    {
        PdfFileAssociation.Unregister(executable, allUsers: true);
        Unregister(allUsers: true);
        if (InstallRoot(executable) is { } root)
            foreach (var shortcut in new[] { StartMenuShortcut(allUsers: true), DesktopShortcut(allUsers: true) })
                if (File.Exists(shortcut) && PointsInto(shortcut, root)) File.Delete(shortcut);
        Registry.LocalMachine.DeleteSubKeyTree(UninstallKey, throwOnMissingSubKey: false);
    }

    /// <summary>SalPDF's entry in Settings › Apps for all users; "Uninstall" runs <c>SalPDF uninstall</c>.</summary>
    private static void WriteUninstallEntry(string executable, string root, string version)
    {
        using var key = Registry.LocalMachine.CreateSubKey(UninstallKey);
        key.SetValue("DisplayName", "SalPDF");
        key.SetValue("DisplayVersion", version);
        key.SetValue("Publisher", Publisher);
        key.SetValue("DisplayIcon", $"\"{executable}\",0");
        key.SetValue("InstallLocation", root);
        key.SetValue("UninstallString", $"\"{executable}\" {UninstallCommandName}");
        key.SetValue("QuietUninstallString", $"\"{executable}\" {UninstallCommandName} --silent");
        key.SetValue("NoModify", 1, RegistryValueKind.DWord);
        key.SetValue("NoRepair", 1, RegistryValueKind.DWord);
        key.SetValue("InstallDate", DateTime.Now.ToString("yyyyMMdd", System.Globalization.CultureInfo.InvariantCulture));
        try
        {
            var bytes = new DirectoryInfo(root).EnumerateFiles("*", SearchOption.AllDirectories).Sum(f => f.Length);
            key.SetValue("EstimatedSize", (int)Math.Min(int.MaxValue, bytes / 1024), RegistryValueKind.DWord);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // the size is only shown in Settings
        }
    }

    private static void RegisterAppPath(string executable, bool allUsers)
    {
        using var root = Hive(allUsers);
        using var key = root.CreateSubKey(AppPathsKey);
        key.SetValue("", executable);
        key.SetValue("Path", Path.GetDirectoryName(executable) ?? "");
    }

    /// <summary>The Windows shell's shortcut object (CLSID_ShellLink).</summary>
    private static IShellLinkW NewShellLink()
    {
        Marshal.ThrowExceptionForHR(CoCreateInstance(new Guid("00021401-0000-0000-C000-000000000046"), IntPtr.Zero, 1 /* in process */,
            typeof(IShellLinkW).GUID, out var link));
        return link;
    }

    /// <summary>A shortcut to <paramref name="executable"/>, started in the user folder (not the install folder, which
    /// programs started from SalPDF would keep in use).</summary>
    internal static void CreateShortcut(string shortcut, string executable, string description)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(shortcut)!);
        var link = NewShellLink();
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
            ((ComObject)(object)link).FinalRelease();
        }
    }

    /// <summary>Whether the shortcut starts a program in <paramref name="root"/> (Velopack's launcher or "current").</summary>
    internal static unsafe bool PointsInto(string shortcut, string root)
    {
        var link = NewShellLink();
        try
        {
            ((IPersistFile)link).Load(shortcut, 0); // STGM_READ
            const int length = 1024;
            var target = stackalloc char[length];
            link.GetPath(target, length, IntPtr.Zero, 0);
            var path = new string(target);
            var prefix = Path.TrimEndingDirectorySeparator(root) + Path.DirectorySeparatorChar;
            return path.StartsWith(prefix, StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception ex) when (ex is COMException or IOException or UnauthorizedAccessException)
        {
            return false;
        }
        finally
        {
            ((ComObject)(object)link).FinalRelease();
        }
    }

    private static bool SamePath(string a, string b)
    {
        try
        {
            return string.Equals(Path.TrimEndingDirectorySeparator(Path.GetFullPath(a)), Path.TrimEndingDirectorySeparator(Path.GetFullPath(b)),
                StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return false;
        }
    }

    private static string? Read(RegistryKey root, string path)
    {
        using var key = root.OpenSubKey(path);
        return key?.GetValue("") as string;
    }

    private static bool Same(string? a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);

    [LibraryImport("ole32.dll")]
    private static partial int CoCreateInstance(in Guid classId, IntPtr outer, uint context, in Guid interfaceId, out IShellLinkW instance);

    // Source-generated COM: with [ComImport] the trimmer removes the methods nobody calls, every later one moves up, and
    // Windows runs another method than the one meant, without an error.
    [GeneratedComInterface(StringMarshalling = StringMarshalling.Utf16)]
    [Guid("000214F9-0000-0000-C000-000000000046")]
    internal unsafe partial interface IShellLinkW
    {
        void GetPath(char* file, int length, IntPtr findData, int flags);
        void GetIDList(out IntPtr list);
        void SetIDList(IntPtr list);
        void GetDescription(char* name, int length);
        void SetDescription(string name);
        void GetWorkingDirectory(char* directory, int length);
        void SetWorkingDirectory(string directory);
        void GetArguments(char* arguments, int length);
        void SetArguments(string arguments);
        void GetHotkey(out short hotkey);
        void SetHotkey(short hotkey);
        void GetShowCmd(out int showCommand);
        void SetShowCmd(int showCommand);
        void GetIconLocation(char* iconPath, int length, out int index);
        void SetIconLocation(string iconPath, int index);
        void SetRelativePath(string path, int reserved);
        void Resolve(IntPtr window, int flags);
        void SetPath(string file);
    }

    [GeneratedComInterface(StringMarshalling = StringMarshalling.Utf16)]
    [Guid("0000010b-0000-0000-C000-000000000046")]
    internal partial interface IPersistFile
    {
        void GetClassID(out Guid classId);
        [PreserveSig] int IsDirty();
        void Load(string file, int mode);
        void Save(string? file, [MarshalAs(UnmanagedType.Bool)] bool remember);
        void SaveCompleted(string? file);
        void GetCurFile(out IntPtr file);
    }
}
