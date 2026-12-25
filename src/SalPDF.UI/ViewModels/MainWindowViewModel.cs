// Copyright (C) 2026 SalSoftware
// SPDX-License-Identifier: AGPL-3.0-or-later

using System.Collections.ObjectModel;
using System.Globalization;
using System.Reflection;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using SalPDF.Conversion;
using SalPDF.Core;
using SalPDF.Core.Editing;
using SalPDF.Core.Reading;
using SalPDF.Engine;
using SalPDF.UI.Resources;
using SalPDF.UI.Services;
using SalPDF.UI.Themes;

namespace SalPDF.UI.ViewModels;

/// <summary>A recent document on the start page.</summary>
public sealed record RecentItemViewModel(string Path, DateTimeOffset LastOpened)
{
    public string Name => System.IO.Path.GetFileName(Path);
    public string Folder => System.IO.Path.GetDirectoryName(Path) ?? "";
    public string When => LastOpened.ToLocalTime().ToString("g", CultureInfo.CurrentCulture);
}

/// <summary>A language of the menus: its culture name, its own name and whether it is the one in use.</summary>
public sealed record LanguageChoice(string Code, string Name, bool IsCurrent);

/// <summary>A theme in the list to choose from.</summary>
public sealed record ThemeChoice(AppTheme Theme, string Name, bool IsCurrent);

/// <summary>Result of an action that may need a file's password.</summary>
public readonly record struct PasswordOutcome<T>(bool Cancelled, T Result, string? Password);

/// <summary>
/// A main window: its document tabs, the start page with recent documents, opening files (dialog, command line,
/// drag-and-drop, another instance), merging, updates and closing with unsaved changes.
/// </summary>
public sealed partial class MainWindowViewModel : ObservableObject, IAsyncDisposable
{
    private static IPdfEngine? s_engine;
    private static Func<IPdfEngine>? s_engineFactory;
    private static readonly Lock s_engineLock = new();

    public MainWindowViewModel(AppServices services, SettingsStore? settings = null, ILog? log = null)
    {
        ArgumentNullException.ThrowIfNull(services);
        Services = services;
        Log = log ?? NullLog.Instance;
        Settings = settings ?? new SettingsStore(null, Log);
        _ribbonExpanded = !Settings.Current.RibbonCollapsed;
        Documents.CollectionChanged += (_, _) => MoveToNewWindowCommand.NotifyCanExecuteChanged();
        RefreshRecent();
    }

    private bool _ribbonExpanded;

    /// <summary>
    /// The ribbon's commands show under the tab row. Hidden (the chevron, Ctrl+F1 or a double click on a tab) only
    /// the tab row stays, leaving more room for the pages; remembered for the next start.
    /// </summary>
    public bool IsRibbonExpanded
    {
        get => _ribbonExpanded;
        set
        {
            if (!SetProperty(ref _ribbonExpanded, value)) return;
            Settings.Current.RibbonCollapsed = !value;
            Settings.Save();
        }
    }

    [RelayCommand]
    private void ToggleRibbon() => IsRibbonExpanded = !IsRibbonExpanded;

    /// <summary>
    /// The languages of the menus (owner's decision 2026-12-09: English by default, nine to choose from), each named in
    /// itself so it can be found by someone who does not read the current one.
    /// </summary>
    public static IReadOnlyList<(string Code, string Name)> UiLanguages { get; } =
    [
        ("en", "English"),
        ("id", "Bahasa Indonesia"),
        ("zh-Hans", "中文 (简体)"),
        ("ja", "日本語"),
        ("es", "Español"),
        ("ru", "Русский"),
        ("ar", "العربية"),
        ("hi", "हिन्दी"),
        ("th", "ไทย"),
    ];

    /// <summary>The code of the language in use: the saved choice, otherwise English.</summary>
    public static string CurrentLanguageCode(string? saved) =>
        UiLanguages.Any(l => l.Code == saved) ? saved! : "en";

    /// <summary>Makes <paramref name="code"/> the language of the menus and of everything formatted from now on.</summary>
    public static void UseLanguage(string code)
    {
        var culture = CultureInfo.GetCultureInfo(CurrentLanguageCode(code));
        CultureInfo.CurrentUICulture = CultureInfo.DefaultThreadCurrentUICulture = culture;
        Strings.Culture = culture;
    }

    public LanguageChoice Language
    {
        get
        {
            var code = CurrentLanguageCode(Settings.Current.Language);
            return new LanguageChoice(code, UiLanguages.First(l => l.Code == code).Name, true);
        }
    }

    public IReadOnlyList<LanguageChoice> Languages =>
        [.. UiLanguages.Select(l => new LanguageChoice(l.Code, l.Name, l.Code == Language.Code))];

    /// <summary>
    /// Switches the language at once: saved for the next start, then the window is built again in it (the open
    /// documents, their pages and unsaved changes stay as they are).
    /// </summary>
    [RelayCommand]
    private void SetLanguage(LanguageChoice? choice)
    {
        if (choice is null || choice.Code == Language.Code) return;
        Settings.Current.Language = choice.Code;
        Settings.Save();
        UseLanguage(choice.Code);
        Log.Info($"Language changed to {choice.Code}.");
        Status = "";
        RefreshRecent();
        OnPropertyChanged(nameof(Language));
        OnPropertyChanged(nameof(Languages));
        Interactions?.Relocalize();
    }

    public IReadOnlyList<ThemeChoice> Themes =>
        [.. AppTheme.All.Select(theme => new ThemeChoice(theme, theme.Name, theme == AppTheme.Find(Settings.Current.Theme)))];

    /// <summary>Changes the look of every window at once; kept until another theme is chosen.</summary>
    [RelayCommand]
    private void SetTheme(ThemeChoice? choice)
    {
        if (choice is null || choice.IsCurrent) return;
        Settings.Current.Theme = choice.Theme.Id;
        Settings.Save();
        if (Avalonia.Application.Current is { } application) AppTheme.Apply(application, choice.Theme);
        Log.Info($"Theme changed to {choice.Theme.Id}.");
        foreach (var window in App.AllWindows(this)) window.OnPropertyChanged(nameof(Themes));
    }

