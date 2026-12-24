// Copyright (C) 2026 SalSoftware
// SPDX-License-Identifier: AGPL-3.0-or-later

using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Platform;
using Avalonia.Threading;
using Avalonia.VisualTree;
using SalPDF.Core.Editing;
using SalPDF.Core.Viewing;
using SalPDF.Engine;
using SalPDF.Engine.MuPdf;
using SalPDF.UI.ViewModels;
using SkiaSharp;
using Xunit;
using static SalPDF.UI.Tests.TestSupport;

namespace SalPDF.UI.Tests;

/// <summary>Text that runs down or up the page, as in the narrow columns of a table: it is edited and saved the way it stands.</summary>
public sealed class VerticalTextEditTests
{
    private static readonly string[] Columns = ["LOGIN", "LOGOUT", "CHANGE PASSWORD", "EXIT", "COPY", "PASTE"];

    private static void SkipWithoutMuPdf()
    {
        if (MuPdfEngine.IsAvailable) return;
        Assert.False(Environment.GetEnvironmentVariable("SALPDF_REQUIRE_MUPDF") == "1", "salpdf_mupdf missing");
        Assert.Skip("Native salpdf_mupdf library not found.");
    }

    /// <summary>Where column <paramref name="i"/> starts: its text's pen.</summary>
    private static (double X, double Y) Pen(int i, int direction) => direction switch
    {
        90 => (200 + i * 30, 300),
        270 => (210 + i * 30, 500),
        _ => (400, 300 + i * 30),
    };

    /// <summary>A table of narrow columns with a heading each, set in an embedded font, and a line of ordinary text above.</summary>
    private static string Table(TempFolder temp, int direction, int pageRotation = 0)
    {
        using var data = SKData.Create(AssetLoader.Open(AssetLoader.GetAssets(new Uri("avares://Avalonia.Fonts.Inter/Assets"), null)
            .First(u => u.AbsolutePath.Contains("Regular", StringComparison.OrdinalIgnoreCase))));
        using var typeface = SKTypeface.FromData(data);
        var path = Path.Combine(temp.Path, "table.pdf");
        using (var stream = File.Create(path))
        using (var document = SKDocument.CreatePdf(stream))
        {
            var canvas = document.BeginPage(595, 842);
            using var font = new SKFont(typeface, 11);
            using var paint = new SKPaint { Color = SKColors.Black, IsAntialias = true };
            using var line = new SKPaint { Color = SKColors.Black, StrokeWidth = 1, IsStroke = true };
            canvas.DrawText("MAIN MENU PASTE", 72, 100, font, paint);
            for (var i = 0; i < Columns.Length; i++)
            {
                var (x, y) = Pen(i, direction);
                canvas.Save();
                canvas.Translate((float)x, (float)y);
                canvas.RotateDegrees(direction);
                canvas.DrawText(Columns[i], 0, 0, font, paint);
                canvas.Restore();
                if (direction is 90 or 270) canvas.DrawLine(190 + i * 30, 290, 190 + i * 30, 510, line);
            }
            document.EndPage();
            document.Close();
        }
        if (pageRotation == 0) return path;
        var turned = Path.Combine(temp.Path, "turned.pdf");
        using var engine = new MuPdfEngine();
        using var made = engine.Open(path);
        made.SetPageRotation(0, pageRotation);
        made.Save(turned, new PdfSaveOptions());
        return turned;
    }

    private static List<TextLine> Lines(IPdfDocument document) => [.. document.ExtractText(0).Blocks.SelectMany(b => b.Lines)];

    private static TextLine Line(IEnumerable<TextLine> lines, string text) => lines.Single(l => l.Text.Trim() == text);

