// Copyright (C) 2026 Leo R Widodo
// SPDX-License-Identifier: AGPL-3.0-or-later

using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using SalPDF.Core.Restructuring;
using SalPDF.UI.Resources;

namespace SalPDF.UI.ViewModels;

/// <summary>Computes the preview of one page (zero-based), with or without its pictures.</summary>
public delegate Task<ScanRestructurePreview> RestructurePreview(int page, bool keepPictures, CancellationToken cancellationToken);

/// <summary>
/// Rebuild scan: which pages become native ones, and the original next to the result before anything is saved, because
/// the scan itself is not kept and OCR can misread. The preview can be turned page by page.
/// </summary>
public sealed partial class RestructureScanDialogViewModel : DialogViewModel, IDisposable
{
    /// <summary>Resolution of the two previews: the text must be readable to be compared.</summary>
    public const double PreviewDpi = 110;

    private readonly int _pageCount;
    private readonly RestructurePreview _render;
    private CancellationTokenSource? _preview;

    public RestructureScanDialogViewModel(int pageCount, int current, IReadOnlyList<int> selected, RestructurePreview render)
    {
        _pageCount = pageCount;
        _render = render;
        Pages = new PageScopeViewModel(pageCount, current, PageScope.All, selected);
        Pages.PropertyChanged += (_, _) => Revalidate();
        PreviewPage = current;
        _ = RefreshPreviewAsync();
    }

    public override string Title => Strings.RestructureScanTitle;

    public override string AcceptText => Strings.RestructureScanAccept;

    public override string? Problem => Pages.Problem;

    public PageScopeViewModel Pages { get; }

    /// <summary>Logos, photos, stamps and signatures stay, as separate pictures.</summary>
    [ObservableProperty]
    public partial bool KeepPictures { get; set; } = true;

    /// <summary>The new file holds only the chosen pages instead of the whole document.</summary>
    [ObservableProperty]
    public partial bool OnlyChosenPages { get; set; }

    [ObservableProperty]
    public partial bool OpenWhenDone { get; set; } = true;

    // ------------------------------------------------------------------------------------------------ preview

    /// <summary>Zero-based page shown in the preview.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(PreviewCaption))]
    [NotifyCanExecuteChangedFor(nameof(PreviousPageCommand), nameof(NextPageCommand))]
    public partial int PreviewPage { get; private set; }

    public string PreviewCaption => string.Format(CultureInfo.CurrentCulture, Strings.EnhancePreviewCaption, PreviewPage + 1);

    public bool HasSeveralPages => _pageCount > 1;

    [ObservableProperty]
    public partial Avalonia.Media.Imaging.Bitmap? Original { get; private set; }

    [ObservableProperty]
    public partial Avalonia.Media.Imaging.Bitmap? Result { get; private set; }

    [ObservableProperty]
    public partial bool PreviewBusy { get; private set; }

    /// <summary>Why there is no result to show: the page stays as it is, or the preview failed.</summary>
    [ObservableProperty]
    public partial string? PreviewNote { get; private set; }

    /// <summary>The latest preview computation, for tests.</summary>
    internal Task PreviewTask { get; private set; } = Task.CompletedTask;

    private bool CanGoBack => PreviewPage > 0;

    private bool CanGoOn => PreviewPage < _pageCount - 1;

    [RelayCommand(CanExecute = nameof(CanGoBack))]
    private void PreviousPage() => Turn(-1);

    [RelayCommand(CanExecute = nameof(CanGoOn))]
    private void NextPage() => Turn(1);

    private void Turn(int by)
    {
        PreviewPage = Math.Clamp(PreviewPage + by, 0, _pageCount - 1);
        Original = null;
        _ = RefreshPreviewAsync();
    }

    partial void OnKeepPicturesChanged(bool value) => _ = RefreshPreviewAsync();

    /// <summary>Stops a preview still being computed (the dialog closed).</summary>
    public void Dispose()
    {
        _preview?.Cancel();
        _preview?.Dispose();
        _preview = null;
    }

    private Task RefreshPreviewAsync()
    {
        // A superseded source is only cancelled: its preview may still be using the token.
        _preview?.Cancel();
        var cts = _preview = new CancellationTokenSource();
        return PreviewTask = UpdateAsync(PreviewPage, KeepPictures, cts.Token);
    }

    private async Task UpdateAsync(int page, bool keepPictures, CancellationToken token)
    {
        PreviewBusy = true;
        PreviewNote = null;
        Result = null;
        try
        {
            // A short pause, so turning several pages quickly reads only the last one.
            await Task.Delay(150, token);
            var preview = await _render(page, keepPictures, token);
            var (before, after) = await Task.Run(() => (Services.BitmapConvert.ToAvalonia(preview.Before),
                preview.After is null ? null : Services.BitmapConvert.ToAvalonia(preview.After)), token);
            if (token.IsCancellationRequested) return;
            (Original, Result) = (before, after);
            PreviewNote = after is null ? Strings.RestructureUnchangedPage : null;
            PreviewBusy = false;
        }
        catch (OperationCanceledException)
        {
        }
#pragma warning disable CA1031 // A failed preview is said in its place; the dialog still works.
        catch (Exception) when (!token.IsCancellationRequested)
#pragma warning restore CA1031
        {
            PreviewNote = Strings.RestructurePreviewFailed;
            PreviewBusy = false;
        }
    }
}
