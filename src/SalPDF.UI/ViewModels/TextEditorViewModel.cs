// Copyright (C) 2026 SalSoftware
// SPDX-License-Identifier: AGPL-3.0-or-later

using System.Globalization;
using Avalonia.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using SalPDF.Core.Editing;
using SalPDF.Core.Viewing;
using SalPDF.Engine;
using SalPDF.UI.Resources;

namespace SalPDF.UI.ViewModels;

/// <summary>
/// The inline text editor over a page (0.28 InlineTextEditor): the replacement text, font family, size, bold, italic,
/// alignment and a nudge in 1-point steps; Finish applies it as a <see cref="TextEdit"/> of the session.
/// </summary>
public sealed partial class TextEditorViewModel : ObservableObject
{
    private readonly DocumentViewModel _owner;
    private readonly double? _pitch;

    internal TextEditorViewModel(DocumentViewModel owner, PageViewModel page, TextEdit start, int? replace, PdfColor? paper = null)
    {
        _owner = owner;
        Page = page;
        Start = start;
        Replace = replace;
        Paper = Backdrop(paper ?? start.Background, start.Color);
        _pitch = TextEditor.LinePitch(start);
        Text = start.Text;
        FontSize = start.FontSize;
        FontIndex = (int)start.Font;
        OriginalFamily = start.OriginalFont is { } original ? FontNames.Family(original) : null;
        FontChoices = OriginalFamily is null ? Fonts : [string.Format(CultureInfo.CurrentCulture, Strings.FontOriginal, OriginalFamily), .. Fonts];
        FontChoice = OriginalFamily is null ? FontIndex : 0;
        Bold = start.Style.HasFlag(TextStyle.Bold);
        Italic = start.Style.HasFlag(TextStyle.Italic);
        AlignmentIndex = (int)start.Alignment;
        OffsetX = start.OffsetX;
        OffsetY = start.OffsetY;
    }

    public PageViewModel Page { get; }

    /// <summary>The edit as it was when the editor opened (the run's own look, or an earlier edit being changed).</summary>
    public TextEdit Start { get; }

    /// <summary>Index of the page's edit being changed, or null for a new edit.</summary>
    public int? Replace { get; }

    public bool IsScan => Start.IsScan;

    public static IReadOnlyList<string> Fonts { get; } = [Strings.FontSans, Strings.FontSerif, Strings.FontMono];

    /// <summary>The family of the original text's font ("Calibri"), or null when there is none to keep.</summary>
    public string? OriginalFamily { get; }

    /// <summary>The font box: the original font first when there is one, then the standard faces.</summary>
    public IReadOnlyList<string> FontChoices { get; }

    /// <summary>Selected entry of <see cref="FontChoices"/>.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(FontFamily), nameof(UsesOriginalFont))]
    public partial int FontChoice { get; set; }

    partial void OnFontChoiceChanged(int value)
    {
        if (!UsesOriginalFont) FontIndex = Math.Clamp(value - (OriginalFamily is null ? 0 : 1), 0, 2);
    }

    /// <summary>
    /// The new text keeps the original font (saved in it when the page's copy of the font has every character): the
    /// original entry is selected and bold/italic were not changed, which the font itself cannot do.
    /// </summary>
    public bool UsesOriginalFont => OriginalFamily is not null && FontChoice == 0 &&
        Bold == Start.Style.HasFlag(TextStyle.Bold) && Italic == Start.Style.HasFlag(TextStyle.Italic);

    public static IReadOnlyList<string> Alignments { get; } = [Strings.AlignLeft, Strings.AlignCenter, Strings.AlignRight];

