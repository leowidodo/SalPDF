// Copyright (C) 2026 SalSoftware
// SPDX-License-Identifier: AGPL-3.0-or-later

using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using SalPDF.Engine;
using SalPDF.Engine.MuPdf;
using SalPDF.UI.Resources;
using SalPDF.UI.Services;
using SalPDF.UI.ViewModels;
using SalPDF.UI.Views;
using SkiaSharp;
using Xunit;
using static SalPDF.UI.Tests.TestSupport;

namespace SalPDF.UI.Tests;

/// <summary>The tasks of Explorer's "SalPDF" menu.</summary>
public sealed class QuickTaskTests
{
    private sealed class FakeWindows : IQuickTaskWindows
    {
        public List<DialogViewModel> Asked { get; } = [];
        public List<string> Opened { get; } = [];
        public int Fronted { get; private set; }

        /// <summary>Answers a dialog; <c>null</c> accepts it at once.</summary>
        public Func<DialogViewModel, Task<bool>>? Answer { get; set; }

        public Task<bool> AskAsync(DialogViewModel dialog)
        {
            Asked.Add(dialog);
            return Answer?.Invoke(dialog) ?? Task.FromResult(dialog.CanAccept);
        }

        public void BringToFront(DialogViewModel dialog) => Fronted++;

        public Task<IReadOnlyList<string>> PickAsync(DialogViewModel dialog) => Task.FromResult<IReadOnlyList<string>>([]);

        public void ShowTasks() { }

        public void Open(string path) => Opened.Add(path);
    }

    private static void SkipWithoutMuPdf()
    {
        if (MuPdfEngine.IsAvailable) return;
        Assert.False(Environment.GetEnvironmentVariable("SALPDF_REQUIRE_MUPDF") == "1", "salpdf_mupdf missing");
        Assert.Skip("Native salpdf_mupdf library not found.");
    }

    private static QuickTasksViewModel Tasks(IQuickTaskWindows windows, Func<IPdfEngine>? engine = null) =>
        new(new AppServices(engine ?? (() => new MuPdfEngine()), new NoUpdateService(), [], Source), NullLog.Instance, windows);

    private static string Pdf(TempFolder temp, string name, params string[] pages)
    {
        var path = Path.Combine(temp.Path, name);
        using var document = SKDocument.CreatePdf(path);
        using var font = new SKFont(SKTypeface.Default, 20);
        using var paint = new SKPaint();
        foreach (var text in pages)
        {
            document.BeginPage(300, 300).DrawText(text, 40, 100, font, paint);
            document.EndPage();
        }
        document.Close();
        return path;
    }

    private static string[] Texts(string path)
    {
        using var engine = new MuPdfEngine();
        using var document = engine.Open(path);
        return [.. Enumerable.Range(0, document.PageCount).Select(i => document.ExtractText(i).GetText().Trim())];
    }

    private static Task Finished(QuickTasksViewModel tasks) => WaitUntilAsync(() => tasks.Tasks.Count > 0 && !tasks.IsRunning, "the tasks", 60_000);

    [AvaloniaFact]
    public async Task Combine_GathersFilesArrivingOneByOne_AndAsksOnce()
    {
        SkipWithoutMuPdf();
        using var temp = new TempFolder();
        var windows = new FakeWindows();
        var answer = new TaskCompletionSource<bool>();
        windows.Answer = _ => answer.Task;
        var tasks = Tasks(windows);
        var originals = new[] { Pdf(temp, "Bab 10.pdf", "ten"), Pdf(temp, "Bab 1.pdf", "one", "one more"), Pdf(temp, "Bab 2.pdf", "two") };
        temp.File("Combined.pdf"); // is not replaced
        var before = originals.Select(File.ReadAllBytes).ToList();

        // As Windows does it: one start for each file.
        var first = tasks.StartAsync(new QuickRequest(QuickAction.Combine, [originals[0]]));
        await tasks.StartAsync(new QuickRequest(QuickAction.Combine, [originals[1]]));
        var dialog = Assert.IsType<MergeDialogViewModel>(Assert.Single(windows.Asked));
        answer.SetResult(true);
        await tasks.StartAsync(new QuickRequest(QuickAction.Combine, [originals[2]])); // a slow one, after the click
        await first;
        Assert.Equal(["Bab 1.pdf", "Bab 2.pdf", "Bab 10.pdf"], dialog.Files.Select(Path.GetFileName));
        await Finished(tasks);

        var task = Assert.Single(tasks.Tasks);
        Assert.True(task.IsDone, task.Text);
        Assert.Equal($"{Strings.MergedFileName} (2).pdf", Path.GetFileName(task.Result));
        Assert.Equal(["one", "one more", "two", "ten"], Texts(task.Result!));
        Assert.Equal(before, originals.Select(File.ReadAllBytes));
        task.OpenCommand.Execute(null);
        tasks.OpenFolderCommand.Execute(null);
        Assert.Equal([task.Result!, temp.Path], windows.Opened);
        Assert.Single(windows.Asked);
    }

