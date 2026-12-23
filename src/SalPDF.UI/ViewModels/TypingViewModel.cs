// Copyright (C) 2026 SalSoftware
// SPDX-License-Identifier: AGPL-3.0-or-later

using System.Text;
using Avalonia;
using Avalonia.Media.Imaging;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using SalPDF.Core.Editing;
using SalPDF.Core.Viewing;
using SalPDF.Engine;
using SalPDF.UI.Services;

namespace SalPDF.UI.ViewModels;

/// <summary>
/// Typing in a paragraph right on the page, as in a word processor: the caret, the selection and what the keys do. What is
/// typed becomes one <see cref="TextEdit"/> of the session when it ends (<see cref="DocumentViewModel.FinishTyping"/>).
/// </summary>
public sealed partial class TypingViewModel : ObservableObject, IDisposable
{
    private readonly DocumentViewModel _owner;
    private readonly PageReference _reference;
    private readonly CancellationTokenSource _closed = new();
    private readonly Stack<(ParagraphText.State Text, int Caret, int Anchor)> _undo = [];
    private readonly Stack<(ParagraphText.State Text, int Caret, int Anchor)> _redo = [];

    /// <summary>What the last change was: letters typed one after the other are one step to undo.</summary>
    private string _lastChange = "";

    /// <summary>The look chosen for what is typed next (Ctrl+B without a selection).</summary>
    private TextLook? _look;

    private int _version;
    private bool _previewing;
    private double _pictureDpi;

    internal TypingViewModel(DocumentViewModel owner, PageViewModel page, ParagraphText text, int direction, int caret)
    {
        _owner = owner;
        _reference = page.Page;
        Page = page;
        Text = text;
        Direction = direction;
        Caret = Anchor = Math.Clamp(caret, 0, text.Length);
        _ = LoadBehindAsync();
    }

    /// <summary>The page it is shown on (another one once the change is part of the document).</summary>
    public PageViewModel Page { get; internal set; }

    public ParagraphText Text { get; }

    /// <summary>Which way the paragraph runs (<see cref="TextEdit.Direction"/>).</summary>
    public int Direction { get; }

    public int Caret { get; private set; }

    /// <summary>The other end of the selection.</summary>
    public int Anchor { get; private set; }

    /// <summary>The typing is over and the change recorded: only shown until the page is drawn with it.</summary>
    [ObservableProperty]
    public partial bool IsFinished { get; internal set; }

    /// <summary>The page without the paragraph, to draw the new text on; null until it is there.</summary>
    public Bitmap? Behind { get; private set; }

    /// <summary>The page as it will be saved, for the lines in <see cref="PreviewRows"/>.</summary>
    public Bitmap? Preview { get; private set; }

    public IReadOnlyList<RowLook> PreviewRows { get; private set; } = [];

    /// <summary>What a line looks like: two with the same are drawn the same.</summary>
    public readonly record struct RowLook(string Text, double X, double Baseline, int Look);

    /// <summary>The text, the caret or the zoom changed.</summary>
    public event EventHandler? Changed;

    public bool HasSelection => Caret != Anchor;

    public int SelectionStart => Math.Min(Caret, Anchor);

    public int SelectionLength => Math.Abs(Caret - Anchor);

    public string SelectedText => Text.Text.Substring(SelectionStart, SelectionLength);

    /// <summary>The page turned back by <see cref="Direction"/>, on which the paragraph stands upright (points).</summary>
    public PdfSize Upright => PageGeometry.Rotate(Page.Size, -Direction);

    /// <summary>A point of the page (DIPs) on the upright page (points).</summary>
    public (double X, double Y) ToText(Point dip) => PageGeometry.Rotate(dip.X / Page.PointsToDip, dip.Y / Page.PointsToDip, Page.Size, -Direction);

    /// <summary>A box of the upright page (points) as it lies on the page (DIPs).</summary>
    public Rect ToPage(PdfRect box)
    {
        var (r, k) = (PageGeometry.Rotate(box, Upright, Direction), Page.PointsToDip);
        return new Rect(r.X * k, r.Y * k, r.Width * k, r.Height * k);
    }

    /// <summary>Where a click still belongs to the paragraph (DIPs).</summary>
    public Rect Reach => ToPage(Text.Bounds).Inflate(3);

    internal Task<bool> MayCopyAsync() => _owner.MayCopyAsync();

    internal void Finish() => _owner.FinishTyping();

