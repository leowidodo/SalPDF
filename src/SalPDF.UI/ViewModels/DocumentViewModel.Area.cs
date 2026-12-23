// Copyright (C) 2026 SalSoftware
// SPDX-License-Identifier: AGPL-3.0-or-later

using Avalonia;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using SalPDF.Core.Editing;
using SalPDF.Engine;
using SalPDF.UI.Resources;

namespace SalPDF.UI.ViewModels;

/// <summary>
/// The area tool, as in a photo editor: drag a rectangle over a page, then copy, cut, erase it (filled with the colour
/// around it), paste a copied piece into it, or drag inside it to move what it holds. A pasted or moved piece floats
/// until it is applied (Enter, or a click elsewhere); it becomes <see cref="AreaEdit"/>s of the session, one undo step.
/// </summary>
public sealed partial class DocumentViewModel
{
    /// <summary>Resolution of copied pieces: as sharp as a saved area edit.</summary>
    internal const double PieceDpi = 300;

    /// <summary>The piece last copied with the area tool, for every document of the app.</summary>
    internal static AreaPiece? AreaClipboard { get; set; }

    private enum AreaDrag
    {
        None,
        Select,
        Move,
        Resize,
    }

    private AreaDrag _areaDrag;
    private Point _areaStart;
    private PdfRect _areaStartRect;

    /// <summary>The area tool's selection, when there is one.</summary>
    [ObservableProperty]
    public partial AreaSelectionViewModel? AreaSelection { get; private set; }

    public bool IsAreaTool { get => Tool == ViewerTool.Area; set { if (value && CanEdit) Tool = ViewerTool.Area; } }

    [RelayCommand(CanExecute = nameof(CanEdit))]
    private void UseAreaTool() => Tool = ViewerTool.Area;

    private void SetArea(AreaSelectionViewModel? area)
    {
        if (AreaSelection is { } old && old != area) old.Page.AreaSelection = null;
        if (area is not null) area.Page.AreaSelection = area;
        AreaSelection = area;
    }

    private static Point ToPoints(PageViewModel page, Point dip) => new(dip.X / page.PointsToDip, dip.Y / page.PointsToDip);

    private static bool Contains(PdfRect r, Point p) => p.X >= r.X && p.X <= r.Right && p.Y >= r.Y && p.Y <= r.Bottom;

    /// <summary>
    /// Pointer down with the area tool (point in page DIPs): sizes or moves a floating piece, starts moving what a
    /// selection holds, or applies what floats and starts a new selection.
    /// </summary>
    public void AreaPressed(PageViewModel page, Point dip, bool onHandle)
    {
        ArgumentNullException.ThrowIfNull(page);
        var point = ToPoints(page, dip);
        _areaStart = point;
        if (AreaSelection is { } current && current.Page == page && (onHandle && current.IsFloating || Contains(current.Area, point)))
        {
            _areaStartRect = current.Area;
            _areaDrag = onHandle && current.IsFloating ? AreaDrag.Resize : AreaDrag.Move;
            return;
        }
        ApplyArea();
        if (page.Page.Rotation != 0)
        {
            SetArea(null);
            Status = Strings.AreaRotatedPage;
            return;
        }
        _areaStartRect = new PdfRect(point.X, point.Y, 0, 0);
        SetArea(new AreaSelectionViewModel(this, page, _areaStartRect));
        _areaDrag = AreaDrag.Select;
    }

    /// <summary>Pointer moved with the button down: grows the selection, or moves or sizes the piece.</summary>
    public void AreaMoved(Point dip)
    {
        if (AreaSelection is not { } area || _areaDrag == AreaDrag.None) return;
        var page = area.Page;
        var point = ToPoints(page, dip);
        var (width, height) = (page.Size.Width, page.Size.Height);
        double X(double x) => Math.Clamp(x, 0, width);
        double Y(double y) => Math.Clamp(y, 0, height);
        switch (_areaDrag)
        {
            case AreaDrag.Select:
                var (x0, x1) = (X(Math.Min(_areaStart.X, point.X)), X(Math.Max(_areaStart.X, point.X)));
                var (y0, y1) = (Y(Math.Min(_areaStart.Y, point.Y)), Y(Math.Max(_areaStart.Y, point.Y)));
                area.Area = new PdfRect(x0, y0, x1 - x0, y1 - y0);
                break;
            case AreaDrag.Resize:
                area.Area = _areaStartRect with
                {
                    Width = Math.Max(MinimumArea, X(point.X) - _areaStartRect.X),
                    Height = Math.Max(MinimumArea, Y(point.Y) - _areaStartRect.Y),
                };
                break;
            case AreaDrag.Move:
                var dx = point.X - _areaStart.X;
                var dy = point.Y - _areaStart.Y;
                // A small jitter of a click does not move anything.
                if (area.IsPlain && !area.IsLifting && Math.Abs(dx) * page.PointsToDip < 3 && Math.Abs(dy) * page.PointsToDip < 3) return;
                if (area.IsPlain && !area.IsLifting) _ = LiftAsync(area);
                area.Area = _areaStartRect with
                {
                    X = Math.Clamp(_areaStartRect.X + dx, 0, Math.Max(0, width - _areaStartRect.Width)),
                    Y = Math.Clamp(_areaStartRect.Y + dy, 0, Math.Max(0, height - _areaStartRect.Height)),
                };
                break;
        }
    }

