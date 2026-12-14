// Copyright (C) 2026 Leo R Widodo
// SPDX-License-Identifier: AGPL-3.0-or-later

using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using SalPDF.Engine;
using SalPDF.UI.ViewModels;

namespace SalPDF.UI.Views;

/// <summary>
/// The frame of the selected object over its page: a dashed box (or line) with square handles at its corners and sides
/// (a line's at its ends), drawn where the object is while it is moved or sized. Draws only; the viewer finds the
/// handles itself (<see cref="ObjectSelectionViewModel.HandleAt"/>).
/// </summary>
public sealed class ObjectFrame : Control
{
    public static readonly StyledProperty<ObjectSelectionViewModel?> SelectionProperty =
        AvaloniaProperty.Register<ObjectFrame, ObjectSelectionViewModel?>(nameof(Selection));

    private static readonly IBrush Accent = new SolidColorBrush(Color.FromRgb(0x1E, 0x6F, 0xD9));
    private static readonly Pen Dashed = new(Accent, 1.2, new DashStyle([4, 3], 0));
    private static readonly Pen Solid = new(Accent, 1.2);

    public ObjectFrame()
    {
        IsHitTestVisible = false;
    }

    public ObjectSelectionViewModel? Selection
    {
        get => GetValue(SelectionProperty);
        set => SetValue(SelectionProperty, value);
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property != SelectionProperty) return;
        if (change.OldValue is ObjectSelectionViewModel old) old.GeometryChanged -= OnGeometryChanged;
        if (change.NewValue is ObjectSelectionViewModel now) now.GeometryChanged += OnGeometryChanged;
        InvalidateVisual();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        if (Selection is { } s) s.GeometryChanged -= OnGeometryChanged;
        base.OnDetachedFromVisualTree(e);
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        if (Selection is { } s)
        {
            s.GeometryChanged -= OnGeometryChanged;
            s.GeometryChanged += OnGeometryChanged;
        }
    }

    private void OnGeometryChanged(object? sender, EventArgs e) => InvalidateVisual();

    public override void Render(DrawingContext context)
    {
        if (Selection is not { } s) return;
        var k = s.Page.PointsToDip;
        Point At(PdfPoint p) => new(p.X * k, p.Y * k);
        if (s.IsLine)
        {
            context.DrawLine(Dashed, At(s.Ends.Start), At(s.Ends.End));
        }
        else
        {
            var b = s.Bounds;
            context.DrawRectangle(null, Dashed, new Rect(b.X * k, b.Y * k, Math.Max(b.Width * k, 1), Math.Max(b.Height * k, 1)));
        }
        const double half = ObjectSelectionViewModel.HandleSize / 2;
        foreach (var (_, at) in s.Handles())
        {
            var c = At(at);
            context.DrawRectangle(Brushes.White, Solid, new Rect(c.X - half, c.Y - half, half * 2, half * 2));
        }
    }
}
