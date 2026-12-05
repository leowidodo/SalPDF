// Copyright (C) 2026 Leo R Widodo
// SPDX-License-Identifier: AGPL-3.0-or-later
// Frozen copy of SalPDF 0.28.0 (Core/PdfDocumentSession.cs); see tools/SalPDF.LegacyBaseline/README.md. Do not change behaviour.

using System.Text;
using SalPDF.Legacy.Core.Models;

namespace SalPDF.Legacy.Core;

public sealed class PdfDocumentSession
{
    private readonly PdfFileService _files;
    private readonly Stack<TextEditHistory> _undoTextEdits = [];
    private readonly Stack<TextEditHistory> _redoTextEdits = [];
    public PdfDocumentSession(PdfFileService files) => _files = files;
    public string? FilePath { get; private set; }
    public PdfPasswordSecurity? PasswordSecurity { get; private set; }
    public List<PageReference> Pages { get; } = [];
    public bool IsModified { get; private set; }
    public bool CanUndoTextEdit => _undoTextEdits.Count > 0;
    public bool CanRedoTextEdit => _redoTextEdits.Count > 0;
    public bool HasWatermark => Pages.Any(page => page.Watermark is not null);
    public bool HasPasswordSecurity => PasswordSecurity is not null;

    public void Open(string path, string? password = null) =>
        OpenCore(path, password, null);

    public void Open(string path, Func<string?> passwordProvider) =>
        OpenCore(path, null, passwordProvider);

    private void OpenCore(string path, string? password, Func<string?>? passwordProvider)
    {
        var fullPath = Path.GetFullPath(path);
        var result = _files.ReadDocument(fullPath, password, passwordProvider);
        FilePath = fullPath;
        PasswordSecurity = string.IsNullOrEmpty(result.Password) ? null : new PdfPasswordSecurity(result.Password);
        Pages.Clear();
        Pages.AddRange(result.Pages);
        ClearTextEditHistory();
        IsModified = false;
    }

    public void Rotate(int index, bool clockwise)
    {
        EnsureIndex(index);
        ClearTextEditHistory();
        Pages[index] = clockwise ? Pages[index].RotateClockwise() : Pages[index].RotateCounterClockwise();
        IsModified = true;
    }

    public void Delete(int index)
    {
        EnsureIndex(index);
        if (Pages.Count == 1) throw new InvalidOperationException("The last page cannot be deleted.");
        ClearTextEditHistory();
        Pages.RemoveAt(index);
        IsModified = true;
    }

    public bool Move(int index, int offset)
    {
        EnsureIndex(index);
        var destination = index + offset;
        if (destination < 0 || destination >= Pages.Count) return false;
        ClearTextEditHistory();
        var page = Pages[index];
        Pages.RemoveAt(index);
        Pages.Insert(destination, page);
        IsModified = true;
        return true;
    }

    public void Duplicate(int index)
    {
        EnsureIndex(index);
        ClearTextEditHistory();
        var page = Pages[index];
        Pages.Insert(index + 1, new PageReference(page.SourcePath, page.SourcePageIndex, page.Rotation, page.Watermark, page.TextEdits, page.SourcePassword));
        IsModified = true;
    }

    public int Insert(string path, int position)
    {
        var fullPath = Path.GetFullPath(path);
        var count = _files.GetPageCount(fullPath);
        if (position < 0 || position > Pages.Count) throw new ArgumentOutOfRangeException(nameof(position));
        ClearTextEditHistory();
        Pages.InsertRange(position, Enumerable.Range(0, count).Select(i => new PageReference(fullPath, i)));
        IsModified = true;
        return count;
    }

    public void ApplyWatermark(IEnumerable<int> indices, TextWatermark watermark)
    {
        ClearTextEditHistory();
        var changed = false;
        foreach (var index in indices.Distinct())
        {
            EnsureIndex(index);
            Pages[index] = Pages[index] with { Watermark = watermark };
            changed = true;
        }
        if (changed) IsModified = true;
    }

