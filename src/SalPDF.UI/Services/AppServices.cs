// Copyright (C) 2026 Leo R Widodo
// SPDX-License-Identifier: AGPL-3.0-or-later

using SalPDF.Engine;

namespace SalPDF.UI.Services;

/// <summary>
/// Platform services handed to the shared UI by the entry point (Desktop, later Android/iOS). The UI never references a
/// concrete engine, updater or OS API itself.
/// </summary>
/// <param name="CreateEngine">Creates the PDF engine; may throw when the native library is missing.</param>
/// <param name="Updates">Update service (Velopack on desktop).</param>
/// <param name="StartupFile">Document to open at start (command line, file association), or <c>null</c>.</param>
/// <param name="SourceCodeUrl">Where the corresponding source is offered (AGPL-3.0 §6/§13).</param>
public sealed record AppServices(Func<IPdfEngine> CreateEngine, IUpdateService Updates, string? StartupFile, Uri SourceCodeUrl);

public interface IUpdateService
{
    /// <summary>Whether this copy was installed by the updater (a build run from the IDE is not).</summary>
    bool IsInstalled { get; }

    /// <summary>Asks the update feed for a newer version. Only called when the user asks (offline by default).</summary>
    Task<UpdateCheckResult> CheckAsync(CancellationToken cancellationToken = default);

    /// <summary>Downloads the version found by the last check, then restarts into it.</summary>
    Task DownloadAndRestartAsync(IProgress<int> progress, CancellationToken cancellationToken = default);
}

public enum UpdateCheckStatus
{
    NotInstalled,
    UpToDate,
    Available,
}

public sealed record UpdateCheckResult(UpdateCheckStatus Status, string? Version = null);

/// <summary>Used where no updater exists (tests, IDE runs, platforms updated by their store).</summary>
public sealed class NoUpdateService : IUpdateService
{
    public bool IsInstalled => false;

    public Task<UpdateCheckResult> CheckAsync(CancellationToken cancellationToken = default) =>
        Task.FromResult(new UpdateCheckResult(UpdateCheckStatus.NotInstalled));

    public Task DownloadAndRestartAsync(IProgress<int> progress, CancellationToken cancellationToken = default) =>
        throw new NotSupportedException();
}

/// <summary>What the view does for the view model (dialogs need a window).</summary>
public interface IMainWindowInteractions
{
    Task<string?> PickPdfAsync();

    Task ShowAboutAsync();
}
