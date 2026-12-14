// Copyright (C) 2026 Leo R Widodo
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
using SalPDF.Core.Imaging;
using SalPDF.Engine;
using SalPDF.Engine.MuPdf;
using SalPDF.UI.Resources;
using SalPDF.UI.ViewModels;
using Xunit;
using static SalPDF.UI.Tests.TestSupport;

namespace SalPDF.UI.Tests;

/// <summary>The objects tool: draw shapes and text boxes, put pictures on a page, select, move, size and format them.</summary>
public sealed class ObjectToolTests
{
    private static Border Surface(Window window, DocumentViewModel document) =>
        window.GetVisualDescendants().OfType<Border>().First(b => b.Name == "PageSurface" && b.DataContext == document.Pages[0]);

    /// <summary>A point given in page points, in window coordinates.</summary>
    private static Point PagePoint(Window window, DocumentViewModel document, double x, double y)
    {
        var k = document.Pages[0].PointsToDip;
        return Surface(window, document).TranslatePoint(new Point(x * k, y * k), window)!.Value;
    }

    private static async Task DragAsync(Window window, DocumentViewModel document, (double X, double Y) from, (double X, double Y) to)
    {
        // A change replaces the page's view model: wait for its page on screen.
        await WaitUntilAsync(() =>
        {
            window.UpdateLayout();
            return window.GetVisualDescendants().OfType<Border>().Any(b => b.Name == "PageSurface" && b.DataContext == document.Pages[0]);
        }, "the page on screen");
        window.MouseDown(PagePoint(window, document, from.X, from.Y), MouseButton.Left);
        Dispatcher.UIThread.RunJobs();
        await Task.Delay(50); // the page's objects are read in the background on the first click
        Dispatcher.UIThread.RunJobs();
        window.MouseMove(PagePoint(window, document, (from.X + to.X) / 2, (from.Y + to.Y) / 2), RawInputModifiers.LeftMouseButton);
        window.MouseMove(PagePoint(window, document, to.X, to.Y), RawInputModifiers.LeftMouseButton);
        window.MouseUp(PagePoint(window, document, to.X, to.Y), MouseButton.Left);
        Dispatcher.UIThread.RunJobs();
    }

    private static void SkipWithoutMuPdf()
    {
        if (MuPdfEngine.IsAvailable) return;
        Assert.False(Environment.GetEnvironmentVariable("SALPDF_REQUIRE_MUPDF") == "1", "salpdf_mupdf missing");
        Assert.Skip("Native salpdf_mupdf library not found.");
    }

    /// <summary>A 60 x 40 picture: a blue square on white.</summary>
    private static byte[] Picture()
    {
        var pixels = new byte[60 * 40 * 4];
        for (var y = 0; y < 40; y++)
            for (var x = 0; x < 60; x++)
            {
                var i = (y * 60 + x) * 4;
                var square = x is >= 20 and < 40 && y is >= 10 and < 30;
                (pixels[i], pixels[i + 1], pixels[i + 2], pixels[i + 3]) = square ? ((byte)200, (byte)40, (byte)20, (byte)255) : ((byte)255, (byte)255, (byte)255, (byte)255);
            }
        return PngWriter.EncodeRgba(new PdfBitmap(60, 40, 240, pixels));
    }

    private static IReadOnlyList<PageObject> Objects(DocumentViewModel document) => document.Session.Pages[0].Objects ?? [];

