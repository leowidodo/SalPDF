// Copyright (C) 2026 SalSoftware
// SPDX-License-Identifier: AGPL-3.0-or-later

using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using SalPDF.Core.Editing;
using SalPDF.Engine.MuPdf;
using SalPDF.UI.Resources;
using SalPDF.UI.ViewModels;
using SalPDF.UI.Views;
using SkiaSharp;
using Xunit;
using static SalPDF.UI.Tests.TestSupport;

namespace SalPDF.UI.Tests;

/// <summary>Typing right in the text of a page, as in a word processor: no tool to choose first.</summary>
public sealed class TypingTests
{
    private static readonly string[] Paragraph =
    [
        "Artificial intelligence helps doctors to read pictures of",
        "patients faster, and it finds small changes that people",
        "may overlook. It does not replace them.",
    ];

    private const string Next = "The second paragraph stays where it is.";

    private static string Pdf(TempFolder temp)
    {
        var path = Path.Combine(temp.Path, "text.pdf");
        using var stream = File.Create(path);
        using var document = SKDocument.CreatePdf(stream);
        using var face = SKTypeface.FromFamilyName("Arial");
        using var font = new SKFont(face, 14);
        using var paint = new SKPaint { Color = SKColors.Black };
        for (var page = 0; page < 2; page++)
        {
            var canvas = document.BeginPage(500, 400);
            for (var i = 0; i < 3; i++) canvas.DrawText(Paragraph[i], 60, 100 + 18 * i, font, paint);
            canvas.DrawText(Next, 60, 180, font, paint);
            document.EndPage();
        }
        document.Close();
        return path;
    }

    private static async Task<(MainWindow Window, MainWindowViewModel ViewModel, DocumentViewModel Document, string Path)> OpenAsync(TempFolder temp)
    {
        if (!MuPdfEngine.IsAvailable)
        {
            Assert.False(Environment.GetEnvironmentVariable("SALPDF_REQUIRE_MUPDF") == "1", "salpdf_mupdf missing");
            Assert.Skip("Native salpdf_mupdf library not found.");
        }
        var path = Pdf(temp);
        var (window, viewModel) = Show(() => new MuPdfEngine());
        await viewModel.OpenPathAsync(path);
        var document = viewModel.SelectedDocument!;
        await WaitUntilAsync(() => document.Pages[0].Image is not null && document.Pages[0].SizeKnown, "the page");
        return (window, viewModel, document, path);
    }

    /// <summary>A point of a page (points) in the window.</summary>
    private static Point At(Window window, DocumentViewModel document, double x, double y, int page = 0)
    {
        var surface = window.GetVisualDescendants().OfType<Border>().First(b => b.Name == "PageSurface" && b.DataContext == document.Pages[page]);
        var k = document.Pages[page].PointsToDip;
        return surface.TranslatePoint(new Point(x * k, y * k), window)!.Value;
    }

    private static void Click(Window window, Point at)
    {
        window.MouseMove(at);
        window.MouseDown(at, MouseButton.Left);
        window.MouseUp(at, MouseButton.Left);
        Dispatcher.UIThread.RunJobs();
    }

    private static async Task<TypingViewModel> TypeAtAsync(Window window, DocumentViewModel document, double x, double y)
    {
        Click(window, At(window, document, x, y));
        await WaitUntilAsync(() => document.Typing is not null && window.FocusManager!.GetFocusedElement() is ParagraphEditor, "the caret");
        return document.Typing!;
    }

    private static List<string> Lines(string path)
    {
        using var engine = new MuPdfEngine();
        using var saved = engine.Open(path);
        return [.. TextRuns.JoinLines(saved.ExtractText(0)).Blocks.SelectMany(b => b.Lines).Where(l => l.Text.Trim().Length > 0).OrderBy(l => l.Chars[0].Baseline).Select(l => l.Text.Trim())];
    }

