// Copyright (C) 2026 Leo R Widodo
// SPDX-License-Identifier: AGPL-3.0-or-later

using System.Globalization;
using Avalonia.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using SalPDF.Core.Editing;
using SalPDF.Core.Fonts;
using SalPDF.Engine;
using SalPDF.UI.Resources;
using CoreAlignment = SalPDF.Core.Editing.TextAlignment;

namespace SalPDF.UI.ViewModels;

/// <summary>A colour of the format bar's palettes; <see cref="IsNone"/> for no colour (no fill, no outline).</summary>
public sealed record Swatch(PdfColor? Color)
{
    public bool IsNone => Color is null;

    public IBrush Brush { get; } = Color is { } c ? new SolidColorBrush(Avalonia.Media.Color.FromRgb(c.R, c.G, c.B)) : Brushes.Transparent;
}

/// <summary>
/// The selected object on a page (objects tool): its frame and handles while it is moved or sized, the text typed in a
/// text box, and the format bar beside it. Positions in points of the page; <c>Left</c>/<c>Top</c>/... in DIPs.
/// A change from the format bar is a change of the page (<see cref="DocumentViewModel.UpdateObject"/>), after which
/// the page shows a new selection of the same object.
/// </summary>
public sealed partial class ObjectSelectionViewModel : ObservableObject
{
    private readonly DocumentViewModel _owner;
    private PdfRect _bounds;
    private (PdfPoint Start, PdfPoint End) _ends;

    internal ObjectSelectionViewModel(DocumentViewModel owner, PageViewModel page, PageObject o, bool isNew = false, bool editing = false,
        bool draft = false)
    {
        _owner = owner;
        Page = page;
        Item = o;
        OnPage = isNew || draft ? null : o;
        IsNew = isNew;
        _bounds = o.Bounds;
        _ends = o.LineEnds();
        IsEditing = editing && o.Kind == PageObjectKind.Text;
        EditText = o.Text;
        FontChoices = FontCatalog.Standard.Contains(o.FontFamily, StringComparer.OrdinalIgnoreCase) || AllFonts.Contains(o.FontFamily)
            ? AllFonts
            : [o.FontFamily, .. AllFonts];
    }

    public PageViewModel Page { get; }

    /// <summary>The object; while its text is typed, with what was chosen in the format bar since.</summary>
    public PageObject Item { get; private set; }

    /// <summary>The object as the page has it; null for one being drawn, or a new text until typing ends.</summary>
    internal PageObject? OnPage { get; }

    /// <summary>Being drawn: not part of the page yet.</summary>
    internal bool IsNew { get; }

    /// <summary>Moved, sized or drawn since the pointer went down.</summary>
    internal bool Moved { get; set; }

    public bool IsText => Item.Kind == PageObjectKind.Text;

    public bool IsImage => Item.Kind == PageObjectKind.Image;

    public bool IsShape => Item.Kind == PageObjectKind.Shape;

    public bool IsLine => Item.IsLine;

    /// <summary>Text boxes and shapes other than lines can be filled; everything but pictures has an outline.</summary>
    public bool HasFill => !IsImage && !IsLine;

    public bool HasOutline => !IsImage;

    public bool ShowsBar => !IsNew;

    // ------------------------------------------------------------------------------------------------ geometry

    /// <summary>The object's box while it is moved or sized (for a line, the box around its ends).</summary>
    public PdfRect Bounds
    {
        get => _bounds;
        internal set
        {
            _bounds = value;
            OnGeometryChanged();
        }
    }

    /// <summary>A line's ends while it is moved or sized.</summary>
    internal (PdfPoint Start, PdfPoint End) Ends
    {
        get => _ends;
        set
        {
            _ends = value;
            _bounds = Item.WithLineEnds(value.Start, value.End).Bounds;
            OnGeometryChanged();
        }
    }

    /// <summary>The object where the drag left it.</summary>
    internal PageObject Current => IsLine ? Item.WithLineEnds(_ends.Start, _ends.End) : Item with { Bounds = _bounds };

    private double K => Page.PointsToDip;

    public double Left => _bounds.X * K;

    public double Top => _bounds.Y * K;

