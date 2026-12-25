// Copyright (C) 2026 SalSoftware
// SPDX-License-Identifier: AGPL-3.0-or-later

using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Microsoft.Win32;
using SalPDF.UI;
using SalPDF.UI.Services;

namespace SalPDF.Desktop;

/// <summary>
/// Another SalPDF beside the copy from the Microsoft Store: from the installer (for this user or for all users) or 0.28
/// (MSI). Windows takes them for different applications, so the Store neither replaces nor removes them.
/// </summary>
[SupportedOSPlatform("windows")]
internal sealed partial class OlderCopy(ILog? log = null) : IOlderCopy
{
    /// <summary>The command <c>SalPDF remove-older</c> of the Store copy: uninstalls the other one without asking.</summary>
    public const string CommandName = "remove-older";

    /// <summary>UpgradeCode of the MSI of SalPDF 0.28, as in the setup wizard.</summary>
    private const string LegacyUpgradeCode = "{DCEAC370-7B07-4CA0-8398-784E4A6D442A}";

    private const int GuidLength = 38;

    private static readonly TimeSpan UninstallTimeout = TimeSpan.FromMinutes(5);

    private ILog Log => log ?? App.Log;

    /// <summary>An installed SalPDF: a folder with Velopack's uninstaller, or the product code of an MSI.</summary>
    internal sealed record Copy(string Version, string? Folder, string? ProductCode, bool ForAllUsers);

    /// <summary>The other SalPDF, with the version Settings › Apps shows, or <c>null</c> when there is none.</summary>
    public OlderCopyInfo? Find() => FindCopy() is { } copy ? new OlderCopyInfo(copy.Version, copy.ForAllUsers) : null;

    private static Copy? FindCopy() => Installed(Registry.CurrentUser, forAllUsers: false) ?? Installed(Registry.LocalMachine, forAllUsers: true) ?? Legacy();

    /// <summary>An entry whose folder is gone is left over from a copy that no longer works, and not worth a word.</summary>
    internal static Copy? Installed(RegistryKey hive, bool forAllUsers)
    {
        using var key = hive.OpenSubKey(WindowsRegistration.UninstallKey);
        return key?.GetValue("InstallLocation") is string folder && Directory.Exists(folder) && key.GetValue("DisplayVersion") is string version
            ? new Copy(version, folder, null, forAllUsers)
            : null;
    }

    private static Copy? Legacy()
    {
        var product = new char[GuidLength + 1];
        if (MsiEnumRelatedProducts(LegacyUpgradeCode, 0, 0, product) != 0) return null;
        var code = new string(product, 0, GuidLength);
        var version = new char[64];
        var length = (uint)version.Length;
        return new Copy(MsiGetProductInfo(code, "VersionString", version, ref length) == 0 ? new string(version, 0, (int)length) : "0.28", null, code, ForAllUsers: true);
    }

    public async Task<OlderCopyRemoval> RemoveAsync()
    {
        if (FindCopy() is not { } copy) return OlderCopyRemoval.Removed;
        // The uninstaller would end it, with whatever is not saved in it.
        if (IsOpen(Path.GetDirectoryName(Environment.ProcessPath)!)) return OlderCopyRemoval.StillOpen;
        try
        {
            if (copy is { Folder: { } folder, ForAllUsers: false })
            {
                var code = OutsidePackage.Run(Path.Combine(folder, "Update.exe"), "--uninstall --silent", UninstallTimeout, out var way);
                Log.Info($"Uninstaller of SalPDF {copy.Version}: exit code {code} ({way}).");
            }
            else
            {
                var start = copy.Folder is { } shared
                    ? StoreMove.Uninstaller(shared, forAllUsers: true, silent: true)
                    : new ProcessStartInfo("msiexec.exe", $"/x {copy.ProductCode} /qn /norestart") { UseShellExecute = true, Verb = "runas" };
                using var process = Process.Start(start) ?? throw new InvalidOperationException("The uninstaller did not start.");
                using var timeout = new CancellationTokenSource(UninstallTimeout);
                await process.WaitForExitAsync(timeout.Token).ConfigureAwait(false);
                Log.Info($"Uninstaller of SalPDF {copy.Version}, as administrator: exit code {process.ExitCode}.");
            }
        }
        catch (Win32Exception ex) when (ex.NativeErrorCode == 1223) // ERROR_CANCELLED
        {
            return OlderCopyRemoval.Refused;
        }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException or TimeoutException or OperationCanceledException or IOException)
        {
            Log.Warn($"SalPDF {copy.Version} could not be uninstalled: {ex.Message}");
            return OlderCopyRemoval.Failed;
        }
        // What counts is that Windows no longer has it; the last of it goes a moment after the uninstaller ends.
        for (var i = 0; i < 60 && FindCopy() is { } left && left == copy; i++) await Task.Delay(500).ConfigureAwait(false);
        return FindCopy() is { } still && still == copy ? OlderCopyRemoval.Failed : OlderCopyRemoval.Removed;
    }

    /// <summary>A SalPDF that is not in <paramref name="ownFolder"/> runs. One of another user, which cannot be looked at, counts too.</summary>
    internal static bool IsOpen(string ownFolder)
    {
        var open = false;
        foreach (var process in Process.GetProcessesByName("SalPDF"))
            using (process)
                open |= PathOf(process) is not { } path || !path.StartsWith(Path.TrimEndingDirectorySeparator(ownFolder) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
        return open;
    }

    private static string? PathOf(Process process)
    {
        try
        {
            return process.HasExited ? Environment.ProcessPath : process.MainModule?.FileName;
        }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException)
        {
            return null;
        }
    }

    [LibraryImport("msi.dll", EntryPoint = "MsiEnumRelatedProductsW", StringMarshalling = StringMarshalling.Utf16)]
    private static partial uint MsiEnumRelatedProducts(string upgradeCode, uint reserved, uint index, [Out] char[] productCode);

    [LibraryImport("msi.dll", EntryPoint = "MsiGetProductInfoW", StringMarshalling = StringMarshalling.Utf16)]
    private static partial uint MsiGetProductInfo(string product, string property, [Out] char[] value, ref uint length);
}
