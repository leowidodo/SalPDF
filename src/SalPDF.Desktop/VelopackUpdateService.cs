// Copyright (C) 2026 Leo R Widodo
// SPDX-License-Identifier: AGPL-3.0-or-later

using SalPDF.UI.Services;
using Velopack;
using Velopack.Sources;

namespace SalPDF.Desktop;

/// <summary>
/// Updates from the GitHub Releases of the public repository. Nothing is contacted until the user asks to check
/// (offline by default); no data other than the HTTP request itself is sent.
/// </summary>
internal sealed class VelopackUpdateService(Uri repositoryUrl) : IUpdateService
{
    private readonly UpdateManager _manager = new(new GithubSource(repositoryUrl.ToString(), accessToken: null, prerelease: false));
    private UpdateInfo? _pending;

    public bool IsInstalled => _manager.IsInstalled;

    public async Task<UpdateCheckResult> CheckAsync(CancellationToken cancellationToken = default)
    {
        if (!_manager.IsInstalled) return new UpdateCheckResult(UpdateCheckStatus.NotInstalled);
        _pending = await _manager.CheckForUpdatesAsync().WaitAsync(cancellationToken).ConfigureAwait(false);
        return _pending is null
            ? new UpdateCheckResult(UpdateCheckStatus.UpToDate)
            : new UpdateCheckResult(UpdateCheckStatus.Available, _pending.TargetFullRelease.Version.ToString());
    }

    public async Task DownloadAndRestartAsync(IProgress<int> progress, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(progress);
        var update = _pending ?? throw new InvalidOperationException("Check for updates first.");
        await _manager.DownloadUpdatesAsync(update, progress.Report, cancellationToken).ConfigureAwait(false);
        _manager.ApplyUpdatesAndRestart(update);
    }
}