    public double Width => Math.Max(_bounds.Width * K, 1);

    public double Height => Math.Max(_bounds.Height * K, 1);

    /// <summary>Side of a handle square, in DIPs.</summary>
    public const double HandleSize = 9;

    internal bool Contains(Avalonia.Point point) =>
        point.X >= _bounds.X && point.X <= _bounds.Right && point.Y >= _bounds.Y && point.Y <= _bounds.Bottom;

    /// <summary>Where the handles are, in points: a line's two ends, or a box's corners and sides.</summary>
    internal IEnumerable<(string Name, PdfPoint At)> Handles()
    {
        if (IsNew || IsEditing) yield break;
        if (IsLine)
        {
            yield return ("start", _ends.Start);
            yield return ("end", _ends.End);
            yield break;
        }
        var b = _bounds;
        double cx = b.X + b.Width / 2, cy = b.Y + b.Height / 2;
        yield return ("nw", new PdfPoint(b.X, b.Y));
        yield return ("n", new PdfPoint(cx, b.Y));
        yield return ("ne", new PdfPoint(b.Right, b.Y));
        yield return ("e", new PdfPoint(b.Right, cy));
        yield return ("se", new PdfPoint(b.Right, b.Bottom));
        yield return ("s", new PdfPoint(cx, b.Bottom));
        yield return ("sw", new PdfPoint(b.X, b.Bottom));
        yield return ("w", new PdfPoint(b.X, cy));
    }

    /// <summary>The handle at <paramref name="point"/> (points), or null.</summary>
    internal string? HandleAt(Avalonia.Point point)
    {
        if (IsEditing) return null;
        var reach = (HandleSize / 2 + 3) / K;
        foreach (var (name, at) in Handles())
            if (Math.Abs(point.X - at.X) <= reach && Math.Abs(point.Y - at.Y) <= reach) return name;
        return null;
    }

    /// <summary>The format bar sits under the object, or above it (or inside) near the bottom of the page or of the screen.</summary>
    public double ToolbarLeft => Math.Max(0, Math.Min(Left, Page.Width - ToolbarWidth));

    public double ToolbarTop
    {
        get
        {
            var rows = Math.Ceiling((IsText ? 470 : 300) / ToolbarMaxWidth) + (IsText ? 1 : 0);
            var height = rows * 38 + 6;
            var below = Top + Height + 10;
            var seen = _owner.VisiblePart(Page);
            if (below + height <= seen.Bottom) return below;
            var above = Top - height - 10;
            if (above >= seen.Top) return above;
            return below + height <= Page.Height ? below : above >= 0 ? above : Math.Max(0, Top + 10);
        }
    }

    private double ToolbarWidth => Math.Min(IsText ? 470 : 300, ToolbarMaxWidth);

    /// <summary>The bar is no wider than the page; on a small page it wraps.</summary>
    public double ToolbarMaxWidth => Math.Max(140, Page.Width - 4);

    /// <summary>Raised when the frame has to be drawn again.</summary>
    public event EventHandler? GeometryChanged;

