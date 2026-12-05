// Copyright (C) 2026 Leo R Widodo
// SPDX-License-Identifier: AGPL-3.0-or-later

using System.Globalization;
using Avalonia.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using SalPDF.Core.Editing;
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

    internal TextEditorViewModel(DocumentViewModel owner, PageViewModel page, TextEdit start, int? replace)
    {
        _owner = owner;
        Page = page;
        Start = start;
        Replace = replace;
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
    [NotifyPropertyChangedFor(nameof(EditorHeight), nameof(EditorWidth))]
    public partial string Text { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(FontSizeDip), nameof(EditorHeight), nameof(EditorWidth), nameof(Top), nameof(ToolbarTop), nameof(FontSizeText))]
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
    [NotifyPropertyChangedFor(nameof(Left), nameof(ToolbarLeft))]
    public partial double OffsetX { get; private set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Top))]
    public partial double OffsetY { get; private set; }

    // ------------------------------------------------------------- placement on the page (DIPs)

    private double K => Page.PointsToDip;

    public double Left => (Start.Area.X + OffsetX) * K - 2;

    /// <summary>The first baseline sits about 0.8 em below the top of a line of text.</summary>
    public double Top => (Start.Baseline - FontSize * 0.9 + OffsetY) * K - 2;

    public double EditorWidth => Math.Max(Start.Area.Width * K, (Text.Split('\n').Max(l => l.Length) + 2) * FontSize * 0.55 * K) + 6;

    public double EditorHeight => (Text.Split('\n').Length * FontSize * TextEdit.LineSpacing + FontSize * 0.4) * K + 6;

    /// <summary>Height the format bar needs (DIPs), to keep it on the page.</summary>
    internal const double ToolbarHeight = 40;

    /// <summary>Where the format bar goes: under the text box, or above it near the bottom of the page.</summary>
    public double ToolbarTop =>
        Top + EditorHeight + 6 + ToolbarHeight <= Page.Height ? Top + EditorHeight + 6 : Math.Max(0, Top - ToolbarHeight - 6);

    /// <summary>The bar's left edge, pulled back so its right end stays on the page where there is room.</summary>
    public double ToolbarLeft => Math.Max(0, Math.Min(Left, Page.Width - 620));

    public double FontSizeDip => FontSize * K;

    /// <summary>The original font's family when it is kept (falling back to the closest standard face if the system
    /// does not have it), otherwise the chosen standard face.</summary>
    public FontFamily FontFamily => new(UsesOriginalFont
        ? $"{OriginalFamily}, {FontNames.RawFamily(Start.OriginalFont!)}, {StandardFamily}"
        : StandardFamily);

    private string StandardFamily => FontIndex switch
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

    public IBrush Background => new SolidColorBrush(Color.FromRgb(Start.Background.R, Start.Background.G, Start.Background.B));

    /// <summary>Called by the page after a zoom change.</summary>
    internal void Relayout()
    {
        OnPropertyChanged(nameof(Left));
        OnPropertyChanged(nameof(Top));
        OnPropertyChanged(nameof(EditorWidth));
        OnPropertyChanged(nameof(EditorHeight));
        OnPropertyChanged(nameof(ToolbarTop));
        OnPropertyChanged(nameof(ToolbarLeft));
        OnPropertyChanged(nameof(FontSizeDip));
    }

    partial void OnTextChanged(string value) => OnPropertyChanged(nameof(ToolbarTop));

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
            Alignment = (Core.Editing.TextAlignment)Math.Clamp(AlignmentIndex, 0, 2),
            OffsetX = OffsetX,
            OffsetY = OffsetY,
        };
    }

    [RelayCommand]
    private void Finish() => _owner.CommitTextEdit(this);

    [RelayCommand]
    private void Cancel() => _owner.CancelTextEdit();

    [RelayCommand]
    private void Nudge(string? direction)
    {
        switch (direction)
        {
            case "left": OffsetX -= 1; break;
            case "right": OffsetX += 1; break;
            case "up": OffsetY -= 1; break;
            case "down": OffsetY += 1; break;
        }
        OnPropertyChanged(nameof(ToolbarTop));
    }
}