    public bool RemoveWatermarks()
    {
        ClearTextEditHistory();
        var changed = false;
        for (var index = 0; index < Pages.Count; index++)
        {
            if (Pages[index].Watermark is null) continue;
            Pages[index] = Pages[index] with { Watermark = null };
            changed = true;
        }
        if (changed) IsModified = true;
        return changed;
    }

    public void SetPasswordSecurity(string openPassword)
    {
        if (string.IsNullOrWhiteSpace(openPassword)) throw new ArgumentException("An open password is required.", nameof(openPassword));
        if (openPassword.Length < 12)
            throw new ArgumentException("The open password must contain at least 12 characters.", nameof(openPassword));
        if (Encoding.UTF8.GetByteCount(openPassword) > 127)
            throw new ArgumentException("The open password cannot exceed 127 UTF-8 bytes for PDF 2.0 compatibility.", nameof(openPassword));
        PasswordSecurity = new PdfPasswordSecurity(openPassword);
        ClearTextEditHistory();
        IsModified = true;
    }

    public bool RemovePasswordSecurity()
    {
        if (PasswordSecurity is null) return false;
        // Keep PageReference.SourcePassword until SavePages has read the encrypted source.
        // The newly saved document is then reopened without a password.
        PasswordSecurity = null;
        ClearTextEditHistory();
        IsModified = true;
        return true;
    }

    public void ApplyTextEdit(int index, PdfTextEdit edit, int? replaceEditIndex = null)
    {
        EnsureIndex(index);
        var before = Pages[index];
        var wasModified = IsModified;
        var edits = Pages[index].TextEdits?.ToList() ?? [];
        if (edits.Any(previous => previous.IsCommitted))
            throw new NotSupportedException("Previously overlaid text requires review. Open the original PDF to use native text replacement.");
        if (replaceEditIndex is >= 0 && replaceEditIndex < edits.Count)
            edit = edit with { OriginalText = edits[replaceEditIndex.Value].OriginalText,
                OriginalFontSize = edits[replaceEditIndex.Value].OriginalFontSize };
        if (replaceEditIndex is >= 0 && replaceEditIndex < edits.Count) edits[replaceEditIndex.Value] = edit;
        else edits.Add(edit);
        var candidate = Pages[index] with { TextEdits = edits };
        if (edit.IsScanned)
        {
            if (edits.Any(previous => !previous.IsScanned) || new PdfTextSearchService().GetScanSize(before) is null)
                throw new NotSupportedException("Scan editing requires a page with a scanned image and no visible PDF text.");
        }
        else NativePdfTextEditor.Validate(candidate);
        Pages[index] = candidate;
        _undoTextEdits.Push(new TextEditHistory(index, before, Pages[index], wasModified));
        _redoTextEdits.Clear();
        IsModified = true;
    }

    public bool UndoTextEdit(out int pageIndex)
    {
        pageIndex = -1;
        if (_undoTextEdits.Count == 0) return false;
        var history = _undoTextEdits.Pop();
        if (history.PageIndex >= Pages.Count) { ClearTextEditHistory(); return false; }
        Pages[history.PageIndex] = history.Before;
        _redoTextEdits.Push(history);
        IsModified = history.WasModified;
        pageIndex = history.PageIndex;
        return true;
    }

    public bool RedoTextEdit(out int pageIndex)
    {
        pageIndex = -1;
        if (_redoTextEdits.Count == 0) return false;
        var history = _redoTextEdits.Pop();
        if (history.PageIndex >= Pages.Count) { ClearTextEditHistory(); return false; }
        Pages[history.PageIndex] = history.After;
        _undoTextEdits.Push(history);
        IsModified = true;
        pageIndex = history.PageIndex;
        return true;
    }

    public void Save(string path)
    {
        var password = PasswordSecurity?.OpenPassword;
        _files.SavePages(Pages, path, password);
        Open(path, password);
    }

    private void EnsureIndex(int index)
    {
        if (index < 0 || index >= Pages.Count) throw new ArgumentOutOfRangeException(nameof(index));
    }

    private void ClearTextEditHistory() { _undoTextEdits.Clear(); _redoTextEdits.Clear(); }
    private sealed record TextEditHistory(int PageIndex, PageReference Before, PageReference After, bool WasModified);
}
