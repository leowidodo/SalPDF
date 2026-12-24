// Copyright (C) 2026 SalSoftware
// SPDX-License-Identifier: AGPL-3.0-or-later

using Avalonia;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using CommunityToolkit.Mvvm.ComponentModel;
using SalPDF.Core.Editing;
using SalPDF.Core.Viewing;
using SalPDF.Engine;
using SalPDF.UI.Services;

namespace SalPDF.UI.ViewModels;

/// <summary>
/// One page of a document tab, shown in the page list and the thumbnail strip. Its bitmaps exist only while the page
/// is on screen (<see cref="Realize"/> / <see cref="Unrealize"/>), so a 600-page document costs the memory of the few
/// pages in view.
/// </summary>
public sealed partial class PageViewModel : ObservableObject, IDisposable
{
    private readonly DocumentViewModel _owner;
    private CancellationTokenSource? _render;
    private CancellationTokenSource? _thumbnailRender;
    private bool _realized;
    private bool _thumbnailRealized;
    private double _imageZoom;

    internal PageViewModel(DocumentViewModel owner, PageReference page, int index, PdfSize size)
    {
        _owner = owner;
        Page = page;
        Index = index;
        Size = size;
        UpdateLayout();
    }

    public PageReference Page { get; private set; }

    /// <summary>Displayed size in points.</summary>
    public PdfSize Size { get; private set; }

