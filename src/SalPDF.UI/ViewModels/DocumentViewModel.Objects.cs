// Copyright (C) 2026 Leo R Widodo
// SPDX-License-Identifier: AGPL-3.0-or-later

using System.Runtime.CompilerServices;
using Avalonia;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using SalPDF.Core.Editing;
using SalPDF.Core.Imaging;
using SalPDF.Engine;
using SalPDF.UI.Resources;
using SalPDF.UI.Services;

namespace SalPDF.UI.ViewModels;

/// <summary>
/// The objects tool, as in a word processor: text boxes, pictures and shapes put on a page. A text box or a shape is
/// drawn with a drag (or a click, at its usual size); a picture comes from a file. A click selects an object: drag it to
/// move it, its handles to size it (a line by its ends), double-click a text box to type in it. Every change is one
/// undo step of the session (<see cref="EditSession.SetPageObjects"/>); the objects stay editable after saving.
/// </summary>
public sealed partial class DocumentViewModel
{
    private enum ObjectDrag
    {
        None,
        Move,
        Resize,
        Draw,
    }

    /// <summary>Colours of a new shape: Word's blue, with a darker outline.</summary>
    internal static readonly PdfColor ShapeFill = new(0x44, 0x72, 0xC4), ShapeStroke = new(0x2F, 0x52, 0x8F);

    private ObjectDrag _objectDrag;
    private string? _objectHandle;
    private Point _objectStart;
    private PdfRect _objectStartBounds;
    private (PdfPoint Start, PdfPoint End) _objectStartEnds;
    private int _objectPress;

    /// <summary>The object under the pointer was selected before the button went down.</summary>
    private bool _wasSelected;
    private ShapeKind _lastShape = ShapeKind.Rectangle;

    /// <summary>The objects a page's file has, read once per page reference (an edited page carries its own).</summary>
    private readonly ConditionalWeakTable<PageReference, IReadOnlyList<PageObject>> _fileObjects = new();

    /// <summary>The text box or shape the next click (or drag) on a page draws; null when none is waiting.</summary>
    private PageObject? _pendingObject;