    [AvaloniaTheory]
    [InlineData(90, 0)]
    [InlineData(270, 0)]
    [InlineData(180, 0)]
    [InlineData(90, 90)] // the page itself is turned: its headings then run upside down on screen
    [InlineData(90, 270)] // and here they read like ordinary text
    public async Task RealEngine_EditedTextKeepsItsDirectionAndPlace(int direction, int pageRotation)
    {
        SkipWithoutMuPdf();
        using var temp = new TempFolder();
        var source = Table(temp, direction, pageRotation);
        using var engine = new MuPdfEngine();
        List<TextLine> before;
        using (var original = engine.Open(source)) before = Lines(original);
        var shown = (direction + pageRotation) % 360;
        var paste = Line(before, "PASTE");
        Assert.Equal(shown, TextDirections.Of(paste));

        var (window, viewModel) = Show(() => new MuPdfEngine());
        await viewModel.OpenPathAsync(source);
        var document = viewModel.SelectedDocument!;
        await WaitUntilAsync(() => document.Pages[0].SizeKnown && document.Pages[0].Image is not null, "the page");
        var page = document.Pages[0];
        document.IsEditTool = true;
        var middle = new Point((paste.Bounds.X + paste.Bounds.Right) / 2 * page.PointsToDip, (paste.Bounds.Y + paste.Bounds.Bottom) / 2 * page.PointsToDip);
        await document.BeginTextEditAsync(page, middle);
        var editor = Assert.IsType<TextEditorViewModel>(document.Editor);
        Assert.Equal("PASTE", editor.Text);
        Assert.Equal(11, editor.FontSize, 0.2);
        Assert.Equal(shown, editor.Direction);
        editor.Text = "PASTE 12345";
        Capture(window, $"vertical-{direction}-{pageRotation}-typing");
        editor.FinishCommand.Execute(null);
        await WaitUntilAsync(() => document.Pages[0].Image is not null, "the edited page");
        Capture(window, $"vertical-{direction}-{pageRotation}-done");

        // A click on the new text opens that edit again.
        await document.BeginTextEditAsync(document.Pages[0], middle);
        Assert.Equal(0, document.Editor!.Replace);
        document.Editor.CancelCommand.Execute(null);

        var copy = Path.Combine(temp.Path, "edited.pdf");
        Assert.True(await document.SaveToAsync(copy));
        await viewModel.DisposeAsync();

        using var saved = engine.Open(copy);
        Assert.Equal(pageRotation, saved.GetPageRotation(0));
        var after = Lines(saved);
        var edited = Line(after, "PASTE 12345");
        Assert.Equal(shown, TextDirections.Of(edited));
        // It starts at the same pen position, so it stands in the same column.
        Assert.Equal(paste.Chars[0].OriginX, edited.Chars[0].OriginX, 0.05);
        Assert.Equal(paste.Chars[0].Baseline, edited.Chars[0].Baseline, 0.05);
        Assert.DoesNotContain(after, l => l.Text.Trim() == "PASTE");
        // Everything else is where it was.
        foreach (var old in before.Where(l => l != paste)) Assert.Equal(old.Bounds, Line(after, old.Text.Trim()).Bounds);
    }

