// Copyright (C) 2026 SalSoftware
// SPDX-License-Identifier: AGPL-3.0-or-later

using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using SalPDF.Core;
using SalPDF.UI.Resources;
using SalPDF.UI.ViewModels;
using SalPDF.UI.Views;
using Xunit;
using static SalPDF.UI.Tests.TestSupport;

namespace SalPDF.UI.Tests;

/// <summary>Many files at once: their order, the list they are dragged in, and inserting them in one go.</summary>
public sealed class ManyFilesTests
{
    private static string[] Sources(DocumentViewModel document) => [.. document.Session.Pages.Select(p => Path.GetFileNameWithoutExtension(p.Source.Path))];

    [Fact]
    public void Files_AreInTheOrderOfTheirNumbers()
    {
        var english = CultureInfo.GetCultureInfo("en");
        Assert.Equal(["/a/Bab 1.pdf", "/a/bab 2.pdf", "/a/Bab 10.pdf", "/a/Lampiran.pdf"],
            FileNames.InOrder(["/a/Bab 10.pdf", "/a/Lampiran.pdf", "/a/bab 2.pdf", "/a/Bab 1.pdf"], english));
        Assert.Equal(["Report.pdf", "Report 2.pdf"], FileNames.InOrder(["Report 2.pdf", "Report.pdf"], english));
    }

    [Fact]
    public void AFreeName_NeverIsAFileThatExists()
    {
        using var temp = new TempFolder();
        Assert.Equal(Path.Combine(temp.Path, "Report.docx"), FileNames.Free(temp.Path, "Report", ".docx"));
        temp.File("Report.docx");
        temp.File("Report (2).docx");
        Assert.Equal(Path.Combine(temp.Path, "Report (3).docx"), FileNames.Free(temp.Path, "Report", ".docx"));
        Directory.CreateDirectory(Path.Combine(temp.Path, "Parts"));
        Assert.Equal(Path.Combine(temp.Path, "Parts (2)"), FileNames.Free(temp.Path, "Parts", ""));
    }

    [Fact]
    public void Merge_TakesOnlyWhatBelongsThere_AndKeepsTheOrderOfTheUser()
    {
        var dialog = new MergeDialogViewModel(() => Task.FromResult<IReadOnlyList<string>>([]), []);
        dialog.Arrive(["b10.pdf"]);
        dialog.Arrive(["b2.pdf", "notes.txt"]);
        dialog.Arrive(["b1.pdf"]);
        Assert.Equal(["b1.pdf", "b2.pdf", "b10.pdf"], dialog.Files);
        dialog.Move(2, 0);
        dialog.Arrive(["a.pdf"]); // from now on new files go last
        Assert.Equal(["b10.pdf", "b1.pdf", "b2.pdf", "a.pdf"], dialog.Files);
        dialog.SortByNameCommand.Execute(null);
        Assert.Equal(["a.pdf", "b1.pdf", "b2.pdf", "b10.pdf"], dialog.Files);
    }

    [AvaloniaFact]
    public void TheList_IsOrderedByDraggingAndByKeys()
    {
        var dialog = new MergeDialogViewModel(() => Task.FromResult<IReadOnlyList<string>>([]), Enumerable.Range(1, 12).Select(i => $"/files/Bab {i}.pdf"));
        var window = new DialogWindow(dialog);
        window.Show();
        Dispatcher.UIThread.RunJobs();
        var list = window.GetVisualDescendants().OfType<ListBox>().Single(l => l.Name == "FileList");
        Point On(int index)
        {
            var item = list.ContainerFromIndex(index)!;
            return item.TranslatePoint(new Point(60, item.Bounds.Height / 2), window)!.Value;
        }

        window.MouseDown(On(0), MouseButton.Left);
        window.MouseMove(On(0) + new Point(0, 8), RawInputModifiers.LeftMouseButton);
        window.MouseMove(On(2), RawInputModifiers.LeftMouseButton);
        Dispatcher.UIThread.RunJobs();
        Capture(window, "merge-drag");
        window.MouseUp(On(2), MouseButton.Left);
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(["/files/Bab 2.pdf", "/files/Bab 3.pdf", "/files/Bab 1.pdf", "/files/Bab 4.pdf"], dialog.Files.Take(4));
        Assert.Equal(2, dialog.SelectedIndex);

        window.KeyPressQwerty(PhysicalKey.ArrowUp, RawInputModifiers.Alt);
        Dispatcher.UIThread.RunJobs();
        Assert.Equal("/files/Bab 1.pdf", dialog.Files[1]);
        window.KeyPressQwerty(PhysicalKey.Delete, RawInputModifiers.None);
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(["/files/Bab 2.pdf", "/files/Bab 3.pdf"], dialog.Files.Take(2));
        Assert.Equal(11, dialog.Files.Count);

        // Letting go ends it: moving the mouse afterwards does nothing.
        window.MouseMove(On(5), RawInputModifiers.None);
        Assert.Equal("/files/Bab 3.pdf", dialog.Files[1]);
        window.Close();
    }