    [AvaloniaFact]
    public async Task AClickInTheText_PutsTheCaretThere_AndTypingWrapsTheLines()
    {
        using var temp = new TempFolder();
        var (window, viewModel, document, path) = await OpenAsync(temp);
        Assert.Equal(ViewerTool.Hand, document.Tool);
        var typing = await TypeAtAsync(window, document, 130, 96);
        Assert.Equal(string.Join(' ', Paragraph), typing.Text.Text);
        Assert.Equal(130, typing.Text.CaretX(typing.Caret), 6.0);
        Assert.False(document.Session.IsModified);
        await WaitUntilAsync(() => typing.Behind is not null, "the page behind");
        Capture(window, "typing-caret");

        typing.MoveTo(Paragraph[0].IndexOf("helps", StringComparison.Ordinal));
        window.KeyTextInput("often and ");
        window.KeyTextInput("gladly ");
        Dispatcher.UIThread.RunJobs();
        Assert.StartsWith("Artificial intelligence often and gladly helps doctors", typing.Text.Text, StringComparison.Ordinal);
        Assert.Equal(4, typing.Text.Rows.Count);
        Capture(window, "typing-typed");
        await WaitUntilAsync(() => typing.Preview is not null, "the page as it will be saved");
        Capture(window, "typing-preview");

        // Saving takes what is typed, without anything to press first.
        Assert.True(await document.SaveAsync(), document.Status);
        Assert.Null(document.Typing);
        var lines = Lines(path);
        Assert.Equal(5, lines.Count);
        Assert.Contains("often and gladly helps", string.Join(' ', lines), StringComparison.Ordinal);
        Assert.Contains(Next, lines);
        await viewModel.DisposeAsync();
    }

    [AvaloniaFact]
    public async Task EscOrAClickElsewhere_KeepsTheText_AsOneStepToUndo()
    {
        using var temp = new TempFolder();
        var (window, viewModel, document, _) = await OpenAsync(temp);
        await TypeAtAsync(window, document, 130, 96);
        window.KeyTextInput("X");
        window.KeyTextInput("Y");
        // Ctrl+Z takes back what was typed, then Ctrl+Y brings it again: the window's own undo waits.
        window.KeyPressQwerty(PhysicalKey.Z, RawInputModifiers.Control);
        Assert.False(document.Typing!.Text.IsChanged);
        window.KeyPressQwerty(PhysicalKey.Y, RawInputModifiers.Control);
        Assert.True(document.Typing.Text.IsChanged);
        window.KeyPressQwerty(PhysicalKey.Escape, RawInputModifiers.None);
        Dispatcher.UIThread.RunJobs();
        Assert.Null(document.Typing);
        Assert.Single(document.Session.Pages[0].TextEdits);
        Assert.NotNull(document.Pages[0].Image); // never blank in between
        await WaitUntilAsync(() => document.Pages[0].Typing is null, "the page drawn with the new text");
        Capture(window, "typing-done");

        // On in the text just written, then elsewhere.
        var again = await TypeAtAsync(window, document, 70, 176);
        Assert.Equal(Next, again.Text.Text);
        window.KeyPressQwerty(PhysicalKey.End, RawInputModifiers.None);
        for (var i = 0; i < 3; i++) window.KeyPressQwerty(PhysicalKey.Backspace, RawInputModifiers.None);
        Click(window, At(window, document, 400, 300));
        Assert.Equal(2, document.Session.Pages[0].TextEdits.Count);
        document.UndoCommand.Execute(null);
        Assert.Single(document.Session.Pages[0].TextEdits);
        document.UndoCommand.Execute(null);
        Dispatcher.UIThread.RunJobs();
        Assert.False(document.Session.IsModified);

        // A click without typing records nothing.
        await TypeAtAsync(window, document, 130, 96);
        window.KeyPressQwerty(PhysicalKey.Escape, RawInputModifiers.None);
        Assert.False(document.Session.IsModified);
        await viewModel.DisposeAsync();
    }

    [AvaloniaFact]
    public async Task TheHandStillPans_AndShowsATextCursorOverText()
    {
        using var temp = new TempFolder();
        var (window, viewModel, document, _) = await OpenAsync(temp);
        document.ZoomInCommand.Execute(null);
        document.ZoomInCommand.Execute(null);
        Dispatcher.UIThread.RunJobs();
        var scroller = window.GetVisualDescendants().OfType<ScrollViewer>().First(s => s.Name == "Scroller");
        var list = window.GetVisualDescendants().OfType<ItemsControl>().First(s => s.Name == "PageList");
        var text = At(window, document, 130, 113);
        window.MouseMove(text);
        await WaitUntilAsync(() => document.Pages[0].Text is not null, "the text");
        var before = scroller.Offset.Y;
        window.MouseMove(text + new Point(1, 0));
        Assert.Equal("Ibeam", list.Cursor!.ToString());
        window.MouseMove(At(window, document, 130, 20));
        Assert.Equal("Hand", list.Cursor!.ToString());

        window.MouseDown(text, MouseButton.Left);
        window.MouseMove(text - new Point(0, 60), RawInputModifiers.LeftMouseButton);
        window.MouseUp(text - new Point(0, 60), MouseButton.Left);
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(before + 60, scroller.Offset.Y, 1.0);
        Assert.Null(document.Typing);
        await viewModel.DisposeAsync();
    }

