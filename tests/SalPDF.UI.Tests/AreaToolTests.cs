// Copyright (C) 2026 Leo R Widodo
// SPDX-License-Identifier: AGPL-3.0-or-later

using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using SalPDF.Engine;
using SalPDF.Engine.MuPdf;
using SalPDF.UI.Resources;
using SalPDF.UI.ViewModels;
using Xunit;
using static SalPDF.UI.Tests.TestSupport;

namespace SalPDF.UI.Tests;

/// <summary>The area tool: select part of a page, copy, cut, erase, paste and move it, as in a photo editor.</summary>
public sealed class AreaToolTests
{
    private static Border Surface(Window window, DocumentViewModel document, int page) =>
        window.GetVisualDescendants().OfType<Border>().First(b => b.Name == "PageSurface" && b.DataContext == document.Pages[page]);

    /// <summary>A point given in page points, in window coordinates.</summary>
    private static Point PagePoint(Window window, DocumentViewModel document, double x, double y)
    {
        var k = document.Pages[0].PointsToDip;
        return Surface(window, document, 0).TranslatePoint(new Point(x * k, y * k), window)!.Value;
    }

    private static void Drag(Window window, DocumentViewModel document, (double X, double Y) from, (double X, double Y) to)
    {
        window.MouseDown(PagePoint(window, document, from.X, from.Y), MouseButton.Left);
        Dispatcher.UIThread.RunJobs();
        window.MouseMove(PagePoint(window, document, (from.X + to.X) / 2, (from.Y + to.Y) / 2), RawInputModifiers.LeftMouseButton);
        window.MouseMove(PagePoint(window, document, to.X, to.Y), RawInputModifiers.LeftMouseButton);
        Dispatcher.UIThread.RunJobs();
    }

    private static void Release(Window window, DocumentViewModel document, (double X, double Y) at)
    {
        window.MouseUp(PagePoint(window, document, at.X, at.Y), MouseButton.Left);
        Dispatcher.UIThread.RunJobs();
    }

    private static Point Center(Window window, Control control) =>
        control.TranslatePoint(new Point(control.Bounds.Width / 2, control.Bounds.Height / 2), window)!.Value;

    private static void SkipWithoutMuPdf()
    {
        if (MuPdfEngine.IsAvailable) return;
        Assert.False(Environment.GetEnvironmentVariable("SALPDF_REQUIRE_MUPDF") == "1", "salpdf_mupdf missing");
        Assert.Skip("Native salpdf_mupdf library not found.");
    }

    [AvaloniaFact]
    public async Task AreaTool_SelectsWithTheMouse_AndRefusesWhatItCannotDo()
    {
        DocumentViewModel.AreaClipboard = null;
        using var temp = new TempFolder();
        var (window, viewModel) = Show(() => new FakeEngine(2));
        await viewModel.OpenPathAsync(temp.File("doc.pdf"));
        var document = viewModel.SelectedDocument!;
        document.FitPageCommand.Execute(null);
        await WaitUntilAsync(() => document.Pages[0].Image is not null, "the page");
        document.UseAreaToolCommand.Execute(null);
        Assert.True(document.IsAreaTool);
        Assert.Equal(Strings.AreaHint, document.Status);

        await document.PasteAreaCommand.ExecuteAsync(null);
        Assert.Equal(Strings.AreaNothingToPaste, document.Status);

        Drag(window, document, (60, 80), (200, 150));
        Release(window, document, (200, 150));
        var area = Assert.IsType<AreaSelectionViewModel>(document.AreaSelection);
        Assert.Same(area, document.Pages[0].AreaSelection);
        Assert.True(area.IsPlain);
        Assert.Equal(60, area.Area.X, 1);
        Assert.Equal(140, area.Area.Width, 1);
        Assert.Equal(70, area.Area.Height, 1);
        Assert.Equal(Strings.AreaSelectedHint, document.Status);
        Capture(window, "area-select");

        // Esc drops it; a mere click selects nothing.
        window.KeyPressQwerty(PhysicalKey.Escape, RawInputModifiers.None);
        Dispatcher.UIThread.RunJobs();
        Assert.Null(document.AreaSelection);
        Assert.Null(document.Pages[0].AreaSelection);
        Drag(window, document, (300, 300), (300.5, 300.5));
        Release(window, document, (300.5, 300.5));
        Assert.Null(document.AreaSelection);

        // Leaving the tool drops the selection; a page turned in this edit cannot be edited.
        Drag(window, document, (60, 80), (200, 150));
        Release(window, document, (200, 150));
        Assert.NotNull(document.AreaSelection);
        document.IsHandTool = true;
        Assert.Null(document.AreaSelection);
        document.IsAreaTool = true;
        document.RotateRightCommand.Execute(null);
        Dispatcher.UIThread.RunJobs();
        document.AreaPressed(document.Pages[0], new Point(10, 10), onHandle: false);
        Assert.Null(document.AreaSelection);
        Assert.Equal(Strings.AreaRotatedPage, document.Status);
        await viewModel.DisposeAsync();
    }