    // ------------------------------------------------------------- the format bar

    private const double BarHeight = 38;

    private Rect SelectionBox
    {
        get
        {
            var (first, last) = (Text.RowOf(SelectionStart), Text.RowOf(SelectionStart + SelectionLength));
            var box = ToPage(Text.RowPart(first, SelectionStart, first == last ? SelectionStart + SelectionLength : Text.Rows[first].End));
            return first == last ? box : box.Union(ToPage(Text.RowPart(last, Text.Rows[last].Start, SelectionStart + SelectionLength)));
        }
    }

    public bool ShowsBar => HasSelection && !IsFinished;

    public double BarTop => SelectionBox is var b && b.Y - BarHeight - 6 >= 0 ? b.Y - BarHeight - 6 : b.Bottom + 6;

    public double BarLeft => Math.Max(0, Math.Min(SelectionBox.X, Page.Width - 170));

    public bool IsBold => Marked().All(l => l.Style.HasFlag(TextStyle.Bold));

    public bool IsItalic => Marked().All(l => l.Style.HasFlag(TextStyle.Italic));

    /// <summary>The looks of what is selected, or the one for what is typed next.</summary>
    private IEnumerable<TextLook> Marked() => HasSelection ? Text.Looks.Skip(SelectionStart).Take(SelectionLength) : [_look ?? Text.LookAt(Caret)];

    [RelayCommand]
    internal Task ToggleBoldAsync() => ToggleAsync(TextStyle.Bold, !IsBold);

    [RelayCommand]
    internal Task ToggleItalicAsync() => ToggleAsync(TextStyle.Italic, !IsItalic);

    [RelayCommand]
    private void Larger() => Resize(1);

    [RelayCommand]
    private void Smaller() => Resize(-1);

    private void Resize(double by) => Restyle(l => l with { FontSize = Math.Clamp(Math.Round(l.FontSize + by, 1), 4, 144) });

    private async Task ToggleAsync(TextStyle style, bool on)
    {
        var all = Text.Looks;
        TextLook Change(TextLook look)
        {
            if (look.Style.HasFlag(style) == on) return look;
            var wanted = on ? look.Style | style : look.Style & ~style;
            // A font is bold or it is not: the page's own bold one of the family, else its name for one installed here.
            var family = FontNames.RawFamily(look.FontName);
            var name = look.FontName.Length == 0 ? "" : all.Concat(Text.Original.Looks).FirstOrDefault(l => l.Style == wanted && FontNames.RawFamily(l.FontName) == family)?.FontName
                ?? family + (wanted switch { TextStyle.Bold | TextStyle.Italic => "-BoldItalic", TextStyle.Bold => "-Bold", TextStyle.Italic => "-Italic", _ => "" });
            return look with { Style = wanted, FontName = name };
        }
        await MeasureAsync([.. Marked().Select(Change).Distinct()], Text.Text);
        Restyle(Change);
    }

    private void Restyle(Func<TextLook, TextLook> change)
    {
        if (IsFinished) return;
        if (HasSelection)
        {
            Remember("style");
            Text.Restyle(SelectionStart, SelectionLength, change);
            TextChanged();
        }
        else
        {
            _look = change(_look ?? Text.LookAt(Caret));
            CaretMoved();
        }
    }

    // ------------------------------------------------------------- the caret

    private double? _column;

    /// <summary>Moves the caret, with <paramref name="select"/> the selection's end.</summary>
    public void MoveTo(int index, bool select = false)
    {
        Caret = Math.Clamp(index, 0, Text.Length);
        if (!select) Anchor = Caret;
        _column = null;
        _look = null;
        _lastChange = "";
        CaretMoved();
    }

    public void Select(int from, int to)
    {
        MoveTo(from);
        MoveTo(to, select: true);
    }

    public void SelectAll() => Select(0, Text.Length);

    public void SelectWord(int index)
    {
        var text = Text.Text;
        if (text.Length == 0) return;
        var at = Math.Min(index, text.Length - 1);
        if (at > 0 && !IsWord(text[at]) && IsWord(text[at - 1])) at--;
        var (from, to) = (at, at + 1);
        if (IsWord(text[at]))
        {
            while (from > 0 && IsWord(text[from - 1])) from--;
            while (to < text.Length && IsWord(text[to])) to++;
        }
        Select(from, to);
    }