    [AvaloniaFact]
    public async Task Shapes_TextBoxesAndPictures_AreDrawnChangedAndSaved()
    {
        SkipWithoutMuPdf();
        using var temp = new TempFolder();
        var ui = new FakeInteractions();
        var (window, viewModel) = Show(() => new MuPdfEngine(), ui);
        await viewModel.OpenPathAsync(temp.File("real.pdf", MainWindowTests.MinimalPdf));
        var document = viewModel.SelectedDocument!;
        document.FitPageCommand.Execute(null);
        await WaitUntilAsync(() => document.Pages[0].Image is not null, "the page");

        // An octagon, drawn with a drag.
        document.InsertShapeCommand.Execute("Octagon");
        Assert.True(document.IsObjectTool);
        Assert.True(document.IsDrawingObject);
        Assert.Equal(Strings.ObjectDrawShapeHint, document.Status);
        await DragAsync(window, document, (100, 300), (220, 400));
        await WaitUntilAsync(() => Objects(document).Count == 1, "the octagon on the page");
        var shape = Assert.Single(Objects(document));
        Assert.Equal(ShapeKind.Octagon, shape.Shape);
        Assert.Equal(new PdfRect(100, 300, 120, 100), shape.Bounds);
        Assert.Equal(DocumentViewModel.ShapeFill, shape.Fill);
        var selection = Assert.IsType<ObjectSelectionViewModel>(document.ObjectSelection);
        Assert.Same(selection, document.Pages[0].ObjectSelection);
        Assert.False(document.IsDrawingObject);
        Assert.Equal(Strings.StatusObjectAdded, document.Status);
        await WaitUntilAsync(() => document.Pages[0].Image is not null, "the page with the shape");
        Capture(window, "objects-shape");

        // Moved by a drag; sized by its bottom-right handle; filled red from the format bar.
        await DragAsync(window, document, (160, 350), (200, 450));
        Assert.Equal(new PdfRect(140, 400, 120, 100), Objects(document)[0].Bounds);
        await DragAsync(window, document, (260, 500), (300, 520));
        Assert.Equal(new PdfRect(140, 400, 160, 120), Objects(document)[0].Bounds);
        document.ObjectSelection!.FillSwatch = ObjectSelectionViewModel.ColorsOrNone.First(s => s.Color == new PdfColor(0xFF, 0, 0));
        Assert.Equal(new PdfColor(0xFF, 0, 0), Objects(document)[0].Fill);
        Assert.Equal(shape.Id, document.ObjectSelection!.Item.Id);

        // A text box: a click puts it there at its usual width; typing, Esc, then Ctrl+B makes it bold.
        document.InsertTextBoxCommand.Execute(null);
        await DragAsync(window, document, (80, 560), (80, 560));
        Assert.True(document.ObjectSelection is { IsEditing: true, IsText: true });
        Dispatcher.UIThread.RunJobs();
        var editor = window.GetVisualDescendants().OfType<TextBox>().First(b => b.Name == "ObjectEditorBox");
        Assert.True(editor.IsFocused);
        window.KeyTextInput("Halo duniax");
        window.KeyPressQwerty(PhysicalKey.ArrowLeft, RawInputModifiers.None);
        window.KeyPressQwerty(PhysicalKey.Delete, RawInputModifiers.None); // the text box's own Delete
        Dispatcher.UIThread.RunJobs();
        Assert.Equal("Halo dunia", editor.Text);
        // Ctrl+A and Ctrl+Z are the text box's own while typing, not the window's (select the page, undo).
        window.KeyPressQwerty(PhysicalKey.A, RawInputModifiers.Control);
        window.KeyTextInput("Q");
        Dispatcher.UIThread.RunJobs();
        Assert.Equal("Q", editor.Text);
        Assert.Equal("", document.SelectedText);
        window.KeyPressQwerty(PhysicalKey.Z, RawInputModifiers.Control);
        Dispatcher.UIThread.RunJobs();
        Assert.Equal("Halo dunia", editor.Text);
        Assert.Equal(2, Objects(document).Count);
        Capture(window, "objects-typing");
        window.KeyPressQwerty(PhysicalKey.Escape, RawInputModifiers.None);
        Dispatcher.UIThread.RunJobs();
        var text = Objects(document).Single(o => o.Kind == PageObjectKind.Text);
        Assert.Equal("Halo dunia", text.Text);
        Assert.Equal(200, text.Bounds.Width, 1);
        Assert.InRange(text.Bounds.Height, 14, 40);
        window.KeyPressQwerty(PhysicalKey.B, RawInputModifiers.Control);
        Dispatcher.UIThread.RunJobs();
        Assert.True(Objects(document).Single(o => o.Kind == PageObjectKind.Text).Bold);
        Assert.Equal(["Octagon", "Text"], Objects(document).Select(o => o.Kind == PageObjectKind.Text ? "Text" : o.Shape.ToString()));

        // A picture from a file, then its white background made transparent.
        var picture = Path.Combine(temp.Path, "picture.png");
        await File.WriteAllBytesAsync(picture, Picture());
        ui.PickedFiles.Enqueue([picture]);
        await document.InsertImageCommand.ExecuteAsync(null);
        var image = Objects(document).Single(o => o.Kind == PageObjectKind.Image);
        Assert.Equal(45, image.Bounds.Width, 1); // 60 pixels at 96 an inch
        Assert.True(document.RemoveBackgroundCommand.CanExecute(null));
        ui.Dialog = dialog => dialog is RemoveBackgroundDialogViewModel { HasBackground: true };
        await document.RemoveBackgroundCommand.ExecuteAsync(null);
        Assert.IsType<RemoveBackgroundDialogViewModel>(ui.Dialogs[^1]);
        Assert.Equal(Strings.StatusBackgroundRemoved, document.Status);
        image = Objects(document).Single(o => o.Kind == PageObjectKind.Image);
        using (var check = new MuPdfEngine().CreateEmpty())
        {
            var pixels = check.DecodeImage(image.Image!);
            Assert.Equal(0, pixels.Pixels[3]); // the corner
            Assert.Equal(255, pixels.Pixels[(20 * 60 + 30) * 4 + 3]); // the square
        }
        await WaitUntilAsync(() => document.Pages[0].Image is not null, "the page with three objects");
        Capture(window, "objects-all");

        // Delete removes it; Undo brings it back. Esc drops the selection.
        window.KeyPressQwerty(PhysicalKey.Delete, RawInputModifiers.None);
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(2, Objects(document).Count);
        Assert.Null(document.ObjectSelection);
        document.UndoCommand.Execute(null);
        Assert.Equal(3, Objects(document).Count);

        var copy = Path.Combine(temp.Path, "objects.pdf");
        Assert.True(await document.SaveToAsync(copy));
        await viewModel.DisposeAsync();

        using var engine = new MuPdfEngine();
        using (var saved = engine.Open(copy))
        {
            var read = PageObjectWriter.Read(saved, 0);
            Assert.Equal(3, read.Count);
            Assert.Equal("Halo dunia", read.Single(o => o.Kind == PageObjectKind.Text).Text);
            Assert.Equal(new PdfRect(140, 400, 160, 120), read.Single(o => o.Kind == PageObjectKind.Shape).Bounds);
        }

        // Opened again: the objects can be selected and moved as before.
        var (window2, viewModel2) = Show(() => new MuPdfEngine(), new FakeInteractions());
        await viewModel2.OpenPathAsync(copy);
        var again = viewModel2.SelectedDocument!;
        again.FitPageCommand.Execute(null);
        await WaitUntilAsync(() => again.Pages[0].Image is not null, "the saved page");
        again.UseObjectToolCommand.Execute(null);
        Assert.Equal(Strings.ObjectsHint, again.Status);
        await DragAsync(window2, again, (220, 460), (220, 470));
        await WaitUntilAsync(() => again.Session.Pages[0].Objects is not null, "the moved shape");
        Assert.Equal(new PdfRect(140, 410, 160, 120), Objects(again).Single(o => o.Kind == PageObjectKind.Shape).Bounds);
        Assert.NotNull(Objects(again).Single(o => o.Kind == PageObjectKind.Image).ImageOf);
        await viewModel2.DisposeAsync();
    }

    [AvaloniaFact]
    public async Task ATurnedPage_RefusesObjects_AndTheRibbonHasAnInsertTab()
    {
        using var temp = new TempFolder();
        var (window, viewModel) = Show(() => new FakeEngine(1));
        await viewModel.OpenPathAsync(temp.File("doc.pdf"));
        var document = viewModel.SelectedDocument!;
        var tabs = window.FindControl<TabStrip>("RibbonTabs")!;
        tabs.SelectedIndex = 1;
        Dispatcher.UIThread.RunJobs();
        Assert.True(window.FindControl<Button>("InsertTextBoxButton")!.IsEffectivelyVisible);
        Capture(window, "ribbon-insert");

        document.RotateRightCommand.Execute(null);
        document.InsertShapeCommand.Execute(null);
        await document.ObjectPressedAsync(document.Pages[0], new Point(20, 20), 1);
        Assert.Equal(Strings.ObjectsRotatedPage, document.Status);
        Assert.Null(document.ObjectSelection);
        Assert.False(document.IsDrawingObject);
        document.IsHandTool = true;
        Assert.False(document.IsObjectTool);
        await viewModel.DisposeAsync();
    }
}
