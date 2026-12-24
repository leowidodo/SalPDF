// Copyright (C) 2026 SalSoftware
// SPDX-License-Identifier: AGPL-3.0-or-later

using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Media.Immutable;
using SalPDF.Core.Printing;
using SalPDF.Engine;

namespace SalPDF.UI.Views;

/// <summary>A sheet of paper with the page where it will be printed; what falls off the paper is not shown.</summary>
public sealed class PrintPreview : Control
{
    public static readonly StyledProperty<PaperInfo?> PaperProperty = AvaloniaProperty.Register<PrintPreview, PaperInfo?>(nameof(Paper));
    public static readonly StyledProperty<PdfRect> AreaProperty = AvaloniaProperty.Register<PrintPreview, PdfRect>(nameof(Area));
    public static readonly StyledProperty<IImage?> PageProperty = AvaloniaProperty.Register<PrintPreview, IImage?>(nameof(Page));
    public static readonly StyledProperty<bool> ShowPrintableProperty = AvaloniaProperty.Register<PrintPreview, bool>(nameof(ShowPrintable));

    private static readonly IPen s_edge = new ImmutablePen(new ImmutableSolidColorBrush(Color.Parse("#9AA0A6")));
    private static readonly IPen s_printable = new ImmutablePen(new ImmutableSolidColorBrush(Color.Parse("#D9480F")), 1, new ImmutableDashStyle([4, 3], 0));
    private static readonly IBrush s_shadow = new ImmutableSolidColorBrush(Colors.Black, 0.14);

    static PrintPreview() => AffectsRender<PrintPreview>(PaperProperty, AreaProperty, PageProperty, ShowPrintableProperty);

    public PaperInfo? Paper { get => GetValue(PaperProperty); set => SetValue(PaperProperty, value); }

    /// <summary>The page's place on the paper, in points.</summary>
    public PdfRect Area { get => GetValue(AreaProperty); set => SetValue(AreaProperty, value); }

    public IImage? Page { get => GetValue(PageProperty); set => SetValue(PageProperty, value); }

    /// <summary>Draws the edge of what the printer can print on.</summary>
    public bool ShowPrintable { get => GetValue(ShowPrintableProperty); set => SetValue(ShowPrintableProperty, value); }

    public override void Render(DrawingContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        if (Paper is not { Width: > 0, Height: > 0 } paper) return;
        const double Margin = 6;
        var scale = Math.Min((Bounds.Width - 2 * Margin) / paper.Width, (Bounds.Height - 2 * Margin) / paper.Height);
        if (scale <= 0) return;
        var sheet = new Rect((Bounds.Width - paper.Width * scale) / 2, (Bounds.Height - paper.Height * scale) / 2, paper.Width * scale, paper.Height * scale);
        Rect OnSheet(PdfRect r) => new(sheet.X + r.X * scale, sheet.Y + r.Y * scale, r.Width * scale, r.Height * scale);

        context.FillRectangle(s_shadow, sheet.Translate(new Vector(2, 2)));
        context.FillRectangle(Brushes.White, sheet);
        if (Page is { } page)
        {
            using (context.PushClip(sheet))
            using (context.PushRenderOptions(new RenderOptions { BitmapInterpolationMode = Avalonia.Media.Imaging.BitmapInterpolationMode.HighQuality }))
                context.DrawImage(page, OnSheet(Area));
        }
        if (ShowPrintable && (paper.Printable.Width < paper.Width - 1 || paper.Printable.Height < paper.Height - 1))
            context.DrawRectangle(s_printable, OnSheet(paper.Printable));
        context.DrawRectangle(s_edge, sheet);
    }
}