    private static bool IsWord(char c) => char.IsLetterOrDigit(c) || c is '_' or '\'' or '\u2019' || char.IsSurrogate(c) || char.GetUnicodeCategory(c) is System.Globalization.UnicodeCategory.NonSpacingMark;

    /// <summary>The next place for the caret in a direction: a character, or a whole word.</summary>
    public int Beside(int index, int step, bool word)
    {
        var text = Text.Text;
        if (!word)
        {
            var to = Math.Clamp(index + step, 0, text.Length);
            return to > 0 && to < text.Length && char.IsLowSurrogate(text[to]) ? to + step : to;
        }
        if (step > 0)
        {
            while (index < text.Length && IsWord(text[index])) index++;
            if (index < text.Length && !IsWord(text[index]) && !char.IsWhiteSpace(text[index])) index++;
            while (index < text.Length && char.IsWhiteSpace(text[index])) index++;
        }
        else
        {
            while (index > 0 && char.IsWhiteSpace(text[index - 1])) index--;
            if (index > 0 && !IsWord(text[index - 1])) index--;
            else while (index > 0 && IsWord(text[index - 1])) index--;
        }
        return index;
    }

    public void MoveBeside(int step, bool word, bool select)
    {
        // Without Shift an arrow leaves the selection at its end on that side.
        if (HasSelection && !select && !word) MoveTo(step < 0 ? SelectionStart : SelectionStart + SelectionLength);
        else MoveTo(Beside(Caret, step, word), select);
    }

    /// <summary>One line up or down, staying in the column; false at the paragraph's first or last line.</summary>
    public bool MoveLine(int step, bool select)
    {
        var column = _column ?? Text.CaretX(Caret);
        var row = Text.RowOf(Caret) + step;
        if (row < 0 || row >= Text.Rows.Count)
        {
            if (!select) return false;
            MoveTo(step < 0 ? 0 : Text.Length, select);
            return true;
        }
        MoveTo(Text.HitTestRow(row, column), select);
        _column = column;
        return true;
    }

    public double Column => _column ?? Text.CaretX(Caret);

    public void MoveToLineEnd(bool end, bool select)
    {
        var row = Text.Rows[Text.RowOf(Caret)];
        MoveTo(end ? row.End : row.Start, select);
    }

    // ------------------------------------------------------------- typing

    /// <summary>Types text in the place of the selection.</summary>
    public void Insert(string? text)
    {
        var clean = Clean(text);
        if (IsFinished || clean.Length == 0) return;
        var look = _look ?? Text.LookAt(HasSelection ? SelectionStart + 1 : Caret);
        Remember(clean.Length > 1 || HasSelection || clean is " " or "\n" ? "" : "type");
        var at = SelectionStart;
        Text.Replace(at, SelectionLength, clean, look);
        Caret = Anchor = at + clean.Length;
        _look = look; // typing goes on in the look it began with
        TextChanged();
        if (!Text.Widths.Knows(look, clean)) _ = MeasureAsync([look], clean, layout: true);
    }

    /// <summary>Backspace and Delete: the selection, or what is beside the caret.</summary>
    public void Delete(int step, bool word)
    {
        if (IsFinished) return;
        var other = HasSelection ? Anchor : Beside(Caret, step, word);
        if (other == Caret) return;
        Remember(HasSelection || word ? "" : step < 0 ? "back" : "delete");
        var (from, to) = (Math.Min(Caret, other), Math.Max(Caret, other));
        _look = Text.LookAt(from + 1);
        Text.Replace(from, to - from, "", _look);
        Caret = Anchor = from;
        TextChanged();
    }

