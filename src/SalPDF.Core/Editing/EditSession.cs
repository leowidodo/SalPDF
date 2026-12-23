// Copyright (C) 2026 SalSoftware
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

    /// <summary>
    /// What the opened file allows here: everything, unless it forbids copying or printing and was opened without its
    /// permissions password (see <see cref="UnlockAsync"/>). SalPDF honours it as PDF readers should.
    /// </summary>
    public PdfPermissions Allowed { get; private set; } = PdfPermissions.All;

    /// <summary>The copy/print restriction written when saving, or null. A restricted file stays restricted when saved again.</summary>
    public PdfRestriction? Restriction { get; private set; }

    public bool IsRestricted => Restriction is not null;

    /// <summary>True when <paramref name="permission"/> is allowed here.</summary>
    public bool Allows(PdfPermissions permission) => (Allowed & permission) == permission;

    /// <summary>True when a page has a watermark that the next save will apply.</summary>
    public bool HasWatermark => _pages.Exists(p => p.Watermark is not null);

    /// <summary>Raised after any change to <see cref="Pages"/>, <see cref="IsModified"/> or <see cref="OpenPassword"/>.</summary>
    public event EventHandler? Changed;

    /// <summary>Opens <paramref name="path"/>. Throws <see cref="PdfPasswordException"/> when a password is needed or wrong.</summary>
    public static Task<EditSession> OpenAsync(IPdfEngine engine, string path, string? password = null,
        CancellationToken cancellationToken = default) => OpenAsync(engine, path, password, null, cancellationToken);

    /// <summary>Like <see cref="OpenAsync(IPdfEngine, string, string?, CancellationToken)"/>; a reflowable document (EPUB)
    /// is laid out with <paramref name="layout"/>.</summary>
    public static async Task<EditSession> OpenAsync(IPdfEngine engine, string path, string? password, ReflowLayout? layout,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(engine);
        var session = new EditSession(engine);
        await session.LoadAsync(new PdfSource(path, password, layout), password, null, cancellationToken).ConfigureAwait(false);
        return session;
    }

    /// <summary>True when the open file flows its text into pages (EPUB): it is read here, and saved as a PDF.</summary>
    public bool IsReflowable { get; private set; }

    /// <summary>The layout of a reflowable file (null for the engine's own, or for a fixed-page file).</summary>
    public ReflowLayout? Layout { get; private set; }

    /// <summary>
    /// Lays the open reflowable file out again: every page is new, so edits and their history end. The reader's place is
    /// kept by the caller with a bookmark (see <see cref="Viewing.PageRenderService.MakeBookmarkAsync"/>).
    /// </summary>
    public async Task RelayoutAsync(ReflowLayout layout, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(layout);
        if (!IsReflowable || FilePath is not { } path) throw new InvalidOperationException("Only a reflowable document (EPUB) can be laid out again.");
        await LoadAsync(new PdfSource(path, OpenPassword, layout), OpenPassword, Restriction, cancellationToken).ConfigureAwait(true);
    }

    public void Rotate(int index, bool clockwise) => Rotate([index], clockwise ? 90 : -90);

    /// <summary>Turns pages by <paramref name="degrees"/> (clockwise, a multiple of 90) as one change: one undo takes it back.</summary>
    public void Rotate(IReadOnlyCollection<int> indices, int degrees)
    {
        ArgumentNullException.ThrowIfNull(indices);
        if (degrees % 90 != 0) throw new ArgumentOutOfRangeException(nameof(degrees), degrees, "Pages turn by quarter turns.");
        foreach (var index in indices) EnsureIndex(index);
        if (indices.Count == 0 || degrees % 360 == 0) return;
        Record();
        foreach (var index in indices.Distinct()) _pages[index] = _pages[index].Rotate(degrees);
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

    /// <summary>Deletes several pages as one change: one undo brings them all back.</summary>
    public void Delete(IReadOnlyCollection<int> indices)
    {
        ArgumentNullException.ThrowIfNull(indices);
        foreach (var index in indices) EnsureIndex(index);
        var gone = indices.ToHashSet();
        if (gone.Count == 0) return;
        if (gone.Count == _pages.Count) throw new InvalidOperationException("The last page cannot be deleted.");
        Record();
        foreach (var index in gone.OrderDescending()) _pages.RemoveAt(index);
        MarkModified();
    }

    /// <summary>
    /// Moves pages, in their order, to before the page now at <paramref name="position"/> (the number of pages: to the
    /// end) as one change. Returns <c>false</c> (no change) when they are there already.
    /// </summary>
    public bool MovePages(IReadOnlyCollection<int> indices, int position)
    {
        ArgumentNullException.ThrowIfNull(indices);
        foreach (var index in indices) EnsureIndex(index);
        if (position < 0 || position > _pages.Count) throw new ArgumentOutOfRangeException(nameof(position));
        var moving = indices.ToHashSet();
        List<PageReference> next = [.. Except(0, position), .. moving.Order().Select(i => _pages[i]), .. Except(position, _pages.Count)];
        if (next.SequenceEqual(_pages)) return false;
        Record();
        _pages.Clear();
        _pages.AddRange(next);
        MarkModified();
        return true;

        IEnumerable<PageReference> Except(int from, int to) => Enumerable.Range(from, to - from).Where(i => !moving.Contains(i)).Select(i => _pages[i]);
    }

    /// <summary>Inserts pages (copies of pages of this or another document) at <paramref name="position"/> as one change.</summary>
    public void InsertPages(int position, IReadOnlyCollection<PageReference> pages)
    {
        ArgumentNullException.ThrowIfNull(pages);
        if (position < 0 || position > _pages.Count) throw new ArgumentOutOfRangeException(nameof(position));
        if (pages.Concat(_pages).DistinctBy(p => p.Id).Count() != pages.Count + _pages.Count)
            throw new ArgumentException("Each page needs its own id: insert duplicates.", nameof(pages));
        if (pages.Count == 0) return;
        Record();
        _pages.InsertRange(position, pages);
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

    /// <summary>True when a page has area edits that the next save will apply.</summary>
    public bool HasAreaEdits => _pages.Exists(p => p.AreaEdits.Count > 0);

    /// <summary>
    /// Paints areas of a page anew (<see cref="AreaEdit"/>), as one step to undo: moving a piece is erasing it and
    /// pasting it elsewhere. Positions are those of the source page, so pages turned in this edit cannot be edited.
    /// <para><paramref name="objects"/> are the page's objects afterwards when some lay in an erased area; null leaves them.</para>
    /// </summary>
    public void ApplyAreaEdits(int index, IEnumerable<AreaEdit> edits, IReadOnlyList<PageObject>? objects = null)
    {
        EnsureIndex(index);
        ArgumentNullException.ThrowIfNull(edits);
        var added = edits.ToArray();
        if (added.Length == 0) return;
        var page = _pages[index];
        if (page.Rotation != 0) throw new InvalidOperationException("Turn the page back before editing it.");
        Record();
        _pages[index] = page with { AreaEdits = [.. page.AreaEdits, .. added], Objects = objects is null ? page.Objects : [.. objects] };
        MarkModified();
    }

    /// <summary>True when a page's objects (text boxes, images, shapes) changed and the next save writes them.</summary>
    public bool HasObjectEdits => _pages.Exists(p => p.Objects is not null);

    /// <summary>
    /// Sets the objects of a page (see <see cref="PageObject"/>), bottom to top, as one step to undo. Positions are
    /// those of the source page, so pages turned in this edit cannot get objects.
    /// </summary>
    public void SetPageObjects(int index, IReadOnlyList<PageObject> objects)
    {
        EnsureIndex(index);
        ArgumentNullException.ThrowIfNull(objects);
        var page = _pages[index];
        if (page.Rotation != 0) throw new InvalidOperationException("Turn the page back before editing it.");
        if (objects.Select(o => o.Id).Distinct(StringComparer.Ordinal).Count() != objects.Count)
            throw new ArgumentException("Each object needs its own id.", nameof(objects));
        Record();
        _pages[index] = page with { Objects = [.. objects] };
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

    /// <summary>
    /// Forbids what <paramref name="allowed"/> leaves out (copying, printing) to whoever opens the saved file without
    /// <paramref name="permissionsPassword"/>. The file still opens without a password unless it has an open password.
    /// </summary>
    public void SetRestriction(PdfPermissions allowed, string permissionsPassword)
    {
        PasswordPolicy.Validate(permissionsPassword);
        if (!Allows(PdfPermissions.All)) throw new InvalidOperationException("Unlock the document with its permissions password first.");
        if (allowed == PdfPermissions.All) throw new ArgumentException("Choose at least one thing to forbid.", nameof(allowed));
        Record();
        Restriction = new PdfRestriction(allowed, permissionsPassword);
        MarkModified();
    }

    /// <summary>Saves the next version without the restriction. Returns <c>false</c> when it had none or is still locked.</summary>
    public bool RemoveRestriction()
    {
        if (Restriction is null || !Allows(PdfPermissions.All)) return false;
        Record();
        Restriction = null;
        MarkModified();
        return true;
    }

    /// <summary>
    /// Lifts the file's restriction here when <paramref name="permissionsPassword"/> is its permissions password; the
    /// restriction itself stays for the next save until <see cref="RemoveRestriction"/>. False when the password is wrong.
    /// </summary>
    public async Task<bool> UnlockAsync(string permissionsPassword, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrEmpty(permissionsPassword);
        if (Allows(PdfPermissions.All)) return true;
        if (FilePath is not { } path) return false;
        var unlocked = await Task.Run(() =>
        {
            try
            {
                using var document = _engine.Open(path, permissionsPassword);
                return document.Permissions == PdfPermissions.All;
            }
            catch (PdfPasswordException)
            {
                return false;
            }
        }, cancellationToken).ConfigureAwait(true);
        if (!unlocked) return false;
        Allowed = PdfPermissions.All;
        Restriction = Restriction is { } restriction ? restriction with { PermissionsPassword = permissionsPassword } : null;
        MarkModified();
        return true;
    }

    /// <summary>Writes the pages to <paramref name="path"/> (which may be the current file) and continues editing the saved file.</summary>
    public async Task SaveAsync(string path, IProgress<double>? progress = null, CancellationToken cancellationToken = default)
    {
        // An EPUB is never overwritten with PDF bytes: it is saved as a new PDF file.
        if (IsReflowable && FilePath is { } current && string.Equals(Path.GetFullPath(current), Path.GetFullPath(path), StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("A reflowable document (EPUB) is saved as a new PDF file, not over itself.");
        var book = UnchangedBook();
        var count = _pages.Count;
        // The book as laid out now, saved as a whole: with its contents as bookmarks, its links and its title.
        var whole = book is not null && await Task.Run(() =>
        {
            using var document = _engine.Open(book);
            if (document.PageCount != count) return false;
            Reading.EbookToPdf.WriteSafely(path, temporary => document.SaveAsPdf(temporary, PdfConversionParts.All, progress, cancellationToken));
            return true;
        }, cancellationToken).ConfigureAwait(true);
        if (!whole) await PdfComposer.WriteAsync(_engine, _pages, path, OpenPassword, Restriction, progress, cancellationToken).ConfigureAwait(true);
        await ReloadAsync(path, cancellationToken).ConfigureAwait(true);
    }

    /// <summary>The e-book this session shows, when its pages are there in order (no password, nothing turned,
    /// watermarked or edited; the caller checks none is missing): saved as a whole, it keeps what copying page by page
    /// loses.</summary>
    private PdfSource? UnchangedBook()
    {
        if (!IsReflowable || OpenPassword is not null || Restriction is not null || _pages.Count == 0) return null;
        var source = _pages[0].Source;
        for (var i = 0; i < _pages.Count; i++)
        {
            var page = _pages[i];
            if (page.Source != source || page.SourcePageIndex != i || page.Rotation != 0 || page.Watermark is not null || page.HasEdits) return null;
        }
        return source;
    }

    /// <summary>
    /// Continues on the saved file: read with the permissions password when known (whoever set the restriction keeps
    /// every right), with the open password otherwise; the open password and the restriction carry over.
    /// </summary>
    private Task ReloadAsync(string path, CancellationToken cancellationToken) =>
        LoadAsync(new PdfSource(path, Restriction?.PermissionsPassword ?? OpenPassword), OpenPassword, Restriction, cancellationToken);

    /// <summary>
    /// Writes the pages made smaller (see <see cref="PdfComposer.CompressAsync"/>) to <paramref name="path"/>, with the
    /// password the document has. Editing continues on the compressed file only when it replaced the current file.
    /// </summary>
    public async Task SaveCompressedAsync(string path, PdfCompressionOptions options, IProgress<double>? progress = null,
        CancellationToken cancellationToken = default)
    {
        await PdfComposer.CompressAsync(_engine, _pages, path, options, OpenPassword, Restriction, progress, cancellationToken).ConfigureAwait(true);
        if (FilePath is { } current && string.Equals(Path.GetFullPath(current), Path.GetFullPath(path), StringComparison.OrdinalIgnoreCase))
            await ReloadAsync(path, cancellationToken).ConfigureAwait(true);
    }

    private async Task LoadAsync(PdfSource source, string? openPassword, PdfRestriction? restriction, CancellationToken cancellationToken)
    {
        var (pages, allowed, reflowable) = await PdfComposer.ReadAsync(_engine, source, cancellationToken).ConfigureAwait(true);
        FilePath = source.Path;
        IsReflowable = reflowable;
        Layout = reflowable ? source.Layout : null;
        OpenPassword = string.IsNullOrEmpty(openPassword) ? null : openPassword;
        Allowed = allowed;
        // A file that forbids something keeps forbidding it when saved again (with a new permissions password when the
        // old one is not known).
        Restriction = restriction ?? (allowed == PdfPermissions.All ? null : new PdfRestriction(allowed, null));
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
        Restriction = state.Restriction;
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

    private State Snapshot() => new([.. _pages], OpenPassword, Restriction, _version);

    private void MarkModified() => Changed?.Invoke(this, EventArgs.Empty);

    private sealed record State(PageReference[] Pages, string? Password, PdfRestriction? Restriction, int Version);

    private void EnsureIndex(int index)
    {
        if ((uint)index >= (uint)_pages.Count) throw new ArgumentOutOfRangeException(nameof(index));
    }
}