    /// <summary>Marking one word of a heading with the mouse, typing, Ctrl+Enter.</summary>
    [AvaloniaFact]
    public async Task RealEngine_MarkedWordOfAVerticalLine_IsReplaced()
    {
        SkipWithoutMuPdf();
        using var temp = new TempFolder();
        var source = Table(temp, 90);
        var (window, viewModel) = Show(() => new MuPdfEngine());
        await viewModel.OpenPathAsync(source);
        var document = viewModel.SelectedDocument!;
        await WaitUntilAsync(() => document.Pages[0].SizeKnown && document.Pages[0].Image is not null, "the page");
        document.FitPageCommand.Execute(null);
        document.IsEditTool = true;
        Dispatcher.UIThread.RunJobs();
        using var engine = new MuPdfEngine();
        TextLine heading;
        using (var original = engine.Open(source)) heading = Line(Lines(original), "CHANGE PASSWORD");
        var (first, last) = (heading.Chars[7].Bounds, heading.Chars[^1].Bounds);

        var surface = window.GetVisualDescendants().OfType<Border>().First(b => b.Name == "PageSurface");
        var k = document.Pages[0].PointsToDip;
        Point At(PdfRect r, double down) => surface.TranslatePoint(new Point((r.X + r.Width / 2) * k, (r.Y + r.Height * down) * k), window)!.Value;
        window.MouseDown(At(first, 0.3), MouseButton.Left);
        await Task.Delay(100, TestContext.Current.CancellationToken);
        window.MouseMove(At(last, 0.7));
        await WaitUntilAsync(() => document.Pages[0].SelectionRects.Count == 1, "the marked word");
        var mark = document.Pages[0].SelectionRects[0];
        Assert.True(mark.Height > 3 * mark.Width, $"the mark runs down the column: {mark}");
        window.MouseUp(At(last, 0.7), MouseButton.Left);
        await WaitUntilAsync(() => document.Editor is not null, "the editor");
        Assert.Equal("PASSWORD", document.Editor!.Text);
        var box = window.GetVisualDescendants().OfType<TextBox>().First(b => b.Name == "EditorBox");
        Assert.True(box.IsFocused);
        // The box lies over the column, taller than wide.
        var corners = new[] { new Point(0, 0), new Point(box.Bounds.Width, box.Bounds.Height) }.Select(p => box.TranslatePoint(p, surface)!.Value).ToList();
        Assert.True(Math.Abs(corners[1].Y - corners[0].Y) > Math.Abs(corners[1].X - corners[0].X));
        Assert.InRange((first.X + first.Width / 2) * k, corners.Min(c => c.X), corners.Max(c => c.X));
        window.KeyTextInput("LOGIN");
        window.KeyPressQwerty(PhysicalKey.Enter, RawInputModifiers.Control);
        Dispatcher.UIThread.RunJobs();
        Assert.Equal("LOGIN", Assert.Single(document.Session.Pages[0].TextEdits).Text);
        var text = await document.Renderer.GetTextAsync(document.Session.Pages[0], TestContext.Current.CancellationToken);
        var changed = TextDirections.Upright(text, 90);
        Assert.Contains("CHANGE LOGIN", TextRuns.JoinLines(changed).GetText(), StringComparison.Ordinal);
        await viewModel.DisposeAsync();
    }

    /// <summary>The arrows of the format bar move the text as seen on the page.</summary>
    [AvaloniaFact]
    public async Task RealEngine_NudgeMovesAsSeenOnThePage()
    {
        SkipWithoutMuPdf();
        using var temp = new TempFolder();
        var (_, viewModel) = Show(() => new MuPdfEngine());
        await viewModel.OpenPathAsync(Table(temp, 90));
        var document = viewModel.SelectedDocument!;
        await WaitUntilAsync(() => document.Pages[0].SizeKnown, "the page");
        document.IsEditTool = true;
        var k = document.Pages[0].PointsToDip;
        await document.BeginTextEditAsync(document.Pages[0], new Point(203 * k, 310 * k));
        var editor = document.Editor!;
        Assert.Equal("LOGIN", editor.Text);
        for (var i = 0; i < 4; i++) editor.NudgeCommand.Execute("right");
        editor.NudgeCommand.Execute("down");
        editor.FinishCommand.Execute(null);
        var text = await document.Renderer.GetTextAsync(document.Session.Pages[0], TestContext.Current.CancellationToken);
        var moved = Line(text.Blocks.SelectMany(b => b.Lines), "LOGIN").Chars[0];
        Assert.Equal(204, moved.OriginX, 0.05);
        Assert.Equal(301, moved.Baseline, 0.05);
        await viewModel.DisposeAsync();
    }

    [Fact]
    public void Rotate_TakesThePenPositionsAlong()
    {
        var c = new TextChar("A", new PdfRect(100, 192, 7, 11), "F", 10, TextStyle.None, PdfColor.Black) { OriginX = 100, Baseline = 200 };
        var page = new StructuredTextPage(new PdfSize(600, 800), [new SalPDF.Engine.TextBlock(c.Bounds, [new TextLine(c.Bounds, [c])])]);
        foreach (var turn in (int[])[90, 180, 270])
        {
            var turned = PageGeometry.Rotate(page, turn);
            Assert.Equal(turn, TextDirections.Of(turned.Blocks[0].Lines[0]));
            var back = TextDirections.Upright(turned, turn).Blocks[0].Lines[0].Chars[0];
            Assert.Equal(c, back);
        }
    }
}