    /// <summary>Pointer up: a selection too small to use (a click) is dropped.</summary>
    public void AreaReleased()
    {
        var drag = _areaDrag;
        _areaDrag = AreaDrag.None;
        if (AreaSelection is not { } area) return;
        if (drag == AreaDrag.Select)
        {
            if (area.Area.Width < MinimumArea || area.Area.Height < MinimumArea) SetArea(null);
            else Status = Strings.AreaSelectedHint;
        }
    }

    /// <summary>Smallest selection kept, in points.</summary>
    private const double MinimumArea = 2;

    /// <summary>Takes up what the selection holds so it can be moved: the piece floats, its place will be filled with
    /// the colour around it.</summary>
    private async Task LiftAsync(AreaSelectionViewModel area)
    {
        area.IsLifting = true;
        var from = _areaStartRect;
        var taken = await TakeAsync(area.Page, from, fill: true);
        if (taken is not { } t || AreaSelection != area)
        {
            area.IsLifting = false;
            return;
        }
        area.Float(t.Piece, area.Area, from, t.Fill);
        Status = Strings.AreaPlaceHint;
    }

    /// <summary>The pixels of <paramref name="area"/> as the page shows now, and the colour around it.</summary>
    private async Task<(PdfBitmap Piece, PdfColor Fill)?> TakeAsync(PageViewModel page, PdfRect area, bool fill)
    {
        try
        {
            if (fill) await ObjectsOfAsync(page); // what erasing takes along (see CommitArea)
            var size = await Renderer.GetPageSizeAsync(page.Page);
            var bitmap = await Renderer.RenderAsync(page.Page, PieceDpi);
            var piece = AreaEditor.Crop(bitmap, size, area);
            return (piece, fill ? AreaEditor.Surrounding(bitmap, size, area) : default);
        }
        catch (Exception ex) when (ex is ObjectDisposedException or PdfEngineException or OperationCanceledException or ArgumentException)
        {
            return null;
        }
    }

    /// <summary>Ctrl+C: the area with the area tool, otherwise the selected text.</summary>
    [RelayCommand]
    private Task Copy() => Tool == ViewerTool.Area && AreaSelection is not null ? CopyAreaAsync() : CopyTextAsync();

    internal async Task CopyAreaAsync()
    {
        if (AreaSelection is not { } area || !await PermittedAsync(PdfPermissions.Copy)) return;
        if (area.Piece is { } floating)
        {
            AreaClipboard = new AreaPiece(floating, area.Area);
        }
        else
        {
            if (await TakeAsync(area.Page, area.Area, fill: false) is not { } taken) return;
            AreaClipboard = new AreaPiece(taken.Piece, area.Area);
        }
        s_pagesCopiedLast = false;
        Status = Strings.StatusAreaCopied;
    }

    [RelayCommand]
    internal async Task CutAreaAsync()
    {
        if (AreaSelection is null || Tool != ViewerTool.Area) return;
        await CopyAreaAsync();
        if (AreaClipboard is not null) await EraseAreaAsync();
    }

    /// <summary>Delete: fills the selection with the colour around it; a floating piece is dropped.</summary>
    [RelayCommand]
    internal async Task EraseAreaAsync()
    {
        if (AreaSelection is not { } area || Tool != ViewerTool.Area) return;
        if (area.IsFloating)
        {
            SetArea(null);
            return;
        }
        if (await TakeAsync(area.Page, area.Area, fill: true) is not { } taken || AreaSelection != area) return;
        CommitArea(area.Page, [new AreaEdit { Area = area.Area, Fill = taken.Fill }], Strings.StatusAreaErased, keep: area.Area);
    }

