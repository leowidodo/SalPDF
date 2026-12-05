// Copyright (C) 2026 Leo R Widodo
// SPDX-License-Identifier: AGPL-3.0-or-later

using System.Globalization;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using SalPDF.Engine;
using SalPDF.Engine.MuPdf;
using SalPDF.UI.Resources;
using SalPDF.UI.Services;
using SalPDF.UI.ViewModels;
using SalPDF.UI.Views;
using Xunit;

namespace SalPDF.UI.Tests;

public sealed class MainWindowTests
{
    private static readonly Uri Source = new("https://example.invalid/source");

    [Fact]
    public void Strings_ExistInEnglishAndIndonesian()
    {
        Assert.Equal("Open…", Strings.ResourceManager.GetString(nameof(Strings.Open), CultureInfo.InvariantCulture));
        Assert.Equal("Buka…", Strings.ResourceManager.GetString(nameof(Strings.Open), new CultureInfo("id-ID")));
        var neutral = Strings.ResourceManager.GetResourceSet(CultureInfo.InvariantCulture, true, false)!;
        foreach (System.Collections.DictionaryEntry entry in neutral)
            Assert.False(string.IsNullOrWhiteSpace(Strings.ResourceManager.GetString((string)entry.Key, new CultureInfo("id"))), (string)entry.Key);
    }

    [AvaloniaFact]
    public async Task EmptyWindow_ShowsHint()
    {
        var (window, viewModel) = Show(new FakeEngine(pages: 1));
        Assert.True(viewModel.ShowEmptyHint);
        Assert.False(viewModel.HasDocument);
        Capture(window, "empty");
        await viewModel.DisposeAsync();
    }

    [AvaloniaFact]
    public async Task OpenNavigateAndZoom_RendersPages()
    {
        var (window, viewModel) = Show(new FakeEngine(pages: 3));
        var labelChanged = false;
        viewModel.PropertyChanged += (_, e) => labelChanged |= e.PropertyName == nameof(MainWindowViewModel.PageLabel);
        await viewModel.OpenPathAsync("sample.pdf");
        Assert.True(labelChanged);
        Assert.Equal(3, viewModel.PageCount);
        Assert.Equal("1 / 3", viewModel.PageLabel);
        var width100 = viewModel.PageImage!.PixelSize.Width;

        await viewModel.NextPageCommand.ExecuteAsync(null);
        Assert.Equal(1, viewModel.PageIndex);
        await viewModel.ZoomInCommand.ExecuteAsync(null);
        Assert.Equal(1.1, viewModel.Zoom);
        Assert.True(viewModel.PageImage!.PixelSize.Width > width100);
        Assert.Equal("sample.pdf - SalPDF", viewModel.Title);
        Capture(window, "fake-document");
        await viewModel.DisposeAsync();
    }

    [AvaloniaFact]
    public async Task ProtectedDocument_AsksForPasswordUntilCorrect()
    {
        var (_, viewModel) = Show(new FakeEngine(pages: 1) { Password = "secret" });
        await viewModel.OpenPathAsync("locked.pdf");
        Assert.True(viewModel.IsPasswordRequired);
        Assert.Equal(Strings.PasswordPrompt, viewModel.PasswordPrompt);

        viewModel.Password = "wrong";
        await viewModel.UnlockCommand.ExecuteAsync(null);
        Assert.True(viewModel.IsPasswordRequired);
        Assert.Equal(Strings.PasswordWrong, viewModel.PasswordPrompt);

        viewModel.Password = "secret";
        await viewModel.UnlockCommand.ExecuteAsync(null);
        Assert.False(viewModel.IsPasswordRequired);
        Assert.Equal(1, viewModel.PageCount);
        await viewModel.DisposeAsync();
    }

    [AvaloniaFact]
    public async Task MissingEngine_IsReportedNotThrown()
    {
        var (_, viewModel) = Show(() => throw new PlatformNotSupportedException());
        await viewModel.OpenPathAsync("sample.pdf");
        Assert.Equal(Strings.EngineMissing, viewModel.Status);
        await viewModel.DisposeAsync();
    }

    [AvaloniaFact]
    public async Task UpdateCheck_WhenNotInstalled_SaysSo()
    {
        var (_, viewModel) = Show(new FakeEngine(pages: 1));
        await viewModel.CheckForUpdatesCommand.ExecuteAsync(null);
        Assert.Equal(Strings.UpdateNotInstalled, viewModel.Status);
        Assert.False(viewModel.IsUpdateAvailable);
        await viewModel.DisposeAsync();
    }

