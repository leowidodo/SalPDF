// Copyright (C) 2026 SalSoftware
// SPDX-License-Identifier: AGPL-3.0-or-later

namespace SalPDF.Setup.Model;

/// <summary>SalPDF 0.28, installed for all users by its Windows Installer package (MSI).</summary>
public sealed record LegacyInstall(string ProductCode, string Version);

/// <summary>Who SalPDF is installed for.</summary>
public enum InstallScope
{
    /// <summary>The current user only (Velopack's own way, no administrator rights): %LocalAppData%\Programs\SalPDF.</summary>
    CurrentUser,

    /// <summary>Everyone on the computer: Program Files, registered for the computer; needs administrator rights, also for updates.</summary>
    AllUsers,
}

/// <summary>A SalPDF installed by Velopack (this wizard or the plain Setup.exe), for the current user or for all users.</summary>
public sealed record VelopackInstall(string Version, string Folder, string? UninstallCommand, InstallScope Scope = InstallScope.CurrentUser);

/// <summary>
/// A program that must be closed before installing: SalPDF itself, or a program that keeps the installation folder in
/// use (a file of it open, or its working directory there). <paramref name="Started"/> guards against a reused id.
/// </summary>
public sealed record BlockingApp(int ProcessId, string Name, string? WindowTitle, DateTime? Started = null);

/// <summary>
/// Everything the wizard does to the computer, so the wizard can be tested with a fake. The Windows implementation is
/// <see cref="WindowsSetupSystem"/>.
/// </summary>
public interface ISetupSystem
{
    /// <summary>The version this wizard installs.</summary>
    string Version { get; }

    /// <summary>Where a new installation goes unless the user chooses otherwise.</summary>
    string DefaultFolder(InstallScope scope);

    /// <summary>Finds SalPDF 0.28 (MSI), or <c>null</c>.</summary>
    LegacyInstall? FindLegacy();

    /// <summary>Finds an installation made by Velopack, or <c>null</c>.</summary>
    VelopackInstall? FindVelopack();

    /// <summary>
    /// The version of the SalPDF this user has from the Microsoft Store, or <c>null</c>. Windows would keep it beside the one
    /// this wizard installs, both with the same name.
    /// </summary>
    string? FindStoreCopy();

    /// <summary>Starts the SalPDF from the Microsoft Store.</summary>
    void LaunchStoreCopy();

    /// <summary>
    /// The programs that must be closed before installing into <paramref name="folder"/>: any open SalPDF (any version)
    /// and every program using the folder. Empty when nothing is in the way.
    /// </summary>
    Task<IReadOnlyList<BlockingApp>> FindBlockingAppsAsync(string folder, CancellationToken cancellationToken);

    /// <summary>
    /// Ends <paramref name="apps"/> at once (the user chose "Force close"; unsaved work in them is lost). Throws
    /// <see cref="InvalidOperationException"/> naming the programs that could not be ended.
    /// </summary>
    Task ForceCloseAsync(IReadOnlyList<BlockingApp> apps, CancellationToken cancellationToken);

    /// <summary>
    /// Why SalPDF cannot be installed in <paramref name="folder"/> (it is not writable, or holds other files), or
    /// <c>null</c> when it can. May create the folder to find out. For all users the folder is written as administrator
    /// later; it must not be in the user's own profile, where the others cannot reach it.
    /// </summary>
    string? CheckFolder(string folder, InstallScope scope);

    /// <summary>Uninstalls SalPDF 0.28. Windows asks for administrator rights; refusing throws <see cref="OperationCanceledException"/>.</summary>
    Task RemoveLegacyAsync(LegacyInstall install, CancellationToken cancellationToken);

    /// <summary>
    /// Uninstalls a Velopack installation that is in another folder than the new one, or installed for other users. One
    /// for all users needs administrator rights; refusing throws <see cref="OperationCanceledException"/>.
    /// </summary>
    Task RemoveVelopackAsync(VelopackInstall install, CancellationToken cancellationToken);

    /// <summary>
    /// Installs this version into <paramref name="folder"/> (an installation already there is replaced). For all users,
    /// Windows asks for administrator rights; refusing throws <see cref="OperationCanceledException"/>.
    /// </summary>
    Task InstallAsync(string folder, InstallScope scope, CancellationToken cancellationToken);

    /// <summary>Opens Settings > Default apps at SalPDF, where the user makes it the app for PDF files.</summary>
    void OpenDefaultAppsSettings(InstallScope scope);

    /// <summary>Starts the installed SalPDF.</summary>
    void Launch(string folder);

    /// <summary>The error report of a failed installation, for the user to review: version, system, error, setup logs.</summary>
    string ComposeReport(string? errorMessage);

    /// <summary>Saves the reviewed report as a zip, opens its folder and a new email to the developer; returns the zip's path.</summary>
    string SendReport(string report);
}