    [AvaloniaFact]
    public async Task RealEngine_CopyMoveErasePaste_AreSavedInThePdf()
    {
        SkipWithoutMuPdf();
        DocumentViewModel.AreaClipboard = null;
        using var temp = new TempFolder();
        var (window, viewModel) = Show(() => new MuPdfEngine());
        await viewModel.OpenPathAsync(temp.File("real.pdf", MainWindowTests.MinimalPdf));
        var document = viewModel.SelectedDocument!;
        document.FitPageCommand.Execute(null);
        await WaitUntilAsync(() => document.Pages[0].Image is not null, "the page");
        document.IsAreaTool = true;
        Dispatcher.UIThread.RunJobs();

        // "Halo dunia / Hello world": 14 pt, baseline 182 from the top.
        Drag(window, document, (55, 166), (240, 188));
        Release(window, document, (240, 188));
        var selected = Assert.IsType<AreaSelectionViewModel>(document.AreaSelection);
        await document.CopyCommand.ExecuteAsync(null);
        Assert.Equal(Strings.StatusAreaCopied, document.Status);
        var copied = Assert.IsType<AreaPiece>(DocumentViewModel.AreaClipboard);
        Assert.Equal(selected.Area, copied.Area);
        Assert.Equal(55, copied.Area.X, 1);
        Assert.InRange(copied.Pixels.Width, 185 * 300 / 72 - 2, 185 * 300 / 72 + 2);

        // Dragging inside the selection lifts what it holds; Enter puts it down: erased there, drawn here, one step.
        Drag(window, document, (120, 178), (120, 268));
        await WaitUntilAsync(() => document.AreaSelection is { IsFloating: true }, "the lifted piece");
        window.MouseMove(PagePoint(window, document, 120, 278), RawInputModifiers.LeftMouseButton);
        Release(window, document, (120, 278));
        var moving = document.AreaSelection!;
        Assert.Equal(166 + 100, moving.Area.Y, 1);
        Assert.Equal(Strings.AreaPlaceHint, document.Status);
        Capture(window, "area-moving");
        window.KeyPressQwerty(PhysicalKey.Enter, RawInputModifiers.None);
        Dispatcher.UIThread.RunJobs();
        Assert.Null(document.AreaSelection);
        Assert.Equal(Strings.StatusAreaMoved, document.Status);
        Assert.Equal(2, document.Session.Pages[0].AreaEdits.Count);
        Assert.True(document.Session.IsModified);
        var text = await document.Renderer.GetTextAsync(document.Session.Pages[0]);
        Assert.DoesNotContain("Halo dunia", text.GetText(), StringComparison.Ordinal);

        // Select an empty place, paste into it (stretched to fill it), apply with the tool bar's button.
        Drag(window, document, (60, 400), (200, 440));
        Release(window, document, (200, 440));
        await document.PasteAreaCommand.ExecuteAsync(null);
        var pasted = Assert.IsType<AreaSelectionViewModel>(document.AreaSelection);
        Assert.True(pasted.IsFloating);
        Assert.Equal(60, pasted.Area.X, 1);
        Assert.Equal(400, pasted.Area.Y, 1);
        Assert.Equal(140, pasted.Area.Width, 1);
        Assert.Equal(40, pasted.Area.Height, 1);
        await WaitUntilAsync(() => document.Pages[0].Image is not null, "the edited page");
        Capture(window, "area-pasted");
        var apply = window.GetVisualDescendants().OfType<Button>().First(b => b.Command == pasted.ApplyCommand);
        window.MouseDown(Center(window, apply), MouseButton.Left);
        window.MouseUp(Center(window, apply), MouseButton.Left);
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(Strings.StatusAreaPasted, document.Status);
        Assert.Equal(3, document.Session.Pages[0].AreaEdits.Count);

        // Erase (Delete) keeps the selection, on the page as it now is; Undo takes the last step back.
        Drag(window, document, (60, 82), (540, 142));
        Release(window, document, (540, 142));
        await document.EraseAreaCommand.ExecuteAsync(null);
        Assert.Equal(Strings.StatusAreaErased, document.Status);
        Assert.Equal(4, document.Session.Pages[0].AreaEdits.Count);
        Assert.NotNull(document.AreaSelection);
        Assert.Same(document.Pages[0], document.AreaSelection!.Page);
        await WaitUntilAsync(() => document.Pages[0].Image is not null, "the erased page");
        Capture(window, "area-erased");
        document.UndoCommand.Execute(null);
        Assert.Equal(3, document.Session.Pages[0].AreaEdits.Count);
        document.RedoCommand.Execute(null);

        var copy = Path.Combine(temp.Path, "edited.pdf");
        Assert.True(await document.SaveToAsync(copy));
        await viewModel.DisposeAsync();

        using var engine = new MuPdfEngine();
        using var saved = engine.Open(copy);
        var savedText = saved.ExtractText(0).GetText();
        Assert.DoesNotContain("Halo dunia", savedText, StringComparison.Ordinal);
        Assert.DoesNotContain("SalPDF - MuPDF", savedText, StringComparison.Ordinal);
        Assert.Contains("Halo dunia", saved.ExtractText(1).GetText(), StringComparison.Ordinal); // the other page is untouched
        var bitmap = saved.Render(0, 72);
        int Dark(int x0, int y0, int x1, int y1)
        {
            var count = 0;
            for (var y = y0; y < y1; y++)
            for (var x = x0; x < x1; x++)
                if (bitmap.Pixels[y * bitmap.Stride + x * 4 + 1] < 100) count++;
            return count;
        }
        Assert.Equal(0, Dark(56, 166, 240, 188)); // where the line was
        Assert.True(Dark(56, 266, 240, 288) > 60, "The moved line shows below.");
        Assert.True(Dark(60, 400, 200, 440) > 40, "The pasted copy shows.");
        Assert.True(bitmap.Pixels[110 * bitmap.Stride + 300 * 4] > 240, "The blue band is erased.");
    }
}
