// Copyright (C) 2026 SalSoftware
// SPDX-License-Identifier: AGPL-3.0-or-later

using SalPDF.UI.ViewModels;

namespace SalPDF.UI.Services;

public enum FileKind
{
    Pdf,
    Image,
    Office,
    Word,
    PowerPoint,
    Excel,
    Png,
    Json,
    Markdown,
    Text,

    /// <summary>What can be combined into one PDF: PDF documents and pictures.</summary>
    Combinable,

    /// <summary>E-books (EPUB).</summary>
    Epub,

    /// <summary>Everything SalPDF opens in a tab: PDF documents and e-books.</summary>
    Readable,
}

public enum SaveChoice
{
    Save,
    DontSave,
    Cancel,
}

/// <summary>What a window does for its view models (dialogs, pickers and the clipboard need a window).</summary>
public interface IMainWindowInteractions
{
    Task<IReadOnlyList<string>> PickFilesAsync(FileKind kind, bool multiple);

    Task<string?> PickSaveFileAsync(FileKind kind, string suggestedName);

    Task<string?> PickFolderAsync();

    /// <summary>Shows a dialog for <paramref name="dialog"/>; returns <c>true</c> when the user accepted it.</summary>
    Task<bool> ShowDialogAsync(DialogViewModel dialog);

    Task<SaveChoice> AskSaveChangesAsync(string documentName);

    Task ShowMessageAsync(string message);

    /// <summary>Shows a progress window for a long operation until the returned object is disposed.</summary>
    IDisposable ShowProgress(ProgressViewModel progress);

    Task<bool> ConfirmAsync(string message);

    /// <summary>
    /// Waits until nothing else is open over the window (a dialog, the presentation), for a window that comes up by
    /// itself. <c>false</c>: this window is gone.
    /// </summary>
    Task<bool> WhenFreeAsync() => Task.FromResult(true);

    /// <summary>The window for the OS, so that a dialog of the OS opens over it; 0 when it has none.</summary>
    nint WindowHandle => 0;

    Task SetClipboardTextAsync(string text);

    Task ShowAboutAsync();

    /// <summary>Opens the guide at <paramref name="id"/>, or where it was left (null).</summary>
    void ShowGuide(string? id) { }

    void ShowPresentation(DocumentViewModel document);

    void OpenNewWindow();

    /// <summary>Shows a document taken out of this window's tabs in a new window.</summary>
    void ShowInNewWindow(DocumentViewModel document);

    /// <summary>The documents of all other windows become tabs of this one, and those windows close.</summary>
    void JoinWindows();

    /// <summary>Opens a folder or file with the OS (for "show in folder" after a conversion).</summary>
    void Reveal(string path);

    /// <summary>Opens a web page in the default browser (only addresses SalPDF itself defines, such as a provider's key page).</summary>
    void OpenLink(Uri address);

    /// <summary>Opens the list of installed applications of the OS, where the user can uninstall one.</summary>
    void OpenInstalledApps() { }

    /// <summary>Builds the window again after the language changed, keeping its documents.</summary>
    void Relocalize() { }
}