    /// <summary>End to end with the real MuPDF engine when the native library is present (CI builds it).</summary>
    [AvaloniaFact]
    public async Task RealEngine_RendersAPdf()
    {
        if (!MuPdfEngine.IsAvailable)
        {
            Assert.False(Environment.GetEnvironmentVariable("SALPDF_REQUIRE_MUPDF") == "1", "salpdf_mupdf missing");
            Assert.Skip("Native salpdf_mupdf library not found.");
        }
        var path = Path.Combine(Path.GetTempPath(), $"salpdf-ui-{Guid.NewGuid():N}.pdf");
        await File.WriteAllTextAsync(path, MinimalPdf, TestContext.Current.CancellationToken);
        try
        {
            var (window, viewModel) = Show(() => new MuPdfEngine());
            await viewModel.OpenPathAsync(path);
            Assert.Equal(2, viewModel.PageCount);
            var image = viewModel.PageImage!;
            Assert.InRange(image.PixelSize.Width, 792, 794);
            Capture(window, "mupdf-document");
            await viewModel.DisposeAsync();
        }
        finally
        {
            File.Delete(path);
        }
    }

    // Two A4 pages with text and a filled rectangle; the xref offsets are left to MuPDF's repair on purpose.
    private const string MinimalPdf = """
        %PDF-1.7
        1 0 obj << /Type /Catalog /Pages 2 0 R >> endobj
        2 0 obj << /Type /Pages /Kids [3 0 R 4 0 R] /Count 2 >> endobj
        3 0 obj << /Type /Page /Parent 2 0 R /MediaBox [0 0 595 842] /Contents 5 0 R /Resources << /Font << /F1 6 0 R >> >> >> endobj
        4 0 obj << /Type /Page /Parent 2 0 R /MediaBox [0 0 595 842] /Contents 5 0 R /Resources << /Font << /F1 6 0 R >> >> >> endobj
        5 0 obj << /Length 120 >> stream
        0.2 0.4 0.8 rg 60 700 475 60 re f
        BT /F1 32 Tf 1 1 1 rg 80 718 Td (SalPDF - MuPDF) Tj ET
        BT /F1 14 Tf 0 0 0 rg 60 660 Td (Halo dunia / Hello world) Tj ET
        endstream endobj
        6 0 obj << /Type /Font /Subtype /Type1 /BaseFont /Helvetica >> endobj
        trailer << /Root 1 0 R /Size 7 >>
        %%EOF
        """;

    private static (MainWindow Window, MainWindowViewModel ViewModel) Show(IPdfEngine engine) => Show(() => engine);

    private static (MainWindow Window, MainWindowViewModel ViewModel) Show(Func<IPdfEngine> engine)
    {
        var viewModel = new MainWindowViewModel(new AppServices(engine, new NoUpdateService(), null, Source));
        var window = new MainWindow(viewModel, Source) { Width = 900, Height = 650 };
        window.Show();
        Dispatcher.UIThread.RunJobs();
        return (window, viewModel);
    }

    private static void Capture(MainWindow window, string name)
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

    private sealed class FakeEngine(int pages) : IPdfEngine
    {
        public string? Password { get; init; }
        public string Name => "fake";
        public string Version => "1";
        public PdfEngineCapabilities Capabilities => PdfEngineCapabilities.Render;
        public IPdfDocument CreateEmpty() => throw new NotSupportedException();
        public void Dispose() { }

        public IPdfDocument Open(string path, string? password = null) =>
            Password is null || Password == password ? new FakeDocument(pages) : throw new PdfPasswordException();
    }

    /// <summary>A4 pages with a grey frame and a dark bar whose width grows with the page number.</summary>
    private sealed class FakeDocument(int pages) : IPdfDocument
    {
        public int PageCount => pages;
        public bool IsEncrypted => false;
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

        public StructuredTextPage ExtractText(int pageIndex) => throw new NotSupportedException();
        public IReadOnlyList<PdfImageInfo> ExtractImages(int pageIndex) => throw new NotSupportedException();
        public IReadOnlyList<PdfPathSegment> ExtractLines(int pageIndex) => throw new NotSupportedException();
        public void SetPageRotation(int pageIndex, int degrees) => throw new NotSupportedException();
        public void DeletePage(int pageIndex) => throw new NotSupportedException();
        public void MovePage(int fromIndex, int toIndex) => throw new NotSupportedException();
        public void InsertPageFrom(IPdfDocument source, int sourcePageIndex, int destinationIndex) => throw new NotSupportedException();
        public void AddText(int pageIndex, string text, double x, double y, double fontSize, PdfColor color, double opacity = 1, double rotation = 0) => throw new NotSupportedException();
        public double MeasureText(string text, double fontSize, TextStyle style = TextStyle.None) => throw new NotSupportedException();
        public void FlattenPage(int pageIndex, double dpi) => throw new NotSupportedException();
        public void Redact(int pageIndex, PdfRect area) => throw new NotSupportedException();
        public string? GetMetadata(string key) => null;
        public void SetMetadata(string key, string value) => throw new NotSupportedException();
        public string? GetPageDictionaryString(int pageIndex, string key) => null;
        public void Save(string path, PdfSaveOptions options) => throw new NotSupportedException();
    }
}
