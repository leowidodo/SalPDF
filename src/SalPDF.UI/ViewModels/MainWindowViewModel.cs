// Copyright (C) 2026 Leo R Widodo
// SPDX-License-Identifier: AGPL-3.0-or-later

using System.Globalization;
using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using SalPDF.Core.Viewing;
using SalPDF.Engine;
using SalPDF.UI.Resources;
using SalPDF.UI.Services;

namespace SalPDF.UI.ViewModels;

/// <summary>Single-document viewer: open (with password), page navigation, zoom, update check.</summary>
public sealed partial class MainWindowViewModel : ObservableObject, IAsyncDisposable
{
    private readonly AppServices _services;
    private IPdfEngine? _engine;
    private DocumentSession? _session;
    private string? _pendingPath;

    public MainWindowViewModel(AppServices services)
    {
        ArgumentNullException.ThrowIfNull(services);
        _services = services;
    }

    public IMainWindowInteractions? Interactions { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasDocument), nameof(PageLabel))]
    [NotifyCanExecuteChangedFor(nameof(PreviousPageCommand), nameof(NextPageCommand), nameof(ZoomInCommand),
        nameof(ZoomOutCommand), nameof(ActualSizeCommand))]
    public partial int PageCount { get; private set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(PageLabel))]
    [NotifyCanExecuteChangedFor(nameof(PreviousPageCommand), nameof(NextPageCommand))]
    public partial int PageIndex { get; private set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ZoomLabel))]
    public partial double Zoom { get; private set; } = 1;

    [ObservableProperty]
    public partial WriteableBitmap? PageImage { get; private set; }

    [ObservableProperty]
    public partial string Title { get; private set; } = Strings.AppTitle;

    [ObservableProperty]
    public partial string Status { get; private set; } = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowEmptyHint))]
    public partial bool IsPasswordRequired { get; private set; }

    [ObservableProperty]
    public partial string PasswordPrompt { get; private set; } = Strings.PasswordPrompt;

    [ObservableProperty]
    public partial string Password { get; set; } = string.Empty;

    [ObservableProperty]
    public partial bool IsUpdateAvailable { get; private set; }

    /// <summary>Device pixels per logical pixel of the window, set by the view.</summary>
    public double RenderScaling { get; set; } = 1;

    public bool HasDocument => PageCount > 0;

    public bool ShowEmptyHint => !HasDocument && !IsPasswordRequired;

    public string PageLabel => HasDocument
        ? string.Format(CultureInfo.CurrentCulture, Strings.PageOf, PageIndex + 1, PageCount)
        : string.Empty;

    public string ZoomLabel => string.Format(CultureInfo.CurrentCulture, "{0:0} %", Zoom * 100);

    partial void OnPageCountChanged(int value) => OnPropertyChanged(nameof(ShowEmptyHint));

    /// <summary>Opens the file given on the command line, if any.</summary>
    public Task StartAsync() => _services.StartupFile is { } path ? OpenPathAsync(path) : Task.CompletedTask;

    [RelayCommand]
    private async Task OpenAsync()
    {
        if (Interactions is null) return;
        var path = await Interactions.PickPdfAsync();
        if (path is not null) await OpenPathAsync(path);
    }

    public async Task OpenPathAsync(string path, string? password = null)
    {
        Status = string.Format(CultureInfo.CurrentCulture, Strings.StatusOpening, Path.GetFileName(path));
        DocumentSession session;
        try
        {
            _engine ??= _services.CreateEngine();
            session = await DocumentSession.OpenAsync(_engine, path, password);
        }
        catch (PdfPasswordException)
        {
            _pendingPath = path;
            PasswordPrompt = password is null ? Strings.PasswordPrompt : Strings.PasswordWrong;
            Password = string.Empty;
            IsPasswordRequired = true;
            Status = Path.GetFileName(path);
            return;
        }
        catch (PlatformNotSupportedException)
        {
            Status = Strings.EngineMissing;
            return;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or PdfEngineException or NotSupportedException)
        {
            Status = string.Format(CultureInfo.CurrentCulture, Strings.ErrorOpen, ex.Message);
            return;
        }

        await CloseSessionAsync();
        _session = session;
        _pendingPath = null;
        IsPasswordRequired = false;
        Password = string.Empty;
        PageIndex = 0;
        PageCount = session.PageCount;
        Title = $"{Path.GetFileName(path)} - {Strings.AppTitle}";
        Status = string.Format(CultureInfo.CurrentCulture, Strings.StatusPages, session.PageCount);
        await RenderAsync();
    }

    [RelayCommand]
    private Task UnlockAsync() =>
        _pendingPath is null ? Task.CompletedTask : OpenPathAsync(_pendingPath, Password);

    [RelayCommand]
    private void CancelUnlock()
    {
        _pendingPath = null;
        Password = string.Empty;
        IsPasswordRequired = false;
        if (!HasDocument) Status = string.Empty;
    }

    private bool CanGoPrevious() => HasDocument && PageIndex > 0;

    [RelayCommand(CanExecute = nameof(CanGoPrevious))]
    private Task PreviousPageAsync() => GoToPageAsync(PageIndex - 1);

    private bool CanGoNext() => HasDocument && PageIndex < PageCount - 1;

    [RelayCommand(CanExecute = nameof(CanGoNext))]
    private Task NextPageAsync() => GoToPageAsync(PageIndex + 1);

    public Task GoToPageAsync(int pageIndex)
    {
        if (!HasDocument) return Task.CompletedTask;
        PageIndex = Math.Clamp(pageIndex, 0, PageCount - 1);
        return RenderAsync();
    }

    private bool CanZoom() => HasDocument;

    [RelayCommand(CanExecute = nameof(CanZoom))]
    private Task ZoomInAsync() => SetZoomAsync(ZoomMath.ZoomIn(Zoom));

    [RelayCommand(CanExecute = nameof(CanZoom))]
    private Task ZoomOutAsync() => SetZoomAsync(ZoomMath.ZoomOut(Zoom));

    [RelayCommand(CanExecute = nameof(CanZoom))]
    private Task ActualSizeAsync() => SetZoomAsync(1);

    private Task SetZoomAsync(double zoom)
    {
        Zoom = Math.Clamp(zoom, ZoomMath.Min, ZoomMath.Max);
        return RenderAsync();
    }

    /// <summary>Re-renders the current page, e.g. after the window moved to a screen with another scaling.</summary>
    public async Task RenderAsync()
    {
        if (_session is not { } session) return;
        try
        {
            var (zoom, scaling, page) = (Zoom, RenderScaling, PageIndex);
            double DpiFor(PdfSize size) => ZoomMath.RenderDpi(size.Width, size.Height, zoom, scaling);
            var bitmap = await session.RenderAsync(page, DpiFor(await session.GetPageSizeAsync(page)));
            if (!ReferenceEquals(session, _session)) return;
            var previous = PageImage;
            PageImage = ToWriteableBitmap(bitmap, 96 * RenderScaling);
            previous?.Dispose();
            // Render the next and previous page while the user reads this one (0.28 kept the same ±1 window).
            _ = PrefetchQuietlyAsync(session, [page + 1, page - 1], DpiFor);
        }
        catch (OperationCanceledException)
        {
            // Superseded by a newer page or zoom request.
        }
        catch (ObjectDisposedException)
        {
            // The document was closed meanwhile.
        }
        catch (PdfEngineException ex)
        {
            Status = string.Format(CultureInfo.CurrentCulture, Strings.ErrorRender, ex.Message);
        }
    }

    private static async Task PrefetchQuietlyAsync(DocumentSession session, int[] pages, Func<PdfSize, double> dpiFor)
    {
        try
        {
            await session.PrefetchAsync(pages, dpiFor);
        }
        catch (Exception ex) when (ex is PdfEngineException or ObjectDisposedException)
        {
            // Only a head start: the page renders (and reports errors) normally when the user goes there.
        }
    }

    [RelayCommand]
    private async Task CheckForUpdatesAsync()
    {
        Status = Strings.UpdateChecking;
        try
        {
            var result = await _services.Updates.CheckAsync();
            IsUpdateAvailable = result.Status == UpdateCheckStatus.Available;
            Status = result.Status switch
            {
                UpdateCheckStatus.Available => string.Format(CultureInfo.CurrentCulture, Strings.UpdateAvailable, result.Version),
                UpdateCheckStatus.UpToDate => Strings.UpdateUpToDate,
                _ => Strings.UpdateNotInstalled,
            };
        }
#pragma warning disable CA1031 // Any updater/network failure is reported to the user, never fatal.
        catch (Exception ex)
#pragma warning restore CA1031
        {
            Status = string.Format(CultureInfo.CurrentCulture, Strings.UpdateFailed, ex.Message);
        }
    }

    [RelayCommand]
    private async Task InstallUpdateAsync()
    {
        try
        {
            var progress = new Progress<int>(percent =>
                Status = string.Format(CultureInfo.CurrentCulture, Strings.UpdateDownloading, percent));
            await _services.Updates.DownloadAndRestartAsync(progress);
        }
#pragma warning disable CA1031 // Any updater/network failure is reported to the user, never fatal.
        catch (Exception ex)
#pragma warning restore CA1031
        {
            Status = string.Format(CultureInfo.CurrentCulture, Strings.UpdateFailed, ex.Message);
        }
    }

    [RelayCommand]
    private Task AboutAsync() => Interactions?.ShowAboutAsync() ?? Task.CompletedTask;

    public async ValueTask DisposeAsync()
    {
        await CloseSessionAsync();
        _engine?.Dispose();
        _engine = null;
    }

    private async Task CloseSessionAsync()
    {
        if (_session is { } session)
        {
            _session = null;
            await session.DisposeAsync();
        }
        PageCount = 0;
        var image = PageImage;
        PageImage = null;
        image?.Dispose();
    }

    private static WriteableBitmap ToWriteableBitmap(PdfBitmap source, double dpi)
    {
        var bitmap = new WriteableBitmap(new PixelSize(source.Width, source.Height), new Vector(dpi, dpi),
            PixelFormat.Bgra8888, AlphaFormat.Opaque);
        using var buffer = bitmap.Lock();
        var rowBytes = source.Width * 4;
        for (var y = 0; y < source.Height; y++)
            Marshal.Copy(source.Pixels, y * source.Stride, buffer.Address + y * buffer.RowBytes, rowBytes);
        return bitmap;
    }
}
