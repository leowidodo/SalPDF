// Copyright (C) 2026 Leo R Widodo
// SPDX-License-Identifier: AGPL-3.0-or-later

using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using Avalonia.VisualTree;
using SalPDF.Engine;
using SalPDF.UI.Resources;
using SalPDF.UI.ViewModels;
using Xunit;
using static SalPDF.UI.Tests.TestSupport;

namespace SalPDF.UI.Tests;

/// <summary>
/// The page as the user sees and clicks it: the whole page shows at any display scaling, the editor's buttons work with
/// the mouse, and text dragged over is selected and copied.
/// </summary>
public sealed class PointerAndScalingTests
{
    /// <summary>
    /// At 125 % display scaling the page bitmap has 1.25 pixels per DIP. Shown with a DPI other than 96 it was drawn
    /// 1.25 × too large and cut off on the right and at the bottom (and clicks hit text other than the one shown).
    /// </summary>
    [AvaloniaTheory]
    [InlineData(1.25)]
    [InlineData(1.5)]
    [InlineData(2.0)]
    public async Task DisplayScaling_TheWholePageIsDrawn(double scaling)
    {
        using var temp = new TempFolder();
        var (window, viewModel) = Show(() => new FakeEngine(1));
        viewModel.RenderScaling = scaling;
        await viewModel.OpenPathAsync(temp.File("a.pdf"));
        var document = viewModel.SelectedDocument!;
        await WaitUntilAsync(() => document.Pages[0].Image is not null && document.Pages[0].Thumbnail is not null, "the page and its thumbnail");
        Capture(window, $"scaling-{scaling * 100:0}");

        // FakeDocument draws a grey frame along the page edges: it must show at the right edge of the page on screen.
        var surface = Surface(window, document, 0);
        var frame = window.CaptureRenderedFrame()!;
        var topLeft = surface.TranslatePoint(default, window)!.Value;
        var y = (int)(topLeft.Y + 200);
        var rightEdge = (int)Math.Floor(topLeft.X + surface.Bounds.Width) - 2;
        Assert.InRange(Gray(frame, rightEdge, y), 120, 200);
        Assert.InRange(Gray(frame, (int)(topLeft.X + surface.Bounds.Width / 2), y), 240, 255);

        // The thumbnail too: its frame shows just inside its 2-pixel border, its middle is paper.
        var thumbnail = window.GetVisualDescendants().OfType<Border>().First(b => b.Classes.Contains("thumb"));
        var thumbLeft = thumbnail.TranslatePoint(default, window)!.Value;
        var (thumbRight, thumbY) = ((int)Math.Floor(thumbLeft.X + thumbnail.Bounds.Width), (int)(thumbLeft.Y + 60));
        Assert.InRange(Enumerable.Range(thumbRight - 6, 4).Min(x => Gray(frame, x, thumbY)), 0, 225);
        Assert.InRange(Gray(frame, (int)(thumbLeft.X + thumbnail.Bounds.Width / 2), thumbY), 240, 255);
        await viewModel.DisposeAsync();
    }

    /// <summary>Finish and ✕ in the format bar, clicked with the mouse, apply or drop the edit.</summary>
    [AvaloniaFact]
    public async Task EditTool_FinishAndCancelButtonsWorkWithTheMouse()
    {
        using var temp = new TempFolder();
        var (window, viewModel) = Show(() => new FakeEngine(1));
        await viewModel.OpenPathAsync(temp.File("a.pdf"));
        var document = viewModel.SelectedDocument!;
        await WaitUntilAsync(() => document.Pages[0].Image is not null, "the page");
        document.IsEditTool = true;
        Dispatcher.UIThread.RunJobs();

        Click(window, PagePoint(window, document, 80, 105)); // "Page 1 hello" at 72, 100
        await WaitUntilAsync(() => document.Editor is not null, "the editor");
        window.KeyTextInput("Halo");
        Dispatcher.UIThread.RunJobs();
        Click(window, Center(window, EditorButton(window, document.Editor!.FinishCommand)));
        Assert.Null(document.Editor);
        Assert.Equal("Halo", Assert.Single(document.Session.Pages[0].TextEdits).Text);

        Click(window, PagePoint(window, document, 74, 105));
        await WaitUntilAsync(() => document.Editor is not null, "the editor on the edit");
        window.KeyTextInput("Something else");
        Dispatcher.UIThread.RunJobs();
        Click(window, Center(window, EditorButton(window, document.Editor!.CancelCommand)));
        Assert.Null(document.Editor);
        Assert.Equal("Halo", Assert.Single(document.Session.Pages[0].TextEdits).Text);
        await viewModel.DisposeAsync();
    }

