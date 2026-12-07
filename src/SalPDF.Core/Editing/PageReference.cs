// Copyright (C) 2026 Leo R Widodo
// SPDX-License-Identifier: AGPL-3.0-or-later

using SalPDF.Engine;

namespace SalPDF.Core.Editing;

/// <summary>
/// A file that pages are taken from, with the password that opened it. Pages keep a reference to their
/// source until the document is saved, so edits stay cheap and the original file is never touched.
/// </summary>
/// <summary>
/// A file that forbids copying or printing (or other actions) to whoever opens it without the permissions password.
/// <see cref="Allowed"/> is what it still allows. <see cref="PermissionsPassword"/> lifts the restriction; null when it
/// is not known (a restricted file opened without it), and a random one is written when saving.
/// </summary>
public sealed record PdfRestriction(PdfPermissions Allowed, string? PermissionsPassword);

public sealed class PdfSource
{
    public PdfSource(string path, string? password = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        Path = System.IO.Path.GetFullPath(path);
        Password = string.IsNullOrEmpty(password) ? null : password;
    }

    public string Path { get; }

    /// <summary>Password used to open the source, or <c>null</c>. Never shown by <see cref="ToString"/>.</summary>
    public string? Password { get; }

    public override string ToString() => Path;
}

/// <summary>
/// One page of an edited document: which source page it shows, the rotation added on top of the page's own
/// <c>/Rotate</c>, and the watermark and text edits to apply when saving. <see cref="Id"/> identifies the page across moves and
/// rotations; only <see cref="Duplicate"/> creates a new one.
/// </summary>
public sealed record PageReference(PdfSource Source, int SourcePageIndex, int Rotation = 0, TextWatermark? Watermark = null)
{
    public Guid Id { get; init; } = Guid.NewGuid();

    /// <summary>Text replaced on this page, applied in order when saving (a new list for every change).</summary>
    public IReadOnlyList<TextEdit> TextEdits { get; init; } = [];

    public PageReference RotateClockwise() => this with { Rotation = Normalize(Rotation + 90) };

    public PageReference RotateCounterClockwise() => this with { Rotation = Normalize(Rotation - 90) };

    public PageReference Duplicate() => this with { Id = Guid.NewGuid() };

    internal static int Normalize(int degrees) => (degrees % 360 + 360) % 360;
}
