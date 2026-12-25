// Copyright (C) 2026 SalSoftware
// SPDX-License-Identifier: AGPL-3.0-or-later

using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Data.Converters;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using SalPDF.Setup.ViewModels;

namespace SalPDF.Setup.Views;

public sealed partial class SetupWindow : Window
{
    /// <summary>How long each feature stays on screen while installing.</summary>
    internal static readonly TimeSpan SlideTime = TimeSpan.FromSeconds(4.5);

    private readonly DispatcherTimer _slides;

    // For the XAML previewer only.
    public SetupWindow() : this(new SetupViewModel(new PreviewSystem()))
    {
    }

    public SetupWindow(SetupViewModel model)
    {
        ArgumentNullException.ThrowIfNull(model);
        DataContext = model;
        InitializeComponent();
        model.PickFolder = PickFolderAsync;
        model.CloseRequested += (_, _) => Close();
        _slides = new DispatcherTimer { Interval = SlideTime };
        _slides.Tick += (_, _) => model.NextSlide();
        model.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName != nameof(SetupViewModel.Page)) return;
            if (model.IsInstalling) _slides.Start();
            else _slides.Stop();
        };
        // The installation cannot be stopped halfway: the window stays open until it ends.
        Closing += (_, e) => e.Cancel |= model.IsInstalling;
    }

    private async Task<string?> PickFolderAsync()
    {
        var folders = await StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions { AllowMultiple = false });
        return folders.Count > 0 ? folders[0].TryGetLocalPath() : null;
    }

    /// <summary>Design-time data for the previewer.</summary>
    private sealed class PreviewSystem : Model.ISetupSystem
    {
        public string Version => "1.0.0";
        public string DefaultFolder(Model.InstallScope scope) =>
            scope == Model.InstallScope.AllUsers ? @"C:\Program Files\SalPDF" : @"C:\Users\You\AppData\Local\Programs\SalPDF";
        public Model.LegacyInstall? FindLegacy() => new("{00000000-0000-0000-0000-000000000000}", "0.28.0");
        public Model.VelopackInstall? FindVelopack() => null;
        public string? FindStoreCopy() => null;
        public void LaunchStoreCopy() { }
        public Task<IReadOnlyList<Model.BlockingApp>> FindBlockingAppsAsync(string folder, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<Model.BlockingApp>>([]);
        public Task ForceCloseAsync(IReadOnlyList<Model.BlockingApp> apps, CancellationToken cancellationToken) => Task.CompletedTask;
        public string? CheckFolder(string folder, Model.InstallScope scope) => null;
        public Task RemoveLegacyAsync(Model.LegacyInstall install, CancellationToken cancellationToken) => Task.CompletedTask;
        public Task RemoveVelopackAsync(Model.VelopackInstall install, CancellationToken cancellationToken) => Task.CompletedTask;
        public Task InstallAsync(string folder, Model.InstallScope scope, CancellationToken cancellationToken) => Task.CompletedTask;
        public void OpenDefaultAppsSettings(Model.InstallScope scope) { }
        public void Launch(string folder) { }
        public string ComposeReport(string? errorMessage) => "";
        public string SendReport(string report) => "";
    }
}

/// <summary>Looks up an application resource (the slide illustrations) by key.</summary>
public sealed class ResourceConverter : IValueConverter
{
    public static ResourceConverter Instance { get; } = new();

    /// <summary>SemiBold for <c>true</c> (the step that runs), Normal otherwise.</summary>
    public static IValueConverter BoldWhenTrue { get; } =
        new FuncValueConverter<bool, FontWeight>(value => value ? FontWeight.SemiBold : FontWeight.Normal);

    public object? Convert(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        value is string key && Application.Current is { } app && app.TryGetResource(key, app.ActualThemeVariant, out var resource)
            ? resource
            : null;

    public object? ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}