    /// <summary>Dragging over text with the edit tool opens the editor on exactly that text, in either direction.</summary>
    [AvaloniaTheory]
    [InlineData(109, 127, 0)]
    [InlineData(127, 109, 0)]
    [InlineData(109, 127, 400)] // let go before the text of the page is read
    public async Task EditTool_DragMarksOnlyTheTextToEdit(double from, double to, int delay)
    {
        using var temp = new TempFolder();
        var (window, viewModel) = Show(() => new FakeEngine(1) { TextDelay = TimeSpan.FromMilliseconds(delay) });
        await viewModel.OpenPathAsync(temp.File("a.pdf"));
        var document = viewModel.SelectedDocument!;
        await WaitUntilAsync(() => document.Pages[0].Image is not null, "the page");
        document.IsEditTool = true;
        Dispatcher.UIThread.RunJobs();

        // "Page 1 hello": 6 points per character from x = 72, so "hello" is 114–144.
        window.MouseDown(PagePoint(window, document, from + 6, 105), MouseButton.Left);
        window.MouseMove(PagePoint(window, document, (from + to) / 2 + 6, 105), RawInputModifiers.LeftMouseButton);
        window.MouseMove(PagePoint(window, document, to + 6, 105), RawInputModifiers.LeftMouseButton);
        if (delay == 0)
        {
            await WaitUntilAsync(() => document.Pages[0].SelectionRects.Count == 1, "the marked text to be shown");
            Capture(window, $"edit-block-drag-{from:0}");
        }
        window.MouseUp(PagePoint(window, document, to + 6, 105), MouseButton.Left);
        await WaitUntilAsync(() => document.Editor is not null, "the editor");
        Assert.Equal("hell", document.Editor!.Text);
        Assert.Empty(document.Pages[0].SelectionRects);
        Dispatcher.UIThread.RunJobs();
        Capture(window, "edit-block-editor");

        window.KeyTextInput("HELL");
        Dispatcher.UIThread.RunJobs();
        document.Editor!.FinishCommand.Execute(null);
        var edit = Assert.Single(document.Session.Pages[0].TextEdits);
        Assert.Equal(("hell", "HELL"), (edit.OriginalText, edit.Text));
        Assert.Equal(114, edit.Area.X, 0.01);
        Assert.Equal(24, edit.Area.Width, 0.01);
        await viewModel.DisposeAsync();
    }

    [AvaloniaFact]
    public async Task EditTool_DragOverNothing_SaysSo()
    {
        using var temp = new TempFolder();
        var (window, viewModel) = Show(() => new FakeEngine(1));
        await viewModel.OpenPathAsync(temp.File("a.pdf"));
        var document = viewModel.SelectedDocument!;
        await WaitUntilAsync(() => document.Pages[0].Image is not null, "the page");
        document.IsEditTool = true;
        Dispatcher.UIThread.RunJobs();
        window.MouseDown(PagePoint(window, document, 300, 200), MouseButton.Left);
        window.MouseMove(PagePoint(window, document, 380, 220), RawInputModifiers.LeftMouseButton);
        window.MouseUp(PagePoint(window, document, 380, 220), MouseButton.Left);
        await WaitUntilAsync(() => document.Status == Strings.EditNoText, "the message");
        Assert.Null(document.Editor);
        await viewModel.DisposeAsync();
    }