    private static string Clean(string? text)
    {
        if (string.IsNullOrEmpty(text)) return "";
        var clean = new StringBuilder(text.Length);
        foreach (var c in text.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n'))
            if (c == '\t') clean.Append("    ");
            else if (c is '\n' || !char.IsControl(c)) clean.Append(c is '\u00A0' ? ' ' : c);
        return clean.ToString();
    }

    private void Remember(string change)
    {
        if (change.Length == 0 || change != _lastChange) _undo.Push((Text.Save(), Caret, Anchor));
        _lastChange = change;
        _redo.Clear();
    }

    /// <summary>Takes the last change back; false when nothing was typed yet.</summary>
    public bool Undo() => Step(_undo, _redo);

    public bool Redo() => Step(_redo, _undo);

    private bool Step(Stack<(ParagraphText.State Text, int Caret, int Anchor)> from, Stack<(ParagraphText.State Text, int Caret, int Anchor)> to)
    {
        if (from.Count == 0) return false;
        to.Push((Text.Save(), Caret, Anchor));
        var state = from.Pop();
        Text.Restore(state.Text);
        (Caret, Anchor, _lastChange, _look) = (state.Caret, state.Anchor, "", null);
        TextChanged();
        return true;
    }

    private async Task MeasureAsync(IReadOnlyList<TextLook> looks, string text, bool layout = false)
    {
        try
        {
            Text.Widths.Add(await _owner.Renderer.MeasureAsync(_reference, looks, text, _closed.Token));
            if (!layout || IsFinished) return;
            Text.Layout();
            TextChanged();
        }
        catch (Exception ex) when (ex is ObjectDisposedException or PdfEngineException or OperationCanceledException)
        {
        }
    }

    private void TextChanged()
    {
        _version++;
        _column = null;
        CaretMoved();
        _ = ShowSavedLookAsync();
    }

    private void CaretMoved()
    {
        OnPropertyChanged(nameof(ShowsBar));
        OnPropertyChanged(nameof(BarLeft));
        OnPropertyChanged(nameof(BarTop));
        OnPropertyChanged(nameof(IsBold));
        OnPropertyChanged(nameof(IsItalic));
        Changed?.Invoke(this, EventArgs.Empty);
    }

    // ------------------------------------------------------------- pictures of the page

    private double Dpi => ZoomMath.RenderDpi(Page.Size.Width, Page.Size.Height, _owner.Zoom, _owner.RenderScaling);

    /// <summary>After a zoom change.</summary>
    internal void Relayout()
    {
        CaretMoved();
        if (!IsFinished && Math.Abs(_pictureDpi - Dpi) > 0.5) _ = LoadBehindAsync();
    }

    private async Task LoadBehindAsync()
    {
        try
        {
            var dpi = _pictureDpi = Dpi;
            var glyphs = Text.Original.Lines.SelectMany(l => l.Glyphs).Select(g => PageGeometry.Rotate(g, Upright, Direction)).ToList();
            var picture = await _owner.Renderer.RenderWithoutAsync(_reference, glyphs, dpi, _closed.Token);
            if (_closed.IsCancellationRequested || dpi != _pictureDpi) return;
            var old = Behind;
            Behind = BitmapConvert.ToAvalonia(picture);
            old?.Dispose();
            Changed?.Invoke(this, EventArgs.Empty);
        }
        catch (Exception ex) when (ex is ObjectDisposedException or PdfEngineException or OperationCanceledException)
        {
        }
    }

    /// <summary>
    /// The page's fonts are often not on this computer, so what is typed is first drawn in one that comes close. Whenever the
    /// keys rest, the engine draws the page as it will be saved, and lines that did not change since are shown from that.
    /// </summary>
    private async Task ShowSavedLookAsync()
    {
        if (_previewing) return;
        _previewing = true;
        try
        {
            for (var shown = -1; shown != _version && !_closed.IsCancellationRequested;)
            {
                await Task.Delay(120, _closed.Token);
                shown = _version;
                if (Text.Build(Direction) is not { } edit) continue;
                var rows = Text.Rows.Select(LookOf).ToList();
                var picture = await _owner.Renderer.RenderAsync(_reference with { TextEdits = [.. _reference.TextEdits, edit] }, Dpi, _closed.Token);
                if (_closed.IsCancellationRequested) return;
                var old = Preview;
                Preview = BitmapConvert.ToAvalonia(picture);
                PreviewRows = rows;
                old?.Dispose();
                Changed?.Invoke(this, EventArgs.Empty);
            }
        }
        catch (Exception ex) when (ex is ObjectDisposedException or PdfEngineException or OperationCanceledException or NotSupportedException)
        {
        }
        finally
        {
            _previewing = false;
        }
    }

    internal RowLook LookOf(ParagraphText.Row row)
    {
        var look = new HashCode();
        for (var i = row.Start; i < row.End; i++) look.Add(Text.Looks[i]);
        return new RowLook(Text.Text[row.Start..row.End], Math.Round(row.X, 2), Math.Round(row.Baseline, 2), look.ToHashCode());
    }

    public void Dispose()
    {
        if (_closed.IsCancellationRequested) return;
        _closed.Cancel();
        _closed.Dispose();
        Behind?.Dispose();
        Preview?.Dispose();
        (Behind, Preview, PreviewRows) = (null, null, []);
    }
}
