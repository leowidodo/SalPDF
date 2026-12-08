// Copyright (C) 2026 Leo R Widodo
// SPDX-License-Identifier: AGPL-3.0-or-later

using Avalonia.Media;
using Avalonia.Media.Imaging;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using SalPDF.Engine;
using SalPDF.UI.Services;

namespace SalPDF.UI.ViewModels;

/// <summary>A piece of a page on the area tool's clipboard: its pixels and the rectangle (points) it was copied from.</summary>
public sealed record AreaPiece(PdfBitmap Pixels, PdfRect Area);

/// <summary>
/// The area tool's selection on a page, like a photo editor's marquee: a rectangle to copy, cut, erase or paste into,
/// or a floating piece (pasted, or lifted to be moved) that can be dragged and sized until it is applied.
/// Positions in points of the page; the <c>Left</c>/<c>Top</c>/... properties give them in DIPs for the view.
/// </summary>
public sealed partial class AreaSelectionViewModel : ObservableObject
{
    private readonly DocumentViewModel _owner;

    internal AreaSelectionViewModel(DocumentViewModel owner, PageViewModel page, PdfRect area)
    {
        _owner = owner;
        Page = page;
        Area = area;
    }

    public PageViewModel Page { get; }

    /// <summary>The selected rectangle; for a floating piece, where it will be put.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Left), nameof(Top), nameof(Width), nameof(Height), nameof(HandleLeft), nameof(HandleTop),
        nameof(ToolbarLeft), nameof(ToolbarTop))]
    public partial PdfRect Area { get; internal set; }

    /// <summary>The floating piece's pixels, or null for a plain selection.</summary>
    public PdfBitmap? Piece { get; private set; }

    /// <summary>The floating piece as shown over the page.</summary>
    [ObservableProperty]
    public partial Bitmap? PieceImage { get; private set; }

    public bool IsFloating => Piece is not null;

    public bool IsPlain => Piece is null;

    /// <summary>Where a piece being moved was lifted from (erased when it is applied); null for a pasted piece.</summary>
    internal PdfRect? LiftedFrom { get; private set; }

    /// <summary>The colour the place a moved piece leaves is filled with.</summary>
    internal PdfColor LiftedFill { get; private set; }

    /// <summary>A moved piece's old place, shown already filled while the piece floats.</summary>
    public bool HasHole => LiftedFrom is not null;

    public double HoleLeft => (LiftedFrom?.X ?? 0) * K;

    public double HoleTop => (LiftedFrom?.Y ?? 0) * K;

    public double HoleWidth => (LiftedFrom?.Width ?? 0) * K;

    public double HoleHeight => (LiftedFrom?.Height ?? 0) * K;

    public IBrush HoleBrush => new SolidColorBrush(Color.FromRgb(LiftedFill.R, LiftedFill.G, LiftedFill.B));

    /// <summary>True while the content of the selection is being taken up to move it.</summary>
    internal bool IsLifting { get; set; }

    private double K => Page.PointsToDip;

    public double Left => Area.X * K;

    public double Top => Area.Y * K;

    public double Width => Area.Width * K;

    public double Height => Area.Height * K;

    /// <summary>The square at the bottom-right corner that sizes a floating piece.</summary>
    public double HandleLeft => Left + Width - HandleSize / 2;

    public double HandleTop => Top + Height - HandleSize / 2;

    public const double HandleSize = 10;

    /// <summary>The tool bar sits under the selection, or above it (or inside) near the bottom of the page.</summary>
    public double ToolbarLeft => Math.Max(0, Math.Min(Left, Page.Width - ToolbarWidth));

    public double ToolbarTop
    {
        get
        {
            var below = Top + Height + 8;
            if (below + ToolbarHeight <= Page.Height) return below;
            var above = Top - ToolbarHeight - 8;
            return above >= 0 ? above : Math.Max(0, Top + 8);
        }
    }

    private const double ToolbarWidth = 230, ToolbarHeight = 40;

    /// <summary>Makes this a floating <paramref name="piece"/> over <paramref name="area"/>; <paramref name="liftedFrom"/>
    /// when the piece is moved from that rectangle, filled with <paramref name="fill"/>.</summary>
    internal void Float(PdfBitmap piece, PdfRect area, PdfRect? liftedFrom = null, PdfColor fill = default)
    {
        Piece = piece;
        LiftedFrom = liftedFrom;
        LiftedFill = fill;
        IsLifting = false;
        PieceImage = BitmapConvert.ToAvalonia(piece);
        Area = area;
        OnPropertyChanged(nameof(IsFloating));
        OnPropertyChanged(nameof(IsPlain));
        OnHoleChanged();
    }

    /// <summary>After a zoom: the same rectangles in new DIPs.</summary>
    internal void Relayout()
    {
        OnPropertyChanged(nameof(Area));
        OnHoleChanged();
    }

    private void OnHoleChanged()
    {
        foreach (var name in (string[])[nameof(HasHole), nameof(HoleLeft), nameof(HoleTop), nameof(HoleWidth), nameof(HoleHeight), nameof(HoleBrush)])
            OnPropertyChanged(name);
    }

    [RelayCommand]
    private Task Copy() => _owner.CopyAreaAsync();

    [RelayCommand]
    private Task Cut() => _owner.CutAreaAsync();

    [RelayCommand]
    private Task Erase() => _owner.EraseAreaAsync();

    [RelayCommand]
    private Task Paste() => _owner.PasteAreaAsync();

    [RelayCommand]
    private void Apply() => _owner.ApplyArea();

    [RelayCommand]
    private void Cancel() => _owner.CancelArea();
}
