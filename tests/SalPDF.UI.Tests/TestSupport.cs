// Copyright (C) 2026 SalSoftware
// SPDX-License-Identifier: AGPL-3.0-or-later

using System.Diagnostics;
using Window = Avalonia.Controls.Window;
using Avalonia.Headless;
using Avalonia.Threading;
using SalPDF.Engine;
using SalPDF.UI.Services;
using SalPDF.UI.ViewModels;
using SalPDF.UI.Views;
using Xunit;

namespace SalPDF.UI.Tests;

internal static class TestSupport
{
    public static readonly Uri Source = new("https://example.invalid/source");

    /// <summary>Shows a main window; its dialogs and pickers are answered by <paramref name="ui"/> instead of real windows.</summary>
    public static (MainWindow Window, MainWindowViewModel ViewModel) Show(Func<IPdfEngine> engine, FakeInteractions? ui = null,
        SettingsStore? settings = null, Func<AppServices, AppServices>? configure = null)
    {
        var services = new AppServices(engine, new NoUpdateService(), [], Source);
        var viewModel = new MainWindowViewModel(configure?.Invoke(services) ?? services, settings);
        var window = new MainWindow(viewModel) { Width = 1000, Height = 700 };
        viewModel.Interactions = ui ?? new FakeInteractions();
        window.Show();
        Dispatcher.UIThread.RunJobs();
        return (window, viewModel);
    }

    /// <summary>Pumps the dispatcher until <paramref name="condition"/> holds (renders run on worker threads).</summary>
    public static async Task WaitUntilAsync(Func<bool> condition, string what, int timeoutMs = 10_000)
    {
        var clock = Stopwatch.StartNew();
        while (!condition())
        {
            if (clock.ElapsedMilliseconds > timeoutMs) Assert.Fail($"Timed out waiting for {what}.");
            Dispatcher.UIThread.RunJobs();
            await Task.Delay(10);
        }
        Dispatcher.UIThread.RunJobs();
    }

    public static void Capture(Window window, string name)
    {
        Dispatcher.UIThread.RunJobs();
        var frame = window.CaptureRenderedFrame();
        var dir = Environment.GetEnvironmentVariable("SALPDF_UI_CAPTURE_DIR");
        if (frame is not null && !string.IsNullOrEmpty(dir))
        {
            Directory.CreateDirectory(dir);
            frame.Save(Path.Combine(dir, $"{name}.png"), new Avalonia.Media.Imaging.PngBitmapEncoderOptions());
        }
    }
}

/// <summary>A temporary folder deleted with the test.</summary>
internal sealed class TempFolder : IDisposable
{
    public string Path { get; } = System.IO.Path.Combine(System.IO.Path.GetTempPath(), $"salpdf-ui-{Guid.NewGuid():N}");

    public TempFolder() => Directory.CreateDirectory(Path);

    /// <summary>A placeholder file: the fake engine never reads it, but the app checks that it exists.</summary>
    public string File(string name, string content = "%PDF-fake")
    {
        var path = System.IO.Path.Combine(Path, name);
        System.IO.File.WriteAllText(path, content);
        return path;
    }

    public void Dispose()
    {
        try { Directory.Delete(Path, recursive: true); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }
}

/// <summary>Scripted answers for everything the view models ask the window.</summary>
internal sealed class FakeInteractions : IMainWindowInteractions
{
    public Queue<string?> Passwords { get; } = new();
    public Queue<IReadOnlyList<string>> PickedFiles { get; } = new();
    public string? SaveFile { get; set; }
    public string? Folder { get; set; }
    public bool Confirm { get; set; } = true;
    public SaveChoice SaveChoice { get; set; } = SaveChoice.DontSave;
    public Func<DialogViewModel, bool>? Dialog { get; set; }
    public List<DialogViewModel> Dialogs { get; } = [];
    public List<string> Messages { get; } = [];
    public string? Clipboard { get; private set; }
    public int SaveQuestions { get; private set; }

    public Task<IReadOnlyList<string>> PickFilesAsync(FileKind kind, bool multiple) =>
        Task.FromResult(PickedFiles.Count > 0 ? PickedFiles.Dequeue() : (IReadOnlyList<string>)[]);

    public Task<string?> PickSaveFileAsync(FileKind kind, string suggestedName) => Task.FromResult(SaveFile);

    public Task<string?> PickFolderAsync() => Task.FromResult(Folder);

    public void JoinWindows() => throw new NotSupportedException();

    public Task<bool> ShowDialogAsync(DialogViewModel dialog)
    {
        Dialogs.Add(dialog);
        if (dialog is OpenPasswordDialogViewModel password)
        {
            if (Passwords.Count == 0 || Passwords.Dequeue() is not { } next) return Task.FromResult(false);
            password.Password = next;
            return Task.FromResult(true);
        }
        return Task.FromResult(Dialog?.Invoke(dialog) ?? dialog.CanAccept);
    }

    public Task<SaveChoice> AskSaveChangesAsync(string documentName)
    {
        SaveQuestions++;
        return Task.FromResult(SaveChoice);
    }

    public Task ShowMessageAsync(string message)
    {
        Messages.Add(message);
        return Task.CompletedTask;
    }

    /// <summary>Every progress window shown, and whether it is still open.</summary>
    public List<(ProgressViewModel Progress, bool Open)> ProgressWindows { get; } = [];

    public IDisposable ShowProgress(ProgressViewModel progress)
    {
        ProgressWindows.Add((progress, true));
        return new Closer(() =>
        {
            var i = ProgressWindows.FindIndex(p => p.Progress == progress);
            ProgressWindows[i] = (progress, false);
        });
    }

    private sealed class Closer(Action close) : IDisposable
    {
        public void Dispose() => close();
    }