    [AvaloniaFact]
    public async Task Combine_GivenUp_MakesNothing()
    {
        using var temp = new TempFolder();
        var windows = new FakeWindows { Answer = _ => Task.FromResult(false) };
        var tasks = Tasks(windows, () => new FakeEngine(1));
        var first = tasks.StartAsync(new QuickRequest(QuickAction.Combine, [temp.File("a.pdf")]));
        await tasks.StartAsync(new QuickRequest(QuickAction.Combine, [temp.File("b.pdf")])); // arrives after Cancel
        await first;
        Assert.Single(windows.Asked);
        Assert.Empty(tasks.Tasks);
    }

    [AvaloniaFact]
    public async Task Split_AsksOnceForAllFiles_AndMakesAFolderForEach()
    {
        SkipWithoutMuPdf();
        using var temp = new TempFolder();
        var windows = new FakeWindows();
        var answer = new TaskCompletionSource<bool>();
        windows.Answer = _ => answer.Task;
        var tasks = Tasks(windows);
        var first = tasks.StartAsync(new QuickRequest(QuickAction.Split, [Pdf(temp, "long.pdf", "a", "b", "c")]));
        await tasks.StartAsync(new QuickRequest(QuickAction.Split, [Pdf(temp, "short.pdf", "x")]));
        var dialog = Assert.IsType<SplitDialogViewModel>(Assert.Single(windows.Asked));
        Assert.Contains("2", dialog.Subject, StringComparison.Ordinal);
        dialog.ByRanges = true;
        Assert.False(dialog.CanAccept);
        dialog.RangesText = "1-2, 3";
        Assert.True(dialog.CanAccept, dialog.Problem);
        answer.SetResult(true);
        await first;
        await Finished(tasks);

        Assert.Equal([QuickTaskState.Done, QuickTaskState.Failed], tasks.Tasks.Select(t => t.State)); // the short one has no page 3
        Assert.Equal($"long - {Strings.QuickSplitFolder}", Path.GetFileName(tasks.Tasks[0].Result));
        var parts = Directory.GetFiles(tasks.Tasks[0].Result!).Order(StringComparer.Ordinal).ToList();
        Assert.Equal([["a", "b"], ["c"]], parts.Select(Texts));
        Assert.Single(Directory.GetDirectories(temp.Path));
        Assert.Equal(Strings.QuickFinishedWithErrors, tasks.Summary);
    }

