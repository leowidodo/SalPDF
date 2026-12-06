// Copyright (C) 2026 Leo R Widodo
// SPDX-License-Identifier: AGPL-3.0-or-later

using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Headless.XUnit;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using SalPDF.UI.Text;
using SalPDF.UI.Views;
using Xunit;
using static SalPDF.UI.Tests.TestSupport;

namespace SalPDF.UI.Tests;

/// <summary>The AI assistant's answers: Markdown read into blocks and spans, shown formatted, copied as plain text.</summary>
public sealed class MarkdownTests
{
    /// <summary>An answer shaped like the ones providers give (headings, labelled bullets, a table, code, a quote).</summary>
    internal const string Answer = """
        This document is the **Poster Competition** socialization by the POD Department (page 1).

        ## Background & objective
        * **Background:** engagement rose from 3.46 to 3.65, against a target of *4.08* (page 3).
        * **Objective:** promote the values:
          - Respect for the individual
          - Joy of *experiencing* and sharing
        * Theme: "Stay Joyful, Stay Strong" (page 4).

        ### Timeline
        1. Registration closes 20 June.
        2. Judging, then the `top-10` exhibition.

        | Item | Date | Prize |
        |:-----|:----:|------:|
        | 1st place | 1 Jul | 2.000.000 |
        | Favourite | 3 Jul | 500.000 |

        > Posters must be original; no confidential company information.

        ---
        Use `snake_case_names` as they are, see [the rules](https://example.test/rules).
        """;

    [Fact]
    public void Parse_ReadsTheBlocksOfAnAnswer()
    {
        var blocks = Markdown.Parse(Answer);
        Assert.Collection(blocks,
            b => Assert.IsType<MarkdownParagraph>(b),
            b => Assert.Equal(new MarkdownHeading(2, "Background & objective"), b),
            b =>
            {
                var list = Assert.IsType<MarkdownList>(b);
                Assert.Equal([0, 0, 1, 1, 0], list.Items.Select(i => i.Level));
                Assert.All(list.Items, i => Assert.Null(i.Number));
                Assert.Equal("Respect for the individual", list.Items[2].Text);
            },
            b => Assert.Equal(new MarkdownHeading(3, "Timeline"), b),
            b => Assert.Equal(["1.", "2."], Assert.IsType<MarkdownList>(b).Items.Select(i => i.Number)),
            b =>
            {
                var table = Assert.IsType<MarkdownTable>(b);
                Assert.Equal(["Item", "Date", "Prize"], table.Header);
                Assert.Equal([MarkdownAlign.Left, MarkdownAlign.Center, MarkdownAlign.Right], table.Align);
                Assert.Equal(["Favourite", "3 Jul", "500.000"], table.Rows[1]);
            },
            b => Assert.Equal("Posters must be original; no confidential company information.",
                Assert.IsType<MarkdownParagraph>(Assert.Single(Assert.IsType<MarkdownQuote>(b).Blocks)).Text),
            b => Assert.IsType<MarkdownRule>(b),
            b => Assert.IsType<MarkdownParagraph>(b));
    }

    [Fact]
    public void Inline_StylesBoldItalicCodeAndLinks_AndLeavesOtherMarksAlone()
    {
        Assert.Equal(
            [new("Total ", MarkdownStyle.None), new("1.250.000", MarkdownStyle.Bold), new(" is ", MarkdownStyle.None),
             new("due", MarkdownStyle.Italic), new(" ", MarkdownStyle.None), new("now", MarkdownStyle.Bold | MarkdownStyle.Italic)],
            Markdown.Inline("Total **1.250.000** is *due* ***now***"));
        Assert.Equal([new("run ", MarkdownStyle.None), new("a **b**", MarkdownStyle.Code)], Markdown.Inline("run `a **b**`"));
        Assert.Equal([new("see ", MarkdownStyle.None), new("rules", MarkdownStyle.Link, "https://example.test/r")],
            Markdown.Inline("see [rules](https://example.test/r)"));
        // Not emphasis: snake_case, arithmetic, an unclosed mark, escaped marks.
        Assert.Equal("file_name_v2 and 2 * 3 * 4 and **open and *star*", Markdown.Plain("file_name_v2 and 2 * 3 * 4 and **open and \\*star\\*"));
        var lines = Markdown.Inline("first<br>second\nthird");
        Assert.Equal(2, lines.Count(s => s.IsLineBreak));
    }

    [Fact]
    public void ToPlainText_RemovesTheMarks_ForPastingIntoAMailOrDocument()
    {
        var plain = Markdown.ToPlainText(Answer);
        Assert.StartsWith("This document is the Poster Competition socialization", plain, StringComparison.Ordinal);
        Assert.Contains("Background & objective\n", plain.Replace("\r\n", "\n", StringComparison.Ordinal), StringComparison.Ordinal);
        Assert.Contains("• Background: engagement rose", plain, StringComparison.Ordinal);
        Assert.Contains("    • Respect for the individual", plain, StringComparison.Ordinal);
        Assert.Contains("1. Registration closes 20 June.", plain, StringComparison.Ordinal);
        Assert.Contains("Favourite\t3 Jul\t500.000", plain, StringComparison.Ordinal);
        Assert.DoesNotContain("**", plain, StringComparison.Ordinal);
        Assert.DoesNotContain("##", plain, StringComparison.Ordinal);
        Assert.DoesNotContain("`", plain, StringComparison.Ordinal);
    }

    [AvaloniaFact]
    public void View_ShowsHeadingsListsTablesAndCode_Formatted()
    {
        var view = new MarkdownView { Markdown = Answer, Width = 356 };
        var window = new Window
        {
            Width = 380,
            Height = 900,
            Background = Brushes.White,
            Content = new ScrollViewer { Padding = new Avalonia.Thickness(12), Content = view },
        };
        window.Show();
        Dispatcher.UIThread.RunJobs();
        Capture(window, "assistant-markdown");

        var texts = view.GetVisualDescendants().OfType<SelectableTextBlock>().ToList();
        var heading = texts.First(t => t.Classes.Contains("heading"));
        Assert.Equal("Background & objective", heading.Inlines!.OfType<Run>().Single().Text);
        Assert.True(heading.FontSize > 14 && heading.FontWeight >= FontWeight.SemiBold);
        var runs = texts.SelectMany(t => t.Inlines?.OfType<Run>() ?? []).ToList();
        Assert.Contains(runs, r => r.Text == "Poster Competition" && r.FontWeight == FontWeight.SemiBold);
        Assert.Contains(runs, r => r.Text == "4.08" && r.FontStyle == FontStyle.Italic);
        Assert.DoesNotContain(runs, r => r.Text!.Contains("**", StringComparison.Ordinal) || r.Text.Contains("##", StringComparison.Ordinal));
        Assert.Contains(view.GetVisualDescendants().OfType<TextBlock>(), t => t.Text == "•");
        Assert.Contains(view.GetVisualDescendants().OfType<TextBlock>(), t => t.Text == "2.");
        var table = view.GetVisualDescendants().OfType<Border>().Single(b => b.Classes.Contains("table"));
        Assert.Equal(9, table.GetVisualDescendants().OfType<SelectableTextBlock>().Count()); // 3 × (header + 2 rows)
        Assert.True(table.Bounds.Width <= 356 + 0.5, $"table {table.Bounds.Width} wide"); // fits, scrolls sideways if not
        window.Close();
    }
}
