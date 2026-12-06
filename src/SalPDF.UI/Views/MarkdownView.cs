// Copyright (C) 2026 Leo R Widodo
// SPDX-License-Identifier: AGPL-3.0-or-later

using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Layout;
using Avalonia.Media;
using SalPDF.UI.Text;

namespace SalPDF.UI.Views;

/// <summary>
/// Shows a Markdown answer of the AI assistant as formatted text: headings, paragraphs, bullet and numbered lists,
/// tables, code, quotes and rules, with bold, italic, code and link styling inside them. Text stays selectable.
/// </summary>
public sealed class MarkdownView : StackPanel
{
    public static readonly StyledProperty<string?> MarkdownProperty =
        AvaloniaProperty.Register<MarkdownView, string?>(nameof(Markdown));

    private static readonly FontFamily Mono = new("Cascadia Mono, Consolas, Menlo, DejaVu Sans Mono, Liberation Mono, monospace");

    private const double BodySize = 13;
    private const double LineHeight = 19.5;

    public MarkdownView()
    {
        Spacing = 8;
    }

    public string? Markdown
    {
        get => GetValue(MarkdownProperty);
        set => SetValue(MarkdownProperty, value);
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == MarkdownProperty) Build();
    }

    private void Build()
    {
        Children.Clear();
        var blocks = Text.Markdown.Parse(Markdown);
        for (var i = 0; i < blocks.Count; i++)
        {
            var control = Render(blocks[i]);
            // A heading after other text gets more room above it than below, so it introduces what follows.
            if (blocks[i] is MarkdownHeading && i > 0) control.Margin = new Thickness(0, 6, 0, 0);
            Children.Add(control);
        }
    }

    private Control Render(MarkdownBlock block) => block switch
    {
        MarkdownHeading heading => Heading(heading),
        MarkdownParagraph paragraph => Paragraph(paragraph.Text),
        MarkdownList list => List(list),
        MarkdownCode code => Code(code),
        MarkdownQuote quote => Quote(quote),
        MarkdownTable table => Table(table),
        _ => Rule(),
    };

    private SelectableTextBlock Heading(MarkdownHeading heading)
    {
        var block = TextBlockOf(heading.Text);
        (block.FontSize, block.FontWeight) = heading.Level switch
        {
            1 => (17.0, FontWeight.Bold),
            2 => (15.5, FontWeight.SemiBold),
            3 => (14.0, FontWeight.SemiBold),
            _ => (BodySize, FontWeight.SemiBold),
        };
        block.LineHeight = double.NaN;
        block.Classes.Add("heading");
        return block;
    }

    private SelectableTextBlock Paragraph(string text) => TextBlockOf(text);

    /// <summary>Each item on its own row: the marker in a fixed column, nested items indented with their marker.</summary>
    private StackPanel List(MarkdownList list)
    {
        var panel = new StackPanel { Spacing = 4 };
        // Numbers line up on their dot: the marker column is as wide as the widest number of the list.
        var numberWidth = list.Items.Any(i => i.Number is { Length: > 2 }) ? 24 : 16;
        foreach (var item in list.Items)
        {
            var row = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*"), Margin = new Thickness(4 + item.Level * 18, 0, 0, 0) };
            var marker = new TextBlock
            {
                Text = item.Number ?? (item.Level % 3) switch { 0 => "•", 1 => "◦", _ => "▪" },
                FontSize = BodySize,
                LineHeight = LineHeight,
                FontWeight = item.Number is null ? FontWeight.Bold : FontWeight.Normal,
                TextAlignment = TextAlignment.Right,
                Width = item.Number is null ? 10 : numberWidth,
                Margin = new Thickness(0, 0, 8, 0),
            };
            marker.Bind(TextBlock.ForegroundProperty, this.GetResourceObservable("MutedTextBrush"));
            var text = TextBlockOf(item.Text);
            Grid.SetColumn(text, 1);
            row.Children.Add(marker);
            row.Children.Add(text);
            panel.Children.Add(row);
        }
        return panel;
    }

    private Border Code(MarkdownCode code)
    {
        var text = new SelectableTextBlock
        {
            Text = code.Text,
            FontFamily = Mono,
            FontSize = 12,
            TextWrapping = TextWrapping.NoWrap,
        };
        var border = new Border
        {
            CornerRadius = new CornerRadius(6),
            BorderThickness = new Thickness(1),
            Padding = new Thickness(10, 8),
            Child = new ScrollViewer
            {
                HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Auto,
                VerticalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled,
                Content = text,
            },
        };
        border.Bind(Border.BackgroundProperty, this.GetResourceObservable("CodeBackgroundBrush"));
        border.Bind(Border.BorderBrushProperty, this.GetResourceObservable("HairlineBrush"));
        return border;
    }

    private Border Quote(MarkdownQuote quote)
    {
        var inner = new MarkdownView();
        inner.Bind(TextElement.ForegroundProperty, this.GetResourceObservable("MutedTextBrush"));
        foreach (var block in quote.Blocks) inner.Children.Add(inner.Render(block));
        var border = new Border { BorderThickness = new Thickness(3, 0, 0, 0), Padding = new Thickness(10, 2, 0, 2), Child = inner };
        border.Bind(Border.BorderBrushProperty, this.GetResourceObservable("HairlineBrush"));
        return border;
    }

    private Border Rule()
    {
        var rule = new Border { Height = 1, Margin = new Thickness(0, 4) };
        rule.Bind(Border.BackgroundProperty, this.GetResourceObservable("HairlineBrush"));
        return rule;
    }

    /// <summary>A table with a shaded header and hairlines between rows; wide tables scroll sideways in the narrow panel.</summary>
    private Border Table(MarkdownTable table)
    {
        var columns = table.Header.Count;
        var grid = new Grid();
        for (var c = 0; c < columns; c++) grid.ColumnDefinitions.Add(new ColumnDefinition(GridLength.Auto));
        var rows = new List<IReadOnlyList<string>> { table.Header };
        rows.AddRange(table.Rows);
        for (var r = 0; r < rows.Count; r++)
        {
            grid.RowDefinitions.Add(new RowDefinition(GridLength.Auto));
            for (var c = 0; c < columns; c++)
            {
                var text = TextBlockOf(rows[r][c]);
                text.MaxWidth = 240;
                text.FontSize = 12.5;
                text.LineHeight = double.NaN;
                text.TextAlignment = table.Align[c] switch
                {
                    MarkdownAlign.Center => TextAlignment.Center,
                    MarkdownAlign.Right => TextAlignment.Right,
                    _ => TextAlignment.Left,
                };
                if (r == 0) text.FontWeight = FontWeight.SemiBold;
                var cell = new Border
                {
                    Padding = new Thickness(9, 6),
                    BorderThickness = new Thickness(0, 0, c < columns - 1 ? 1 : 0, r < rows.Count - 1 ? 1 : 0),
                    Child = text,
                };
                cell.Bind(Border.BorderBrushProperty, this.GetResourceObservable("HairlineBrush"));
                if (r == 0) cell.Bind(Border.BackgroundProperty, this.GetResourceObservable("CodeBackgroundBrush"));
                Grid.SetRow(cell, r);
                Grid.SetColumn(cell, c);
                grid.Children.Add(cell);
            }
        }
        var border = new Border
        {
            CornerRadius = new CornerRadius(6),
            BorderThickness = new Thickness(1),
            ClipToBounds = true,
            HorizontalAlignment = HorizontalAlignment.Left,
            Child = new ScrollViewer
            {
                HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Auto,
                VerticalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled,
                Content = grid,
            },
        };
        border.Classes.Add("table");
        border.Bind(Border.BorderBrushProperty, this.GetResourceObservable("HairlineBrush"));
        return border;
    }

    /// <summary>A wrapping, selectable text block with the inline styles of <paramref name="markdown"/>.</summary>
    private SelectableTextBlock TextBlockOf(string markdown)
    {
        var block = new SelectableTextBlock { TextWrapping = TextWrapping.Wrap, FontSize = BodySize, LineHeight = LineHeight };
        var inlines = new InlineCollection();
        foreach (var span in Text.Markdown.Inline(markdown))
        {
            if (span.IsLineBreak)
            {
                inlines.Add(new LineBreak());
                continue;
            }
            var run = new Run(span.Text);
            if (span.Style.HasFlag(MarkdownStyle.Bold)) run.FontWeight = FontWeight.SemiBold;
            if (span.Style.HasFlag(MarkdownStyle.Italic)) run.FontStyle = FontStyle.Italic;
            if (span.Style.HasFlag(MarkdownStyle.Strike)) run.TextDecorations = TextDecorations.Strikethrough;
            if (span.Style.HasFlag(MarkdownStyle.Code))
            {
                run.FontFamily = Mono;
                run.FontSize = BodySize - 1;
                run.Bind(TextElement.BackgroundProperty, this.GetResourceObservable("CodeBackgroundBrush"));
            }
            if (span.Style.HasFlag(MarkdownStyle.Link))
            {
                // Shown, not opened: an answer must not send the user to an address it made up.
                run.TextDecorations = TextDecorations.Underline;
                run.Bind(TextElement.ForegroundProperty, this.GetResourceObservable("AccentTextBrush"));
            }
            inlines.Add(run);
        }
        block.Inlines = inlines;
        return block;
    }
}
