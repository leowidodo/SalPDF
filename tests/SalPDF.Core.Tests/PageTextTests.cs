// Copyright (C) 2026 Leo R Widodo
// SPDX-License-Identifier: AGPL-3.0-or-later

using SalPDF.Core.Viewing;
using SalPDF.Engine;
using Xunit;

namespace SalPDF.Core.Tests;

public sealed class PageTextTests
{
    /// <summary>Blocks of lines; each character is 5 pt wide, lines 10 pt apart, blocks 30 pt apart.</summary>
    private static PageText Page(params string[][] blocks)
    {
        var y = 0.0;
        var result = new List<TextBlock>();
        foreach (var block in blocks)
        {
            var lines = new List<TextLine>();
            foreach (var line in block)
            {
                var chars = line.Select((c, i) => new TextChar(c.ToString(), new PdfRect(i * 5, y, 5, 8), "Helvetica", 8, TextStyle.None, PdfColor.Black)).ToList();
                lines.Add(new TextLine(new PdfRect(0, y, line.Length * 5, 8), chars));
                y += 10;
            }
            result.Add(new TextBlock(new PdfRect(0, lines[0].Bounds.Y, 100, y - lines[0].Bounds.Y), lines));
            y += 20;
        }
        return new PageText(new StructuredTextPage(new PdfSize(200, 200), result));
    }

    [Fact]
    public void DraggingSelectsAcrossLinesWithOneRectanglePerLine()
    {
        var page = Page(["Hello world", "second line"]);
        var range = page.Range(page.HitTest(31, 4), page.HitTest(12, 14)); // from the 'w' to the 'c'
        Assert.Equal("world\nsec", range.Text);
        Assert.Equal([new PdfRect(30, 0, 25, 8), new PdfRect(0, 10, 15, 8)], range.Rects);
    }

    [Fact]
    public void BackwardDragSelectsTheSameText()
    {
        var page = Page(["Hello world"]);
        Assert.Equal("lo w", page.Range(page.HitTest(31, 4), page.HitTest(16, 4)).Text);
    }

    [Fact]
    public void HitTestOutsideTextPicksTheNearestCharacterOnTheNearestLine()
    {
        var page = Page(["abc", "def"]);
        Assert.Equal(5, page.HitTest(150, 12)); // right of "def"
        Assert.Equal(0, page.HitTest(-10, -10));
    }

    [Fact]
    public void IsOnText_OnlyOnOrRightNextToACharacter()
    {
        var page = Page(["abc", "def"]); // 5 points per character, lines 8 points high, 10 apart
        Assert.True(page.IsOnText(7, 4));
        Assert.True(page.IsOnText(16, 4));  // just past the 'c'
        Assert.False(page.IsOnText(150, 12));
        Assert.False(page.IsOnText(7, 40));
        Assert.False(Page([]).IsOnText(0, 0));
    }

    [Fact]
    public void ClickingAWordSelectsIt()
    {
        var page = Page(["Hari-hari baik, ya"]);
        Assert.Equal("Hari-hari", page.Word(2).Text);
        Assert.Equal("baik", page.Word(11).Text);
        Assert.Equal(",", page.Word(14).Text);
    }

    [Fact]
    public void BlocksAreSeparatedByAnEmptyLine() =>
        Assert.Equal("one\ntwo\n\nthree", Page(["one", "two"], ["three"]).AllText());

    [Fact]
    public void FindIgnoresCaseAccentsAndLineBreaksInsideABlock()
    {
        var page = Page(["Kafe di", "pojok. KAFÉ lagi"], ["di pojok"]);
        var hits = page.Find("kafe");
        Assert.Equal(["Kafe", "KAFÉ"], hits.Select(h => h.Text));

        var across = Assert.Single(page.Find("di  pojok"), h => h.Rects.Count == 2); // one line into the next
        Assert.Equal("di\npojok", across.Text);
        Assert.Equal(2, page.Find("di pojok").Count);  // and the one in the second block
        Assert.Empty(page.Find("   "));
    }
}