    public AppServices Services { get; }

    public SettingsStore Settings { get; }

    public ILog Log { get; }

    private AssistantService? _assistant;

    /// <summary>The AI assistant's configuration and calls (offline until the user sets it up).</summary>
    public AssistantService Assistant => _assistant ??= new AssistantService(Settings, Services.Secrets, Log, Services.AssistantHttpHandler);

    /// <summary>Shows the AI settings; true when they were saved.</summary>
    public async Task<bool> OpenAssistantSettingsAsync()
    {
        if (Interactions is not { } ui) return false;
        using var dialog = new AssistantSettingsDialogViewModel(Assistant, ui.OpenLink);
        if (!await ui.ShowDialogAsync(dialog)) return false;
        Status = dialog.Save() switch
        {
            KeyStorage.SessionOnly => Strings.AiSavedSessionOnly,
            _ => Assistant.IsActive ? Strings.AiSavedOn : Strings.AiSavedOff,
        };
        return true;
    }

    [RelayCommand]
    private async Task AssistantSettingsAsync() => await OpenAssistantSettingsAsync();

    public IMainWindowInteractions? Interactions { get; set; }

    /// <summary>OCR settings when the verified language files are installed (checked once per process).</summary>
    internal OcrOptions? OcrOptions => OcrData.Find(Services.OcrDataDirectory);

    /// <summary>Device pixels per DIP of the window, set by the view.</summary>
    public double RenderScaling { get; set; } = 1;