    public static IReadOnlyList<double> Sizes { get; } = [8, 9, 10, 11, 12, 14, 16, 18, 24, 36];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(EditorHeight), nameof(EditorWidth), nameof(ToolbarLeft), nameof(ToolbarTop))]
    public partial string Text { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(FontSizeDip), nameof(EditorHeight), nameof(EditorWidth), nameof(Top), nameof(ToolbarTop), nameof(ToolbarLeft), nameof(FontSizeText), nameof(LineHeightDip))]
    public partial double FontSize { get; set; }

    /// <summary>Size typed in the editable box (invariant or local decimal), clamped to 4–144 pt like 0.28.</summary>
    public string FontSizeText
    {
        get => FontSize.ToString("0.#", CultureInfo.CurrentCulture);
        set
        {
            if (double.TryParse(value, NumberStyles.Number, CultureInfo.CurrentCulture, out var size) ||
                double.TryParse(value, NumberStyles.Number, CultureInfo.InvariantCulture, out size))
                FontSize = Math.Clamp(size, 4, 144);
        }
    }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(FontFamily))]
    public partial int FontIndex { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(FontWeight), nameof(UsesOriginalFont), nameof(FontFamily))]
    public partial bool Bold { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(FontStyle), nameof(UsesOriginalFont), nameof(FontFamily))]
    public partial bool Italic { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(TextAlignment))]
    public partial int AlignmentIndex { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Left), nameof(ToolbarLeft), nameof(ToolbarTop))]
    public partial double OffsetX { get; private set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Top), nameof(ToolbarLeft), nameof(ToolbarTop))]
    public partial double OffsetY { get; private set; }

    // ------------------------------------------------------------- placement on the page (DIPs)

    private double K => Page.PointsToDip;

    /// <summary>
    /// Which way the text runs (<see cref="TextEdit.Direction"/>): the layer with the text box is turned by it, so the text is
    /// typed as it stands on the page. <see cref="Left"/>, <see cref="Top"/> and the box's size are on that layer.
    /// </summary>
    public double Direction => Start.Direction;

    private bool IsSideways => Start.Direction is 90 or 270;

    /// <summary>Size of the turned layer: once turned it covers the page.</summary>
    public double LayerWidth => IsSideways ? Page.Height : Page.Width;

    public double LayerHeight => IsSideways ? Page.Width : Page.Height;

    /// <summary>The text box as it lies on the page.</summary>
    private PdfRect OnPage => PageGeometry.Rotate(new PdfRect(Left, Top, EditorWidth * Stretch, EditorHeight), new PdfSize(LayerWidth, LayerHeight), Start.Direction);

    public double Left => (Start.Area.X + OffsetX) * K - 2;

    /// <summary>The first baseline sits about 0.8 em below the top of a line of text.</summary>
    public double Top => (Start.Baseline - FontSize * 0.9 + OffsetY) * K - 2;

    /// <summary>Widening of the letters (<see cref="TextEdit.Stretch"/>): the text box is drawn that much wider.</summary>
    public double Stretch => Start.Stretch;

    /// <summary>Width of the text box before it is widened by <see cref="Stretch"/>.</summary>
    public double EditorWidth => Math.Max(Start.Area.Width * K / Stretch, (Text.Split('\n').Max(l => l.Length) + 2) * FontSize * 0.55 * K) + 6;

    public double EditorHeight => (Text.Split('\n').Length * Pitch + FontSize * 0.4) * K + 6;

    /// <summary>Distance between lines (points): that of the original lines when several were marked.</summary>
    private double Pitch => _pitch is { } p && FontSize <= p * 1.05 ? p : FontSize * TextEdit.LineSpacing;

    /// <summary>Line height of the text box (DIPs); its own for a single line.</summary>
    public double LineHeightDip => _pitch is null ? double.NaN : Pitch * K;

    /// <summary>Height the format bar needs (DIPs), to keep it on the page.</summary>
    internal const double ToolbarHeight = 40;

    /// <summary>Where the format bar goes: under the text box, or above it near the bottom of the page.</summary>
    public double ToolbarTop => OnPage is var box && box.Bottom + 6 + ToolbarHeight <= Page.Height ? box.Bottom + 6 : Math.Max(0, box.Y - ToolbarHeight - 6);

    /// <summary>The bar's left edge, pulled back so its right end stays on the page where there is room.</summary>
    public double ToolbarLeft => Math.Max(0, Math.Min(OnPage.X, Page.Width - 620));

    public double FontSizeDip => FontSize * K;

    /// <summary>The original font's family when it is kept (falling back to the closest standard face if the system
    /// does not have it), otherwise the chosen standard face.</summary>
    public FontFamily FontFamily => new(UsesOriginalFont
        ? $"{OriginalFamily}, {FontNames.RawFamily(Start.OriginalFont!)}, {StandardFamily}"
        : StandardFamily);

    private string StandardFamily => StandardFamilies(FontIndex);

    /// <summary>What a font of the page is drawn with here: the same one when it is installed, else the closest standard face.</summary>
    internal static FontFamily FamilyOf(string fontName, StandardFont standard) => new(fontName.Length == 0
        ? StandardFamilies((int)standard)
        : $"{FontNames.Family(fontName)}, {FontNames.RawFamily(fontName)}, {StandardFamilies((int)standard)}");

    private static string StandardFamilies(int index) => index switch
    {
        1 => "Times New Roman, Liberation Serif, Tinos, serif",
        2 => "Courier New, Liberation Mono, Cousine, monospace",
        _ => "Arial, Helvetica, Liberation Sans, Arimo, sans-serif",
    };

    public FontWeight FontWeight => Bold ? FontWeight.Bold : FontWeight.Normal;

    public FontStyle FontStyle => Italic ? FontStyle.Italic : FontStyle.Normal;

    public Avalonia.Media.TextAlignment TextAlignment => AlignmentIndex switch
    {
        1 => Avalonia.Media.TextAlignment.Center,
        2 => Avalonia.Media.TextAlignment.Right,
        _ => Avalonia.Media.TextAlignment.Left,
    };

    public IBrush Foreground => new SolidColorBrush(Color.FromRgb(Start.Color.R, Start.Color.G, Start.Color.B));

    /// <summary>What the text is typed on: the colour of the page there, unless the text could not be read on it.</summary>
    public PdfColor Paper { get; }

    public IBrush Background => new SolidColorBrush(Color.FromRgb(Paper.R, Paper.G, Paper.B));

    /// <summary>
    /// <paramref name="paper"/> when <paramref name="text"/> can be read on it, otherwise white or dark grey: text in (nearly)
    /// the colour of the page, or of a box the editor does not show, must never be invisible while it is edited.
    /// </summary>
    internal static PdfColor Backdrop(PdfColor paper, PdfColor text)
    {
        if (Contrast(paper, text) >= 2) return paper;
        var (white, dark) = (new PdfColor(255, 255, 255), new PdfColor(45, 45, 48));
        return Contrast(white, text) >= Contrast(dark, text) ? white : dark;
    }

    /// <summary>Contrast ratio of two colours as WCAG defines it: 1 (the same) to 21 (black on white).</summary>
    internal static double Contrast(PdfColor a, PdfColor b)
    {
        static double Channel(byte v) => v / 255.0 is var c && c <= 0.04045 ? c / 12.92 : Math.Pow((c + 0.055) / 1.055, 2.4);
        static double Luminance(PdfColor c) => 0.2126 * Channel(c.R) + 0.7152 * Channel(c.G) + 0.0722 * Channel(c.B);
        var (x, y) = (Luminance(a), Luminance(b));
        return (Math.Max(x, y) + 0.05) / (Math.Min(x, y) + 0.05);
    }

    /// <summary>Called by the page after a zoom change.</summary>
    internal void Relayout()
    {
        OnPropertyChanged(nameof(LayerWidth));
        OnPropertyChanged(nameof(LayerHeight));
        OnPropertyChanged(nameof(Left));
        OnPropertyChanged(nameof(Top));
        OnPropertyChanged(nameof(EditorWidth));
        OnPropertyChanged(nameof(EditorHeight));
        OnPropertyChanged(nameof(ToolbarTop));
        OnPropertyChanged(nameof(ToolbarLeft));
        OnPropertyChanged(nameof(FontSizeDip));
        OnPropertyChanged(nameof(LineHeightDip));
    }

    /// <summary>The edit to record: the original area and look, with what was changed in the editor.</summary>
    public TextEdit Build()
    {
        var style = (Bold ? TextStyle.Bold : TextStyle.None) | (Italic ? TextStyle.Italic : TextStyle.None);
        return Start with
        {
            Text = Text.Replace("\r\n", "\n", StringComparison.Ordinal).TrimEnd('\n'),
            FontSize = FontSize,
            Font = (StandardFont)Math.Clamp(FontIndex, 0, 2),
            OriginalFont = UsesOriginalFont ? Start.OriginalFont : null,
            Style = style,
            KeepsLook = KeepsLook,
            Alignment = (Core.Editing.TextAlignment)Math.Clamp(AlignmentIndex, 0, 2),
            OffsetX = OffsetX,
            OffsetY = OffsetY,
        };
    }

    /// <summary>Only the words were changed, not how they look (<see cref="TextEdit.KeepsLook"/>).</summary>
    private bool KeepsLook => Start.KeepsLook && FontSize == Start.FontSize && AlignmentIndex == (int)Start.Alignment &&
        OffsetX == Start.OffsetX && OffsetY == Start.OffsetY && Bold == Start.Style.HasFlag(TextStyle.Bold) &&
        Italic == Start.Style.HasFlag(TextStyle.Italic) && (OriginalFamily is null ? FontIndex == (int)Start.Font : UsesOriginalFont);

    [RelayCommand]
    private void Finish() => _owner.CommitTextEdit(this);

    [RelayCommand]
    private void Cancel() => _owner.CancelTextEdit();

    [RelayCommand]
    private void Nudge(string? direction)
    {
        var (dx, dy) = direction switch { "left" => (-1, 0), "right" => (1, 0), "up" => (0, -1), "down" => (0, 1), _ => (0, 0) };
        // As seen on the page, also for text that does not run from left to right.
        var (x, y) = Start.Direction switch { 90 => (dy, -dx), 180 => (-dx, -dy), 270 => (-dy, dx), _ => (dx, dy) };
        OffsetX += x;
        OffsetY += y;
    }
}