    /// <summary>Black text stays readable while it is edited when the app is dark (reported: black on black).</summary>
    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task EditTool_TheEditorKeepsThePagesBackground(bool dark)
    {
        using var temp = new TempFolder();
        var (window, viewModel) = Show(() => new FakeEngine(1));
        window.RequestedThemeVariant = dark ? Avalonia.Styling.ThemeVariant.Dark : Avalonia.Styling.ThemeVariant.Light;
        await viewModel.OpenPathAsync(temp.File("a.pdf"));
        var document = viewModel.SelectedDocument!;
        await WaitUntilAsync(() => document.Pages[0].Image is not null, "the page");
        document.IsEditTool = true;
        Dispatcher.UIThread.RunJobs();
        Click(window, PagePoint(window, document, 80, 105));
        await WaitUntilAsync(() => document.Editor is not null, "the editor");
        Dispatcher.UIThread.RunJobs();
        var box = window.GetVisualDescendants().OfType<TextBox>().First(b => b.Name == "EditorBox");
        Assert.True(box.IsFocused);
        box.SelectionStart = box.SelectionEnd = 0; // no selection highlight in the picture
        Dispatcher.UIThread.RunJobs();
        Capture(window, dark ? "edit-dark" : "edit-light");
        var border = box.GetVisualDescendants().OfType<Border>().First(b => b.Name == "PART_BorderElement");
        Assert.Equal(Avalonia.Media.Colors.White, Assert.IsAssignableFrom<Avalonia.Media.ISolidColorBrush>(border.Background).Color);
        window.MouseMove(Center(window, box));
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(Avalonia.Media.Colors.White, Assert.IsAssignableFrom<Avalonia.Media.ISolidColorBrush>(border.Background).Color);
        Assert.Equal(Avalonia.Media.Colors.Black, Assert.IsAssignableFrom<Avalonia.Media.ISolidColorBrush>(box.Foreground).Color);
        await viewModel.DisposeAsync();
    }

