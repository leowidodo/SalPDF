// Copyright (C) 2026 SalSoftware
// SPDX-License-Identifier: AGPL-3.0-or-later

using System.ComponentModel;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using SalPDF.UI.Services;
using SalPDF.UI.ViewModels;

namespace SalPDF.UI.Views;

/// <summary>
/// The small window of the tasks started from Explorer: what is being made of which file, and a button that opens the
/// result. Closing it while a task runs stops the tasks first.
/// </summary>
public sealed partial class QuickTasksWindow : Window
{
    private bool _closing;

    public QuickTasksWindow() => InitializeComponent();

    private void OnClose(object? sender, RoutedEventArgs e) => Close();

    protected override void OnClosing(WindowClosingEventArgs e)
    {
        ArgumentNullException.ThrowIfNull(e);
        base.OnClosing(e);
        if (DataContext is not QuickTasksViewModel { IsRunning: true } tasks) return;
        e.Cancel = true;
        if (_closing) return;
        _closing = true;
        tasks.PropertyChanged += CloseWhenStopped;
        tasks.CancelCommand.Execute(null);
    }

    private void CloseWhenStopped(object? sender, PropertyChangedEventArgs e)
    {
        if (sender is not QuickTasksViewModel { IsRunning: false } tasks || e.PropertyName != nameof(QuickTasksViewModel.IsRunning)) return;
        tasks.PropertyChanged -= CloseWhenStopped;
        Dispatcher.UIThread.Post(Close);
    }
}

/// <summary>
/// The windows of the tasks from Explorer. They stand on their own: SalPDF may have been started just for them, and it ends
/// with the last of them.
/// </summary>
internal sealed class QuickTaskWindows : IQuickTaskWindows
{
    private readonly Dictionary<DialogViewModel, DialogWindow> _asking = [];
    private QuickTasksWindow? _window;
    private readonly QuickTasksViewModel _tasks;

    public QuickTaskWindows(AppServices services, ILog log) => _tasks = new(services, log, this);

    public Task StartAsync(QuickRequest request) => _tasks.StartAsync(request);

    public async Task<bool> AskAsync(DialogViewModel dialog)
    {
        var window = new DialogWindow(dialog) { ShowInTaskbar = true };
        _asking[dialog] = window;
        try
        {
            if (_window is { IsVisible: true } owner && dialog is OpenPasswordDialogViewModel)
            {
                owner.Activate();
                return await window.ShowDialog<bool>(owner);
            }
            var closed = new TaskCompletionSource();
            window.WindowStartupLocation = WindowStartupLocation.CenterScreen;
            window.Closed += (_, _) => closed.TrySetResult();
            window.Show();
            window.Activate();
            await closed.Task;
            return window.Accepted;
        }
        finally
        {
            _asking.Remove(dialog);
        }
    }

    public void BringToFront(DialogViewModel dialog)
    {
        if (_asking.TryGetValue(dialog, out var window)) window.Activate();
    }

    public async Task<IReadOnlyList<string>> PickAsync(DialogViewModel dialog)
    {
        if (!_asking.TryGetValue(dialog, out var window)) return [];
        var files = await window.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = Resources.Strings.ChooseFiles,
            AllowMultiple = true,
            FileTypeFilter = [FileTypes.For(FileKind.Combinable)],
        });
        return [.. files.Select(f => f.TryGetLocalPath()).OfType<string>()];
    }

    public void ShowTasks()
    {
        if (_window is not null) return;
        _window = new QuickTasksWindow { DataContext = _tasks };
        _window.Closed += (_, _) =>
        {
            _window = null;
            _tasks.Tasks.Clear(); // the next tasks start with an empty list
        };
        _window.Show();
        _window.Activate();
    }

    public void Open(string path)
    {
        if (FilesDialogViewModel.IsPdf(path)) App.OpenFromOtherInstance([path]);
        else if (Directory.Exists(path)) _ = _window?.Launcher.LaunchDirectoryInfoAsync(new DirectoryInfo(path));
        else if (File.Exists(path)) _ = _window?.Launcher.LaunchFileInfoAsync(new FileInfo(path));
    }
}
