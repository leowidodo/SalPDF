// Copyright (C) 2026 Leo R Widodo
// SPDX-License-Identifier: AGPL-3.0-or-later

using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;

namespace SalPDF.UI.Views;

/// <summary>Fills a list of rectangles (text selection, search hits) over a page; never takes the mouse.</summary>
public sealed class RectsOverlay : Control
{
    public static readonly StyledProperty<IReadOnlyList<Rect>?> RectsProperty =
        AvaloniaProperty.Register<RectsOverlay, IReadOnlyList<Rect>?>(nameof(Rects));

    public static readonly StyledProperty<IBrush?> FillProperty =
        AvaloniaProperty.Register<RectsOverlay, IBrush?>(nameof(Fill));

    static RectsOverlay()
    {
        AffectsRender<RectsOverlay>(RectsProperty, FillProperty);
        IsHitTestVisibleProperty.OverrideDefaultValue<RectsOverlay>(false);
    }

    public IReadOnlyList<Rect>? Rects
    {
        get => GetValue(RectsProperty);
        set => SetValue(RectsProperty, value);
    }

    public IBrush? Fill
    {
        get => GetValue(FillProperty);
        set => SetValue(FillProperty, value);
    }

    public override void Render(DrawingContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        if (Rects is not { Count: > 0 } rects || Fill is not { } fill) return;
        foreach (var rect in rects) context.FillRectangle(fill, rect.Inflate(new Thickness(1, 1)));
    }
}
