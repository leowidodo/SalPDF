// Copyright (C) 2026 Leo R Widodo
// SPDX-License-Identifier: AGPL-3.0-or-later

using SalPDF.Engine;

namespace SalPDF.Core.Editing;

/// <summary>
/// The page list of a document being edited (ported from SalPDF 0.28 <c>PdfDocumentSession</c>). Edits only change
/// page references; nothing is written until <see cref="SaveAsync"/>, which composes a new file and reloads it.
/// Not thread-safe: call it from one thread (the UI thread); the slow parts run on the thread pool.
/// </summary>
public sealed class EditSession
{
    private readonly IPdfEngine _engine;
    private readonly List<PageReference> _pages = [];
    private readonly Stack<State> _undo = new();
    private readonly Stack<State> _redo = new();
    private int _version;
    private int _nextVersion;
    private int _savedVersion;

    private EditSession(IPdfEngine engine) => _engine = engine;

    public string? FilePath { get; private set; }

    public IReadOnlyList<PageReference> Pages => _pages;

    public bool IsModified => _version != _savedVersion;

    public bool CanUndo => _undo.Count > 0;

    public bool CanRedo => _redo.Count > 0;

    /// <summary>Open password applied when saving, or <c>null</c> for an unencrypted file. Starts as the password
    /// the document was opened with, so saving keeps an encrypted document encrypted.</summary>
    public string? OpenPassword { get; private set; }

    public bool HasPasswordSecurity => OpenPassword is not null;

    /// <summary>True when a page has a watermark that the next save will apply.</summary>
    public bool HasWatermark => _pages.Exists(p => p.Watermark is not null);

    /// <summary>Raised after any change to <see cref="Pages"/>, <see cref="IsModified"/> or <see cref="OpenPassword"/>.</summary>
    public event EventHandler? Changed;

    /// <summary>Opens <paramref name="path"/>. Throws <see cref="PdfPasswordException"/> when a password is needed or wrong.</summary>
    public static async Task<EditSession> OpenAsync(IPdfEngine engine, string path, string? password = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(engine);
        var session = new EditSession(engine);
        await session.LoadAsync(new PdfSource(path, password), cancellationToken).ConfigureAwait(false);
        return session;
    }

    public void Rotate(int index, bool clockwise)
    {
        EnsureIndex(index);
        Record();
        _pages[index] = clockwise ? _pages[index].RotateClockwise() : _pages[index].RotateCounterClockwise();
        MarkModified();
    }

    public void Delete(int index)
    {
        EnsureIndex(index);
        if (_pages.Count == 1) throw new InvalidOperationException("The last page cannot be deleted.");
        Record();
        _pages.RemoveAt(index);
        MarkModified();
    }

    /// <summary>Moves a page by <paramref name="offset"/> positions. Returns <c>false</c> (no change) at either end.</summary>
    public bool Move(int index, int offset)
    {
        EnsureIndex(index);
        var destination = index + offset;
        if (offset == 0 || destination < 0 || destination >= _pages.Count) return false;
        Record();
        var page = _pages[index];
        _pages.RemoveAt(index);
        _pages.Insert(destination, page);
        MarkModified();
        return true;
    }

    /// <summary>Inserts an independent copy of a page right after it.</summary>
    public void Duplicate(int index)
    {
        EnsureIndex(index);
        Record();
        _pages.Insert(index + 1, _pages[index].Duplicate());
        MarkModified();
    }

    /// <summary>Inserts all pages of <paramref name="path"/> at <paramref name="position"/>; returns how many.</summary>
    public async Task<int> InsertAsync(string path, int position, string? password = null,
        CancellationToken cancellationToken = default)
    {
        if (position < 0 || position > _pages.Count) throw new ArgumentOutOfRangeException(nameof(position));
        var inserted = await PdfComposer.ReadPagesAsync(_engine, new PdfSource(path, password), cancellationToken)
            .ConfigureAwait(true); // back on the caller's (UI) thread before touching the list
        if (position > _pages.Count) throw new InvalidOperationException("The document changed while the file was read.");
        if (inserted.Count == 0) return 0;
        Record();
        _pages.InsertRange(position, inserted);
        MarkModified();
        return inserted.Count;
    }

    /// <summary>Sets the watermark of the pages at <paramref name="indices"/> (replacing an earlier one); applied when saving.</summary>
    public void ApplyWatermark(IEnumerable<int> indices, TextWatermark watermark)
    {
        ArgumentNullException.ThrowIfNull(indices);
        ArgumentNullException.ThrowIfNull(watermark);
        var targets = indices.Distinct().ToArray();
        foreach (var index in targets) EnsureIndex(index);
        if (targets.Length == 0) return;
        Record();
        foreach (var index in targets) _pages[index] = _pages[index] with { Watermark = watermark };
        MarkModified();
    }

    /// <summary>Drops the watermarks that have not been saved yet. Returns <c>false</c> when there were none.</summary>
    public bool RemoveWatermarks()
    {
        if (!HasWatermark) return false;
        Record();
        var changed = false;
        for (var i = 0; i < _pages.Count; i++)
        {
            if (_pages[i].Watermark is null) continue;
            _pages[i] = _pages[i] with { Watermark = null };
            changed = true;
        }
        if (changed) MarkModified();
        return changed;
    }

