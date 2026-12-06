// Copyright (C) 2026 Leo R Widodo
// SPDX-License-Identifier: AGPL-3.0-or-later

namespace SalPDF.Setup.Model;

/// <summary>SalPDF 0.28, installed for all users by its Windows Installer package (MSI).</summary>
public sealed record LegacyInstall(string ProductCode, string Version);

/// <summary>A SalPDF installed by Velopack (this wizard or the plain Setup.exe), for the current user.</summary>
public sealed record VelopackInstall(string Version, string Folder, string? UninstallCommand);

/// <summary>
/// Everything the wizard does to the computer, so the wizard can be tested with a fake. The Windows implementation is
/// <see cref="WindowsSetupSystem"/>.
/// </summary>
public interface ISetupSystem
{
    /// <summary>The version this wizard installs.</summary>
    string Version { get; }

    /// <summary>Where a new installation goes unless the user chooses otherwise.</summary>
    string DefaultFolder { get; }

    /// <summary>Finds SalPDF 0.28 (MSI), or <c>null</c>.</summary>
    LegacyInstall? FindLegacy();

    /// <summary>Finds an installation made by Velopack, or <c>null</c>.</summary>
    VelopackInstall? FindVelopack();

    /// <summary>True while a SalPDF window (any version) is open: it must be closed first.</summary>
    bool IsSalPdfRunning();

    /// <summary>
    /// Why SalPDF cannot be installed in <paramref name="folder"/> (it is not writable, or holds other files), or
    /// <c>null</c> when it can. May create the folder to find out.
    /// </summary>
    string? CheckFolder(string folder);

    /// <summary>Uninstalls SalPDF 0.28. Windows asks for administrator rights; refusing throws <see cref="OperationCanceledException"/>.</summary>
    Task RemoveLegacyAsync(LegacyInstall install, CancellationToken cancellationToken);

    /// <summary>Uninstalls a Velopack installation that is in another folder than the new one.</summary>
    Task RemoveVelopackAsync(VelopackInstall install, CancellationToken cancellationToken);

    /// <summary>Installs this version into <paramref name="folder"/> (an installation already there is replaced).</summary>
    Task InstallAsync(string folder, CancellationToken cancellationToken);

    /// <summary>Opens Settings > Default apps at SalPDF, where the user makes it the app for PDF files.</summary>
    void OpenDefaultAppsSettings();

    /// <summary>Starts the installed SalPDF.</summary>
    void Launch(string folder);
}
