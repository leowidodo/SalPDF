// Copyright (C) 2026 SalSoftware
// SPDX-License-Identifier: AGPL-3.0-or-later

using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using SalPDF.Conversion;
using SalPDF.Core;
using SalPDF.Core.Editing;
using SalPDF.Engine;
using SalPDF.UI.Resources;
using SalPDF.UI.Services;

namespace SalPDF.UI.ViewModels;

/// <summary>What the tasks from Explorer need of windows.</summary>
public interface IQuickTaskWindows
{
    /// <summary>Asks something in a window of its own (there may be no other SalPDF window); <c>true</c> when it was accepted.</summary>
    Task<bool> AskAsync(DialogViewModel dialog);

    /// <summary>Brings the window that asks <paramref name="dialog"/> to the front.</summary>
    void BringToFront(DialogViewModel dialog);

    /// <summary>Files picked for combining: PDFs and pictures.</summary>
    Task<IReadOnlyList<string>> PickAsync(DialogViewModel dialog);

    /// <summary>Shows the list of tasks, unless it is there already.</summary>
    void ShowTasks();

    /// <summary>Opens a result: a PDF in SalPDF, anything else in its own application, a folder in Explorer.</summary>
    void Open(string path);
}

public enum QuickTaskState
{
    Waiting,
    Running,
    Done,
    Failed,
    Cancelled,
}

/// <summary>One line of the list: a file (or several becoming one) and what came of it.</summary>
public sealed partial class QuickTaskViewModel(string name, Func<IProgress<double>, CancellationToken, Task<QuickResult>> work, Action<string> open) : ObservableObject
{
    public string Name { get; } = name;

    internal Func<IProgress<double>, CancellationToken, Task<QuickResult>> Work { get; } = work;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsRunning), nameof(IsDone), nameof(IsFailed), nameof(Text))]
    public partial QuickTaskState State { get; internal set; }

    /// <summary>0 … 100; 0 while it is not known how far it is.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsIndeterminate))]
    public partial double Percent { get; internal set; }

    public bool IsIndeterminate => Percent <= 0;

    public bool IsRunning => State == QuickTaskState.Running;

    public bool IsDone => State == QuickTaskState.Done;

    public bool IsFailed => State == QuickTaskState.Failed;

    /// <summary>The file or folder that was made.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Text))]
    [NotifyCanExecuteChangedFor(nameof(OpenCommand))]
    public partial string? Result { get; internal set; }

    /// <summary>What went wrong, or something worth knowing about the result.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Text))]
    public partial string? Note { get; internal set; }

    /// <summary>The second line.</summary>
    public string Text => State switch
    {
        QuickTaskState.Waiting => Strings.QuickWaiting,
        QuickTaskState.Running => Strings.QuickRunning,
        QuickTaskState.Cancelled => Strings.StatusCancelled,
        _ => Note ?? Path.GetFileName(Result) ?? "",
    };

    private bool HasResult() => Result is not null;

    [RelayCommand(CanExecute = nameof(HasResult))]
    private void Open() => open(Result!);
}

/// <param name="Path">What was made; <c>null</c> when there is nothing new.</param>
/// <param name="Note">Shown instead of the name of the result.</param>
public sealed record QuickResult(string? Path, string? Note = null);

/// <summary>
/// The work of Explorer's "SalPDF" menu: as few questions as can be (the order when combining, how to split), then one
/// file after the other in the background. A result goes beside its file under a name nothing has yet; the files
/// themselves are never changed.
/// </summary>
public sealed partial class QuickTasksViewModel(AppServices services, ILog log, IQuickTaskWindows windows) : ObservableObject
{
    /// <summary>So long after the last file nothing more of the same selection is expected.</summary>
    internal static readonly TimeSpan SelectionPause = TimeSpan.FromSeconds(1.5);

    private Action? _stop;
    /// <summary>More than any document has; only so that a slip of the keyboard is noticed.</summary>
    private const int MostPages = 100_000;

    private Selection<MergeDialogViewModel>? _combining;
    private Selection<SplitDialogViewModel>? _splitting;

