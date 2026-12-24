// Copyright (C) 2026 SalSoftware
// SPDX-License-Identifier: AGPL-3.0-or-later

using System.Globalization;
using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Input.TextInput;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Rendering;
using Avalonia.Threading;
using SalPDF.Core.Editing;
using SalPDF.Core.Viewing;
using SalPDF.Engine;
using SalPDF.UI.ViewModels;

namespace SalPDF.UI.Views;

/// <summary>
/// The caret in a page's own text (<see cref="TypingViewModel"/>). It lies over the page and draws only what is not on it: the
/// caret, the selection, and the lines that changed. Everything else stays the page itself, so a click changes nothing.
/// </summary>
public sealed class ParagraphEditor : Control, ICustomHitTest
{
    public static readonly StyledProperty<TypingViewModel?> TypingProperty = AvaloniaProperty.Register<ParagraphEditor, TypingViewModel?>(nameof(Typing));

    private static readonly IBrush Selected = new SolidColorBrush(Color.FromArgb(0x55, 0x1E, 0x6F, 0xD9));

    private readonly DispatcherTimer _blink = new() { Interval = TimeSpan.FromMilliseconds(530) };
    private readonly ImeClient _ime;
    private bool _caretShown = true;
    private bool _selecting;

    static ParagraphEditor() => FocusableProperty.OverrideDefaultValue<ParagraphEditor>(true);

    public ParagraphEditor()
    {
        FocusAdorner = null;
        // As the page around it is drawn.
        TextOptions.SetTextRenderingMode(this, TextRenderingMode.Antialias);
        _ime = new ImeClient(this);
        _blink.Tick += (_, _) =>
        {
            _caretShown = !_caretShown;
            InvalidateVisual();
        };
        AddHandler(TextInputMethodClientRequestedEvent, (_, e) => e.Client = _ime);
    }

    public TypingViewModel? Typing
    {
        get => GetValue(TypingProperty);
        set => SetValue(TypingProperty, value);
    }

    /// <summary>Up or Down left the paragraph: -1 or 1.</summary>
    public event EventHandler<int>? Left;

    /// <summary>The keyboard went elsewhere: typing is over.</summary>
    public event EventHandler? Ended;

