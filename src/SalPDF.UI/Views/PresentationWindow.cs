// Copyright (C) 2026 Leo R Widodo
// SPDX-License-Identifier: AGPL-3.0-or-later

using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using SalPDF.Core.Viewing;
using SalPDF.Engine;
using SalPDF.UI.Resources;
using SalPDF.UI.Services;
using SalPDF.UI.ViewModels;

namespace SalPDF.UI.Views;

/// <summary>
/// Full-screen presentation (0.28 Presentation): one page at a time fitted to the screen. Next: →, ↓, Page Down,
/// Space, click or wheel; previous: ←, ↑, Page Up; Home/End; Ctrl+wheel or Ctrl +/− zooms; a zoomed-in page is dragged
/// with the left button like the Hand tool; Esc ends. A right click opens a menu (like PowerPoint's) whose Laser pointer
/// (Ctrl+L) turns the mouse into a red dot for pointing at the page; Arrow (Ctrl+A) or Esc turns it back.
/// </summary>
[System.Diagnostics.CodeAnalysis.SuppressMessage("Design", "CA1001", Justification = "The render token source is cancelled and disposed when the window closes.")]
internal sealed class PresentationWindow : Window
{
    private readonly DocumentViewModel _document;
    private readonly Image _image = new() { Stretch = Stretch.Uniform };
    private readonly ScrollViewer _scroller;
    private readonly Canvas _overlay = new() { IsHitTestVisible = false };
    private readonly Border _laser;
    private readonly ContextMenu _menu;
    private readonly MenuItem _laserItem;
    private readonly MenuItem _arrowItem;
    private bool _laserOn;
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
        // The laser dot: red with a soft glow, drawn above the page and centred on the pointer.
        _laser = new Border
        {
            Width = LaserSize,
            Height = LaserSize,
            CornerRadius = new CornerRadius(LaserSize / 2),
            Background = new RadialGradientBrush
            {
                GradientStops = { new GradientStop(Color.FromRgb(255, 140, 140), 0), new GradientStop(Color.FromRgb(240, 20, 20), 0.55), new GradientStop(Color.FromRgb(200, 0, 0), 1) },
            },
            BoxShadow = BoxShadows.Parse("0 0 10 3 #B0FF2020"),
            IsVisible = false,
        };
        _overlay.Children.Add(_laser);
        Content = new Panel { Children = { _scroller, _overlay } };
        _laserItem = new MenuItem { Header = Strings.LaserPointer, ToggleType = MenuItemToggleType.Radio, GroupName = "pointer", InputGesture = new KeyGesture(Key.L, KeyModifiers.Control) };
        _laserItem.Click += (_, _) => SetLaser(true);
        _arrowItem = new MenuItem { Header = Strings.ArrowPointer, ToggleType = MenuItemToggleType.Radio, GroupName = "pointer", IsChecked = true, InputGesture = new KeyGesture(Key.A, KeyModifiers.Control) };
        _arrowItem.Click += (_, _) => SetLaser(false);
        var next = new MenuItem { Header = Strings.NextPage, InputGesture = new KeyGesture(Key.Right) };
        next.Click += (_, _) => Go(1);
        var previous = new MenuItem { Header = Strings.PreviousPage, InputGesture = new KeyGesture(Key.Left) };
        previous.Click += (_, _) => Go(-1);
        var end = new MenuItem { Header = Strings.EndShow, InputGesture = new KeyGesture(Key.Escape) };
        end.Click += (_, _) => Close();
        _menu = new ContextMenu { Items = { next, previous, new Separator(), _laserItem, _arrowItem, new Separator(), end } };
        _menu.Closed += (_, _) => Focus();
        PointerExited += (_, _) => _laser.IsVisible = false;
        Focusable = true;
        Opened += (_, _) =>
        {
            Focus(); // the keyboard goes to the presentation, not the window behind it
            _ = ShowPageAsync();
        };
        SizeChanged += (_, _) => _ = ShowPageAsync();
        // A click turns the page; on a zoomed-in page the left button drags it (like the Hand tool) to bring another part
        // into view, and only a click without dragging turns the page.
        AddHandler(PointerPressedEvent, OnPressed, RoutingStrategies.Tunnel);
        AddHandler(PointerMovedEvent, OnMoved, RoutingStrategies.Tunnel);
        AddHandler(PointerReleasedEvent, OnReleased, RoutingStrategies.Tunnel);
        // Tunnel: the window sees keys and the wheel before the scroll viewer, which otherwise used them to scroll (and
        // swallowed them), so arrows, Home/End and Ctrl+wheel did nothing once it had the focus or the page was zoomed.
        AddHandler(KeyDownEvent, OnKey, RoutingStrategies.Tunnel);
        AddHandler(PointerWheelChangedEvent, OnWheel, RoutingStrategies.Tunnel);
        Closed += (_, _) =>
        {
            _render?.Cancel();
            _render?.Dispose();
            (_image.Source as IDisposable)?.Dispose();
            _document.GoToPage(_index);
        };
    }

    /// <summary>The page shown (0-based) and the zoom on top of fitting the screen; for tests.</summary>
    internal int PageIndex => _index;

    internal double Zoom => _zoom;

    /// <summary>Whether the mouse is the laser pointer, and where its dot is; for tests.</summary>
    internal bool IsLaser => _laserOn;

    internal Border LaserDot => _laser;

    internal ContextMenu Menu => _menu;

    /// <summary>Diameter of the laser dot (device-independent pixels).</summary>
    internal const double LaserSize = 18;

    /// <summary>Switches between the laser pointer (the system cursor hidden, a red dot in its place) and the arrow.</summary>
    internal void SetLaser(bool on)
    {
        _laserOn = on;
        _laserItem.IsChecked = on;
        _arrowItem.IsChecked = !on;
        if (!on) _laser.IsVisible = false;
        UpdateCursor();
    }

    private void MoveLaser(Point at)
    {
        Canvas.SetLeft(_laser, at.X - LaserSize / 2);
        Canvas.SetTop(_laser, at.Y - LaserSize / 2);
        _laser.IsVisible = true;
    }

    /// <summary>Where the zoomed-in page is scrolled to; for tests.</summary>
    internal Vector Offset => _scroller.Offset;

    /// <summary>Movement (device-independent pixels) after which a press is a drag, not a click.</summary>
    internal const double DragThreshold = 4;

    private Point? _pressAt;
    private Vector _pressOffset;
    private bool _dragging;

    private void OnPressed(object? sender, PointerPressedEventArgs e)
    {
        var point = e.GetCurrentPoint(this);
        if (point.Properties.IsRightButtonPressed)
        {
            // Like PowerPoint: the right button opens the menu (pages, laser pointer, end show).
            _menu.Open(this);
            e.Handled = true;
        }
        else if (point.Properties.IsLeftButtonPressed)
        {
            _pressAt = point.Position;
            _pressOffset = _scroller.Offset;
            _dragging = false;
            e.Pointer.Capture(this);
            e.Handled = true;
        }
    }

    private void OnMoved(object? sender, PointerEventArgs e)
    {
        if (_laserOn) MoveLaser(e.GetPosition(this));
        if (_pressAt is not { } start || !CanPan) return;
        var delta = e.GetPosition(this) - start;
        if (!_dragging && Math.Abs(delta.X) < DragThreshold && Math.Abs(delta.Y) < DragThreshold) return;
        _dragging = true;
        if (!_laserOn) Cursor = new Cursor(StandardCursorType.SizeAll);
        PanTo(_pressOffset - delta);
        e.Handled = true;
    }

    private void OnReleased(object? sender, PointerReleasedEventArgs e)
    {
        if (_pressAt is null) return;
        var dragged = _dragging;
        _pressAt = null;
        _dragging = false;
        e.Pointer.Capture(null);
        UpdateCursor();
        if (!dragged && e.InitialPressMouseButton == MouseButton.Left) Go(1);
        e.Handled = true;
    }

    /// <summary>A page larger than the screen can be dragged.</summary>
    private bool CanPan => _scroller.Extent.Width > _scroller.Viewport.Width + 0.5 || _scroller.Extent.Height > _scroller.Viewport.Height + 0.5;

    /// <summary>Scrolls the zoomed page, kept inside its edges.</summary>
    internal void PanTo(Vector offset)
    {
        var max = new Vector(Math.Max(0, _scroller.Extent.Width - _scroller.Viewport.Width), Math.Max(0, _scroller.Extent.Height - _scroller.Viewport.Height));
        _scroller.Offset = new Vector(Math.Clamp(offset.X, 0, max.X), Math.Clamp(offset.Y, 0, max.Y));
    }

    /// <summary>A hand over a page that can be dragged, the arrow otherwise.</summary>
    /// <summary>The laser pointer hides it (the red dot takes its place).</summary>
    private void UpdateCursor() =>
        Cursor = _laserOn ? new Cursor(StandardCursorType.None) : _zoom > 1 ? new Cursor(StandardCursorType.Hand) : Cursor.Default;

    private void OnKey(object? sender, KeyEventArgs e)
    {
        var control = e.KeyModifiers.HasFlag(KeyModifiers.Control);
        switch (e.Key)
        {
            // Esc first puts the arrow back, as in PowerPoint; then it ends the show.
            case Key.Escape when _laserOn: SetLaser(false); break;
            case Key.Escape: Close(); break;
            case Key.L when control: SetLaser(!_laserOn); break;
            case Key.A when control: SetLaser(false); break;
            case Key.Right or Key.Down or Key.PageDown or Key.Space or Key.Enter: Go(1); break;
            case Key.Left or Key.Up or Key.PageUp or Key.Back: Go(-1); break;
            case Key.Home: Go(-_index); break;
            case Key.End: Go(_document.Pages.Count - 1 - _index); break;
            case Key.OemPlus or Key.Add when control: SetZoom(ZoomMath.ZoomIn(_zoom)); break;
            case Key.OemMinus or Key.Subtract when control: SetZoom(ZoomMath.ZoomOut(_zoom)); break;
            case Key.D0 or Key.NumPad0 when control: SetZoom(1); break;
            default: return;
        }
        e.Handled = true;
    }

    /// <summary>Ctrl+wheel zooms; the wheel alone turns the page, or scrolls a zoomed-in page.</summary>
    private void OnWheel(object? sender, PointerWheelEventArgs e)
    {
        if (e.KeyModifiers.HasFlag(KeyModifiers.Control)) SetZoom(e.Delta.Y > 0 ? ZoomMath.ZoomIn(_zoom) : ZoomMath.ZoomOut(_zoom));
        else if (_zoom <= 1) Go(e.Delta.Y < 0 ? 1 : -1);
        else return;
        e.Handled = true;
    }

    private void Go(int offset)
    {
        var next = Math.Clamp(_index + offset, 0, _document.Pages.Count - 1);
        if (next == _index) return;
        _index = next;
        _zoom = 1;
        UpdateCursor();
        _ = ShowPageAsync();
    }

    private void SetZoom(double zoom)
    {
        _zoom = Math.Clamp(zoom, 1, ZoomMath.Max);
        UpdateCursor();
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
            _image.Source = BitmapConvert.ToAvalonia(bitmap);
            _image.Width = size.Width * 96 / 72 * fit;
            _image.Height = size.Height * 96 / 72 * fit;
            previous?.Dispose();
        }
        catch (Exception ex) when (ex is OperationCanceledException or ObjectDisposedException or PdfEngineException)
        {
        }
    }
}