    public ObservableCollection<QuickTaskViewModel> Tasks { get; } = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Summary))]
    [NotifyCanExecuteChangedFor(nameof(CancelCommand))]
    public partial bool IsRunning { get; private set; }

    public string Summary => IsRunning
        ? string.Format(CultureInfo.CurrentCulture, Strings.QuickProgress, Tasks.Count(t => t.State > QuickTaskState.Running), Tasks.Count)
        : Tasks.Any(t => t.State == QuickTaskState.Failed) ? Strings.QuickFinishedWithErrors : Strings.QuickFinished;

    /// <summary>The folder of the latest result.</summary>
    private string? ResultFolder => Path.GetDirectoryName(Tasks.LastOrDefault(t => t.Result is not null)?.Result);

    private bool HasResults() => ResultFolder is not null;

    [RelayCommand(CanExecute = nameof(HasResults))]
    private void OpenFolder() => windows.Open(ResultFolder!);

    /// <summary>Stops what is running and what still waits.</summary>
    [RelayCommand(CanExecute = nameof(IsRunning))]
    private void Cancel() => _stop?.Invoke();

    /// <summary>Takes a request; ends when it is in the list of tasks, or was given up.</summary>
    public async Task StartAsync(QuickRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        var files = FileNames.InOrder(request.Files.Where(f => QuickRequest.Takes(request.Action, f)));
        foreach (var other in request.Files.Except(files))
            Enqueue(new QuickTaskViewModel(Path.GetFileName(other), (_, _) => throw new NotSupportedException(Strings.QuickWrongKind), windows.Open));
        if (files.Count == 0) return;
        log.Info($"Explorer: {QuickRequest.NameOf(request.Action)}, {files.Count} file(s).");
        if (request.Action == QuickAction.Combine) await CombineAsync(files);
        else if (request.Action == QuickAction.Split) await SplitAsync(files);
        else
            foreach (var file in files)
                Enqueue(new QuickTaskViewModel(Path.GetFileName(file), (progress, token) => request.Action switch
                {
                    QuickAction.ToPdf => ToPdfAsync(file, progress, token),
                    QuickAction.Compress => CompressAsync(file, progress, token),
                    _ => ConvertAsync(file, request.Action, progress, token),
                }, windows.Open));
    }

    // ---------------------------------------------------------------- the tasks

    private IPdfEngine Engine => MainWindowViewModel.SharedEngine(services);

    private async Task CombineAsync(IReadOnlyList<string> files)
    {
        if (_combining is { } open)
        {
            open.Dialog.Arrive(files); // the next file of the same selection, or more files for the list that is open
            open.Touch();
            windows.BringToFront(open.Dialog);
            return;
        }
        MergeDialogViewModel dialog = null!;
        dialog = new MergeDialogViewModel(() => windows.PickAsync(dialog), [], f => QuickRequest.Takes(QuickAction.Combine, f));
        dialog.Arrive(files);
        _combining = new Selection<MergeDialogViewModel>(dialog);
        var accepted = await windows.AskAsync(dialog);
        await _combining.CompleteAsync(); // also when it was given up: a late file must not open the window again
        _combining = null;
        if (!accepted) return;
        var chosen = dialog.Files.ToList();
        Enqueue(new QuickTaskViewModel(Strings.MergedFileName + ".pdf", async (progress, token) =>
        {
            var sources = new List<PdfSource>();
            foreach (var file in chosen)
            {
                try
                {
                    sources.Add(new PdfSource(file, (await ReadAsync(file, token)).Password));
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or PdfEngineException)
                {
                    throw new InvalidOperationException($"{Path.GetFileName(file)}: {ex.Message}", ex);
                }
            }
            var destination = FileNames.Free(FolderOf(chosen[0]), Strings.MergedFileName, ".pdf");
            await PicturesToPdf.MergeAsync(Engine, sources, destination, progress, token);
            return new QuickResult(destination);
        }, windows.Open));
    }

    /// <summary>How to split is asked once, for all files of the selection.</summary>
    private async Task SplitAsync(IReadOnlyList<string> files)
    {
        if (_splitting is { } open)
        {
            open.Files.AddRange(files);
            open.Touch();
            open.Dialog.Subject = string.Format(CultureInfo.CurrentCulture, Strings.FileCount, open.Files.Count);
            return;
        }
        // The files are read when they are split (a password may be asked for then), and may differ in length: the ranges are
        // checked against the pages of each file only there.
        var dialog = new SplitDialogViewModel(MostPages)
        {
            Subject = files.Count == 1 ? Path.GetFileName(files[0]) : string.Format(CultureInfo.CurrentCulture, Strings.FileCount, files.Count),
        };
        _splitting = new Selection<SplitDialogViewModel>(dialog);
        _splitting.Files.AddRange(files);
        var accepted = await windows.AskAsync(dialog);
        await _splitting.CompleteAsync();
        var chosen = FileNames.InOrder(_splitting.Files);
        _splitting = null;
        if (!accepted) return;
        foreach (var file in chosen)
            Enqueue(new QuickTaskViewModel(Path.GetFileName(file), async (progress, token) =>
            {
                var (pages, _) = await ReadAsync(file, token, copy: true);
                var name = Path.GetFileNameWithoutExtension(file);
                // A folder of its own: a long document makes many files.
                var folder = FileNames.Free(FolderOf(file), $"{name} - {Strings.QuickSplitFolder}", "");
                try
                {
                    if (dialog.EveryPage) await PdfComposer.SplitEveryPageAsync(Engine, pages, folder, name, progress, token);
                    else await PdfComposer.SplitByRangesAsync(Engine, pages, dialog.RangesText, folder, name, progress, token);
                }
                catch when (Directory.Exists(folder))
                {
                    Directory.Delete(folder, recursive: true); // half of the parts is of no use
                    throw;
                }
                return new QuickResult(folder);
            }, windows.Open));
    }

    /// <summary>
    /// The files picked together in Explorer, which arrive one by one while <paramref name="dialog"/> is already asking.
    /// </summary>
    private sealed class Selection<T>(T dialog)
    {
        private long _lastArrival = Stopwatch.GetTimestamp();

        public T Dialog { get; } = dialog;

        public List<string> Files { get; } = [];

        public void Touch() => _lastArrival = Stopwatch.GetTimestamp();

        /// <summary>Waits until nothing more of the selection is expected.</summary>
        public async Task CompleteAsync()
        {
            while (SelectionPause - Stopwatch.GetElapsedTime(_lastArrival) is { Ticks: > 0 } rest) await Task.Delay(rest);
        }
    }

    private async Task<QuickResult> ConvertAsync(string file, QuickAction action, IProgress<double> progress, CancellationToken token)
    {
        var (format, extension) = action switch
        {
            QuickAction.ToWord => (OfficeFormat.Word, ".docx"),
            QuickAction.ToExcel => (OfficeFormat.Excel, ".xlsx"),
            _ => (OfficeFormat.PowerPoint, ".pptx"),
        };
        var (pages, _) = await ReadAsync(file, token, copy: true);
        var destination = Beside(file, "", extension);
        // The first choices of the conversion windows in SalPDF.
        await PdfConverter.ConvertAsync(Engine, pages, format, destination, ExcelLayout.DataTables, OcrData.Find(services.OcrDataDirectory), progress,
            wordLayout: WordLayout.Flowing, cancellationToken: token);
        return new QuickResult(destination);
    }

    private async Task<QuickResult> CompressAsync(string file, IProgress<double> progress, CancellationToken token)
    {
        // A session keeps the password and what the file forbids.
        var session = await WithPasswordAsync(file, password => EditSession.OpenAsync(Engine, file, password, token));
        var destination = Beside(file, "-" + Strings.CompressSuffix, ".pdf");
        await session.SaveCompressedAsync(destination, CompressionPresets.Balanced, progress, token);
        var (before, after) = (new FileInfo(file).Length, new FileInfo(destination).Length);
        if (after >= before)
        {
            File.Delete(destination);
            return new QuickResult(null, Strings.QuickNotSmaller);
        }
        return new QuickResult(destination, string.Format(CultureInfo.CurrentCulture, Strings.StatusCompressed, Path.GetFileName(destination),
            CompressDialogViewModel.FormatBytes(before), CompressDialogViewModel.FormatBytes(after), 100.0 * (before - after) / before));
    }

    private async Task<QuickResult> ToPdfAsync(string file, IProgress<double> progress, CancellationToken token)
    {
        var destination = Beside(file, "", ".pdf");
        if (OfficeToPdf.IsOfficeFile(file)) await OfficeToPdf.ConvertAsync(services.OfficeConverters, Engine, file, destination, token);
        else await PicturesToPdf.MergeAsync(Engine, [new PdfSource(file)], destination, progress, token);
        return new QuickResult(destination);
    }

    private static string FolderOf(string file) => Path.GetDirectoryName(file) ?? throw new ArgumentException("Not a file in a folder.", nameof(file));

    private static string Beside(string file, string suffix, string extension) =>
        FileNames.Free(FolderOf(file), Path.GetFileNameWithoutExtension(file) + suffix, extension);

    /// <summary>The pages of a file, its password asked for when it needs one; with <paramref name="copy"/> only when it allows copying.</summary>
    private async Task<(IReadOnlyList<PageReference> Pages, string? Password)> ReadAsync(string file, CancellationToken token, bool copy = false)
    {
        string? given = null;
        var read = await WithPasswordAsync(file, password =>
        {
            given = password;
            return PdfComposer.ReadAsync(Engine, new PdfSource(file, password), token);
        });
        if (copy && !read.Allowed.HasFlag(PdfPermissions.Copy)) throw new NotSupportedException(Strings.CopyForbidden);
        return (read.Pages, given);
    }

    private async Task<T> WithPasswordAsync<T>(string file, Func<string?, Task<T>> action)
    {
        var outcome = await MainWindowViewModel.WithPasswordAsync(file, action, windows.AskAsync);
        return outcome.Cancelled ? throw new OperationCanceledException() : outcome.Result;
    }

    // ---------------------------------------------------------------- one after the other

    private void Enqueue(QuickTaskViewModel task)
    {
        Tasks.Add(task);
        OnPropertyChanged(nameof(Summary));
        windows.ShowTasks();
        if (!IsRunning) _ = RunAsync();
    }

    private async Task RunAsync()
    {
        using var cancel = new CancellationTokenSource();
        _stop = cancel.Cancel;
        IsRunning = true;
        while (Tasks.FirstOrDefault(t => t.State == QuickTaskState.Waiting) is { } task)
        {
            if (cancel.IsCancellationRequested) task.State = QuickTaskState.Cancelled;
            else await RunAsync(task, cancel.Token);
            OnPropertyChanged(nameof(Summary));
            OpenFolderCommand.NotifyCanExecuteChanged();
        }
        _stop = null;
        IsRunning = false;
    }

    private async Task RunAsync(QuickTaskViewModel task, CancellationToken token)
    {
        task.State = QuickTaskState.Running;
        try
        {
            var result = await task.Work(new Progress<double>(p => task.Percent = Math.Clamp(p, 0, 1) * 100), token);
            task.Note = result.Note;
            task.Result = result.Path;
            task.State = QuickTaskState.Done;
        }
        catch (OperationCanceledException)
        {
            task.State = QuickTaskState.Cancelled;
        }
#pragma warning disable CA1031 // A file that cannot be done (malformed, folder not writable, ...) is reported in its line; the others go on.
        catch (Exception ex) when (ex is not OutOfMemoryException)
#pragma warning restore CA1031
        {
            log.Fail($"Explorer task failed for {ErrorReport.LogName(task.Name)}", ex);
            task.Note = ex switch
            {
                OfficeConverterMissingException => string.Format(CultureInfo.CurrentCulture, Strings.OfficeConverterMissing,
                    Path.GetExtension(task.Name).TrimStart('.').ToUpperInvariant()),
                InvalidDataException when OfficeToPdf.IsOfficeFile(task.Name) =>
                    string.Format(CultureInfo.CurrentCulture, Strings.OfficeFileUnusable, task.Name),
                _ => ex.Message,
            };
            task.State = QuickTaskState.Failed;
        }
    }
}