    /// <summary>The size was read from the file (until then it is a guess).</summary>
    internal bool SizeKnown { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Number))]
    public partial int Index { get; internal set; }

    public int Number => Index + 1;

    /// <summary>Being dragged to another place in the thumbnails.</summary>
    [ObservableProperty]
    public partial bool IsDragged { get; internal set; }

    /// <summary>Size on screen in device-independent pixels at the document's zoom.</summary>
    [ObservableProperty]
    public partial double Width { get; private set; }

    [ObservableProperty]
    public partial double Height { get; private set; }

    [ObservableProperty]
    public partial double ThumbnailHeight { get; private set; }

    [ObservableProperty]
    public partial Bitmap? Image { get; private set; }

    [ObservableProperty]
    public partial Bitmap? Thumbnail { get; private set; }

    [ObservableProperty]
    public partial bool IsCurrent { get; internal set; }

    /// <summary>Selected text, in DIPs on the page.</summary>
    [ObservableProperty]
    public partial IReadOnlyList<Rect> SelectionRects { get; internal set; } = [];

    /// <summary>All search hits on this page (DIPs).</summary>
    [ObservableProperty]
    public partial IReadOnlyList<Rect> SearchRects { get; internal set; } = [];

    /// <summary>The current search hit when it is on this page (DIPs).</summary>
    [ObservableProperty]
    public partial IReadOnlyList<Rect> CurrentSearchRects { get; internal set; } = [];

    /// <summary>Unsaved watermark drawn over the page (applied to the file when saving).</summary>
    [ObservableProperty]
    public partial WatermarkPreview? Watermark { get; private set; }

    /// <summary>The inline text editor when it is open on this page.</summary>
    [ObservableProperty]
    public partial TextEditorViewModel? Editor { get; internal set; }

    /// <summary>The paragraph being typed in when it is on this page.</summary>
    [ObservableProperty]
    public partial TypingViewModel? Typing { get; internal set; }

    /// <summary>The area tool's selection or floating piece when it is on this page.</summary>
    [ObservableProperty]
    public partial AreaSelectionViewModel? AreaSelection { get; internal set; }

    /// <summary>The selected object (objects tool) when it is on this page.</summary>
    [ObservableProperty]
    public partial ObjectSelectionViewModel? ObjectSelection { get; internal set; }

    /// <summary>The page's characters once read (for selection and search).</summary>
    internal PageText? Text { get; set; }

    /// <summary>The text was asked for because the pointer is over the page.</summary>
    internal bool TextAsked { get; set; }

    public double ThumbnailWidth => _owner.ThumbnailWidth;

    public double PointsToDip => _owner.Zoom * 96 / 72;

    internal void SetSize(PdfSize size)
    {
        SizeKnown = true;
        if (size == Size) return;
        Size = size;
        UpdateLayout();
    }

    /// <summary>
    /// The same page turned: it keeps its place in the lists (so it stays picked in the thumbnails) and is drawn again.
    /// </summary>
    internal void Turn(PageReference page)
    {
        Size = PageGeometry.Rotate(Size, page.Rotation - Page.Rotation);
        Page = page;
        Text = null;
        TextAsked = false;
        var shown = _realized;
        Unrealize();
        _realized = shown; // the layout update then draws it
        RefreshThumbnail();
    }

    internal void UpdateLayout()
    {
        Width = Math.Round(Size.Width * PointsToDip, 2);
        Height = Math.Round(Size.Height * PointsToDip, 2);
        ThumbnailHeight = Math.Round(Size.Height * _owner.ThumbnailWidth / Size.Width, 2);
        OnPropertyChanged(nameof(ThumbnailWidth));
        OnPropertyChanged(nameof(PointsToDip));
        Watermark = Page.Watermark is { } w ? WatermarkPreview.Create(w, Size, PointsToDip, _owner.MeasureWatermark) : null;
        RefreshOverlays();
        Editor?.Relayout();
        Typing?.Relayout();
        AreaSelection?.Relayout();
        ObjectSelection?.Relayout();
        if (_realized && Math.Abs(_imageZoom - _owner.Zoom) > 1e-9) Realize();
    }

    /// <summary>Scales the selection and search rectangles after a zoom change.</summary>
    internal void RefreshOverlays() => _owner.RefreshOverlays(this);

    // Which list shows the page, and which its thumbnail. A document moved to another window is shown there before the list
    // of the window it left lets go of it: that one must not take the pictures away from the new one.
    private object? _shownBy, _thumbnailShownBy;

    internal void ShowIn(object list)
    {
        _shownBy = list;
        Realize();
    }

    internal void LeaveFrom(object list)
    {
        if (!ReferenceEquals(_shownBy, list)) return;
        _shownBy = null;
        Unrealize();
    }

    internal void ShowThumbnailIn(object list)
    {
        _thumbnailShownBy = list;
        RealizeThumbnail();
    }

    internal void LeaveThumbnailFrom(object list)
    {
        if (!ReferenceEquals(_thumbnailShownBy, list)) return;
        _thumbnailShownBy = null;
        UnrealizeThumbnail();
    }

    /// <summary>The page came on screen: render it at the current zoom (cancelled if it scrolls away first).</summary>
    public void Realize()
    {
        _realized = true;
        Cancel(ref _render);
        var cts = _render = new CancellationTokenSource();
        var zoom = _owner.Zoom;
        _ = LoadAsync(zoom, cts.Token);
    }

    public void Unrealize()
    {
        _realized = false;
        Cancel(ref _render);
        var image = Image;
        Image = null;
        image?.Dispose();
        _imageZoom = 0;
        if (Typing is { IsFinished: true } typed) EndTyping(typed);
    }

    internal void EndTyping(TypingViewModel typing)
    {
        if (Typing == typing) Typing = null;
        typing.Dispose();
    }

    /// <summary>
    /// This page takes the place of <paramref name="old"/>, which was changed: it shows that one's pictures, and what was typed on
    /// top of them, until its own are drawn. Otherwise the page would be blank for a moment after every change.
    /// </summary>
    internal void TakeOver(PageViewModel old, TypingViewModel? typed)
    {
        if (old.Size != Size) return;
        (Image, old.Image) = (old.Image, null);
        (Thumbnail, old.Thumbnail) = (old.Thumbnail, null);
        _thumbnailIsOld = Thumbnail is not null;
        if (typed is null || old.Typing != typed || Image is null) return;
        old.Typing = null;
        typed.Page = this;
        Typing = typed;
    }

    private bool _thumbnailIsOld;

    public void RealizeThumbnail()
    {
        _thumbnailRealized = true;
        if (Thumbnail is not null && !_thumbnailIsOld) return;
        Cancel(ref _thumbnailRender);
        var cts = _thumbnailRender = new CancellationTokenSource();
        _ = LoadThumbnailAsync(cts.Token);
    }

    public void UnrealizeThumbnail()
    {
        _thumbnailRealized = false;
        Cancel(ref _thumbnailRender);
        var thumbnail = Thumbnail;
        Thumbnail = null;
        thumbnail?.Dispose();
    }

    /// <summary>After a thumbnail size change: the new size, and a new bitmap if the thumbnail is on screen.</summary>
    internal void RefreshThumbnail()
    {
        var shown = _thumbnailRealized;
        UnrealizeThumbnail();
        UpdateLayout();
        if (shown) RealizeThumbnail();
    }

    internal void ReleaseAll()
    {
        Unrealize();
        UnrealizeThumbnail();
    }

    /// <summary>Cancels pending renders and frees both bitmaps. The page can be realized again afterwards.</summary>
    public void Dispose() => ReleaseAll();

    private async Task LoadAsync(double zoom, CancellationToken token)
    {
        try
        {
            var dpi = ZoomMath.RenderDpi(Size.Width, Size.Height, zoom, _owner.RenderScaling);
            var bitmap = await _owner.Renderer.RenderAsync(Page, dpi, token);
            if (token.IsCancellationRequested || !_realized) return;
            // Copying a large page into an Avalonia bitmap takes tens of milliseconds: not on the UI thread.
            var image = await Task.Run(() => BitmapConvert.ToAvalonia(bitmap), token); // stretched to Width × Height DIPs
            if (token.IsCancellationRequested || !_realized)
            {
                image.Dispose();
                return;
            }
            var previous = Image;
            Image = image;
            _imageZoom = zoom;
            previous?.Dispose();
            if (Typing is { IsFinished: true } typed) EndTyping(typed);
        }
        catch (OperationCanceledException)
        {
        }
        catch (ObjectDisposedException)
        {
        }
        catch (PdfEngineException ex)
        {
            _owner.ReportRenderError(this, ex);
        }
    }

    private async Task LoadThumbnailAsync(CancellationToken token)
    {
        try
        {
            var dpi = _owner.ThumbnailWidth * _owner.RenderScaling / Size.Width * 72;
            var bitmap = await _owner.Renderer.RenderAsync(Page, dpi, RenderPriority.Background, token);
            if (token.IsCancellationRequested || !_thumbnailRealized) return;
            var previous = Thumbnail;
            Thumbnail = BitmapConvert.ToAvalonia(bitmap);
            _thumbnailIsOld = false;
            previous?.Dispose();
        }
        catch (OperationCanceledException)
        {
        }
        catch (ObjectDisposedException)
        {
        }
        catch (PdfEngineException ex)
        {
            _owner.ReportRenderError(this, ex);
        }
    }

    private static void Cancel(ref CancellationTokenSource? cts)
    {
        var old = Interlocked.Exchange(ref cts, null);
        if (old is null) return;
        old.Cancel();
        old.Dispose();
    }
}