    /// <summary>The selected object, with its frame and format bar on its page.</summary>
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(DeleteObjectCommand), nameof(DuplicateObjectCommand), nameof(BringToFrontCommand),
        nameof(SendToBackCommand), nameof(RemoveBackgroundCommand))]
    public partial ObjectSelectionViewModel? ObjectSelection { get; private set; }

    /// <summary>True while a text box or shape waits to be drawn (the pointer is a cross).</summary>
    [ObservableProperty]
    public partial bool IsDrawingObject { get; private set; }

    public bool IsObjectTool { get => Tool == ViewerTool.Objects; set { if (value && CanEdit) Tool = ViewerTool.Objects; } }

    private bool HasObject => ObjectSelection is { IsNew: false };

    private bool HasImageObject => ObjectSelection is { IsNew: false, IsImage: true };

    partial void OnObjectSelectionChanged(ObjectSelectionViewModel? oldValue, ObjectSelectionViewModel? newValue)
    {
        if (oldValue is not null && oldValue.Page.ObjectSelection == oldValue) oldValue.Page.ObjectSelection = null;
        if (newValue is not null) newValue.Page.ObjectSelection = newValue;
    }

    [RelayCommand(CanExecute = nameof(CanEdit))]
    private void UseObjectTool() => Tool = ViewerTool.Objects;

    /// <summary>Called when the tool changes: leaving the objects tool keeps what was typed and drops the selection.</summary>
    private void OnObjectToolChanged(ViewerTool value)
    {
        if (value == ViewerTool.Objects)
        {
            ClearSelection();
            Status = Strings.ObjectsHint;
            return;
        }
        _returnToEditText = false;
        FinishObjectText();
        ObjectSelection = null;
        SetPending(null);
    }

    /// <summary>A text was opened with the edit tool: that tool is back when typing ends.</summary>
    private bool _returnToEditText;

    /// <summary>The edit tool on an inserted text: types in it, like on any other text. False when there is none at
    /// <paramref name="point"/> (points).</summary>
    private async Task<bool> EditInsertedTextAsync(PageViewModel page, Point point)
    {
        if (page.Page.Rotation != 0 || await ObjectsOfAsync(page) is not { } objects || Tool != ViewerTool.EditText || !Pages.Contains(page)) return false;
        if (HitObject(objects, point, page.PointsToDip) is not { Kind: PageObjectKind.Text } hit) return false;
        Tool = ViewerTool.Objects;
        ObjectSelection = new ObjectSelectionViewModel(this, page, hit, editing: true);
        _returnToEditText = true;
        Status = Strings.ObjectTypeHint;
        return true;
    }

    private void SetPending(PageObject? pending)
    {
        _pendingObject = pending;
        IsDrawingObject = pending is not null;
    }

    // ------------------------------------------------------------------------------------------------ inserting

    /// <summary>Ctrl+T: a click on a page puts a text there, to type at once (a drag sets its width).</summary>
    [RelayCommand(CanExecute = nameof(CanEdit))]
    private void InsertTextBox() => Arm(new PageObject { Kind = PageObjectKind.Text, Bounds = default, FontSize = 14 }, Strings.ObjectDrawTextHint);

    /// <summary>A shape from the Shapes menu (Ctrl+Shift+F: the one chosen last): the next drag on a page draws it.</summary>
    [RelayCommand(CanExecute = nameof(CanEdit))]
    private void InsertShape(string? kind)
    {
        var shape = Enum.TryParse<ShapeKind>(kind, ignoreCase: true, out var chosen) ? chosen : _lastShape;
        _lastShape = shape;
        var line = shape is ShapeKind.Line or ShapeKind.Arrow;
        Arm(new PageObject
        {
            Kind = PageObjectKind.Shape,
            Shape = shape,
            Bounds = default,
            Stroke = ShapeStroke,
            Fill = line ? null : ShapeFill,
            StrokeWidth = line ? 2 : 1.5,
        }, Strings.ObjectDrawShapeHint);
    }

    private void Arm(PageObject o, string hint)
    {
        if (Pages.Count == 0) return;
        FinishObjectText();
        if (Tool != ViewerTool.Objects) Tool = ViewerTool.Objects;
        ObjectSelection = null;
        SetPending(o);
        Status = hint;
    }

    /// <summary>Ctrl+G: a picture from a file, in the middle of what is on screen of the current page, sized to fit there.</summary>
    [RelayCommand(CanExecute = nameof(CanEdit))]
    private async Task InsertImageAsync()
    {
        if (Ui is not { } ui || Pages.Count == 0) return;
        var page = Pages[Math.Clamp(CurrentIndex, 0, Pages.Count - 1)];
        if (page.Page.Rotation != 0)
        {
            Status = Strings.ObjectsRotatedPage;
            return;
        }
        var files = await ui.PickFilesAsync(FileKind.Image, multiple: false);
        if (files.Count == 0) return;
        byte[] bytes;
        PdfBitmap pixels;
        try
        {
            bytes = await File.ReadAllBytesAsync(files[0]);
            pixels = await Task.Run(() => DecodeImage(bytes));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or PdfEngineException or NotSupportedException)
        {
            Status = Strings.ImageNotRead;
            return;
        }
        if (await ObjectsOfAsync(page) is null || !Pages.Contains(page)) return;
        // 96 pixels an inch, made to fit in most of the page.
        var (w, h) = (pixels.Width * 0.75, pixels.Height * 0.75);
        var part = VisiblePart(page);
        var seen = ToPoints(part, page);
        // At the edge of the window little of the page may show: the picture keeps a usable size and goes near it.
        var room = (Width: Math.Max(seen.Width, 120) * 0.8, Height: Math.Max(seen.Height, 120) * 0.8);
        var fit = Math.Min(1, Math.Min(Math.Min(page.Size.Width * 0.6, room.Width) / w, Math.Min(page.Size.Height * 0.6, room.Height) / h));
        (w, h) = (w * fit, h * fit);
        var x = Math.Clamp(seen.X + (seen.Width - w) / 2, 0, page.Size.Width - w);
        var y = Math.Clamp(seen.Y + (seen.Height - h) / 2, 0, page.Size.Height - h);
        var o = new PageObject
        {
            Kind = PageObjectKind.Image,
            Bounds = new PdfRect(x, y, w, h),
            Image = bytes,
        };
        FinishObjectText();
        SetPending(null);
        if (Tool != ViewerTool.Objects) Tool = ViewerTool.Objects;
        CommitObjects(page, list => [.. list, o], o.Id, Strings.StatusObjectAdded);
    }

    private PdfBitmap DecodeImage(byte[] bytes)
    {
        using var document = _engine.CreateEmpty();
        return document.DecodeImage(bytes);
    }

    // ------------------------------------------------------------------------------------------------ pointer

    /// <summary>The objects of a page as the edit has them (read from its file the first time).</summary>
    internal async Task<IReadOnlyList<PageObject>?> ObjectsOfAsync(PageViewModel page)
    {
        if (KnownObjects(page.Page) is { } known) return known;
        try
        {
            var read = await Renderer.GetObjectsAsync(page.Page);
            _fileObjects.AddOrUpdate(page.Page, read);
            return read;
        }
        catch (Exception ex) when (ex is ObjectDisposedException or PdfEngineException or OperationCanceledException)
        {
            return null;
        }
    }

    private IReadOnlyList<PageObject>? KnownObjects(PageReference page) =>
        page.Objects ?? (_fileObjects.TryGetValue(page, out var read) ? read : null);

    /// <summary>The top object under <paramref name="point"/> (points): inside its box, or near a line.</summary>
    private static PageObject? HitObject(IReadOnlyList<PageObject> objects, Point point, double pointsToDip)
    {
        var slack = 5 / pointsToDip;
        for (var i = objects.Count - 1; i >= 0; i--)
        {
            var o = objects[i];
            if (o.IsLine)
            {
                var (a, b) = o.LineEnds();
                if (Distance(point, a, b) <= Math.Max(slack, o.StrokeWidth / 2 + 2 / pointsToDip)) return o;
                continue;
            }
            var r = o.Bounds;
            if (point.X >= r.X - slack && point.X <= r.Right + slack && point.Y >= r.Y - slack && point.Y <= r.Bottom + slack) return o;
        }
        return null;
    }

    private static double Distance(Point p, PdfPoint a, PdfPoint b)
    {
        double dx = b.X - a.X, dy = b.Y - a.Y;
        var length = dx * dx + dy * dy;
        var t = length == 0 ? 0 : Math.Clamp(((p.X - a.X) * dx + (p.Y - a.Y) * dy) / length, 0, 1);
        double x = a.X + t * dx - p.X, y = a.Y + t * dy - p.Y;
        return Math.Sqrt(x * x + y * y);
    }

    /// <summary>What the pointer is over with the objects tool (point in page DIPs): a handle of the selection
    /// (<c>nw</c>, <c>n</c>, ..., <c>start</c>, <c>end</c>), <c>move</c> over an object, <c>draw</c> while one waits
    /// to be drawn, or null.</summary>
    internal string? ObjectHover(PageViewModel page, Point dip)
    {
        if (_pendingObject is { } waiting) return waiting.Kind == PageObjectKind.Text ? "text" : "draw";
        var point = ToPoints(page, dip);
        if (ObjectSelection is { } s && s.Page == page)
        {
            if (s.HandleAt(point) is { } handle) return handle;
            if (s.IsEditing && s.Contains(point)) return null;
        }
        return KnownObjects(page.Page) is { } objects && HitObject(objects, point, page.PointsToDip) is not null ? "move" : null;
    }

    /// <summary>Pointer down with the objects tool (point in page DIPs): draws the object that waits, takes a handle,
    /// or selects the object under the pointer to move it (a double click on a text box types in it).</summary>
    public async Task ObjectPressedAsync(PageViewModel page, Point dip, int clicks)
    {
        ArgumentNullException.ThrowIfNull(page);
        var press = ++_objectPress;
        var point = ToPoints(page, dip);
        _objectStart = point;
        _objectDrag = ObjectDrag.None;
        if (ObjectSelection is { IsEditing: true } editing && editing.Page == page && editing.Contains(point)) return;
        FinishObjectText();
        if (Tool != ViewerTool.Objects) return; // the click ended typing, and the edit tool is back
        // What was typed became part of its page, which has a new view model.
        if (!Pages.Contains(page) && Pages.ElementAtOrDefault(page.Index) is { } now) page = now;
        if (page.Page.Rotation != 0)
        {
            ObjectSelection = null;
            SetPending(null);
            Status = Strings.ObjectsRotatedPage;
            return;
        }
        if (_pendingObject is { } pending)
        {
            SetPending(null);
            _ = ObjectsOfAsync(page); // read while the object is drawn, so it can join them when the button is let go
            var start = new PdfPoint(point.X, point.Y);
            var drawn = pending.IsLine ? pending.WithLineEnds(start, start) : pending with { Bounds = new PdfRect(point.X, point.Y, 0, 0) };
            ObjectSelection = new ObjectSelectionViewModel(this, page, drawn, isNew: true);
            _objectStartBounds = drawn.Bounds;
            _objectStartEnds = (start, start);
            _objectHandle = drawn.IsLine ? "end" : "se";
            _objectDrag = ObjectDrag.Draw;
            return;
        }
        if (ObjectSelection is { } current && current.Page == page && current.HandleAt(point) is { } handle)
        {
            _objectHandle = handle;
            _objectStartBounds = current.Bounds;
            _objectStartEnds = current.Ends;
            _objectDrag = ObjectDrag.Resize;
            return;
        }
        var objects = await ObjectsOfAsync(page);
        if (objects is null) return;
        if (HitObject(objects, point, page.PointsToDip) is not { } hit)
        {
            ObjectSelection = null;
            return;
        }
        _wasSelected = ObjectSelection is { } before && before.Page == page && before.Item.Id == hit.Id;
        if (ObjectSelection is not { } selected || selected.Page != page || selected.Item.Id != hit.Id)
            ObjectSelection = selected = new ObjectSelectionViewModel(this, page, hit);
        if (clicks >= 2 && hit.Kind == PageObjectKind.Text)
        {
            BeginObjectText();
            return;
        }
        if (press != _objectPress) return; // let go already: a click
        _objectStartBounds = selected.Bounds;
        _objectStartEnds = selected.Ends;
        _objectDrag = ObjectDrag.Move;
    }

    /// <summary>Pointer moved with the button down: moves, sizes or draws the object. <paramref name="shift"/> keeps
    /// a shape's proportions (a picture keeps them unless Shift is down) and a line at steps of 45°.</summary>
    public void ObjectMoved(Point dip, bool shift)
    {
        if (ObjectSelection is not { } s || _objectDrag == ObjectDrag.None) return;
        var page = s.Page;
        var k = page.PointsToDip;
        var p = ToPoints(page, dip);
        var (width, height) = (page.Size.Width, page.Size.Height);
        var (px, py) = (Math.Clamp(p.X, 0, width), Math.Clamp(p.Y, 0, height));
        if (_objectDrag == ObjectDrag.Move)
        {
            double dx = p.X - _objectStart.X, dy = p.Y - _objectStart.Y;
            // A small jitter of a click does not move anything.
            if (!s.Moved && Math.Abs(dx) * k < 3 && Math.Abs(dy) * k < 3) return;
            var b = _objectStartBounds;
            dx = Math.Clamp(dx, -b.X, Math.Max(-b.X, width - b.Right));
            dy = Math.Clamp(dy, -b.Y, Math.Max(-b.Y, height - b.Bottom));
            if (s.IsLine)
            {
                var (a, e) = _objectStartEnds;
                s.Ends = (new PdfPoint(a.X + dx, a.Y + dy), new PdfPoint(e.X + dx, e.Y + dy));
            }
            else s.Bounds = b with { X = b.X + dx, Y = b.Y + dy };
            s.Moved = true;
            return;
        }
        if (s.IsLine)
        {
            var (a, e) = _objectStartEnds;
            var fixedEnd = _objectHandle == "start" ? e : a;
            var q = new PdfPoint(px, py);
            if (shift)
            {
                // Steps of 45°, at the same length.
                double dx = q.X - fixedEnd.X, dy = q.Y - fixedEnd.Y;
                var angle = Math.Round(Math.Atan2(dy, dx) / (Math.PI / 4)) * (Math.PI / 4);
                var length = Math.Sqrt(dx * dx + dy * dy);
                q = new PdfPoint(fixedEnd.X + Math.Cos(angle) * length, fixedEnd.Y + Math.Sin(angle) * length);
            }
            s.Ends = _objectHandle == "start" ? (q, e) : (a, q);
            s.Moved = true;
            return;
        }
        var r = _objectStartBounds;
        var handle = _objectHandle ?? "se";
        double x0 = r.X, y0 = r.Y, x1 = r.Right, y1 = r.Bottom;
        if (_objectDrag == ObjectDrag.Draw)
        {
            (x1, y1) = (px, py);
        }
        else
        {
            if (handle.Contains('w', StringComparison.Ordinal)) x0 = px;
            if (handle.Contains('e', StringComparison.Ordinal)) x1 = px;
            if (handle.Contains('n', StringComparison.Ordinal)) y0 = py;
            if (handle.Contains('s', StringComparison.Ordinal)) y1 = py;
        }
        var corner = handle.Length == 2;
        var keep = s.IsImage ? !shift : shift;
        if (keep && corner)
        {
            // The corner opposite the one dragged stays; the box keeps its proportions (a square while drawing).
            var aspect = _objectDrag == ObjectDrag.Draw || r.Width <= 0 || r.Height <= 0 ? 1 : r.Width / r.Height;
            var (ax, ay) = (_objectDrag == ObjectDrag.Draw ? r.X : handle.Contains('w', StringComparison.Ordinal) ? r.Right : r.X,
                _objectDrag == ObjectDrag.Draw ? r.Y : handle.Contains('n', StringComparison.Ordinal) ? r.Bottom : r.Y);
            var (mx, my) = (_objectDrag == ObjectDrag.Draw ? x1 : handle.Contains('w', StringComparison.Ordinal) ? x0 : x1,
                _objectDrag == ObjectDrag.Draw ? y1 : handle.Contains('n', StringComparison.Ordinal) ? y0 : y1);
            double w = Math.Abs(mx - ax), h = Math.Abs(my - ay);
            if (w / Math.Max(h, 1e-6) > aspect) h = w / aspect;
            else w = h * aspect;
            var (sx, sy) = (mx < ax ? -1 : 1, my < ay ? -1 : 1);
            (x0, x1) = sx > 0 ? (ax, ax + w) : (ax - w, ax);
            (y0, y1) = sy > 0 ? (ay, ay + h) : (ay - h, ay);
        }
        s.Bounds = new PdfRect(Math.Min(x0, x1), Math.Min(y0, y1), Math.Abs(x1 - x0), Math.Abs(y1 - y0));
        s.Moved = true;
    }

    /// <summary>Pointer up: what was moved, sized or drawn becomes part of the page (one undo step).</summary>
    public void ObjectReleased()
    {
        var drag = _objectDrag;
        _objectDrag = ObjectDrag.None;
        _objectPress++;
        if (ObjectSelection is not { } s) return;
        if (drag == ObjectDrag.Draw)
        {
            var o = s.Current;
            var page = s.Page;
            var small = o.IsLine ? Length(o.LineEnds()) < 4 : o.Bounds.Width < 4 || o.Bounds.Height < 4 && o.Kind != PageObjectKind.Text;
            if (small)
            {
                // A click: the usual size, from where it was clicked.
                var (w, h) = o.Kind == PageObjectKind.Text ? (UsualTextWidth, 20d) : o.IsLine ? (120d, 0d) : (96d, 72d);
                var x = Math.Clamp(_objectStart.X, 0, Math.Max(0, page.Size.Width - w));
                var y = Math.Clamp(_objectStart.Y, 0, Math.Max(0, page.Size.Height - h));
                o = o.IsLine ? o.WithLineEnds(new PdfPoint(x, y), new PdfPoint(x + w, y)) : o with { Bounds = new PdfRect(x, y, w, h) };
            }
            else if (o.Kind == PageObjectKind.Text && o.Bounds.Width < 24)
                o = o with { Bounds = o.Bounds with { Width = 24 } };
            o = Tidy(o);
            if (o.Kind == PageObjectKind.Text) o = FitText(o, keepHeight: !small);
            _ = AddDrawnAsync(page, o);
            return;
        }
        if (!s.Moved)
        {
            // A click on the selected text: type in it, as in other editors.
            if (drag == ObjectDrag.Move && _wasSelected) BeginObjectText();
            return;
        }
        var moved = Tidy(s.Current);
        if (moved.Kind == PageObjectKind.Text && drag == ObjectDrag.Resize) moved = FitText(moved, keepHeight: true);
        CommitObjects(s.Page, list => Replace(list, moved), moved.Id, Strings.StatusObjectChanged);
    }

    /// <summary>Puts a drawn object on its page, once the page's own objects are known.</summary>
    private async Task AddDrawnAsync(PageViewModel page, PageObject o)
    {
        var objects = await ObjectsOfAsync(page);
        ObjectSelection = null;
        if (objects is null || !Pages.Contains(page)) return;
        if (o.Kind == PageObjectKind.Text)
        {
            // Part of the page once something is typed.
            ObjectSelection = new ObjectSelectionViewModel(this, page, o, editing: true, draft: true);
            Status = Strings.ObjectTypeHint;
            return;
        }
        CommitObjects(page, list => [.. list, o], o.Id, Strings.StatusObjectAdded);
    }

    /// <summary>Width (points) of a text put on a page with a click.</summary>
    private const double UsualTextWidth = 240;

    private static double Length((PdfPoint Start, PdfPoint End) line) =>
        Math.Sqrt(Math.Pow(line.End.X - line.Start.X, 2) + Math.Pow(line.End.Y - line.Start.Y, 2));

    /// <summary>Positions to a hundredth of a point: what the pointer gives is no more exact than that.</summary>
    private static PageObject Tidy(PageObject o) => o with
    {
        Bounds = new PdfRect(Math.Round(o.Bounds.X, 2), Math.Round(o.Bounds.Y, 2), Math.Round(o.Bounds.Width, 2), Math.Round(o.Bounds.Height, 2)),
    };

    private static List<PageObject> Replace(IReadOnlyList<PageObject> list, PageObject changed) =>
        [.. list.Select(o => o.Id == changed.Id ? changed : o)];

    // ------------------------------------------------------------------------------------------------ changes

    /// <summary>Sets the objects of <paramref name="page"/> to what <paramref name="change"/> makes of them (one undo
    /// step) and selects <paramref name="select"/> on the page as it now is.</summary>
    private void CommitObjects(PageViewModel page, Func<IReadOnlyList<PageObject>, IReadOnlyList<PageObject>> change, string? select,
        string status)
    {
        var index = Pages.IndexOf(page);
        if (index < 0 || KnownObjects(page.Page) is not { } current) return;
        var next = change(current);
        try
        {
            Session.SetPageObjects(index, next);
        }
        catch (InvalidOperationException)
        {
            Status = Strings.ObjectsRotatedPage;
            return;
        }
        Status = status;
        if (Tool != ViewerTool.Objects) Tool = ViewerTool.Objects;
        if (select is not null && index < Pages.Count && next.FirstOrDefault(o => o.Id == select) is { } chosen)
            ObjectSelection = new ObjectSelectionViewModel(this, Pages[index], chosen);
        else
            ObjectSelection = null;
    }

    /// <summary>A change of the selected object from its format bar (<paramref name="from"/> may be a selection the
    /// page has replaced since; the current one is changed). Text being typed is kept.</summary>
    internal void UpdateObject(ObjectSelectionViewModel from, Func<PageObject, PageObject> change)
    {
        var s = ObjectSelection is { } current && current.Item.Id == from.Item.Id ? current : from;
        if (s.IsNew) return;
        if (s.IsEditing)
        {
            s.Restyle(FitText(change(s.Draft), keepHeight: false));
            return;
        }
        var o = change(s.Item);
        if (o == s.Item) return;
        if (o.Kind == PageObjectKind.Text) o = FitText(o, keepHeight: false);
        CommitObjects(s.Page, list => Replace(list, o), o.Id, Strings.StatusObjectChanged);
    }

    /// <summary>A text box as tall as its text needs (at least as tall as it is, with <paramref name="keepHeight"/>).</summary>
    internal PageObject FitText(PageObject o, bool keepHeight)
    {
        try
        {
            var measure = _measurer ??= _engine.CreateEmpty();
            var needed = PageObjectWriter.TextBoxHeight(measure, o with { Bounds = o.Bounds with { Height = 0 } });
            return o with { Bounds = o.Bounds with { Height = keepHeight ? Math.Max(o.Bounds.Height, needed) : needed } };
        }
        catch (Exception ex) when (ex is PdfEngineException or NotSupportedException)
        {
            return o;
        }
    }

    /// <summary>Double click or Enter on a text box: type in it.</summary>
    internal void BeginObjectText()
    {
        if (ObjectSelection is not { IsText: true, IsNew: false, IsEditing: false } s) return;
        ObjectSelection = new ObjectSelectionViewModel(this, s.Page, s.Item, editing: true);
        Status = Strings.ObjectTypeHint;
    }

    /// <summary>Ends typing in a text box: its new text becomes part of the page. A box left without text, border or
    /// fill (nothing to see) is removed.</summary>
    internal void FinishObjectText()
    {
        if (ObjectSelection is not { IsEditing: true } s) return;
        var o = s.Draft;
        s.IsEditing = false;
        if (string.IsNullOrWhiteSpace(o.Text) && o.Fill is null && o.Stroke is null)
        {
            if (s.OnPage is null) ObjectSelection = null;
            else CommitObjects(s.Page, list => [.. list.Where(x => x.Id != o.Id)], null, Strings.StatusObjectDeleted);
        }
        else if (s.OnPage is null)
        {
            o = FitText(o, keepHeight: false);
            CommitObjects(s.Page, list => [.. list, o], o.Id, Strings.StatusObjectAdded);
        }
        else if (o with { Bounds = s.OnPage.Bounds } == s.OnPage)
        {
            ObjectSelection = new ObjectSelectionViewModel(this, s.Page, s.OnPage);
        }
        else
        {
            o = FitText(o, keepHeight: false);
            CommitObjects(s.Page, list => Replace(list, o), o.Id, Strings.StatusObjectChanged);
        }
        if (!_returnToEditText) return;
        _returnToEditText = false;
        Tool = ViewerTool.EditText;
    }

    /// <summary>Esc: stops typing (the text stays), or drops the selection, or the object waiting to be drawn.</summary>
    internal void CancelObject()
    {
        if (ObjectSelection is { IsEditing: true })
        {
            FinishObjectText();
            return;
        }
        _objectDrag = ObjectDrag.None;
        ObjectSelection = null;
        SetPending(null);
    }

    /// <summary>Delete: removes the selected object (objects tool), or erases the selected area (area tool).</summary>
    [RelayCommand]
    private Task DeleteKey()
    {
        if (Tool != ViewerTool.Objects) return EraseAreaAsync();
        if (HasObject && ObjectSelection is { IsEditing: false }) DeleteObject(); // while typing, Delete is the text box's
        return Task.CompletedTask;
    }

    /// <summary>Ctrl+D: copies the selected object (objects tool), otherwise the current page.</summary>
    [RelayCommand]
    private void DuplicateKey()
    {
        if (Tool == ViewerTool.Objects && HasObject) { if (ObjectSelection is { IsEditing: false }) DuplicateObject(); }
        else if (Tool != ViewerTool.Objects && DuplicateCommand.CanExecute(null)) DuplicateCommand.Execute(null);
    }

    [RelayCommand(CanExecute = nameof(HasObject))]
    private void DeleteObject()
    {
        if (ObjectSelection is not { IsNew: false } s) return;
        var again = _returnToEditText;
        _returnToEditText = false;
        if (s.OnPage is null) ObjectSelection = null; // a new text, not on the page yet
        else CommitObjects(s.Page, list => [.. list.Where(o => o.Id != s.Item.Id)], null, Strings.StatusObjectDeleted);
        if (again) Tool = ViewerTool.EditText;
    }

    /// <summary>Ctrl+D with an object selected: a copy a little down and to the right, selected.</summary>
    [RelayCommand(CanExecute = nameof(HasObject))]
    private void DuplicateObject()
    {
        if (ObjectSelection is not { IsNew: false } s) return;
        FinishObjectText();
        if (ObjectSelection is not { } current) return;
        var o = current.Item;
        var size = current.Page.Size;
        var (dx, dy) = (Math.Min(12, Math.Max(0, size.Width - o.Bounds.Right)), Math.Min(12, Math.Max(0, size.Height - o.Bounds.Bottom)));
        var copy = o with { Id = PageObject.NewId(), Bounds = o.Bounds with { X = o.Bounds.X + dx, Y = o.Bounds.Y + dy } };
        CommitObjects(current.Page, list => [.. list, copy], copy.Id, Strings.StatusObjectAdded);
    }

    [RelayCommand(CanExecute = nameof(HasObject))]
    private void BringToFront()
    {
        FinishObjectText();
        if (ObjectSelection is not { IsNew: false } s) return;
        CommitObjects(s.Page, list => [.. list.Where(o => o.Id != s.Item.Id), s.Item], s.Item.Id, Strings.StatusObjectChanged);
    }

    [RelayCommand(CanExecute = nameof(HasObject))]
    private void SendToBack()
    {
        FinishObjectText();
        if (ObjectSelection is not { IsNew: false } s) return;
        CommitObjects(s.Page, list => [s.Item, .. list.Where(o => o.Id != s.Item.Id)], s.Item.Id, Strings.StatusObjectChanged);
    }

    /// <summary>Arrow keys: move the selected object by a point (ten with Shift).</summary>
    internal bool NudgeObject(double dx, double dy)
    {
        if (ObjectSelection is not { IsNew: false, IsEditing: false } s) return false;
        var o = s.Item;
        var size = s.Page.Size;
        dx = Math.Clamp(dx, -o.Bounds.X, Math.Max(-o.Bounds.X, size.Width - o.Bounds.Right));
        dy = Math.Clamp(dy, -o.Bounds.Y, Math.Max(-o.Bounds.Y, size.Height - o.Bounds.Bottom));
        if (dx == 0 && dy == 0) return true;
        var moved = o with { Bounds = o.Bounds with { X = o.Bounds.X + dx, Y = o.Bounds.Y + dy } };
        CommitObjects(s.Page, list => Replace(list, moved), moved.Id, Strings.StatusObjectChanged);
        return true;
    }

    /// <summary>Ctrl+Shift+C: makes the plain background of the selected picture transparent (preview first).</summary>
    [RelayCommand(CanExecute = nameof(HasImageObject))]
    private async Task RemoveBackgroundAsync()
    {
        if (Ui is not { } ui || ObjectSelection is not { IsNew: false, IsImage: true } s) return;
        PdfBitmap pixels;
        try
        {
            var bytes = s.Item.Image ?? (s.Item.ImageOf is { } of ? await Renderer.GetObjectImageAsync(s.Page.Page, of) : null);
            if (bytes is null) return;
            pixels = await Task.Run(() => DecodeImage(bytes));
        }
        catch (Exception ex) when (ex is ObjectDisposedException or PdfEngineException or OperationCanceledException or NotSupportedException)
        {
            Status = Strings.ImageNotRead;
            return;
        }
        using var dialog = new RemoveBackgroundDialogViewModel(pixels);
        if (!await ui.ShowDialogAsync(dialog)) return;
        var png = await Task.Run(() => PngWriter.EncodeRgba(dialog.Remove()));
        UpdateObject(s, o => o with { Image = png, ImageOf = null });
        Status = Strings.StatusBackgroundRemoved;
    }
}