    [AvaloniaFact]
    public async Task Convert_Compress_AndPictures_RunWithoutQuestions()
    {
        SkipWithoutMuPdf();
        using var temp = new TempFolder();
        var windows = new FakeWindows();
        var tasks = Tasks(windows);
        var pdf = Pdf(temp, "report.pdf", "Hello from the report");
        using (var bitmap = new SKBitmap(200, 100))
        {
            bitmap.Erase(SKColors.SeaGreen);
            using var file = File.Create(Path.Combine(temp.Path, "photo.png"));
            bitmap.Encode(file, SKEncodedImageFormat.Png, 90);
        }
        foreach (var action in new[] { QuickAction.ToWord, QuickAction.ToExcel, QuickAction.ToPowerPoint, QuickAction.Compress })
            await tasks.StartAsync(new QuickRequest(action, [pdf]));
        await tasks.StartAsync(new QuickRequest(QuickAction.ToPdf, [Path.Combine(temp.Path, "photo.png")]));
        await Finished(tasks);

        Assert.Empty(windows.Asked);
        Assert.All(tasks.Tasks, t => Assert.True(t.IsDone, t.Text));
        foreach (var name in new[] { "report.docx", "report.xlsx", "report.pptx", "photo.pdf" }) Assert.True(new FileInfo(Path.Combine(temp.Path, name)).Length > 0, name);
        var compressed = tasks.Tasks[3];
        Assert.True(compressed.Result is null ? compressed.Note == Strings.QuickNotSmaller : new FileInfo(compressed.Result).Length < new FileInfo(pdf).Length);
        Assert.Equal(compressed.Result is null ? 6 : 7, Directory.GetFiles(temp.Path).Length); // no leftovers

        // Again: beside the first result.
        await tasks.StartAsync(new QuickRequest(QuickAction.ToWord, [pdf]));
        await Finished(tasks);
        Assert.Equal("report (2).docx", Path.GetFileName(tasks.Tasks[^1].Result));
    }

    [AvaloniaFact]
    public async Task Problems_AreShownInTheirLine_AndTheOthersGoOn()
    {
        SkipWithoutMuPdf();
        using var temp = new TempFolder();
        var tasks = Tasks(new FakeWindows());
        await tasks.StartAsync(new QuickRequest(QuickAction.ToWord, [temp.File("broken.pdf", "no pdf at all"), Pdf(temp, "good.pdf", "fine"), temp.File("notes.txt")]));
        await Finished(tasks);
        Assert.Equal(["notes.txt", "broken.pdf", "good.pdf"], tasks.Tasks.Select(t => t.Name));
        Assert.Equal([QuickTaskState.Failed, QuickTaskState.Failed, QuickTaskState.Done], tasks.Tasks.Select(t => t.State));
        Assert.Equal(Strings.QuickWrongKind, tasks.Tasks[0].Text);
        Assert.NotEmpty(tasks.Tasks[1].Text);
    }

    [AvaloniaFact]
    public async Task ARestrictedPdf_IsNotConverted()
    {
        using var temp = new TempFolder();
        var tasks = Tasks(new FakeWindows(), () => new FakeEngine(1) { Restricted = PdfPermissions.Print });
        await tasks.StartAsync(new QuickRequest(QuickAction.ToWord, [temp.File("a.pdf")]));
        await Finished(tasks);
        Assert.Equal(Strings.CopyForbidden, Assert.Single(tasks.Tasks).Text);
        Assert.Single(Directory.GetFiles(temp.Path));
    }

    [AvaloniaTheory]
    [InlineData("en"), InlineData("id"), InlineData("ru"), InlineData("ar")]
    public async Task TheWindow_ShowsWhatHappens_AndClosingItStopsTheRest(string language)
    {
        var before = Strings.Culture;
        Strings.Culture = new System.Globalization.CultureInfo(language);
        try
        {
            using var temp = new TempFolder();
            var running = new TaskCompletionSource<bool>();
            // The password question keeps the second file waiting.
            var windows = new FakeWindows { Answer = _ => running.Task };
            var tasks = Tasks(windows, () => new FakeEngine(1) { Password = "secret" });
            await tasks.StartAsync(new QuickRequest(QuickAction.Compress, [temp.File("Laporan tahunan 2026.pdf"), temp.File("Lampiran.pdf"), temp.File("catatan.txt")]));
            var window = new QuickTasksWindow { DataContext = tasks };
            window.Show();
            await WaitUntilAsync(() => tasks.Tasks[1].IsRunning, "the first file");
            Capture(window, $"quick-tasks-{language}");
            var closed = false;
            window.Closed += (_, _) => closed = true;
            window.Close();
            Dispatcher.UIThread.RunJobs();
            Assert.False(closed); // first the running task ends
            running.SetResult(false);
            await WaitUntilAsync(() => closed, "the window to close");
            Assert.Equal([QuickTaskState.Failed, QuickTaskState.Cancelled, QuickTaskState.Cancelled], tasks.Tasks.Select(t => t.State));
        }
        finally
        {
            Strings.Culture = before;
        }
    }
}
