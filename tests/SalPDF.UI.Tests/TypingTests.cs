// Copyright (C) 2026 SalSoftware
// SPDX-License-Identifier: AGPL-3.0-or-later

using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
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

    private static T Named<T>(Window window, string name) where T : Control =>
        window.GetVisualDescendants().OfType<T>().First(c => c.Name == name);

    private static ToggleButton ToolButton(Window window, string icon) =>
        window.GetVisualDescendants().OfType<ToggleButton>().First(b => b.IsEffectivelyVisible && b.Content is IconLabel label && label.Text == icon);

    private static void Click(Window window, Control control)
    {
        Dispatcher.UIThread.RunJobs();
        window.UpdateLayout();
        Click(window, control.TranslatePoint(new Point(control.Bounds.Width / 2, control.Bounds.Height / 2), window)!.Value);
    }

    /// <summary>Every way out of the edit tool leads back to how the document opened: a click on text types in it.</summary>
    [AvaloniaTheory]
    [InlineData("bar")]
    [InlineData("button")]
    [InlineData("Ctrl+E")]
    [InlineData("Esc")]
    public async Task FromTheEditTool_BackToTypingInThePage(string way)
    {
        using var temp = new TempFolder();
        var (window, _, document, _) = await OpenAsync(temp);
        window.Width = 1280; // Home shows every tool
        Dispatcher.UIThread.RunJobs();
        Assert.False(Named<Border>(window, "EditModeBar").IsVisible);
        Click(window, ToolButton(window, Strings.EditText));
        Assert.True(document.IsEditTool);
        Assert.True(Named<Border>(window, "EditModeBar").IsVisible);

        // An edit made with the tool, still open: it is kept (Esc closes the editor first, as before).
        Click(window, At(window, document, 100, 176));
        await WaitUntilAsync(() => document.Editor is not null, "the editor");
        document.Editor!.Text = "Changed with the tool.";
        Capture(window, $"edit-tool-{way.Replace("+", "")}");
        if (way == "Esc")
        {
            document.Editor.FinishCommand.Execute(null);
            Dispatcher.UIThread.RunJobs();
        }
        switch (way)
        {
            case "bar": Click(window, Named<Button>(window, "LeaveEditTool")); break;
            case "button": Click(window, ToolButton(window, Strings.EditText)); break;
            case "Ctrl+E": window.KeyPressQwerty(PhysicalKey.E, RawInputModifiers.Control); break;
            default: window.KeyPressQwerty(PhysicalKey.Escape, RawInputModifiers.None); break;
        }
        Dispatcher.UIThread.RunJobs();

        Assert.True(document.IsHandTool);
        Assert.Null(document.Editor);
        Assert.False(Named<Border>(window, "EditModeBar").IsVisible);
        Assert.False(ToolButton(window, Strings.EditText).IsChecked);
        Assert.True(ToolButton(window, Strings.Hand).IsChecked);
        Assert.Equal("Changed with the tool.", Assert.Single(document.Pages[0].Page.TextEdits).Text);

        // On the same page, also in the text the tool wrote.
        await WaitUntilAsync(() => document.Pages[0].Image is not null, "the page drawn again");
        await TypeAtAsync(window, document, 100, 114);
        document.FinishTyping();
        var typing = await TypeAtAsync(window, document, 100, 176);
        Assert.Contains("Changed with the tool.", typing.Text.Text, StringComparison.Ordinal);
        window.Close();
    }

    [AvaloniaFact]
    public async Task TheToolButtons_ShowTheToolInUse()
    {
        using var temp = new TempFolder();
        var (window, viewModel, document, path) = await OpenAsync(temp);
        window.Width = 1280; // Home shows every tool
        Dispatcher.UIThread.RunJobs();
        // The hand pressed again stays: there is nothing to go back to.
        Click(window, ToolButton(window, Strings.Hand));
        Dispatcher.UIThread.RunJobs();
        Assert.True(document.IsHandTool);
        Assert.True(ToolButton(window, Strings.Hand).IsChecked);

        // Back to the select tool, when that was the one in use.
        Click(window, ToolButton(window, Strings.SelectText));
        Click(window, ToolButton(window, Strings.EditText));
        Click(window, ToolButton(window, Strings.EditText));
        Assert.True(document.IsSelectTool);

        // Another tab, and back: each document keeps its tool.
        Click(window, ToolButton(window, Strings.EditText));
        var other = Path.Combine(temp.Path, "other.pdf");
        File.Copy(path, other);
        await viewModel.OpenPathAsync(other);
        Dispatcher.UIThread.RunJobs();
        Assert.True(viewModel.SelectedDocument!.IsHandTool);
        Assert.False(ToolButton(window, Strings.EditText).IsChecked);
        viewModel.SelectedDocument = document;
        Dispatcher.UIThread.RunJobs();
        Assert.True(document.IsEditTool);
        Assert.True(ToolButton(window, Strings.EditText).IsChecked);
        window.Close();
    }

    /// <summary>What was typed stays shown until its page is drawn again, and a click on other text meanwhile gives the control
    /// that shows it the next paragraph: the keyboard has to follow.</summary>
    [AvaloniaFact]
    public async Task FromOneParagraphStraightToTheNext_TheKeyboardFollows()
    {
        using var temp = new TempFolder();
        var (window, _, document, _) = await OpenAsync(temp);
        var first = await TypeAtAsync(window, document, 130, 96);
        document.FinishTyping();
        Dispatcher.UIThread.RunJobs();
        Assert.IsNotType<ParagraphEditor>(window.FocusManager!.GetFocusedElement());

        // The moment between, however fast this computer draws: the control is loaded with the finished text, then gets the next.
        var page = document.Pages[0];
        Assert.True(await document.BeginTypingAsync(page, new Point(100 * page.PointsToDip, 176 * page.PointsToDip)));
        var next = document.Typing!;
        page.Typing = first;
        Dispatcher.UIThread.RunJobs();
        var control = Named<ParagraphEditor>(window, "ParagraphEditor");
        Assert.Same(first, control.Typing);
        page.Typing = next;
        await WaitUntilAsync(() => window.FocusManager!.GetFocusedElement() is ParagraphEditor, "the keyboard");
        Assert.Same(control, window.FocusManager!.GetFocusedElement()); // that very control
        window.KeyTextInput("y");
        Assert.Equal(Next.Length + 1, next.Text.Length);

        // The keyboard gone elsewhere ends typing here as in a paragraph clicked first.
        Named<ScrollViewer>(window, "Scroller").Focus();
        Assert.Null(document.Typing);
        Assert.Single(document.Pages[0].Page.TextEdits);
        window.Close();
    }

    /// <summary>Taking over what was typed replaces the page under the pointer: that very click still counts, whichever tool.</summary>
    [AvaloniaTheory]
    [InlineData(ViewerTool.Hand)]
    [InlineData(ViewerTool.SelectText)]
    public async Task AfterTyping_OneClickInAnotherParagraph_IsEnough(ViewerTool tool)
    {
        using var temp = new TempFolder();
        var (window, viewModel, document, path) = await OpenAsync(temp);
        document.Tool = tool;
        var first = await TypeAtAsync(window, document, 130, 96);
        window.KeyTextInput("X");
        Dispatcher.UIThread.RunJobs();
        var replaced = document.Pages[0];
        Click(window, At(window, document, 100, 176));
        Assert.NotSame(replaced, document.Pages[0]);
        await WaitUntilAsync(() => document.Typing is { } next && next != first && window.FocusManager!.GetFocusedElement() is ParagraphEditor, "the caret in the other paragraph");
        Assert.Equal(Next, document.Typing!.Text.Text);
        Assert.Equal(100, document.Typing.Text.CaretX(document.Typing.Caret), 6.0);
        // And back again, with a change in this one too.
        window.KeyTextInput("Y");
        Dispatcher.UIThread.RunJobs();
        var second = document.Typing;
        Click(window, At(window, document, 130, 96));
        await WaitUntilAsync(() => document.Typing is { } back && back != second && window.FocusManager!.GetFocusedElement() is ParagraphEditor, "the caret back in the first");
        Assert.Contains("X", document.Typing!.Text.Text, StringComparison.Ordinal);
        Assert.True(await document.SaveAsync(), document.Status);
        var text = string.Join(' ', Lines(path));
        Assert.Contains("X", text, StringComparison.Ordinal);
        Assert.Contains("Y", text, StringComparison.Ordinal);
        await viewModel.DisposeAsync();
    }

    [AvaloniaFact]
    public async Task AfterTyping_TheSelectTool_SelectsWithTheFirstDrag()
    {
        using var temp = new TempFolder();
        var (window, viewModel, document, _) = await OpenAsync(temp);
        document.Tool = ViewerTool.SelectText;
        await TypeAtAsync(window, document, 130, 96);
        window.KeyTextInput("X");
        Dispatcher.UIThread.RunJobs();
        var (from, to) = (At(window, document, 62, 176), At(window, document, 200, 176));
        window.MouseMove(from);
        window.MouseDown(from, MouseButton.Left);
        Dispatcher.UIThread.RunJobs();
        window.UpdateLayout();
        await WaitUntilAsync(() =>
        {
            window.MouseMove(to - new Point(1, 0), RawInputModifiers.LeftMouseButton);
            window.MouseMove(to, RawInputModifiers.LeftMouseButton);
            return document.SelectedText.Length > 0;
        }, "the selection");
        window.MouseUp(to, MouseButton.Left);
        Dispatcher.UIThread.RunJobs();
        Assert.Null(document.Typing);
        await viewModel.DisposeAsync();
    }

    /// <summary>The mouse on the small bar over a selection: the text stays being typed in, with the keyboard and the selection.</summary>
    [AvaloniaFact]
    public async Task TheSmallBar_WorksWithTheMouse()
    {
        using var temp = new TempFolder();
        var (window, viewModel, document, path) = await OpenAsync(temp);
        var typing = await TypeAtAsync(window, document, 130, 96);
        typing.SelectWord(12);
        Dispatcher.UIThread.RunJobs();
        var bar = Named<Border>(window, "TypingBar");
        Control Button(int i) => (Control)((StackPanel)bar.Child!).Children[i];
        void Same()
        {
            Assert.Same(typing, document.Typing);
            Assert.IsType<ParagraphEditor>(window.FocusManager!.GetFocusedElement());
            Assert.Equal("intelligence", typing.SelectedText);
        }

        Click(window, Button(0));
        await WaitUntilAsync(() => typing.IsBold, "bold");
        Same();
        Click(window, Button(1));
        await WaitUntilAsync(() => typing.IsItalic, "italic");
        Same();
        var width = Width();
        Click(window, Button(3));
        await WaitUntilAsync(() => Width() > width, "larger");
        Same();
        Click(window, Button(2));
        await WaitUntilAsync(() => Math.Abs(Width() - width) < 0.01, "smaller");
        Same();
        // Between the buttons: nothing happens, and typing goes on.
        Click(window, Button(0).TranslatePoint(new Point(Button(0).Bounds.Width + 1.5, Button(0).Bounds.Height / 2), window)!.Value);
        Same();
        window.KeyTextInput("Z");
        Assert.StartsWith("Artificial Z helps", typing.Text.Text, StringComparison.Ordinal);

        Assert.True(await document.SaveAsync(), document.Status);
        Assert.Contains("Artificial Z helps", string.Join(' ', Lines(path)), StringComparison.Ordinal);
        await viewModel.DisposeAsync();

        double Width() => typing.Text.CaretX(typing.SelectionStart + typing.SelectionLength) - typing.Text.CaretX(typing.SelectionStart);
    }
}