    private void OnGeometryChanged()
    {
        foreach (var name in (string[])[nameof(Bounds), nameof(Left), nameof(Top), nameof(Width), nameof(Height), nameof(ToolbarLeft),
                     nameof(ToolbarTop), nameof(ToolbarMaxWidth), nameof(EditorFontSize), nameof(EditorPadding)])
            OnPropertyChanged(name);
        GeometryChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>After a zoom: the same object in new DIPs.</summary>
    internal void Relayout() => OnGeometryChanged();

    // ------------------------------------------------------------------------------------------------ typing

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowsBar))]
    public partial bool IsEditing { get; internal set; }

    /// <summary>The text being typed in the box.</summary>
    [ObservableProperty]
    public partial string EditText { get; set; }

    /// <summary>The box grows with its text.</summary>
    partial void OnEditTextChanged(string value)
    {
        if (IsEditing) Bounds = _owner.FitText(Draft, keepHeight: false).Bounds;
    }

    /// <summary>The object with the text typed so far.</summary>
    internal PageObject Draft => Item with { Text = EditText.Replace("\r\n", "\n", StringComparison.Ordinal) };

    /// <summary>Raised when the format bar changed the text being typed.</summary>
    public event EventHandler? Restyled;

    /// <summary>A choice in the format bar while typing: shows at once, and is part of the page when typing ends.</summary>
    internal void Restyle(PageObject o)
    {
        Item = o;
        _bounds = o.Bounds;
        OnPropertyChanged(string.Empty); // everything that follows from the object
        OnGeometryChanged();
        Restyled?.Invoke(this, EventArgs.Empty);
    }

    public double EditorFontSize => Math.Max(1, Item.FontSize * K);

    public Avalonia.Thickness EditorPadding => new(PageObjectWriter.TextPadding * K + (Item.Stroke is null ? 0 : Item.StrokeWidth * K));

    /// <summary>The box's font as the screen has it (the standard PDF families by their usual look-alikes).</summary>
    public FontFamily EditorFontFamily => new(Item.FontFamily.ToUpperInvariant() switch
    {
        "HELVETICA" => "Arial, Helvetica, Liberation Sans, sans-serif",
        "TIMES" => "Times New Roman, Times, Liberation Serif, serif",
        "COURIER" => "Courier New, Courier, Liberation Mono, monospace",
        _ => Item.FontFamily + ", sans-serif",
    });

    public FontWeight EditorFontWeight => Item.Bold ? FontWeight.Bold : FontWeight.Normal;

    public FontStyle EditorFontStyle => Item.Italic ? FontStyle.Italic : FontStyle.Normal;

    public Avalonia.Media.TextAlignment EditorAlignment => Item.Alignment switch
    {
        CoreAlignment.Center => Avalonia.Media.TextAlignment.Center,
        CoreAlignment.Right => Avalonia.Media.TextAlignment.Right,
        CoreAlignment.Justify => Avalonia.Media.TextAlignment.Justify,
        _ => Avalonia.Media.TextAlignment.Left,
    };

    public IBrush EditorForeground => new SolidColorBrush(Color.FromRgb(Item.TextColor.R, Item.TextColor.G, Item.TextColor.B));

    /// <summary>The box's fill, or a colour its text can be read on.</summary>
    public IBrush EditorBackground
    {
        get
        {
            var b = TextEditorViewModel.Backdrop(Item.Fill ?? new PdfColor(255, 255, 255), Item.TextColor);
            return new SolidColorBrush(Color.FromRgb(b.R, b.G, b.B));
        }
    }

    [RelayCommand]
    private void EditTextBox() => _owner.BeginObjectText();

    [RelayCommand]
    private void FinishText() => _owner.FinishObjectText();

    // ------------------------------------------------------------------------------------------------ format bar

    private static readonly Lazy<IReadOnlyList<string>> Fonts = new(() => [.. FontCatalog.Standard, .. FontCatalog.Current.Families]);

    private static IReadOnlyList<string> AllFonts => Fonts.Value;

    public IReadOnlyList<string> FontChoices { get; }

    public static IReadOnlyList<double> FontSizes { get; } = [8, 9, 10, 11, 12, 14, 16, 18, 20, 24, 28, 36, 48, 72];

    public static IReadOnlyList<string> Alignments { get; } = [Strings.AlignLeft, Strings.AlignCenter, Strings.AlignRight, Strings.AlignJustify];

    public static IReadOnlyList<double> LineWidths { get; } = [0.5, 0.75, 1, 1.5, 2, 3, 4, 6, 8];

    public static IReadOnlyList<double> Opacities { get; } = [1, 0.75, 0.5, 0.25];

    public static IReadOnlyList<Swatch> Colors { get; } =
    [
        new(new PdfColor(0, 0, 0)), new(new PdfColor(0x59, 0x59, 0x59)), new(new PdfColor(0xA6, 0xA6, 0xA6)),
        new(new PdfColor(0xFF, 0xFF, 0xFF)), new(new PdfColor(0xC0, 0, 0)), new(new PdfColor(0xFF, 0, 0)),
        new(new PdfColor(0xFF, 0xC0, 0)), new(new PdfColor(0xFF, 0xFF, 0)), new(new PdfColor(0x92, 0xD0, 0x50)),
        new(new PdfColor(0, 0xB0, 0x50)), new(new PdfColor(0, 0xB0, 0xF0)), new(new PdfColor(0, 0x70, 0xC0)),
        new(new PdfColor(0, 0x20, 0x60)), new(new PdfColor(0x70, 0x30, 0xA0)),
        new(DocumentViewModel.ShapeFill), new(DocumentViewModel.ShapeStroke),
    ];

    /// <summary>The palette with "no colour" first (fill and outline).</summary>
    public static IReadOnlyList<Swatch> ColorsOrNone { get; } = [new Swatch(null), .. Colors];

    private void Update(Func<PageObject, PageObject> change) => _owner.UpdateObject(this, change);

    public string FontFamily
    {
        get => Item.FontFamily;
        set { if (!string.IsNullOrEmpty(value) && value != Item.FontFamily) Update(o => o with { FontFamily = value }); }
    }

    /// <summary>The size typed (or picked) in points.</summary>
    public string FontSizeText
    {
        get => Item.FontSize.ToString("0.#", CultureInfo.CurrentCulture);
        set
        {
            if (!double.TryParse(value, NumberStyles.Float, CultureInfo.CurrentCulture, out var size) &&
                !double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out size))
            {
                OnPropertyChanged();
                return;
            }
            size = Math.Clamp(Math.Round(size, 1), 4, 400);
            if (Math.Abs(size - Item.FontSize) > 1e-9) Update(o => o with { FontSize = size });
        }
    }

    public bool Bold { get => Item.Bold; set { if (value != Item.Bold) Update(o => o with { Bold = value }); } }

    public bool Italic { get => Item.Italic; set { if (value != Item.Italic) Update(o => o with { Italic = value }); } }

    public bool Underline { get => Item.Underline; set { if (value != Item.Underline) Update(o => o with { Underline = value }); } }

    public bool Strikethrough { get => Item.Strikethrough; set { if (value != Item.Strikethrough) Update(o => o with { Strikethrough = value }); } }

    public int AlignmentIndex
    {
        get => (int)Item.Alignment;
        set { if (value >= 0 && value <= 3 && value != (int)Item.Alignment) Update(o => o with { Alignment = (CoreAlignment)value }); }
    }

    public Swatch? TextSwatch
    {
        get => Colors.FirstOrDefault(s => s.Color == Item.TextColor);
        set { if (value?.Color is { } c && c != Item.TextColor) Update(o => o with { TextColor = c }); }
    }

    public Swatch? FillSwatch
    {
        get => ColorsOrNone.FirstOrDefault(s => s.Color == Item.Fill);
        set { if (value is not null && value.Color != Item.Fill) Update(o => o with { Fill = value.Color }); }
    }

    public Swatch? StrokeSwatch
    {
        get => ColorsOrNone.FirstOrDefault(s => s.Color == Item.Stroke);
        set { if (value is not null && value.Color != Item.Stroke) Update(o => o with { Stroke = value.Color }); }
    }

    public double? LineWidth
    {
        get => LineWidths.Contains(Item.StrokeWidth) ? Item.StrokeWidth : null;
        set
        {
            if (value is not { } w || Math.Abs(w - Item.StrokeWidth) < 1e-9) return;
            // A text box or shape without outline gets one in its own colour when a width is chosen.
            Update(o => o with { StrokeWidth = w, Stroke = o.Stroke ?? DocumentViewModel.ShapeStroke });
        }
    }

    public double? Opacity
    {
        get => Opacities.Contains(Item.Opacity) ? Item.Opacity : null;
        set { if (value is { } v && Math.Abs(v - Item.Opacity) > 1e-9) Update(o => o with { Opacity = v }); }
    }

    [RelayCommand]
    private void Delete() => _owner.DeleteObjectCommand.Execute(null);

    [RelayCommand]
    private void Duplicate() => _owner.DuplicateObjectCommand.Execute(null);

    [RelayCommand]
    private void Front() => _owner.BringToFrontCommand.Execute(null);

    [RelayCommand]
    private void Back() => _owner.SendToBackCommand.Execute(null);

    [RelayCommand]
    private Task RemoveBackground() => _owner.RemoveBackgroundCommand.ExecuteAsync(null);
}