    [AvaloniaFact]
    public async Task SelectionBoldAndTheOtherParagraph_WorkWithKeysAndMouse()
    {
        using var temp = new TempFolder();
        var (window, viewModel, document, path) = await OpenAsync(temp);
        var typing = await TypeAtAsync(window, document, 130, 96);
        // A double click selects the word; the bar shows, and Ctrl+B makes it bold.
        var at = At(window, document, 130, 96);
        window.MouseDown(at, MouseButton.Left);
        window.MouseUp(at, MouseButton.Left);
        Dispatcher.UIThread.RunJobs();
        typing.SelectWord(12);
        Assert.Equal("intelligence", typing.SelectedText);
        Assert.True(typing.ShowsBar);
        window.KeyPressQwerty(PhysicalKey.B, RawInputModifiers.Control);
        await WaitUntilAsync(() => typing.IsBold, "bold");
        Capture(window, "typing-bold");
        // Down past the last line goes on in the next paragraph, and keeps the bold word.
        typing.MoveTo(typing.Text.Length);
        window.KeyPressQwerty(PhysicalKey.ArrowDown, RawInputModifiers.None);
        await WaitUntilAsync(() => document.Typing is { } next && next != typing, "the next paragraph");
        Assert.Equal(Next, document.Typing!.Text.Text);
        await WaitUntilAsync(() => window.FocusManager!.GetFocusedElement() is ParagraphEditor, "the keyboard there");
        window.KeyPressQwerty(PhysicalKey.A, RawInputModifiers.Control);
        window.KeyPressQwerty(PhysicalKey.Delete, RawInputModifiers.None);
        window.KeyTextInput("New.");
        Assert.True(await document.SaveAsync(), document.Status);
        var lines = Lines(path);
        Assert.Equal("New.", lines[^1]);
        using var engine = new MuPdfEngine();
        using var saved = engine.Open(path);
        var bold = string.Concat(saved.ExtractText(0).Blocks.SelectMany(b => b.Lines).SelectMany(l => l.Chars).Where(c => c.Style.HasFlag(SalPDF.Engine.TextStyle.Bold)).Select(c => c.Text));
        Assert.Equal("intelligence", bold.Trim());
        await viewModel.DisposeAsync();
    }

    [AvaloniaFact]
    public async Task TheSelectTool_StillSelectsByDragging_AndTheEditToolKeepsItsBox()
    {
        using var temp = new TempFolder();
        var (window, viewModel, document, _) = await OpenAsync(temp);
        document.Tool = ViewerTool.SelectText;
        var (from, to) = (At(window, document, 62, 96), At(window, document, 200, 96));
        window.MouseDown(from, MouseButton.Left);
        window.MouseMove(to, RawInputModifiers.LeftMouseButton);
        await WaitUntilAsync(() => document.SelectedText.Length > 0, "the selection");
        window.MouseUp(to, MouseButton.Left);
        Dispatcher.UIThread.RunJobs();
        Assert.StartsWith("Artificial", document.SelectedText, StringComparison.Ordinal);
        Assert.Null(document.Typing);

        await TypeAtAsync(window, document, 130, 96);
        Assert.Equal("", document.SelectedText);
        document.Tool = ViewerTool.EditText;
        Assert.Null(document.Typing);
        Click(window, At(window, document, 130, 96));
        await WaitUntilAsync(() => document.Editor is not null, "the edit tool's box");
        Assert.Null(document.Typing);

        // On a turned page the text is not typed in.
        document.Tool = ViewerTool.Hand;
        document.RotateRightCommand.Execute(null);
        await WaitUntilAsync(() => document.Pages[0].Image is not null, "the turned page");
        var (tx, ty) = SalPDF.Core.Viewing.PageGeometry.Rotate(130, 96, new SalPDF.Engine.PdfSize(500, 400), 90);
        Assert.False(await document.BeginTypingAsync(document.Pages[0], new Point(tx * document.Pages[0].PointsToDip, ty * document.Pages[0].PointsToDip)));
        Assert.Equal(Strings.EditRotatedPage, document.Status);
        await viewModel.DisposeAsync();
    }
}