    public Task<bool> ConfirmAsync(string message)
    {
        Messages.Add(message);
        return Task.FromResult(Confirm);
    }

    public Task SetClipboardTextAsync(string text)
    {
        Clipboard = text;
        return Task.CompletedTask;
    }

    public Task ShowAboutAsync() => Task.CompletedTask;

    public void ShowPresentation(DocumentViewModel document) { }

    public void OpenNewWindow() { }

    public List<DocumentViewModel> NewWindows { get; } = [];

    public void ShowInNewWindow(DocumentViewModel document) => NewWindows.Add(document);

    public List<string> Revealed { get; } = [];

    public void Reveal(string path) => Revealed.Add(path);

    public List<Uri> OpenedLinks { get; } = [];

    public void OpenLink(Uri address) => OpenedLinks.Add(address);

    /// <summary>How often the list of installed applications was opened.</summary>
    public int InstalledAppsOpened { get; private set; }

    public void OpenInstalledApps() => InstalledAppsOpened++;
}

internal sealed class FakeEngine(int pages) : IPdfEngine
{
    public string? Password { get; init; }

    /// <summary>What the file allows without its permissions password (copy &amp; print restriction).</summary>
    public PdfPermissions Restricted { get; init; } = PdfPermissions.All;

    public string? PermissionsPassword { get; init; }

    /// <summary>How long reading a page's text takes (a slow machine).</summary>
    public TimeSpan TextDelay { get; init; }

    public string Name => "fake";
    public string Version => "1";
    public PdfEngineCapabilities Capabilities => PdfEngineCapabilities.Render | PdfEngineCapabilities.StructuredText;
    public IPdfDocument CreateEmpty() => new FakeDocument(0);
    public void Dispose() { }

    public IPdfDocument Open(string path, string? password = null) =>
        Password is null || Password == password || (PermissionsPassword is not null && PermissionsPassword == password)
            ? new FakeDocument(pages)
            {
                Permissions = PermissionsPassword is not null && password == PermissionsPassword ? PdfPermissions.All : Restricted,
                TextDelay = TextDelay,
            }
            : throw new PdfPasswordException();
}

/// <summary>
/// A4 pages with a grey frame and a dark bar whose width grows with the page number. Each page has one line of text,
/// "Page N hello", 6 points per character at y = 100.
/// </summary>
internal sealed class FakeDocument(int pages) : IPdfDocument
{
    public int PageCount => pages;
    public bool IsEncrypted => false;
    public PdfPermissions Permissions { get; init; } = PdfPermissions.All;
    public TimeSpan TextDelay { get; init; }
    public void Dispose() { }
    public PdfSize GetPageSize(int pageIndex) => new(595, 842);
    public int GetPageRotation(int pageIndex) => 0;

    public PdfBitmap Render(int pageIndex, double dpi, CancellationToken cancellationToken = default)
    {
        var width = (int)Math.Round(595 * dpi / 72);
        var height = (int)Math.Round(842 * dpi / 72);
        var pixels = new byte[width * height * 4];
        for (var y = 0; y < height; y++)
        for (var x = 0; x < width; x++)
        {
            var i = (y * width + x) * 4;
            var frame = x < 4 || y < 4 || x >= width - 4 || y >= height - 4;
            var bar = y > height / 10 && y < height / 10 + 30 && x > width / 10 && x < width / 10 + 80 * (pageIndex + 1);
            var value = frame ? (byte)160 : bar ? (byte)40 : (byte)255;
            pixels[i] = pixels[i + 1] = pixels[i + 2] = value;
            pixels[i + 3] = 255;
        }
        return new PdfBitmap(width, height, width * 4, pixels);
    }

    public static string TextOf(int pageIndex) => $"Page {pageIndex + 1} hello";

    public StructuredTextPage ExtractText(int pageIndex)
    {
        if (TextDelay > TimeSpan.Zero) Thread.Sleep(TextDelay);
        var text = TextOf(pageIndex);
        var chars = text.Select((c, i) => new TextChar(c.ToString(), new PdfRect(72 + i * 6, 100, 6, 10), "Helvetica", 10, TextStyle.None, PdfColor.Black)).ToList();
        var bounds = new PdfRect(72, 100, chars.Count * 6, 10);
        return new StructuredTextPage(GetPageSize(pageIndex), [new TextBlock(bounds, [new TextLine(bounds, chars)])]);
    }

    public IReadOnlyList<PdfImageInfo> ExtractImages(int pageIndex) => [];
    public IReadOnlyList<PdfPathSegment> ExtractLines(int pageIndex) => [];
    public void SetPageRotation(int pageIndex, int degrees) => throw new NotSupportedException();
    public void DeletePage(int pageIndex) => throw new NotSupportedException();
    public void MovePage(int fromIndex, int toIndex) => throw new NotSupportedException();
    public void InsertPageFrom(IPdfDocument source, int sourcePageIndex, int destinationIndex) => throw new NotSupportedException();
    public void AddText(int pageIndex, string text, double x, double y, double fontSize, PdfColor color, double opacity = 1, double rotation = 0) => throw new NotSupportedException();
    public double MeasureText(string text, double fontSize, TextStyle style = TextStyle.None) => text.Length * fontSize * 0.5;
    public double MeasureText(string text, double fontSize, StandardFont font, TextStyle style) => text.Length * fontSize * 0.5;
    public void FlattenPage(int pageIndex, double dpi) => throw new NotSupportedException();
    public void Redact(int pageIndex, PdfRect area) => throw new NotSupportedException();
    public string? GetMetadata(string key) => null;
    public void SetMetadata(string key, string value) => throw new NotSupportedException();
    public string? GetPageDictionaryString(int pageIndex, string key) => null;
    public void Save(string path, PdfSaveOptions options) => throw new NotSupportedException();
}