/// <summary>Where and how an unsaved watermark is drawn over a page, in DIPs (same layout rule as the saved one).</summary>
public sealed record WatermarkPreview(string Text, double X, double Top, double FontSize, double Rotation, IBrush Brush)
{
    public static WatermarkPreview Create(TextWatermark watermark, PdfSize page, double pointsToDip, Func<string, double, double> measure)
    {
        ArgumentNullException.ThrowIfNull(watermark);
        ArgumentNullException.ThrowIfNull(measure);
        var (fontSize, x, y) = WatermarkLayout.Place(page, measure(watermark.Text, watermark.FontSize), watermark);
        var c = watermark.Color;
        var brush = new SolidColorBrush(Color.FromArgb((byte)Math.Round(watermark.Opacity * 255), c.R, c.G, c.B));
        // The saved text starts at the baseline; a TextBlock is placed by its top, about one ascent higher.
        var size = fontSize * pointsToDip;
        return new WatermarkPreview(watermark.Text, x * pointsToDip, y * pointsToDip - size * Ascent, size, watermark.Rotation, brush);
    }

    /// <summary>Baseline position in a line of the UI font, as a fraction of the font size.</summary>
    public const double Ascent = 0.95;

    /// <summary>The text turns around the start of its baseline, like the saved watermark.</summary>
    public RelativePoint Origin => new(0, FontSize * Ascent, RelativeUnit.Absolute);
}