    [AvaloniaFact]
    public async Task Insert_TakesManyFilesAtOnce_AsOneStep()
    {
        using var temp = new TempFolder();
        var ui = new FakeInteractions();
        var (_, viewModel) = Show(() => new FakeEngine(2), ui);
        await viewModel.OpenPathAsync(temp.File("main.pdf"));
        var document = viewModel.SelectedDocument!;
        ui.PickedFiles.Enqueue([temp.File("Bab 10.pdf"), temp.File("Bab 2.pdf"), temp.File("Bab 1.pdf")]);
        await document.InsertCommand.ExecuteAsync(null);
        Assert.Equal(["main", "Bab 1", "Bab 1", "Bab 2", "Bab 2", "Bab 10", "Bab 10", "main"], Sources(document));
        Assert.Equal(string.Format(CultureInfo.CurrentCulture, Strings.StatusInsertedFiles, 6, 3), document.Status);
        document.UndoCommand.Execute(null);
        Assert.Equal(["main", "main"], Sources(document));

        // Nothing picked: no dialog.
        var asked = ui.Dialogs.Count;
        await document.InsertCommand.ExecuteAsync(null);
        Assert.Equal(asked, ui.Dialogs.Count);
        await viewModel.DisposeAsync();
    }

    [AvaloniaFact]
    public async Task Insert_WithoutThePassword_ChangesNothing()
    {
        using var temp = new TempFolder();
        var ui = new FakeInteractions();
        ui.Passwords.Enqueue("secret"); // for the document itself; the inserted file gets none
        var (_, viewModel) = Show(() => new FakeEngine(2) { Password = "secret" }, ui);
        await viewModel.OpenPathAsync(temp.File("main.pdf"));
        var document = viewModel.SelectedDocument!;
        await document.InsertFilesAsync([temp.File("a.pdf"), temp.File("b.pdf")], 0);
        Assert.Equal(["main", "main"], Sources(document));
        Assert.Equal(Strings.StatusCancelled, document.Status);
        await viewModel.DisposeAsync();
    }

    [AvaloniaFact]
    public async Task FilesHeldOverTheThumbnails_ShowTheRedLine_AndGoInThere()
    {
        using var temp = new TempFolder();
        var (window, viewModel) = Show(() => new FakeEngine(3));
        window.Height = 1000;
        await viewModel.OpenPathAsync(temp.File("main.pdf"));
        var document = viewModel.SelectedDocument!;
        await WaitUntilAsync(() => document.Pages[0].Image is not null, "the page");
        var list = window.GetVisualDescendants().OfType<ListBox>().First(l => l.Name == "Thumbnails");
        var line = window.GetVisualDescendants().OfType<Border>().First(l => l.Name == "PageDropLine");
        var second = list.ContainerFromIndex(1)!;
        var at = second.TranslatePoint(new Point(second.Bounds.Width / 2, second.Bounds.Height * 0.2), window)!.Value;

        using var files = new DataTransfer();
        foreach (var name in new[] { "Bab 2.pdf", "Bab 1.pdf" })
            files.Add(DataTransferItem.CreateFile(await window.StorageProvider.TryGetFileFromPathAsync(new Uri(temp.File(name))) ?? throw new InvalidOperationException(name)));
        window.DragDrop(at, Avalonia.Input.Raw.RawDragEventType.DragEnter, files, DragDropEffects.Copy);
        window.DragDrop(at, Avalonia.Input.Raw.RawDragEventType.DragOver, files, DragDropEffects.Copy);
        Dispatcher.UIThread.RunJobs();
        Assert.True(line.IsVisible);
        Assert.False(window.FindControl<Border>("DropHint")!.IsVisible);
        Capture(window, "files-over-thumbnails");
        window.DragDrop(at, Avalonia.Input.Raw.RawDragEventType.Drop, files, DragDropEffects.Copy);
        await WaitUntilAsync(() => document.Pages.Count == 9, "the files");
        Assert.Equal(["main", "Bab 1", "Bab 1", "Bab 1", "Bab 2", "Bab 2", "Bab 2", "main", "main"], Sources(document));
        Assert.Single(viewModel.Documents); // not opened as well
        Assert.False(line.IsVisible);

        // On the page they open in tabs, as before.
        var middle = new Point(window.Bounds.Width * 0.6, window.Bounds.Height * 0.6);
        window.DragDrop(middle, Avalonia.Input.Raw.RawDragEventType.DragEnter, files, DragDropEffects.Copy);
        window.DragDrop(middle, Avalonia.Input.Raw.RawDragEventType.DragOver, files, DragDropEffects.Copy);
        Assert.True(window.FindControl<Border>("DropHint")!.IsVisible);
        window.DragDrop(middle, Avalonia.Input.Raw.RawDragEventType.Drop, files, DragDropEffects.Copy);
        await WaitUntilAsync(() => viewModel.Documents.Count == 3, "the tabs");
        await viewModel.DisposeAsync();
    }
}