    /// <summary>
    /// Ctrl+V: the copied piece floats over the selection, stretched to fill it (to replace what it holds), or where
    /// it was copied from on the current page.
    /// </summary>
    [RelayCommand]
    internal Task PasteAreaAsync()
    {
        if (AreaClipboard is not { } clip)
        {
            Status = Strings.AreaNothingToPaste;
            return Task.CompletedTask;
        }
        if (Tool != ViewerTool.Area) Tool = ViewerTool.Area;
        PageViewModel page;
        PdfRect target;
        if (AreaSelection is { IsPlain: true } selection && selection.Area.Width >= MinimumArea)
        {
            page = selection.Page;
            target = selection.Area;
        }
        else
        {
            ApplyArea();
            if (Pages.Count == 0) return Task.CompletedTask;
            page = Pages[Math.Clamp(CurrentIndex, 0, Pages.Count - 1)];
            // Where it came from, made to fit the page.
            var scale = Math.Min(1, Math.Min(page.Size.Width / clip.Area.Width, page.Size.Height / clip.Area.Height));
            var (w, h) = (clip.Area.Width * scale, clip.Area.Height * scale);
            target = new PdfRect(Math.Clamp(clip.Area.X, 0, page.Size.Width - w), Math.Clamp(clip.Area.Y, 0, page.Size.Height - h), w, h);
        }
        if (page.Page.Rotation != 0)
        {
            Status = Strings.AreaRotatedPage;
            return Task.CompletedTask;
        }
        var floating = new AreaSelectionViewModel(this, page, target);
        floating.Float(clip.Pixels, target);
        SetArea(floating);
        Status = Strings.AreaPlaceHint;
        return Task.CompletedTask;
    }

    /// <summary>Enter, or a click elsewhere: puts a floating piece on the page (and erases where a moved one was).</summary>
    internal void ApplyArea()
    {
        if (AreaSelection is not { Piece: { } piece } area) return;
        var edits = new List<AreaEdit>(2);
        if (area.LiftedFrom is { } from) edits.Add(new AreaEdit { Area = from, Fill = area.LiftedFill });
        edits.Add(new AreaEdit { Area = area.Area, Image = piece });
        SetArea(null);
        CommitArea(area.Page, edits, area.LiftedFrom is null ? Strings.StatusAreaPasted : Strings.StatusAreaMoved, keep: null);
    }

    /// <summary>Esc: drops the selection, or the floating piece (a moved piece stays where it was).</summary>
    internal void CancelArea()
    {
        _areaDrag = AreaDrag.None;
        SetArea(null);
    }

    /// <summary>Arrow keys: move a floating piece by a point (ten with Shift).</summary>
    internal bool NudgeArea(double dx, double dy)
    {
        if (AreaSelection is not { IsFloating: true } area) return false;
        var size = area.Page.Size;
        area.Area = area.Area with
        {
            X = Math.Clamp(area.Area.X + dx, 0, Math.Max(0, size.Width - area.Area.Width)),
            Y = Math.Clamp(area.Area.Y + dy, 0, Math.Max(0, size.Height - area.Area.Height)),
        };
        return true;
    }

    /// <summary>Whether at least half of an object lies in <paramref name="area"/>.</summary>
    private static bool MostlyIn(PageObject o, PdfRect area)
    {
        var b = o.Bounds;
        var (w, h) = (Math.Max(b.Width, 1), Math.Max(b.Height, 1)); // a straight line has no height
        var inside = Math.Max(0, Math.Min(b.X + w, area.Right) - Math.Max(b.X, area.X)) * Math.Max(0, Math.Min(b.Y + h, area.Bottom) - Math.Max(b.Y, area.Y));
        return inside >= w * h * 0.5;
    }

    /// <summary>Records <paramref name="edits"/> on the page (one undo step); <paramref name="keep"/> selects that
    /// rectangle again on the page as it now is.</summary>
    private void CommitArea(PageViewModel page, IReadOnlyList<AreaEdit> edits, string status, PdfRect? keep)
    {
        var index = Pages.IndexOf(page);
        if (index < 0) return;
        // Inserted texts, pictures and shapes lie above the page: erased (or moved away) too when they are mostly inside.
        IReadOnlyList<PageObject>? objects = null;
        if (KnownObjects(page.Page) is { } known)
        {
            var kept = known.Where(o => !edits.Any(e => e.Image is null && MostlyIn(o, e.Area))).ToList();
            if (kept.Count < known.Count) objects = kept;
        }
        try
        {
            Session.ApplyAreaEdits(index, edits, objects);
            Status = status;
        }
        catch (InvalidOperationException)
        {
            Status = Strings.AreaRotatedPage;
            return;
        }
        if (keep is { } rect && index < Pages.Count && Tool == ViewerTool.Area)
            SetArea(new AreaSelectionViewModel(this, Pages[index], rect));
    }
}
