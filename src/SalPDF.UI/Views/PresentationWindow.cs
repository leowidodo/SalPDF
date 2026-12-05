// Copyright (C) 2026 Leo R Widodo
// SPDX-License-Identifier: AGPL-3.0-or-later

using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using SalPDF.Core.Viewing;
using SalPDF.Engine;
using SalPDF.UI.Services;
using SalPDF.UI.ViewModels;

namespace SalPDF.UI.Views;

/// <summary>
/// Full-screen presentation (0.28 Presentation): one page at a time fitted to the screen. Next: →, ↓, Page Down,
/// Space, click or wheel; previous: ←, ↑, Page Up; Home/End; Ctrl+wheel or Ctrl +/− zooms; Esc ends.
/// </summary>
[System.Diagnostics.CodeAnalysis.SuppressMessage("Design", "CA1001", Justification = "The render token source is cancelled and disposed when the window closes.")]
internal sealed class PresentationWindow : Window
{
    private readonly DocumentViewModel _document;
    private readonly Image _image = new() { Stretch = Stretch.Uniform };
    private readonly ScrollViewer _scroller;
    private int _index;
    private double _zoom = 1;
    private CancellationTokenSource? _render;

    public PresentationWindow(DocumentViewModel document)
    {
        _document = document;
        _index = document.CurrentIndex;
        Title = document.FileName;
        Background = Brushes.Black;
        WindowState = WindowState.FullScreen;
        WindowDecorations = Avalonia.Controls.WindowDecorations.None;
        _scroller = new ScrollViewer
        {
            HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Hidden,
            VerticalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Hidden,
            Content = new Panel { Children = { _image }, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center },
        };
        Content = _scroller;
        Opened += (_, _) => _ = ShowPageAsync();
        SizeChanged += (_, _) => _ = ShowPageAsync();
        PointerPressed += (_, e) =>
        {
            var point = e.GetCurrentPoint(this);
            if (point.Properties.IsLeftButtonPressed) Go(1);
            else if (point.Properties.IsRightButtonPressed) Go(-1);
        };
        PointerWheelChanged += (_, e) =>
        {
            if (e.KeyModifiers.HasFlag(KeyModifiers.Control)) SetZoom(e.Delta.Y > 0 ? ZoomMath.ZoomIn(_zoom) : ZoomMath.ZoomOut(_zoom));
            else if (_zoom <= 1) Go(e.Delta.Y < 0 ? 1 : -1);
        };
        Closed += (_, _) =>
        {
            _render?.Cancel();
            _render?.Dispose();
            (_image.Source as IDisposable)?.Dispose();
            _document.GoToPage(_index);
        };
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        ArgumentNullException.ThrowIfNull(e);
        var control = e.KeyModifiers.HasFlag(KeyModifiers.Control);
        switch (e.Key)
        {
            case Key.Escape: Close(); break;
            case Key.Right or Key.Down or Key.PageDown or Key.Space or Key.Enter: Go(1); break;
            case Key.Left or Key.Up or Key.PageUp or Key.Back: Go(-1); break;
            case Key.Home: Go(-_index); break;
            case Key.End: Go(_document.Pages.Count - 1 - _index); break;
            case Key.OemPlus or Key.Add when control: SetZoom(ZoomMath.ZoomIn(_zoom)); break;
            case Key.OemMinus or Key.Subtract when control: SetZoom(ZoomMath.ZoomOut(_zoom)); break;
            case Key.D0 when control: SetZoom(1); break;
            default: base.OnKeyDown(e); return;
        }
        e.Handled = true;
    }

    private void Go(int offset)
    {
        var next = Math.Clamp(_index + offset, 0, _document.Pages.Count - 1);
        if (next == _index) return;
        _index = next;
        _zoom = 1;
        _ = ShowPageAsync();
    }

    private void SetZoom(double zoom)
    {
        _zoom = Math.Clamp(zoom, 1, ZoomMath.Max);
        _ = ShowPageAsync();
    }

    private async Task ShowPageAsync()
    {
        if (_index >= _document.Pages.Count || Bounds.Width <= 0) return;
        _render?.Cancel();
        var cts = _render = new CancellationTokenSource();
        var page = _document.Pages[_index];
        var size = page.Size;
        // Fit the page to the screen, then apply the extra zoom.
        var fit = Math.Min(Bounds.Width / (size.Width * 96 / 72), Bounds.Height / (size.Height * 96 / 72)) * _zoom;
        try
        {
            var dpi = ZoomMath.RenderDpi(size.Width, size.Height, fit, RenderScaling);
            var bitmap = await _document.Renderer.RenderAsync(page.Page, dpi, cts.Token);
            if (cts.IsCancellationRequested) return;
            var previous = _image.Source as Bitmap;
            _image.Source = BitmapConvert.ToAvalonia(bitmap, dpi / fit);
            _image.Width = size.Width * 96 / 72 * fit;
            _image.Height = size.Height * 96 / 72 * fit;
            previous?.Dispose();
        }
        catch (Exception ex) when (ex is OperationCanceledException or ObjectDisposedException or PdfEngineException)
        {
        }
    }
}
