// Copyright (C) 2026 Leo R Widodo
// SPDX-License-Identifier: AGPL-3.0-or-later

using Avalonia.Controls;
using Avalonia.Platform.Storage;
using SalPDF.UI.Resources;
using SalPDF.UI.Services;
using SalPDF.UI.ViewModels;

namespace SalPDF.UI.Views;

public sealed partial class MainWindow : Window, IMainWindowInteractions
{
    private readonly MainWindowViewModel _viewModel;
    private readonly Uri _sourceCodeUrl;

    // Required by the XAML designer/loader.
    public MainWindow() : this(new MainWindowViewModel(new AppServices(
        () => throw new PlatformNotSupportedException(), new NoUpdateService(), null, new Uri("https://example.invalid"))),
        new Uri("https://example.invalid"))
    {
    }

    public MainWindow(MainWindowViewModel viewModel, Uri sourceCodeUrl)
    {
        _viewModel = viewModel;
        _sourceCodeUrl = sourceCodeUrl;
        viewModel.Interactions = this;
        DataContext = viewModel;
        InitializeComponent();
        Opened += async (_, _) =>
        {
            _viewModel.RenderScaling = RenderScaling;
            await _viewModel.StartAsync();
        };
        ScalingChanged += async (_, _) =>
        {
            _viewModel.RenderScaling = RenderScaling;
            await _viewModel.RenderAsync();
        };
        _viewModel.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(MainWindowViewModel.IsPasswordRequired) && _viewModel.IsPasswordRequired)
                PasswordBox.Focus();
        };
    }

    public async Task<string?> PickPdfAsync()
    {
        var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = Strings.OpenDialogTitle,
            AllowMultiple = false,
            FileTypeFilter = [new FilePickerFileType(Strings.PdfDocuments) { Patterns = ["*.pdf"], MimeTypes = ["application/pdf"], AppleUniformTypeIdentifiers = ["com.adobe.pdf"] }],
        });
        return files.Count > 0 ? files[0].TryGetLocalPath() : null;
    }

    public Task ShowAboutAsync() => new AboutWindow(_sourceCodeUrl).ShowDialog(this);
}