    [Theory]
    [InlineData(0xffffff, 0x000000, 0xffffff)] // readable: the page's own colour
    [InlineData(0x1f4e79, 0xffffff, 0x1f4e79)] // white on a blue heading
    [InlineData(0x000000, 0x000000, 0xffffff)] // black on black
    [InlineData(0xffffff, 0xffffff, 0x2d2d30)] // white on white
    [InlineData(0xffffff, 0xffff99, 0x2d2d30)] // pale yellow on white
    public void Backdrop_IsAlwaysReadable(int paper, int text, int expected)
    {
        static PdfColor C(int rgb) => new((byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb);
        Assert.Equal(C(expected), TextEditorViewModel.Backdrop(C(paper), C(text)));
    }

    /// <summary>A drag that ends before the page's text is read (a slow machine) still selects what it went over.</summary>
    [AvaloniaFact]
    public async Task SelectTool_ADragBeforeTheTextIsRead_StillSelects()
    {
        using var temp = new TempFolder();
        var (window, viewModel) = Show(() => new FakeEngine(1) { TextDelay = TimeSpan.FromMilliseconds(400) });
        await viewModel.OpenPathAsync(temp.File("a.pdf"));
        var document = viewModel.SelectedDocument!;
        await WaitUntilAsync(() => document.Pages[0].Image is not null, "the page");
        document.IsSelectTool = true;
        Assert.Null(document.Pages[0].Text);

        window.MouseDown(PagePoint(window, document, 73, 105), MouseButton.Left);
        window.MouseMove(PagePoint(window, document, 100, 105), RawInputModifiers.LeftMouseButton);
        window.MouseMove(PagePoint(window, document, 127, 106), RawInputModifiers.LeftMouseButton);
        window.MouseUp(PagePoint(window, document, 127, 106), MouseButton.Left);
        await WaitUntilAsync(() => document.SelectedText == "Page 1 hel", $"the dragged text (now '{document.SelectedText}')");
    }

    /// <summary>Dragging over text selects it; the context menu's Copy text and Ctrl+C put it on the clipboard.</summary>
    [AvaloniaFact]
    public async Task SelectTool_DragSelectsAndCopies()
    {
        using var temp = new TempFolder();
        var ui = new FakeInteractions();
        var (window, viewModel) = Show(() => new FakeEngine(1), ui);
        await viewModel.OpenPathAsync(temp.File("a.pdf"));
        var document = viewModel.SelectedDocument!;
        await WaitUntilAsync(() => document.Pages[0].Image is not null, "the page");
        Assert.True(document.IsHandTool); // a document opens with the hand tool
        document.IsSelectTool = true;

        // "Page 1 hello": 6 points per character from x = 72; drag from "Page" to "hello", the press before the text is read.
        var from = PagePoint(window, document, 73, 105);
        window.MouseDown(from, MouseButton.Left);
        window.MouseMove(PagePoint(window, document, 100, 105), RawInputModifiers.LeftMouseButton);
        window.MouseMove(PagePoint(window, document, 127, 106), RawInputModifiers.LeftMouseButton);
        window.MouseUp(PagePoint(window, document, 127, 106), MouseButton.Left);
        await WaitUntilAsync(() => document.SelectedText == "Page 1 hel", $"the dragged text (now '{document.SelectedText}')");
        Assert.Single(document.Pages[0].SelectionRects);

        // A click outside the text clears the selection; a click on a word selects it.
        Click(window, PagePoint(window, document, 300, 160));
        await WaitUntilAsync(() => document.SelectedText.Length == 0, "the selection to clear");
        Click(window, PagePoint(window, document, 120, 105));
        await WaitUntilAsync(() => document.SelectedText == "hello", $"the word (now '{document.SelectedText}')");

        // Right click keeps the selection and opens the menu; Copy text copies.
        var at = PagePoint(window, document, 120, 105);
        window.MouseDown(at, MouseButton.Right);
        window.MouseUp(at, MouseButton.Right);
        Dispatcher.UIThread.RunJobs();
        Assert.Equal("hello", document.SelectedText);
        var list = window.GetVisualDescendants().OfType<ItemsControl>().First(c => c.Name == "PageList");
        var copy = list.ContextMenu!.Items.OfType<MenuItem>().First(i => i.Command == document.CopyTextCommand);
        Assert.True(copy.IsEffectivelyEnabled, "Copy text is enabled with a selection");
        copy.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        await WaitUntilAsync(() => ui.Clipboard == "hello", "the copied text");
        Assert.Equal(string.Format(System.Globalization.CultureInfo.CurrentCulture, SalPDF.UI.Resources.Strings.StatusTextCopied, 5), document.Status);
        list.ContextMenu.Close();

        Click(window, PagePoint(window, document, 75, 105));
        await WaitUntilAsync(() => document.SelectedText == "Page", "the first word");
        window.KeyPressQwerty(PhysicalKey.C, RawInputModifiers.Control);
        await WaitUntilAsync(() => ui.Clipboard == "Page", "Ctrl+C");
        await viewModel.DisposeAsync();
    }

    private static Border Surface(Window window, DocumentViewModel document, int page) =>
        window.GetVisualDescendants().OfType<Border>().First(b => b.Name == "PageSurface" && b.DataContext == document.Pages[page]);

    /// <summary>A point given in page points, in window coordinates.</summary>
    private static Point PagePoint(Window window, DocumentViewModel document, double x, double y)
    {
        var k = document.Pages[0].PointsToDip;
        return Surface(window, document, 0).TranslatePoint(new Point(x * k, y * k), window)!.Value;
    }

    private static Button EditorButton(Window window, System.Windows.Input.ICommand command) =>
        window.GetVisualDescendants().OfType<Button>().First(b => b.Command == command);

    private static Point Center(Window window, Control control) =>
        control.TranslatePoint(new Point(control.Bounds.Width / 2, control.Bounds.Height / 2), window)!.Value;

    private static void Click(Window window, Point at)
    {
        window.MouseDown(at, MouseButton.Left);
        window.MouseUp(at, MouseButton.Left);
        Dispatcher.UIThread.RunJobs();
    }

    /// <summary>Average of the colour channels of one pixel of a captured frame.</summary>
    private static int Gray(WriteableBitmap frame, int x, int y)
    {
        using var buffer = frame.Lock();
        var pixel = new byte[4];
        Marshal.Copy(buffer.Address + y * buffer.RowBytes + x * 4, pixel, 0, 4);
        return (pixel[0] + pixel[1] + pixel[2]) / 3;
    }
}