    public bool HitTest(Point point) => Typing is { IsFinished: false } t && t.Reach.Contains(point);

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property != TypingProperty) return;
        if (change.OldValue is TypingViewModel old) old.Changed -= OnChanged;
        if (change.NewValue is TypingViewModel now) now.Changed += OnChanged;
        UpdateCursor();
        InvalidateVisual();
        // What was typed before is still shown until its page is drawn; a click on other text meanwhile gives this same
        // control the next paragraph, without loading it anew.
        TakeKeyboard();
    }

    private void TakeKeyboard()
    {
        if (Typing is { IsFinished: false }) Dispatcher.UIThread.Post(() => { if (Typing is { IsFinished: false }) Focus(); }, DispatcherPriority.Loaded);
    }

    private void UpdateCursor() => Cursor = Typing is null ? null : new Cursor(StandardCursorType.Ibeam);

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        TakeKeyboard();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        _blink.Stop();
        base.OnDetachedFromVisualTree(e);
    }

    private void OnChanged(object? sender, EventArgs e)
    {
        _caretShown = true;
        if (_blink.IsEnabled)
        {
            _blink.Stop();
            _blink.Start();
        }
        _ime.Moved();
        InvalidateVisual();
    }

    protected override void OnGotFocus(FocusChangedEventArgs e)
    {
        base.OnGotFocus(e);
        _blink.Start();
        InvalidateVisual();
    }

    protected override void OnLostFocus(FocusChangedEventArgs e)
    {
        base.OnLostFocus(e);
        _blink.Stop();
        _caretShown = false;
        InvalidateVisual();
        if (ContextMenu is { IsOpen: true }) return;
        if (e.NewFocusedElement is Border { Name: "TypingBar" }) return; // it gives the keyboard straight back
        Ended?.Invoke(this, EventArgs.Empty);
    }

    // ------------------------------------------------------------- pointer

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        if (Typing is not { IsFinished: false } t) return;
        var (x, y) = t.ToText(e.GetPosition(this));
        var at = t.Text.HitTest(x, y);
        Focus();
        if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed)
        {
            if (!t.HasSelection || at < t.SelectionStart || at > t.SelectionStart + t.SelectionLength) t.MoveTo(at);
            return;
        }
        if (e.ClickCount == 2) t.SelectWord(at);
        else if (e.ClickCount > 2) t.SelectAll();
        else
        {
            t.MoveTo(at, e.KeyModifiers.HasFlag(KeyModifiers.Shift));
            _selecting = true;
            e.Pointer.Capture(this);
        }
        e.Handled = true;
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        if (!_selecting || Typing is not { } t) return;
        var (x, y) = t.ToText(e.GetPosition(this));
        var at = t.Text.HitTest(x, y);
        if (at != t.Caret) t.MoveTo(at, select: true);
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        if (_selecting)
        {
            _selecting = false;
            e.Pointer.Capture(null);
        }
        base.OnPointerReleased(e);
    }

    // ------------------------------------------------------------- keyboard

    protected override void OnTextInput(TextInputEventArgs e)
    {
        base.OnTextInput(e);
        if (e.Handled || Typing is not { } t || string.IsNullOrEmpty(e.Text)) return;
        t.Insert(e.Text);
        e.Handled = true;
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (e.Handled || Typing is not { IsFinished: false } t) return;
        // On a Mac the command key does what Ctrl does elsewhere (Ctrl works too, as the hints and the other shortcuts say),
        // and Alt goes word by word.
        var mac = RuntimeInformation.IsOSPlatform(OSPlatform.OSX);
        var command = e.KeyModifiers.HasFlag(KeyModifiers.Control) || mac && e.KeyModifiers.HasFlag(KeyModifiers.Meta);
        var word = e.KeyModifiers.HasFlag(mac ? KeyModifiers.Alt : KeyModifiers.Control);
        var shift = e.KeyModifiers.HasFlag(KeyModifiers.Shift);
        var handled = true;
        switch (e.Key)
        {
            case Key.Left: t.MoveBeside(-1, word, shift); break;
            case Key.Right: t.MoveBeside(1, word, shift); break;
            case Key.Up: if (!t.MoveLine(-1, shift)) Left?.Invoke(this, -1); break;
            case Key.Down: if (!t.MoveLine(1, shift)) Left?.Invoke(this, 1); break;
            case Key.Home when command: t.MoveTo(0, shift); break;
            case Key.End when command: t.MoveTo(t.Text.Length, shift); break;
            case Key.Home: t.MoveToLineEnd(end: false, shift); break;
            case Key.End: t.MoveToLineEnd(end: true, shift); break;
            case Key.Back: t.Delete(-1, word); break;
            case Key.Delete: t.Delete(1, word); break;
            case Key.Enter when !command: t.Insert("\n"); break;
            case Key.Tab when !command && !shift: t.Insert("\t"); break;
            case Key.A when command: t.SelectAll(); break;
            case Key.C when command: _ = CopyAsync(cut: false); break;
            case Key.X when command: _ = CopyAsync(cut: true); break;
            case Key.V when command: _ = PasteAsync(); break;
            case Key.Z when command && shift: t.Redo(); break;
            // Nothing typed to take back: the change before that, of the document.
            case Key.Z when command: if (!t.Undo()) handled = false; break;
            case Key.Y when command: if (!t.Redo()) handled = false; break;
            case Key.B when command: _ = t.ToggleBoldAsync(); break;
            case Key.I when command: _ = t.ToggleItalicAsync(); break;
            default: handled = false; break;
        }
        e.Handled = handled;
    }

    internal async Task CopyAsync(bool cut)
    {
        if (Typing is not { HasSelection: true } t || TopLevel.GetTopLevel(this)?.Clipboard is not { } clipboard || !await t.MayCopyAsync()) return;
        try { await clipboard.SetTextAsync(t.SelectedText); }
        catch (ExternalException) { return; } // another program holds the clipboard: nothing is cut
        if (cut) t.Delete(-1, word: false);
    }

    internal async Task PasteAsync()
    {
        if (Typing is not { } t || TopLevel.GetTopLevel(this)?.Clipboard is not { } clipboard) return;
        try { t.Insert(await clipboard.TryGetTextAsync()); }
        catch (ExternalException) { }
    }

    // ------------------------------------------------------------- drawing

    public override void Render(DrawingContext context)
    {
        if (Typing is not { } t) return;
        var text = t.Text;
        var k = t.Page.PointsToDip;
        if (text.IsChanged) DrawChanged(context, t, k);
        if (t.IsFinished) return;
        using (context.PushTransform(Turn(t)))
        {
            if (t.HasSelection)
            {
                var (from, to) = (t.SelectionStart, t.SelectionStart + t.SelectionLength);
                for (var r = 0; r < text.Rows.Count; r++)
                {
                    var row = text.Rows[r];
                    if (row.Next <= from && row.End < from || row.Start >= to && row.Start > from) continue;
                    var part = text.RowPart(r, Math.Clamp(from, row.Start, row.End), Math.Clamp(to, row.Start, row.End));
                    // A break that is selected shows as a little more.
                    var width = part.Width + (to > row.End ? row.Size * 0.25 : 0);
                    context.FillRectangle(Selected, new Rect(part.X * k, part.Y * k, width * k, part.Height * k));
                }
            }
            if (_caretShown && IsFocused) context.FillRectangle(BrushOf(text.LookAt(t.Caret).Color), CaretBox(t));
        }
    }

    /// <summary>The caret on the upright page, in DIPs.</summary>
    private static Rect CaretBox(TypingViewModel t)
    {
        var k = t.Page.PointsToDip;
        var baseline = t.Text.Rows[t.Text.RowOf(t.Caret)].Baseline;
        var size = t.Text.LookAt(t.Caret).FontSize;
        return new Rect(t.Text.CaretX(t.Caret) * k - 0.75, (baseline - size * 0.88) * k, 1.5, size * 1.13 * k);
    }

    /// <summary>From the upright page (DIPs) to the page as it is.</summary>
    private static Matrix Turn(TypingViewModel t) => t.Direction switch
    {
        90 => new Matrix(0, 1, -1, 0, t.Page.Width, 0),
        180 => new Matrix(-1, 0, 0, -1, t.Page.Width, t.Page.Height),
        270 => new Matrix(0, -1, 1, 0, 0, t.Page.Height),
        _ => Matrix.Identity,
    };

    private static void DrawChanged(DrawingContext context, TypingViewModel t, double k)
    {
        var text = t.Text;
        // The lines as they were go, down to the last one that stays.
        foreach (var line in text.ChangedLines)
        {
            var size = Math.Max(line.Area.Height * 0.6, text.Original.Size);
            var top = Math.Min(line.Area.Y, line.Baseline - size * 0.95);
            foreach (var row in text.Rows)
                if (row.Kept && row.Baseline < line.Baseline - 0.1) top = Math.Max(top, row.Baseline + row.Size * 0.24);
            var bottom = Math.Max(line.Area.Bottom, line.Baseline + size * 0.28);
            foreach (var row in text.Rows)
                if (row.Kept && row.Baseline > line.Baseline + 0.1) bottom = Math.Min(bottom, row.Baseline - row.Size * 0.95);
            Cover(new PdfRect(line.Area.X - size * 0.3, top, line.Area.Width + size * 0.6, Math.Max(bottom - top, 0)), t.Behind);
        }
        var typed = new List<ParagraphText.Row>();
        foreach (var row in text.Rows)
        {
            if (row.Kept) continue;
            var index = typed.Count;
            typed.Add(row);
            if (t.Preview is { } preview && t.PreviewRows.Contains(t.LookOf(row)))
                Cover(new PdfRect(row.X - row.Size * 0.3, row.Baseline - row.Size * 0.93, text.CaretX(row.End) - row.X + row.Size * 0.6, row.Size * 1.2), preview);
        }
        using (context.PushTransform(Turn(t)))
            foreach (var row in typed)
                if (t.Preview is null || !t.PreviewRows.Contains(t.LookOf(row)))
                    foreach (var piece in text.Pieces(row)) Draw(context, piece, k);

        void Cover(PdfRect box, Bitmap? picture)
        {
            var place = t.ToPage(box).Intersect(new Rect(0, 0, t.Page.Width, t.Page.Height));
            if (place.Width <= 0 || place.Height <= 0) return;
            if (picture is null)
            {
                context.FillRectangle(Brushes.White, place);
                return;
            }
            // Whole pixels of the picture, so that it lies on the page's own without a seam.
            var (sx, sy) = (picture.Size.Width / t.Page.Width, picture.Size.Height / t.Page.Height);
            var (x0, y0) = (Math.Floor(place.X * sx), Math.Floor(place.Y * sy));
            var source = new Rect(x0, y0, Math.Min(Math.Ceiling(place.Right * sx), picture.Size.Width) - x0, Math.Min(Math.Ceiling(place.Bottom * sy), picture.Size.Height) - y0);
            context.DrawImage(picture, source, new Rect(source.X / sx, source.Y / sy, source.Width / sx, source.Height / sy));
        }
    }

    private static void Draw(DrawingContext context, ParagraphText.Piece piece, double k)
    {
        var look = piece.Look;
        var typeface = new Typeface(TextEditorViewModel.FamilyOf(look.FontName, look.Font), look.Style.HasFlag(TextStyle.Italic) ? FontStyle.Italic : FontStyle.Normal,
            look.Style.HasFlag(TextStyle.Bold) ? FontWeight.Bold : FontWeight.Normal);
        var drawn = new FormattedText(piece.Text, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight, typeface, look.FontSize * k, BrushOf(look.Color));
        if (drawn.WidthIncludingTrailingWhitespace <= 0) return;
        // As wide as the page's font makes it, so that the caret and the next words are where they will be.
        var stretch = (piece.Right - piece.X) * k / drawn.WidthIncludingTrailingWhitespace;
        using (context.PushTransform(new Matrix(stretch, 0, 0, 1, piece.X * k, piece.Baseline * k - drawn.Baseline)))
            context.DrawText(drawn, default);
    }

    private static SolidColorBrush BrushOf(PdfColor color) => new(Color.FromRgb(color.R, color.G, color.B));

    /// <summary>Tells an input method (Chinese, Japanese, accents) where its window goes.</summary>
    private sealed class ImeClient(ParagraphEditor editor) : TextInputMethodClient
    {
        public override Visual TextViewVisual => editor;

        public override bool SupportsPreedit => false;

        public override bool SupportsSurroundingText => false;

        public override string SurroundingText => "";

        public override TextSelection Selection { get; set; }

        public override Rect CursorRectangle => editor.Typing is { } t ? CaretBox(t).TransformToAABB(Turn(t)) : default;

        public void Moved() => RaiseCursorRectangleChanged();
    }
}