    public ObservableCollection<DocumentViewModel> Documents { get; } = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasDocument), nameof(ShowStartPage), nameof(Title))]
    [NotifyCanExecuteChangedFor(nameof(CloseDocumentCommand))]
    public partial DocumentViewModel? SelectedDocument { get; set; }

    public bool HasDocument => SelectedDocument is not null;

    /// <summary>File → Print using system dialog: only where the OS has one.</summary>
    public bool HasSystemPrintDialog => Services.Printing.HasSystemDialog;

    public bool ShowStartPage => SelectedDocument is null;

    public string Title => SelectedDocument is { } d ? $"{d.Header} - {ProductName}" : ProductName;

    [ObservableProperty]
    public partial string Status { get; private set; } = "";

    [ObservableProperty]
    public partial bool IsUpdateAvailable { get; private set; }

    public ObservableCollection<RecentItemViewModel> Recent { get; } = [];

    /// <summary>The start page's list has documents to show (after the search box's filter).</summary>
    public bool HasRecent => Recent.Count > 0;

    /// <summary>No document was ever opened (the start page then shows a hint instead of an empty list).</summary>
    public bool NoRecentAtAll => Settings.Current.Recent.Count == 0;

    public bool HasRecentFilter => RecentFilter.Length > 0;

    [RelayCommand]
    private void ClearRecentFilter() => RecentFilter = "";

    [ObservableProperty]
    public partial string RecentFilter { get; set; } = "";

    [ObservableProperty]
    public partial bool SortRecentByName { get; set; }

    partial void OnRecentFilterChanged(string value) => RefreshRecent();

    partial void OnSortRecentByNameChanged(bool value) => RefreshRecent();

    private void RefreshRecent()
    {
        var filter = RecentFilter.Trim();
        var items = Settings.Current.Recent
            .Where(r => filter.Length == 0 || Path.GetFileName(r.Path).Contains(filter, StringComparison.CurrentCultureIgnoreCase))
            .Select(r => new RecentItemViewModel(r.Path, r.LastOpened));
        items = SortRecentByName
            ? items.OrderBy(r => r.Name, StringComparer.CurrentCultureIgnoreCase)
            : items.OrderByDescending(r => r.LastOpened);
        Recent.Clear();
        foreach (var item in items) Recent.Add(item);
        OnPropertyChanged(nameof(HasRecent));
        OnPropertyChanged(nameof(NoRecentAtAll));
        OnPropertyChanged(nameof(HasRecentFilter));
    }

    /// <summary>
    /// The engine is shared by every window and document of the process (windows share <see cref="AppServices.CreateEngine"/>).
    /// A different factory (tests) replaces it.
    /// </summary>
    private IPdfEngine Engine() => SharedEngine(Services);

    /// <inheritdoc cref="Engine"/>
    internal static IPdfEngine SharedEngine(AppServices services)
    {
        lock (s_engineLock)
        {
            if (s_engine is not null && s_engineFactory == services.CreateEngine) return s_engine;
            s_engine?.Dispose();
            s_engine = null;
            s_engineFactory = services.CreateEngine;
            return s_engine = services.CreateEngine();
        }
    }

    private bool _started;

    /// <summary>Opens the files given on the command line (once: a window built again for another language shows the
    /// same view model), and offers the error report after a crash.</summary>
    public async Task StartAsync()
    {
        if (!_started)
        {
            _started = true;
            foreach (var path in Services.StartupFiles) await OpenPathAsync(path);
        }
        if (OfferReportAfterCrash)
        {
            OfferReportAfterCrash = false;
            await SendReportAsync(afterCrash: true);
        }
        if (OfferUpdateAtStart)
        {
            OfferUpdateAtStart = false;
            await OfferToRemoveOlderCopyAsync();
            await CheckForUpdatesAtStartAsync();
        }
    }

    [RelayCommand]
    private async Task OpenAsync()
    {
        if (Interactions is null) return;
        foreach (var path in await Interactions.PickFilesAsync(FileKind.Readable, multiple: true)) await OpenPathAsync(path);
    }

    [RelayCommand]
    private Task OpenRecentAsync(RecentItemViewModel? item) => item is null ? Task.CompletedTask : OpenPathAsync(item.Path);

    [RelayCommand]
    private void RemoveRecent(RecentItemViewModel? item)
    {
        if (item is null) return;
        Settings.RemoveRecent(item.Path);
        RefreshRecent();
    }

    /// <summary>Several files at once (drag-and-drop, another instance): PDFs and e-books open in tabs, anything else is reported.</summary>
    public async Task OpenPathsAsync(IEnumerable<string> paths)
    {
        foreach (var path in paths)
        {
            if (string.Equals(Path.GetExtension(path), ".pdf", StringComparison.OrdinalIgnoreCase) || EpubFile.IsBook(path)) await OpenPathAsync(path);
            else Status = string.Format(CultureInfo.CurrentCulture, Strings.NotAPdf, Path.GetFileName(path));
        }
    }

    /// <summary>A tab of this window has the file open.</summary>
    internal bool Shows(string path) => Documents.Any(d => SettingsStore.SamePath(d.FilePath, path));

    /// <summary>Opens a PDF or an e-book (EPUB, for reading) in a new tab; a file that is already open selects its tab.</summary>
    public Task OpenPathAsync(string path) => OpenPathAsync(path, remember: true);

    private async Task OpenPathAsync(string path, bool remember)
    {
        var existing = Documents.FirstOrDefault(d => SettingsStore.SamePath(d.FilePath, path));
        if (existing is not null)
        {
            SelectedDocument = existing;
            return;
        }
        if (!File.Exists(path))
        {
            Status = string.Format(CultureInfo.CurrentCulture, Strings.FileNotFound, path);
            Settings.RemoveRecent(path);
            RefreshRecent();
            return;
        }
        var book = EpubFile.IsBook(path);
        if (book && EpubFile.IsDrmProtected(path))
        {
            Status = string.Format(CultureInfo.CurrentCulture, Strings.EpubDrm, Path.GetFileName(path));
            Log.Warn($"Open {ErrorReport.LogName(path)}: the e-book is locked with DRM.");
            if (Interactions is { } locked) await locked.ShowMessageAsync(Status);
            return;
        }
        Status = string.Format(CultureInfo.CurrentCulture, Strings.StatusOpening, Path.GetFileName(path));
        var started = System.Diagnostics.Stopwatch.GetTimestamp();
        try
        {
            var engine = Engine();
            var layout = book ? ReadingLayout() : null;
            var outcome = await WithPasswordAsync(path, password => EditSession.OpenAsync(engine, path, password, layout));
            if (outcome.Cancelled)
            {
                Status = "";
                return;
            }
            var document = new DocumentViewModel(this, engine, outcome.Result);
            Documents.Add(document);
            SelectedDocument = document;
            if (remember)
            {
                Settings.AddRecent(path);
                RefreshRecent();
            }
            // A file that forbids copying or printing says so at once; a book says it opened for reading.
            Status = document.RestrictionNotice ?? (document.IsBook
                ? string.Format(CultureInfo.CurrentCulture, CanConvertEbooks ? Strings.StatusBookOpened : Strings.StatusBookReading, outcome.Result.Pages.Count)
                : string.Format(CultureInfo.CurrentCulture, Strings.StatusPages, outcome.Result.Pages.Count));
            if (document.IsBook) await document.RestoreReadingPositionAsync();
            Log.Info($"Opened {ErrorReport.LogName(path)} ({outcome.Result.Pages.Count} pages) in {System.Diagnostics.Stopwatch.GetElapsedTime(started).TotalMilliseconds:F0} ms.");
        }
        catch (Exception ex) when (ex is PlatformNotSupportedException or DllNotFoundException or TypeInitializationException)
        {
            Status = Strings.EngineMissing;
            Log.Fail("PDF engine could not be loaded", ex);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or PdfEngineException or NotSupportedException or InvalidOperationException)
        {
            Status = string.Format(CultureInfo.CurrentCulture, Strings.ErrorOpen, ex.Message);
            Log.Warn($"Open {ErrorReport.LogName(path)} failed: {ex.Message}");
            if (Interactions is { } ui) await ui.ShowMessageAsync(Status);
        }
    }

    /// <summary>How books are laid out: the reader's text size and theme from the settings.</summary>
    internal ReflowLayout ReadingLayout()
    {
        var reader = Settings.Current.Reader;
        var theme = Enum.TryParse<ReaderTheme>(reader.Theme, out var named) ? named : ReaderTheme.Light;
        return Core.Reading.ReadingLayout.Create(reader.FontSize, theme);
    }

    /// <summary>Runs <paramref name="action"/> without a password, then asks for one as long as the file says it is needed or wrong.</summary>
    public Task<PasswordOutcome<T>> WithPasswordAsync<T>(string path, Func<string?, Task<T>> action) =>
        WithPasswordAsync(path, action, Interactions is { } ui ? ui.ShowDialogAsync : null);

    /// <param name="ask">Shows the dialog that asks for the password.</param>
    /// <inheritdoc cref="WithPasswordAsync{T}(string, Func{string, Task{T}})"/>
    internal static async Task<PasswordOutcome<T>> WithPasswordAsync<T>(string path, Func<string?, Task<T>> action, Func<DialogViewModel, Task<bool>>? ask)
    {
        ArgumentNullException.ThrowIfNull(action);
        string? password = null;
        for (var attempt = 0; ; attempt++)
        {
            try
            {
                return new PasswordOutcome<T>(false, await action(password), password);
            }
            catch (PdfPasswordException)
            {
                if (ask is null) throw;
                var dialog = new OpenPasswordDialogViewModel(Path.GetFileName(path), retry: attempt > 0);
                if (!await ask(dialog)) return new PasswordOutcome<T>(true, default!, null);
                password = dialog.Password;
            }
        }
    }

    internal void OnDocumentChanged(DocumentViewModel document)
    {
        if (document == SelectedDocument) OnPropertyChanged(nameof(Title));
    }

    private bool CanCloseDocument() => SelectedDocument is not null;

    [RelayCommand(CanExecute = nameof(CanCloseDocument))]
    private Task CloseDocumentAsync() => SelectedDocument is { } d ? CloseAsync(d) : Task.CompletedTask;

    [RelayCommand]
    private Task CloseTabAsync(DocumentViewModel? document) => document is null ? Task.CompletedTask : CloseAsync(document);

    /// <summary>Closes a tab, asking to save unsaved changes first; false when the user cancelled.</summary>
    public async Task<bool> CloseAsync(DocumentViewModel document)
    {
        ArgumentNullException.ThrowIfNull(document);
        document.FinishTyping();
        if (document.Session.IsModified && Interactions is { } ui)
        {
            SelectedDocument = document;
            switch (await ui.AskSaveChangesAsync(document.FileName))
            {
                case SaveChoice.Cancel:
                    return false;
                case SaveChoice.Save when !await document.SaveAsync():
                    return false;
            }
        }
        var index = Documents.IndexOf(document);
        Documents.Remove(document);
        if (SelectedDocument == document || SelectedDocument is null)
            SelectedDocument = Documents.Count == 0 ? null : Documents[Math.Clamp(index, 0, Documents.Count - 1)];
        await document.DisposeAsync();
        return true;
    }

    /// <summary>Before the window closes: every tab with unsaved changes is offered for saving; false keeps the window open.</summary>
    public async Task<bool> CanCloseWindowAsync()
    {
        foreach (var document in Documents.Where(d => d.Session.IsModified).ToList())
            if (!await CloseAsync(document)) return false;
        return true;
    }

    [RelayCommand]
    private async Task MergeAsync()
    {
        if (Interactions is not { } ui) return;
        var initial = SelectedDocument is { } d && !d.Session.IsModified && MayBecomePdf(d.FilePath) ? [d.FilePath] : Array.Empty<string>();
        var dialog = new MergeDialogViewModel(() => PickPdfsAsync(ui, multiple: true), initial);
        if (!await ui.ShowDialogAsync(dialog)) return;
        var destination = await ui.PickSaveFileAsync(FileKind.Pdf, Strings.MergedFileName + ".pdf");
        if (destination is null) return;
        Status = Strings.StatusMerging;
        try
        {
            var engine = Engine();
            var sources = new List<PdfSource>();
            foreach (var file in dialog.Files)
            {
                var outcome = await WithPasswordAsync(file, password => PdfComposer.ReadPagesAsync(engine, new PdfSource(file, password)));
                if (outcome.Cancelled)
                {
                    Status = "";
                    return;
                }
                sources.Add(new PdfSource(file, outcome.Password));
            }
            await PicturesToPdf.MergeAsync(engine, sources, destination);
            Status = string.Format(CultureInfo.CurrentCulture, Strings.StatusMerged, sources.Count, Path.GetFileName(destination));
            await OpenPathAsync(destination);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or PdfEngineException or ArgumentException)
        {
            Log.Fail("Merge failed", ex);
            Status = string.Format(CultureInfo.CurrentCulture, Strings.OperationFailed, ex.Message);
            await ui.ShowMessageAsync(Status);
        }
    }

    /// <summary>
    /// Create PDF (0.28 "Buat PDF"): <paramref name="kind"/> is word, powerpoint, excel, images or null for either kind
    /// (start page). Images become one page each; an Office document is converted by Office or LibreOffice.
    /// </summary>
    [RelayCommand]
    private async Task CreatePdfAsync(string? kind)
    {
        if (Interactions is not { } ui) return;
        var (fileKind, multiple) = kind switch
        {
            "word" => (FileKind.Word, false),
            "powerpoint" => (FileKind.PowerPoint, false),
            "excel" => (FileKind.Excel, false),
            "images" => (FileKind.Image, true),
            _ => (FileKind.Office, true),
        };
        var files = await ui.PickFilesAsync(fileKind, multiple);
        if (files.Count == 0) return;
        var office = files.Where(OfficeToPdf.IsOfficeFile).ToList();
        if (office.Count > 0 && files.Count > 1)
        {
            await ui.ShowMessageAsync(Strings.CreatePdfMixed);
            return;
        }
        var destination = await ui.PickSaveFileAsync(FileKind.Pdf, Path.GetFileNameWithoutExtension(files[0]) + ".pdf");
        if (destination is null) return;
        Status = Strings.StatusCreatingPdf;
        using var cancel = new CancellationTokenSource();
        var progress = new ProgressViewModel(Strings.StatusCreatingPdf,
            $"{(files.Count == 1 ? Path.GetFileName(files[0]) : string.Format(CultureInfo.CurrentCulture, Strings.FileCount, files.Count))} → {Path.GetFileName(destination)}",
            cancel.Cancel);
        try
        {
            var engine = Engine();
            using (ui.ShowProgress(progress))
            {
                if (office.Count == 1) await OfficeToPdf.ConvertAsync(Services.OfficeConverters, engine, office[0], destination, cancel.Token);
                else await PicturesToPdf.MergeAsync(engine, [.. files.Select(f => new PdfSource(f))], destination,
                    new Progress<double>(progress.Report), cancel.Token);
            }
            await OpenPathAsync(destination);
            if (SelectedDocument?.FilePath == destination)
                Status = string.Format(CultureInfo.CurrentCulture, Strings.StatusCreatedPdf, Path.GetFileName(destination));
        }
        catch (OperationCanceledException) when (cancel.IsCancellationRequested)
        {
            Status = Strings.StatusCancelled;
        }
        catch (OfficeConverterMissingException)
        {
            Status = string.Format(CultureInfo.CurrentCulture, Strings.OfficeConverterMissing, Path.GetExtension(files[0]).TrimStart('.').ToUpperInvariant());
            await ui.ShowMessageAsync(Status);
        }
        catch (InvalidDataException ex)
        {
            Log.Fail("Create PDF failed", ex);
            Status = string.Format(CultureInfo.CurrentCulture, Strings.OfficeFileUnusable, Path.GetFileName(files[0]));
            await ui.ShowMessageAsync(Status);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or PdfEngineException or ArgumentException
                                       or NotSupportedException or InvalidOperationException or TimeoutException
                                       or System.Runtime.InteropServices.ExternalException)
        {
            Log.Fail("Create PDF failed", ex);
            Status = string.Format(CultureInfo.CurrentCulture, Strings.OperationFailed, ex.Message);
            await ui.ShowMessageAsync(Status);
        }
    }

    /// <summary>A task of the start page: asks for a PDF, opens it and starts what <paramref name="task"/> says.</summary>
    [RelayCommand]
    private async Task StartTaskAsync(string? task)
    {
        if (Interactions is not { } ui || await ui.PickFilesAsync(FileKind.Pdf, false) is not [var file, ..]) return;
        await OpenPathAsync(file);
        if (SelectedDocument is not { } document || !string.Equals(document.FilePath, Path.GetFullPath(file), StringComparison.OrdinalIgnoreCase)) return;
        System.Windows.Input.ICommand? command = task switch
        {
            "word" => document.ConvertToWordCommand,
            "excel" => document.ConvertToExcelCommand,
            "compress" => document.CompressCommand,
            "split" => document.SplitCommand,
            "protect" => document.PasswordSecurityCommand,
            _ => null,
        };
        if (task == "edit") document.IsEditTool = document.CanEdit;
        else if (command?.CanExecute(null) == true) command.Execute(null);
    }

    /// <summary>Whether PDFs and e-books can be converted into each other (<see cref="AppServices.EbookConversion"/>).</summary>
    public bool CanConvertEbooks => Services.EbookConversion;

    /// <summary>PDFs to put into another PDF; e-books only when they may become one.</summary>
    internal async Task<IReadOnlyList<string>> PickPdfsAsync(IMainWindowInteractions ui, bool multiple) =>
        [.. (await ui.PickFilesAsync(FileKind.Pdf, multiple)).Where(MayBecomePdf)];

    private bool MayBecomePdf(string path) => CanConvertEbooks || !EpubFile.IsBook(path);

    /// <summary>
    /// E-book → PDF (Convert tab): the e-book open in the selected tab, or one picked. Its paper, margins and text
    /// size are asked for; its contents become bookmarks and its links stay links.
    /// </summary>
    [RelayCommand(CanExecute = nameof(CanConvertEbooks))]
    private async Task EbookToPdfAsync()
    {
        if (Interactions is not { } ui) return;
        var source = SelectedDocument is { IsBook: true, FilePath: { } open } ? open : (await ui.PickFilesAsync(FileKind.Epub, false)) is [var picked, ..] ? picked : null;
        if (source is null) return;
        if (EpubFile.IsDrmProtected(source))
        {
            await ui.ShowMessageAsync(string.Format(CultureInfo.CurrentCulture, Strings.EpubDrm, Path.GetFileName(source)));
            return;
        }
        var dialog = new EbookPdfDialogViewModel(Path.GetFileName(source), Settings.Current.Reader.FontSize);
        if (!await ui.ShowDialogAsync(dialog)) return;
        var destination = await ui.PickSaveFileAsync(FileKind.Pdf, Path.GetFileNameWithoutExtension(source) + ".pdf");
        if (destination is null) return;
        Status = Strings.StatusCreatingPdf;
        using var cancel = new CancellationTokenSource();
        var progress = new ProgressViewModel(Strings.StatusCreatingPdf, $"{Path.GetFileName(source)} → {Path.GetFileName(destination)}", cancel.Cancel);
        try
        {
            using (ui.ShowProgress(progress))
                await EbookToPdf.ConvertAsync(Engine(), source, destination, dialog.Options, new Progress<double>(progress.Report), cancel.Token);
            Status = string.Format(CultureInfo.CurrentCulture, Strings.StatusCreatedPdf, Path.GetFileName(destination));
            if (dialog.OpenWhenDone)
            {
                await OpenPathAsync(destination);
                Status = string.Format(CultureInfo.CurrentCulture, Strings.StatusCreatedPdf, Path.GetFileName(destination));
            }
        }
        catch (OperationCanceledException) when (cancel.IsCancellationRequested)
        {
            Status = Strings.StatusCancelled;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or PdfEngineException or NotSupportedException)
        {
            Log.Fail("E-book to PDF failed", ex);
            Status = string.Format(CultureInfo.CurrentCulture, Strings.OperationFailed, ex.Message);
            await ui.ShowMessageAsync(Status);
        }
    }

    /// <summary>A window with one document already shows it on its own.</summary>
    private bool CanMoveToNewWindow(DocumentViewModel? document) => Documents.Count > 1;

    /// <summary>
    /// Takes a document (the selected one without a parameter) out of the tabs into a SalPDF window of its own. It is
    /// the same open document: unsaved changes, undo, page and zoom come along, and nothing is asked or read again.
    /// </summary>
    [RelayCommand(CanExecute = nameof(CanMoveToNewWindow))]
    private void MoveToNewWindow(DocumentViewModel? document)
    {
        document ??= SelectedDocument;
        // A running operation reports to the window it was started in.
        if (document is null || document.IsBusy || Documents.Count < 2 || Interactions is not { } ui) return;
        var index = Documents.IndexOf(document);
        if (index < 0) return;
        if (SelectedDocument == document) SelectedDocument = Documents[index == Documents.Count - 1 ? index - 1 : index + 1];
        Documents.RemoveAt(index);
        ui.ShowInNewWindow(document);
        Log.Info($"Moved {ErrorReport.LogName(document.FilePath)} to a window of its own.");
    }

    /// <summary>Shows a document that was open in another window.</summary>
    internal void Adopt(DocumentViewModel document)
    {
        document.MoveTo(this);
        Documents.Add(document);
        SelectedDocument = document;
    }

    /// <summary>Lets go of every document, for another window to show; returns them with the one that was selected.</summary>
    internal (IReadOnlyList<DocumentViewModel> Documents, DocumentViewModel? Selected) HandOver()
    {
        var (documents, selected) = (Documents.ToList(), SelectedDocument);
        SelectedDocument = null;
        Documents.Clear();
        return (documents, selected);
    }

    /// <summary>The documents of another window become tabs after this window's own.</summary>
    internal void AdoptAll(IReadOnlyList<DocumentViewModel> documents, DocumentViewModel? selected)
    {
        foreach (var document in documents)
        {
            document.MoveTo(this);
            Documents.Add(document);
        }
        if (selected is not null) SelectedDocument = selected;
        Log.Info($"Joined a window with {documents.Count} document(s) to this one.");
    }

    /// <summary>Set by the window: there are other windows whose documents can become tabs here.</summary>
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(JoinWindowsCommand))]
    public partial bool HasOtherWindows { get; set; }

    /// <summary>File › Join all windows: the documents of the other windows become tabs of this one.</summary>
    [RelayCommand(CanExecute = nameof(HasOtherWindows))]
    private void JoinWindows() => Interactions?.JoinWindows();

    [RelayCommand]
    private void NewWindow() => Interactions?.OpenNewWindow();

    /// <summary>This build's version as people read it: "0.29", test builds of 0.29 included.</summary>
    public static string AppVersion { get; } = ProductVersion.Of(typeof(MainWindowViewModel).Assembly);

    /// <summary>The full version ("0.29.0-ci.28"): error reports and the log, where the exact build matters.</summary>
    public static string AppFullVersion { get; } = ProductVersion.FullOf(typeof(MainWindowViewModel).Assembly);

    /// <summary>
    /// Set for the first window of a start: it looks for a new version, unless the user turned that off.
    /// </summary>
    public bool OfferUpdateAtStart { get; set; }

    /// <summary>Whether the Help menu has the check for new versions: not in a copy its store updates.</summary>
    public bool CanCheckForUpdates => !Services.UpdatesFromStore;

    /// <summary>Help › Look for new versions at the start; also the check box of the update window.</summary>
    public bool UpdateCheckAtStart
    {
        get => Settings.Current.UpdateCheckAtStart;
        set
        {
            if (value == Settings.Current.UpdateCheckAtStart) return;
            Settings.Current.UpdateCheckAtStart = value;
            Settings.Save();
            foreach (var window in App.AllWindows(this)) window.OnPropertyChanged(nameof(UpdateCheckAtStart));
        }
    }

    /// <summary>How long the check at the start may take; after that it is given up until the next start.</summary>
    private static readonly TimeSpan StartCheckTimeout = TimeSpan.FromSeconds(20);

    /// <summary>
    /// The check at the start: it runs in the background and only speaks up when there is a new version. Without a
    /// connection nothing is shown, as the user did not ask for anything.
    /// </summary>
    private async Task CheckForUpdatesAtStartAsync()
    {
        if (!UpdateCheckAtStart || !Services.Updates.IsInstalled) return;
        try
        {
            using var timeout = new CancellationTokenSource(StartCheckTimeout);
            var token = timeout.Token;
            if (await FindInStoreAsync(token) is not null)
            {
                if (await FreeWindowAsync() is { } window && !_updateOffered) await OfferStoreAsync(window, Services.StoreMove!);
                return;
            }
            var result = await Task.Run(() => Services.Updates.CheckAsync(token), token);
            Log.Info($"Update check at the start: {result.Status} {result.Version}");
            if (result.Status != UpdateCheckStatus.Available) return;
            IsUpdateAvailable = true;
            if (await FreeWindowAsync() is { } ui && !_updateOffered) await OfferUpdateAsync(ui, result);
        }
#pragma warning disable CA1031 // Offline, or the feed is down: not worth a word at the start.
        catch (Exception ex)
#pragma warning restore CA1031
        {
            Log.Warn($"Update check at the start failed: {ex.Message}");
        }
    }

    private bool _updateOffered;

    /// <summary>
    /// The Microsoft Store installs its SalPDF beside one that was installed before and does not remove that one: offers at
    /// the start to uninstall it, until it is gone or the user does not want to see this again.
    /// </summary>
    private async Task OfferToRemoveOlderCopyAsync()
    {
        if (Services.OlderCopy is not { } copy || !Settings.Current.OlderCopyNotice) return;
        try
        {
            if (await Task.Run(copy.Find) is not { } older) return;
            Log.Info($"An older SalPDF is installed beside this one: {older.Version}.");
            while (await FreeWindowAsync() is { } ui)
            {
                var dialog = new OlderCopyDialogViewModel(older);
                var remove = await ui.ShowDialogAsync(dialog);
                if (dialog.DoNotShow)
                {
                    Settings.Current.OlderCopyNotice = false;
                    Settings.Save();
                }
                if (!remove) return;
                OlderCopyRemoval result;
                using (ui.ShowProgress(new ProgressViewModel(string.Format(CultureInfo.CurrentCulture, Strings.OlderCopyRemoving, older.Version),
                           Strings.OlderCopyRemovingNote, cancel: null)))
                    result = await Task.Run(copy.RemoveAsync);
                Log.Info($"Uninstalling SalPDF {older.Version}: {result}.");
                await ui.ShowMessageAsync(string.Format(CultureInfo.CurrentCulture, result switch
                {
                    OlderCopyRemoval.Removed => Strings.OlderCopyRemoved,
                    OlderCopyRemoval.StillOpen => Strings.OlderCopyStillOpen,
                    OlderCopyRemoval.Refused => Strings.OlderCopyRefused,
                    _ => Strings.OlderCopyFailed,
                }, older.Version));
                if (result == OlderCopyRemoval.StillOpen) continue; // closed now: once more
                if (result == OlderCopyRemoval.Failed) ui.OpenInstalledApps();
                return;
            }
        }
#pragma warning disable CA1031 // Only an offer: SalPDF works as well without it.
        catch (Exception ex)
#pragma warning restore CA1031
        {
            Log.Warn($"Removing an older SalPDF failed: {ex.Message}");
        }
    }

    /// <summary>
    /// The window once nothing else is shown over it: not over a dialog or a presentation; it may be built again meanwhile
    /// (another language). <c>null</c> when it was closed.
    /// </summary>
    private async Task<IMainWindowInteractions?> FreeWindowAsync()
    {
        while (Interactions is { } ui)
        {
            var free = await ui.WhenFreeAsync();
            if (ReferenceEquals(ui, Interactions)) return free ? ui : null;
        }
        return null;
    }

    /// <summary>The version in the Microsoft Store, when this copy can move there.</summary>
    private async Task<string?> FindInStoreAsync(CancellationToken cancellationToken)
    {
        if (Services.StoreMove is not { } move) return null;
        var version = await Task.Run(() => move.FindAsync(cancellationToken), cancellationToken);
        Log.Info(version is null ? "The Microsoft Store has no SalPDF to move to." : $"SalPDF {version} is in the Microsoft Store.");
        return version;
    }

    /// <summary>
    /// SalPDF for Windows comes from the Microsoft Store: this copy uninstalls itself and the Store opens, once the changes
    /// in all windows are saved or given up.
    /// </summary>
    private async Task OfferStoreAsync(IMainWindowInteractions ui, IStoreMove move)
    {
        _updateOffered = true;
        var dialog = new StoreMoveDialogViewModel(move.ForAllUsers, UpdateCheckAtStart);
        var accepted = await ui.ShowDialogAsync(dialog);
        UpdateCheckAtStart = dialog.ShowAtStart;
        if (!accepted) return;
        foreach (var window in App.AllWindows(this))
            if (!await window.CanCloseWindowAsync()) return;
        try
        {
            Log.Info("Moving to the Microsoft Store.");
            move.MoveAndExit();
        }
        catch (OperationCanceledException)
        {
            await ui.ShowMessageAsync(Strings.StoreMoveRefused);
        }
#pragma warning disable CA1031 // Reported to the user; this copy stays as it is.
        catch (Exception ex)
#pragma warning restore CA1031
        {
            Log.Warn($"Moving to the Microsoft Store failed: {ex.Message}");
            await ui.ShowMessageAsync(string.Format(CultureInfo.CurrentCulture, Strings.StoreMoveFailed, ex.Message));
        }
    }

    /// <summary>The window about a new version: what is new in it, update now or not, and whether it comes up by itself at the next starts.</summary>
    private async Task OfferUpdateAsync(IMainWindowInteractions ui, UpdateCheckResult found)
    {
        _updateOffered = true;
        var dialog = new UpdateDialogViewModel(UpdateMessage(found.Version, ask: true), UpdateCheckAtStart,
            ReleaseNotes.Points(found.Notes, CultureInfo.CurrentUICulture));
        var update = await ui.ShowDialogAsync(dialog);
        UpdateCheckAtStart = dialog.ShowAtStart; // also when it is not installed now
        if (update) await InstallUpdateAsync();
    }

    /// <summary>
    /// "SalPDF 0.30 is available (you have 0.29)"; when both read the same (a newer test build of 0.29) the message
    /// names no number, as "0.29 is available (you have 0.29)" would read like nothing changed.
    /// </summary>
    internal static string UpdateMessage(string? available, bool ask)
    {
        var shown = ProductVersion.Display(available);
        return shown == AppVersion || shown == "?"
            ? (ask ? Strings.UpdateAvailableNewAsk : Strings.UpdateAvailableNew)
            : ask
                ? string.Format(CultureInfo.CurrentCulture, Strings.UpdateAvailableAsk, shown, AppVersion)
                : string.Format(CultureInfo.CurrentCulture, Strings.UpdateAvailable, shown);
    }

    /// <summary>"SalPDF 0.29": the window title and the About window.</summary>
    public static string ProductName { get; } = $"{Strings.AppTitle} {AppVersion}";

    /// <summary>
    /// Help › Check for updates. The answer comes in a message (the status bar line was hidden behind the open
    /// document's own message, so the check seemed to do nothing); an available update can be installed at once.
    /// </summary>
    [RelayCommand]
    private async Task CheckForUpdatesAsync()
    {
        Status = Strings.UpdateChecking;
        string message;
        try
        {
            using var timeout = new CancellationTokenSource(StartCheckTimeout);
            if (await FindInStoreAsync(timeout.Token) is not null)
            {
                Status = "";
                if (Interactions is { } window) await OfferStoreAsync(window, Services.StoreMove!);
                return;
            }
            var result = await Services.Updates.CheckAsync();
            IsUpdateAvailable = result.Status == UpdateCheckStatus.Available;
            Status = result.Status switch
            {
                UpdateCheckStatus.Available => UpdateMessage(result.Version, ask: false),
                UpdateCheckStatus.UpToDate => Strings.UpdateUpToDate,
                _ => Strings.UpdateNotInstalled,
            };
            Log.Info($"Update check: {result.Status} {result.Version}");
            if (result.Status == UpdateCheckStatus.Available)
            {
                if (Interactions is { } ui) await OfferUpdateAsync(ui, result);
                return;
            }
            message = result.Status == UpdateCheckStatus.UpToDate
                ? string.Format(CultureInfo.CurrentCulture, Strings.UpdateUpToDateVersion, AppVersion)
                : Strings.UpdateNotInstalled;
        }
#pragma warning disable CA1031 // Any updater/network failure is reported to the user, never fatal.
        catch (Exception ex)
#pragma warning restore CA1031
        {
            Status = string.Format(CultureInfo.CurrentCulture, Strings.UpdateFailed, ex.Message);
            Log.Warn($"Update check failed: {ex.Message}");
            message = CheckFailure(ex);
        }
        if (Interactions is { } shown) await shown.ShowMessageAsync(message);
    }

    /// <summary>
    /// Why the check failed, in words that help: GitHub answers 60 questions an hour for one internet address, which an
    /// office or a campus shares; the connection is fine then, and "check the internet connection" led the wrong way.
    /// </summary>
    internal static string CheckFailure(Exception error) => (error as HttpRequestException)?.StatusCode switch
    {
        System.Net.HttpStatusCode.Forbidden or System.Net.HttpStatusCode.TooManyRequests => Strings.UpdateCheckBusy,
        { } status => string.Format(CultureInfo.CurrentCulture, Strings.UpdateCheckServer, (int)status),
        _ => string.Format(CultureInfo.CurrentCulture, Strings.UpdateCheckFailed, error.Message),
    };

    [RelayCommand]
    private async Task InstallUpdateAsync()
    {
        if (Interactions is not { } ui) return;
        using var cancel = new CancellationTokenSource();
        try
        {
            var shown = new ProgressViewModel(Strings.UpdateDownloadingTitle, Strings.UpdateDownloadingNote, cancel.Cancel);
            using (ui.ShowProgress(shown))
            {
                await Services.Updates.DownloadAsync(new Progress<int>(percent => shown.Report(percent / 100.0)), cancel.Token);
            }
            // Only now, as the documents could be edited until here; SalPDF ends at once, with the windows of all documents.
            var windows = App.AllWindows(this);
            var files = windows.SelectMany(w => w.Documents).Select(d => d.FilePath).Where(File.Exists).Distinct().ToList();
            foreach (var window in windows)
                if (!await window.CanCloseWindowAsync()) return;
            Log.Info("Installing the update and restarting.");
            Services.Updates.InstallAndRestart(files);
        }
        catch (OperationCanceledException) when (cancel.IsCancellationRequested)
        {
            Status = Strings.StatusCancelled;
        }
#pragma warning disable CA1031 // Any updater/network failure is reported to the user, never fatal.
        catch (Exception ex)
#pragma warning restore CA1031
        {
            Status = string.Format(CultureInfo.CurrentCulture, Strings.UpdateFailed, ex.Message);
            Log.Warn($"Update failed: {ex.Message}");
            await ui.ShowMessageAsync(Status);
        }
    }

    [RelayCommand]
    private Task AboutAsync() => Interactions?.ShowAboutAsync() ?? Task.CompletedTask;

    /// <summary>Help → Guide (F1): at what is being done now, if there is a guide for it.</summary>
    [RelayCommand]
    private void ShowGuide() => Interactions?.ShowGuide(Guide.GuideBook.For(SelectedDocument));

    /// <summary>
    /// Opens copies of the practice documents of a guide, which can be changed and saved freely. They stay out of the
    /// list of recent documents; copies of earlier days are cleared away.
    /// </summary>
    internal async Task OpenPracticeAsync(Guide.GuideBook book, Guide.GuidePage page)
    {
        var folder = Path.Combine(Path.GetTempPath(), "SalPDF-guide");
        try
        {
            if (Directory.Exists(folder))
            {
                foreach (var old in Directory.EnumerateDirectories(folder).Where(d => Directory.GetLastWriteTimeUtc(d) < DateTime.UtcNow.AddDays(-2)))
                    try { Directory.Delete(old, recursive: true); }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { } // still open somewhere
            }
            var fresh = Directory.CreateDirectory(Path.Combine(folder, Guid.NewGuid().ToString("N"))).FullName;
            DocumentViewModel? first = null;
            foreach (var name in page.Samples)
            {
                var open = Documents.FirstOrDefault(d => d.FilePath is { } path && Path.GetFileName(path) == name && path.StartsWith(folder, StringComparison.Ordinal));
                if (open is null)
                {
                    var path = Path.Combine(fresh, name);
                    await using (var from = book.OpenSample(name))
                    await using (var to = File.Create(path)) await from.CopyToAsync(to);
                    await OpenPathAsync(path, remember: false);
                    open = Documents.FirstOrDefault(d => SettingsStore.SamePath(d.FilePath, path));
                }
                first ??= open;
            }
            if (first is not null) SelectedDocument = first;
            if (!Directory.EnumerateFileSystemEntries(fresh).Any()) Directory.Delete(fresh);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Status = string.Format(CultureInfo.CurrentCulture, Strings.ErrorOpen, ex.Message);
            Log.Warn($"Practice document: {ex.Message}");
        }
    }

    /// <summary>Help → Report a problem.</summary>
    [RelayCommand]
    private Task ReportProblemAsync() => SendReportAsync(afterCrash: false);

    /// <summary>Set for the first window when the last run stopped on an error: it offers to send a report.</summary>
    public bool OfferReportAfterCrash { get; set; }

    /// <summary>
    /// The error report, with the user's consent only: they review it, SalPDF saves it as a zip, opens the folder and a
    /// new email to the developer, to which the user attaches the zip. SalPDF itself sends nothing.
    /// </summary>
    internal async Task SendReportAsync(bool afterCrash)
    {
        if (Interactions is not { } ui) return;
        var data = Services.DataDirectory;
        var preview = ErrorReport.Compose(AppFullVersion, data is null ? null : Path.Combine(data, "logs"), DateTimeOffset.Now);
        var dialog = new ErrorReportDialogViewModel(preview, afterCrash);
        if (!await ui.ShowDialogAsync(dialog) || !dialog.Agree) return;
        var folder = Path.Combine(data ?? Path.GetTempPath(), "reports");
        string zip;
        try
        {
            zip = ErrorReport.Save(folder, ErrorReport.Final(dialog.Description, dialog.Preview), DateTimeOffset.Now);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            await ui.ShowMessageAsync(string.Format(CultureInfo.CurrentCulture, Strings.ReportFailed, ex.Message));
            return;
        }
        Log.Info($"Error report saved ({new FileInfo(zip).Length} bytes); the user sends it by email.");
        ui.Reveal(folder);
        ui.OpenLink(ErrorReport.MailTo(AppFullVersion, Path.GetFileName(zip), dialog.Description));
        await ui.ShowMessageAsync(string.Format(CultureInfo.CurrentCulture, Strings.ReportSaved, zip, ErrorReport.Address));
    }

    public async ValueTask DisposeAsync()
    {
        foreach (var document in Documents.ToList()) await document.DisposeAsync();
        Documents.Clear();
        _assistant?.Dispose();
    }

    /// <summary>Closes the shared engine when the last window of the process is gone.</summary>
    public static void ShutdownEngine()
    {
        lock (s_engineLock)
        {
            s_engine?.Dispose();
            s_engine = null;
            s_engineFactory = null;
        }
    }
}
