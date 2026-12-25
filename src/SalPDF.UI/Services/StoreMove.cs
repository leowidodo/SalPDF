// Copyright (C) 2026 SalSoftware
// SPDX-License-Identifier: AGPL-3.0-or-later

namespace SalPDF.UI.Services;

/// <summary>
/// SalPDF for Windows comes from the Microsoft Store (owner's decision 2026-12-25). A copy from the installer leads there
/// instead of updating itself, as long as the Store can be used on the computer and has a version that is not older.
/// </summary>
public interface IStoreMove
{
    /// <summary>This copy is there for every user of the computer; the Store installs for one user at a time.</summary>
    bool ForAllUsers { get; }

    /// <summary>
    /// The version the Store has, when SalPDF can move there; <c>null</c> when the Store is missing or blocked, has only an
    /// older version, or cannot be asked (the updates from GitHub go on then).
    /// </summary>
    Task<string?> FindAsync(CancellationToken cancellationToken = default);

    /// <summary>
    /// Uninstalls this copy, opens SalPDF in the Store and ends SalPDF at once. Throws
    /// <see cref="OperationCanceledException"/> when administrator permission was refused; nothing has changed then.
    /// </summary>
    void MoveAndExit();
}

/// <param name="Version">As Settings › Apps shows it.</param>
/// <param name="ForAllUsers">Uninstalling it takes it from the other users of the computer too.</param>
public sealed record OlderCopyInfo(string Version, bool ForAllUsers = false);

public enum OlderCopyRemoval
{
    Removed,

    /// <summary>It is running, maybe with unsaved documents.</summary>
    StillOpen,

    /// <summary>Administrator permission was refused.</summary>
    Refused,
    Failed,
}

/// <summary>A SalPDF from the installer beside the copy from the Microsoft Store, which neither knows nor removes it.</summary>
public interface IOlderCopy
{
    OlderCopyInfo? Find();

    Task<OlderCopyRemoval> RemoveAsync();
}

/// <summary>What a SalPDF from the installer left in the user's profile, for the copy from the Store to take over once.</summary>
/// <param name="SettingsFile">Its settings; only read.</param>
/// <param name="TakeOverSecrets">Copies the AI API key, still encrypted, unless this copy has one of its own.</param>
public sealed record OlderData(string SettingsFile, Action TakeOverSecrets);