    /// <summary>True when a page has text edits that the next save will apply.</summary>
    public bool HasTextEdits => _pages.Exists(p => p.TextEdits.Count > 0);

    /// <summary>
    /// Adds a text edit to a page, or replaces its edit number <paramref name="replace"/> (to change text edited
    /// before). Positions are those of the source page, so pages turned in this edit cannot be edited (as in 0.28).
    /// </summary>
    public void ApplyTextEdit(int index, TextEdit edit, int? replace = null)
    {
        EnsureIndex(index);
        ArgumentNullException.ThrowIfNull(edit);
        var page = _pages[index];
        if (page.Rotation != 0) throw new InvalidOperationException("Turn the page back before editing its text.");
        if (replace is { } r && (uint)r >= (uint)page.TextEdits.Count) throw new ArgumentOutOfRangeException(nameof(replace));
        Record();
        var edits = page.TextEdits.ToList();
        if (replace is { } at) edits[at] = edit;
        else edits.Add(edit);
        _pages[index] = page with { TextEdits = edits.ToArray() };
        MarkModified();
    }

    /// <summary>Encrypts the file with AES-256 on the next save. See <see cref="PasswordPolicy"/>.</summary>
    public void SetPasswordSecurity(string openPassword)
    {
        PasswordPolicy.Validate(openPassword);
        Record();
        OpenPassword = openPassword;
        MarkModified();
    }

    /// <summary>Saves the next version without a password. Returns <c>false</c> when it had none.</summary>
    public bool RemovePasswordSecurity()
    {
        if (OpenPassword is null) return false;
        Record();
        // Sources keep their own password: the encrypted original still has to be read when saving.
        OpenPassword = null;
        MarkModified();
        return true;
    }

    /// <summary>Writes the pages to <paramref name="path"/> (which may be the current file) and continues editing the saved file.</summary>
    public async Task SaveAsync(string path, IProgress<double>? progress = null, CancellationToken cancellationToken = default)
    {
        await PdfComposer.WriteAsync(_engine, _pages, path, OpenPassword, progress, cancellationToken).ConfigureAwait(true);
        await LoadAsync(new PdfSource(path, OpenPassword), cancellationToken).ConfigureAwait(true);
    }

    /// <summary>
    /// Writes the pages made smaller (see <see cref="PdfComposer.CompressAsync"/>) to <paramref name="path"/>, with the
    /// password the document has. Editing continues on the compressed file only when it replaced the current file.
    /// </summary>
    public async Task SaveCompressedAsync(string path, PdfCompressionOptions options, IProgress<double>? progress = null,
        CancellationToken cancellationToken = default)
    {
        await PdfComposer.CompressAsync(_engine, _pages, path, options, OpenPassword, progress, cancellationToken).ConfigureAwait(true);
        if (FilePath is { } current && string.Equals(Path.GetFullPath(current), Path.GetFullPath(path), StringComparison.OrdinalIgnoreCase))
            await LoadAsync(new PdfSource(path, OpenPassword), cancellationToken).ConfigureAwait(true);
    }

    private async Task LoadAsync(PdfSource source, CancellationToken cancellationToken)
    {
        var pages = await PdfComposer.ReadPagesAsync(_engine, source, cancellationToken).ConfigureAwait(true);
        FilePath = source.Path;
        OpenPassword = source.Password;
        _pages.Clear();
        _pages.AddRange(pages);
        // The saved file replaces the sources the history points to, so the history ends here.
        _undo.Clear();
        _redo.Clear();
        _version = _savedVersion = _nextVersion++;
        Changed?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Goes back to the state before the last edit. Returns <c>false</c> when there is nothing to undo.</summary>
    public bool Undo() => Restore(_undo, _redo);

    /// <summary>Repeats the last undone edit. Returns <c>false</c> when there is nothing to redo.</summary>
    public bool Redo() => Restore(_redo, _undo);

    private bool Restore(Stack<State> from, Stack<State> to)
    {
        if (!from.TryPop(out var state)) return false;
        to.Push(Snapshot());
        _pages.Clear();
        _pages.AddRange(state.Pages);
        OpenPassword = state.Password;
        _version = state.Version;
        Changed?.Invoke(this, EventArgs.Empty);
        return true;
    }

    /// <summary>Called right before every edit: keeps the state to go back to and gives the edit a new version.</summary>
    private void Record()
    {
        _undo.Push(Snapshot());
        _redo.Clear();
        _version = _nextVersion++;
    }

    private State Snapshot() => new([.. _pages], OpenPassword, _version);

    private void MarkModified() => Changed?.Invoke(this, EventArgs.Empty);

    private sealed record State(PageReference[] Pages, string? Password, int Version);

    private void EnsureIndex(int index)
    {
        if ((uint)index >= (uint)_pages.Count) throw new ArgumentOutOfRangeException(nameof(index));
    }
}
