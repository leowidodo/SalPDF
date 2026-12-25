// Copyright (C) 2026 SalSoftware
// SPDX-License-Identifier: AGPL-3.0-or-later

using System.Globalization;
using Avalonia;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.VisualTree;
using SalPDF.Conversion;
using SalPDF.Core.Editing;
using SalPDF.Engine;
using SalPDF.Engine.MuPdf;
using SalPDF.UI.Resources;
using SalPDF.UI.ViewModels;
using Xunit;
using static SalPDF.UI.Tests.TestSupport;

namespace SalPDF.UI.Tests;

/// <summary>The edit-text tool (0.28 inline editor) and Create PDF from Office documents or images.</summary>
public sealed class EditTextAndCreatePdfTests
{
    private static Point Dip(PageViewModel page, double x, double y) => new(x * page.PointsToDip, y * page.PointsToDip);

    private static void SkipWithoutMuPdf()
    {
        if (MuPdfEngine.IsAvailable) return;
        Assert.False(Environment.GetEnvironmentVariable("SALPDF_REQUIRE_MUPDF") == "1", "salpdf_mupdf missing");
        Assert.Skip("Native salpdf_mupdf library not found.");
    }

    [AvaloniaFact]
    public async Task EditTool_OpensOnTheRun_CancelsAndRefusesTurnedPages()
    {
        using var temp = new TempFolder();
        var (window, viewModel) = Show(() => new FakeEngine(2));
        await viewModel.OpenPathAsync(temp.File("doc.pdf"));
        var document = viewModel.SelectedDocument!;
        var page = document.Pages[0];
        document.IsEditTool = true;
        Assert.Equal(Strings.EditHint, document.Status);

        await document.BeginTextEditAsync(page, Dip(page, 80, 105)); // "Page 1 hello" at 72, 100
        var editor = Assert.IsType<TextEditorViewModel>(document.Editor);
        Assert.Same(editor, page.Editor);
        Assert.Equal(FakeDocument.TextOf(0), editor.Text);
        Assert.Equal(10, editor.FontSize);
        Assert.InRange(editor.Left, 72 * page.PointsToDip - 3, 72 * page.PointsToDip);
        Capture(window, "edit-text");

        editor.FontSizeText = "500"; // clamped like 0.28
        Assert.Equal(144, editor.FontSize);
        editor.NudgeCommand.Execute("right");
        Assert.Equal(1, editor.Build().OffsetX);
        editor.CancelCommand.Execute(null);
        Assert.Null(document.Editor);
        Assert.Null(page.Editor);
        Assert.Empty(document.Session.Pages[0].TextEdits);

        await document.BeginTextEditAsync(page, Dip(page, 400, 600)); // nothing there, and not a scan
        Assert.Null(document.Editor);
        Assert.Equal(Strings.EditNoText, document.Status);

        await document.BeginTextEditAsync(page, Dip(page, 80, 105));
        Assert.NotNull(document.Editor);
        document.IsSelectTool = true; // leaving the tool closes the editor
        Assert.Null(document.Editor);

        document.IsEditTool = true;
        document.GoToPage(0);
        document.RotateRightCommand.Execute(null);
        await document.BeginTextEditAsync(document.Pages[0], new Point(10, 10));
        Assert.Null(document.Editor);
        Assert.Equal(Strings.EditRotatedPage, document.Status);
        await viewModel.DisposeAsync();
    }

    [AvaloniaFact]
    public async Task CreatePdf_ExplainsAMissingConverterAndMixedChoices()
    {
        using var temp = new TempFolder();
        var ui = new FakeInteractions { SaveFile = Path.Combine(temp.Path, "out.pdf") };
        var (_, viewModel) = Show(() => new FakeEngine(1), ui);

        ui.PickedFiles.Enqueue([temp.File("letter.docx")]);
        await viewModel.CreatePdfCommand.ExecuteAsync("word");
        Assert.Equal(string.Format(CultureInfo.CurrentCulture, Strings.OfficeConverterMissing, "DOCX"), ui.Messages[^1]);

        ui.PickedFiles.Enqueue([temp.File("a.docx"), temp.File("b.png")]);
        await viewModel.CreatePdfCommand.ExecuteAsync(null);
        Assert.Equal(Strings.CreatePdfMixed, ui.Messages[^1]);
        Assert.False(File.Exists(ui.SaveFile));
        Assert.Empty(viewModel.Documents);
        await viewModel.DisposeAsync();
    }

    [AvaloniaFact]
    public async Task RealEngine_EditedTextIsSavedInThePdf()
    {
        SkipWithoutMuPdf();
        using var temp = new TempFolder();
        var (window, viewModel) = Show(() => new MuPdfEngine());
        await viewModel.OpenPathAsync(temp.File("real.pdf", MainWindowTests.MinimalPdf));
        var document = viewModel.SelectedDocument!;
        var page = document.Pages[0];
        document.IsEditTool = true;

        await document.BeginTextEditAsync(page, Dip(page, 90, 177)); // "Halo dunia / Hello world", 14 pt, baseline 182
        var editor = Assert.IsType<TextEditorViewModel>(document.Editor);
        Assert.Equal("Halo dunia / Hello world", editor.Text);
        Assert.Equal(14, editor.FontSize, 0.5);
        editor.Text = "Halo SalPDF";
        editor.Bold = true;
        editor.FinishCommand.Execute(null);
        Assert.Null(document.Editor);
        Assert.Equal(Strings.StatusTextEdited, document.Status);
        Assert.Single(document.Session.Pages[0].TextEdits);
        Assert.True(document.Session.IsModified);
        await WaitUntilAsync(() => document.Pages[0].Image is not null, "the edited page image");
        Capture(window, "edit-text-done");

        // Clicking the edit again changes it instead of stacking a second one.
        await document.BeginTextEditAsync(document.Pages[0], Dip(document.Pages[0], 75, 177));
        var again = Assert.IsType<TextEditorViewModel>(document.Editor);
        Assert.Equal(0, again.Replace);
        Assert.True(again.Bold);
        again.Text = "Halo SalPDF 2026";
        again.FinishCommand.Execute(null);
        Assert.Single(document.Session.Pages[0].TextEdits);

        var copy = Path.Combine(temp.Path, "edited.pdf");
        Assert.True(await document.SaveToAsync(copy));
        await viewModel.DisposeAsync();

        using var engine = new MuPdfEngine();
        using var saved = engine.Open(copy);
        var text = saved.ExtractText(0).GetText();
        Assert.Contains("Halo SalPDF 2026", text, StringComparison.Ordinal);
        Assert.DoesNotContain("dunia", text, StringComparison.Ordinal);
        Assert.Contains("Halo dunia", saved.ExtractText(1).GetText(), StringComparison.Ordinal); // the other page is untouched
    }

    /// <summary>The real input path: click with the edit tool, type, Ctrl+Enter, as a user would.</summary>
    [AvaloniaFact]
    public async Task RealEngine_EditTextWithMouseAndKeyboard()
    {
        SkipWithoutMuPdf();
        using var temp = new TempFolder();
        var (window, viewModel) = Show(() => new MuPdfEngine());
        await viewModel.OpenPathAsync(temp.File("real.pdf", MainWindowTests.MinimalPdf));
        var document = viewModel.SelectedDocument!;
        await WaitUntilAsync(() => document.Pages[0].Image is not null, "the first page image");
        document.IsEditTool = true;
        Avalonia.Threading.Dispatcher.UIThread.RunJobs();

        var surface = window.GetVisualDescendants().OfType<Avalonia.Controls.Border>()
            .First(b => b.Name == "PageSurface" && b.DataContext == document.Pages[0]);
        var k = document.Pages[0].PointsToDip;
        var at = surface.TranslatePoint(new Point(90 * k, 177 * k), window)!.Value;
        window.MouseDown(at, Avalonia.Input.MouseButton.Left);
        window.MouseUp(at, Avalonia.Input.MouseButton.Left);
        await WaitUntilAsync(() => document.Editor is not null, "the editor to open");
        Capture(window, "edit-input-open");

        var box = window.GetVisualDescendants().OfType<Avalonia.Controls.TextBox>().First(b => b.Name == "EditorBox");
        Assert.True(box.IsFocused, "the editor's text box has the keyboard");
        window.KeyTextInput("Selamat pagi");
        Avalonia.Threading.Dispatcher.UIThread.RunJobs();
        Assert.Equal("Selamat pagi", document.Editor!.Text); // the selected original text is replaced
        window.KeyPressQwerty(Avalonia.Input.PhysicalKey.Enter, Avalonia.Input.RawInputModifiers.None);
        window.KeyTextInput("dunia");
        Avalonia.Threading.Dispatcher.UIThread.RunJobs();
        Assert.Equal("Selamat pagi\ndunia", document.Editor!.Text.Replace("\r", "", StringComparison.Ordinal));
        window.KeyPressQwerty(Avalonia.Input.PhysicalKey.Backspace, Avalonia.Input.RawInputModifiers.None);
        Avalonia.Threading.Dispatcher.UIThread.RunJobs();
        Assert.EndsWith("duni", document.Editor!.Text, StringComparison.Ordinal);
        Assert.Equal(2, document.Pages.Count); // Backspace edits text, it does not touch pages
        Capture(window, "edit-input-typed");

        window.KeyPressQwerty(Avalonia.Input.PhysicalKey.Enter, Avalonia.Input.RawInputModifiers.Control);
        Avalonia.Threading.Dispatcher.UIThread.RunJobs();
        Assert.Null(document.Editor);
        Assert.Single(document.Session.Pages[0].TextEdits);
        await WaitUntilAsync(() => document.Pages[0].Image is not null, "the edited page");
        Assert.Equal("Selamat pagi\nduni", document.Session.Pages[0].TextEdits[0].Text);
        Capture(window, "edit-input-done");
        await viewModel.DisposeAsync();
    }

    [AvaloniaFact]
    public async Task RealEngine_ScanIsReadWithOcrAndEdited()
    {
        SkipWithoutMuPdf();
        var data = Environment.GetEnvironmentVariable("SALPDF_TESSDATA");
        if (string.IsNullOrEmpty(data) || OcrDataFor(data) is null) Assert.Skip("SALPDF_TESSDATA has no verified Tesseract language files.");
        using var temp = new TempFolder();
        var scan = Path.Combine(temp.Path, "scan.pdf");
        using (var engine = new MuPdfEngine())
        {
            // A faint watermark flattens the page (0.28 behaviour): the text becomes pixels only.
            var session = await EditSession.OpenAsync(engine, temp.File("text.pdf", LetterPdf));
            session.ApplyWatermark([0], new TextWatermark(".") { Opacity = 0.01 });
            await session.SaveAsync(scan);
            using var check = engine.Open(scan);
            Assert.Empty(check.ExtractText(0).GetText().Trim());
            Assert.NotEmpty(check.ExtractImages(0));
        }
        var (_, viewModel) = Show(() => new MuPdfEngine(), configure: s => s with { OcrDataDirectory = data });
        await viewModel.OpenPathAsync(scan);
        var document = viewModel.SelectedDocument!;
        var page = document.Pages[0];
        document.IsEditTool = true;

        await document.BeginTextEditAsync(page, Dip(page, 120, 92)); // "Surat Keterangan Kerja", 20 pt, baseline 100
        Assert.True(document.Editor is not null, document.Status);
        var editor = document.Editor;
        Assert.True(editor.IsScan);
        Assert.Contains("Keterangan", editor.Text, StringComparison.Ordinal);
        Assert.Equal(Strings.EditReviewOcr, document.Status);
        Assert.Equal("Surat Keterangan Kerja", editor.Text); // the whole line, as for real text
        Assert.Equal(100, editor.Build().Baseline, 1.0); // the new text stands where the old one stood, in its size
        Assert.Equal(20, editor.Build().FontSize, 1.5);
        editor.Text = "Halo SalPDF";
        editor.FinishCommand.Execute(null);
        Assert.Equal(Strings.StatusScanEdited, document.Status);
        Assert.True(document.Session.Pages[0].TextEdits[0].IsScan);
        Assert.True(document.Session.Undo());

        // Dragging a rectangle around one word edits that word only: the words beside it are not painted over.
        page = document.Pages[0];
        document.TextEditPressed(page, Dip(page, 91, 82));
        document.TextEditMoved(Dip(page, 150, 95));
        document.TextEditMoved(Dip(page, 200, 106));
        await document.TextEditReleasedAsync();
        Assert.True(document.Editor is not null, document.Status);
        Assert.Equal("Keterangan", document.Editor.Text);
        document.Editor.Text = "Pengantar";
        document.Editor.FinishCommand.Execute(null);
        var area = Assert.Single(document.Session.Pages[0].TextEdits).Area;
        Assert.InRange(area.X, 88, 98);
        Assert.InRange(area.Right, 190, 201);
        await viewModel.DisposeAsync();
    }

    /// <summary>
    /// Another program changed the page by pasting a picture of the new words over the old text. Editing the text under the
    /// picture left the picture: old and new words showed on top of each other.
    /// </summary>
    [AvaloniaTheory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task RealEngine_WordsInAPictureOverTheText_AreReplaced_NotDoubled(bool withOcr)
    {
        SkipWithoutMuPdf();
        var data = Environment.GetEnvironmentVariable("SALPDF_TESSDATA");
        if (withOcr && (string.IsNullOrEmpty(data) || OcrDataFor(data) is null)) Assert.Skip("SALPDF_TESSDATA has no verified Tesseract language files.");
        using var temp = new TempFolder();
        var covered = Path.Combine(temp.Path, "covered.pdf");
        var saved = Path.Combine(temp.Path, "saved.pdf");
        using var engine = new MuPdfEngine();
        using (var picture = engine.Open(temp.File("picture.pdf", LetterPdf)))
        using (var page = engine.Open(temp.File("text.pdf", LetterPdf.Replace("Keterangan Kerja", "Keterangan", StringComparison.Ordinal))))
        {
            page.AddImage(0, new PdfRect(0, 0, 400, 200), picture.Render(0, 200));
            page.Save(covered, new PdfSaveOptions());
        }
        var (_, viewModel) = Show(() => new MuPdfEngine(), configure: s => s with { OcrDataDirectory = withOcr ? data : null });
        await viewModel.OpenPathAsync(covered);
        var document = viewModel.SelectedDocument!;
        document.IsEditTool = true;
        await document.BeginTextEditAsync(document.Pages[0], Dip(document.Pages[0], 120, 92));
        Assert.True(document.Editor is not null, document.Status);
        Assert.False(document.Editor.IsScan);
        // What is seen is edited; without OCR only the text below is known.
        Assert.Equal(withOcr ? "Surat Keterangan Kerja" : "Surat Keterangan", document.Editor.Text);
        Assert.Equal(100, document.Editor.Build().Baseline, 1.0);
        Assert.Equal(20, document.Editor.Build().FontSize, 0.1);
        document.Editor.Text = "Halo";
        document.Editor.FinishCommand.Execute(null);
        Assert.True(Assert.Single(document.Session.Pages[0].TextEdits).InPicture);
        Assert.True(await document.SaveToAsync(saved));

        using var result = engine.Open(saved);
        Assert.Equal("Halo", result.ExtractText(0).GetText().Trim()); // still a page of text, without the old one
        var image = result.Render(0, 72);
        int Dark(int x0, int x1)
        {
            var count = 0;
            for (var y = 80; y < 108; y++)
                for (var x = x0; x < x1; x++)
                    if (image.Pixels[y * image.Stride + x * 4 + 1] < 128) count++;
            return count;
        }
        Assert.True(Dark(38, 84) > 20); // the new word
        Assert.Equal(0, Dark(90, withOcr ? 400 : 190)); // nothing left of the old ones
        await viewModel.DisposeAsync();
    }

    /// <summary>
    /// A title of several lines, pasted as a stretched picture over the old wording. Marking it showed other lines than the
    /// page, and finishing set all of it again in another font and size.
    /// </summary>
    [AvaloniaFact]
    public async Task RealEngine_MarkingLinesOfAStretchedPicture_ShowsThemAsTheyAre_AndChangesOnlyTheNewWord()
    {
        SkipWithoutMuPdf();
        var data = Environment.GetEnvironmentVariable("SALPDF_TESSDATA");
        if (string.IsNullOrEmpty(data) || OcrDataFor(data) is null) Assert.Skip("SALPDF_TESSDATA has no verified Tesseract language files.");
        using var temp = new TempFolder();
        var blank = LetterPdf.Replace("(Surat Keterangan Kerja) Tj", "", StringComparison.Ordinal);
        var path = Path.Combine(temp.Path, "title.pdf");
        using (var engine = new MuPdfEngine())
        using (var picture = engine.Open(temp.File("picture.pdf", blank)))
        using (var page = engine.Open(temp.File("text.pdf", blank)))
        {
            string[] lines = ["Recipe collection and", "kitchen inventory — Data", "seasonal dishes —", "Requirements 314 27"];
            for (var i = 0; i < lines.Length; i++)
            {
                picture.AddText(0, lines[i], 40, 50 + i * 24, 20, PdfColor.Black, 1, 0, StandardFont.Times, TextStyle.Bold);
                page.AddText(0, lines[i].Replace(" 314 27", "", StringComparison.Ordinal), 40, 50 + i * 24, 20, new PdfColor(35, 31, 32), 1, 0, StandardFont.Times, TextStyle.Bold);
            }
            page.AddImage(0, new PdfRect(0, 10, 400, 160), picture.Render(0, 400));
            page.Save(path, new PdfSaveOptions());
        }
        var (window, viewModel) = Show(() => new MuPdfEngine(), configure: s => s with { OcrDataDirectory = data });
        await viewModel.OpenPathAsync(path);
        var document = viewModel.SelectedDocument!;
        document.IsEditTool = true;
        var shown = document.Pages[0];
        var before = await document.Renderer.RenderAsync(shown.Page, 144);

        document.TextEditPressed(shown, Dip(shown, 42, 46));
        document.TextEditMoved(Dip(shown, 100, 80));
        document.TextEditMoved(Dip(shown, 215, 104));
        await document.TextEditReleasedAsync();

        var editor = document.Editor;
        Assert.True(editor is not null, document.Status);
        Assert.Equal("Recipe collection and\nkitchen inventory — Data\nseasonal dishes —\nRequirements 314 27", editor.Text);
        Assert.Equal(16, editor.FontSize, 0.5); // 20 pt squeezed to 80 %
        Assert.Equal(1.25, editor.Stretch, 0.04);
        Assert.True(editor.Bold);
        Assert.Equal(PdfColor.Black, editor.Start.Color); // as the picture shows it, not as the text below is
        Avalonia.Threading.Dispatcher.UIThread.RunJobs();
        Capture(window, "edit-stretched-title");
        editor.Text = editor.Text.Replace("314", "986", StringComparison.Ordinal);
        editor.FinishCommand.Execute(null);

        var edit = Assert.Single(document.Session.Pages[0].TextEdits);
        Assert.True(edit.KeepsLook);
        var after = await document.Renderer.RenderAsync(document.Pages[0].Page, 144);
        var (left, right, top) = (after.Width, 0, after.Height);
        for (var y = 0; y < after.Height; y++)
            for (var x = 0; x < after.Width; x++)
                if (Math.Abs(after.Pixels[y * after.Stride + x * 4] - before.Pixels[y * before.Stride + x * 4]) > 40)
                    (left, right, top) = (Math.Min(left, x), Math.Max(right, x), Math.Min(top, y));
        Assert.True(top > 92 * 2 - 1, $"only the last line changed, not {top / 2}"); // its digits begin at about 94
        Assert.True(left > 155 * 2 && right < 200 * 2, $"only the number changed, not {left / 2}-{right / 2}");
        await viewModel.DisposeAsync();
    }

    [AvaloniaFact]
    public async Task RealEngine_RebuildScan_SavesANewPdfWithText_AndOpensIt()
    {
        SkipWithoutMuPdf();
        var data = Environment.GetEnvironmentVariable("SALPDF_TESSDATA");
        if (string.IsNullOrEmpty(data) || OcrDataFor(data) is null) Assert.Skip("SALPDF_TESSDATA has no verified Tesseract language files.");
        using var temp = new TempFolder();
        var scan = Path.Combine(temp.Path, "scan.pdf");
        var rebuilt = Path.Combine(temp.Path, "scan-native.pdf");
        using (var engine = new MuPdfEngine())
        {
            var session = await EditSession.OpenAsync(engine, temp.File("text.pdf", LetterPdf));
            session.ApplyWatermark([0], new TextWatermark(".") { Opacity = 0.01 });
            await session.SaveAsync(scan);
        }
        var ui = new FakeInteractions { SaveFile = rebuilt };
        var (_, viewModel) = Show(() => new MuPdfEngine(), ui, configure: s => s with { OcrDataDirectory = data });
        await viewModel.OpenPathAsync(scan);
        var original = viewModel.SelectedDocument!;

        await original.RestructureScanCommand.ExecuteAsync(null);

        Assert.IsType<RestructureScanDialogViewModel>(ui.Dialogs[^1]);
        Assert.False(original.Session.IsModified);
        Assert.Equal(rebuilt, viewModel.SelectedDocument!.FilePath); // the new file is opened
        using (var engine = new MuPdfEngine())
        using (var result = engine.Open(rebuilt))
            Assert.Contains("Surat Keterangan Kerja", result.ExtractText(0).GetText(), StringComparison.Ordinal);
        await viewModel.DisposeAsync();
    }

    private static OcrOptions? OcrDataFor(string directory) => Services.OcrData.Find(directory);

    // One line of black text on white, 400 × 200 pt: what a scanned letter looks like once flattened.
    private const string LetterPdf = """
        %PDF-1.7
        1 0 obj << /Type /Catalog /Pages 2 0 R >> endobj
        2 0 obj << /Type /Pages /Kids [3 0 R] /Count 1 >> endobj
        3 0 obj << /Type /Page /Parent 2 0 R /MediaBox [0 0 400 200] /Contents 4 0 R /Resources << /Font << /F1 5 0 R >> >> >> endobj
        4 0 obj << /Length 60 >> stream
        BT /F1 20 Tf 0 0 0 rg 40 100 Td (Surat Keterangan Kerja) Tj ET
        endstream endobj
        5 0 obj << /Type /Font /Subtype /Type1 /BaseFont /Helvetica >> endobj
        trailer << /Root 1 0 R /Size 6 >>
        %%EOF
        """;

    [AvaloniaFact]
    public async Task RealEngine_CreatesAPdfFromImagesAndFromAnOfficeDocument()
    {
        SkipWithoutMuPdf();
        using var temp = new TempFolder();
        var ui = new FakeInteractions { SaveFile = Path.Combine(temp.Path, "images.pdf") };
        var office = new FakeOfficeConverter();
        var (_, viewModel) = Show(() => new MuPdfEngine(), ui, configure: s => s with { OfficeConverters = [office] });

        ui.PickedFiles.Enqueue([Bmp(temp, "one.bmp", 120, 80), Bmp(temp, "two.bmp", 60, 90)]);
        await viewModel.CreatePdfCommand.ExecuteAsync("images");
        Assert.Equal(2, viewModel.SelectedDocument?.Pages.Count);
        Assert.Equal(string.Format(CultureInfo.CurrentCulture, Strings.StatusCreatedPdf, "images.pdf"), viewModel.Status);

        ui.SaveFile = Path.Combine(temp.Path, "letter.pdf");
        var letter = Path.Combine(temp.Path, "letter.docx");
        using (var zip = System.IO.Compression.ZipFile.Open(letter, System.IO.Compression.ZipArchiveMode.Create))
            zip.CreateEntry("[Content_Types].xml"); // enough of an OOXML package for the check; the fake converts it
        var before = File.ReadAllBytes(letter);
        ui.PickedFiles.Enqueue([letter]);
        await viewModel.CreatePdfCommand.ExecuteAsync("word");
        Assert.Equal(1, office.Calls);
        Assert.Equal("letter.pdf", Path.GetFileName(viewModel.SelectedDocument?.FilePath));
        Assert.Equal(2, viewModel.SelectedDocument?.Pages.Count);
        Assert.Equal(before, File.ReadAllBytes(letter)); // the user's file is never touched
        // Both runs showed a progress window, closed when they ended.
        Assert.Equal(2, ui.ProgressWindows.Count);
        Assert.All(ui.ProgressWindows, p => Assert.False(p.Open));
        Assert.Equal("letter.docx → letter.pdf", ui.ProgressWindows[1].Progress.Detail);

        // A document with a password is no OOXML package any more: said in the user's words, nothing written.
        var locked = Path.Combine(temp.Path, "locked.docx");
        File.WriteAllText(locked, "not a package");
        ui.SaveFile = Path.Combine(temp.Path, "locked.pdf");
        ui.PickedFiles.Enqueue([locked]);
        await viewModel.CreatePdfCommand.ExecuteAsync("word");
        Assert.Equal(string.Format(CultureInfo.CurrentCulture, Strings.OfficeFileUnusable, "locked.docx"), viewModel.Status);
        Assert.False(File.Exists(ui.SaveFile));
        await viewModel.DisposeAsync();
    }

    /// <summary>Writes a 24-bit BMP of the given size (grey) for the image → PDF path.</summary>
    private static string Bmp(TempFolder temp, string name, int width, int height)
    {
        var stride = (width * 3 + 3) & ~3;
        using var stream = new MemoryStream();
        using (var w = new BinaryWriter(stream, System.Text.Encoding.ASCII, leaveOpen: true))
        {
            w.Write((byte)'B');
            w.Write((byte)'M');
            w.Write(54 + stride * height);
            w.Write(0);
            w.Write(54);
            w.Write(40);
            w.Write(width);
            w.Write(height);
            w.Write((short)1);
            w.Write((short)24);
            w.Write(0);
            w.Write(stride * height);
            w.Write(2835);
            w.Write(2835);
            w.Write(0);
            w.Write(0);
            for (var i = 0; i < stride * height; i++) w.Write((byte)128);
        }
        var path = Path.Combine(temp.Path, name);
        File.WriteAllBytes(path, stream.ToArray());
        return path;
    }

    /// <summary>Stands in for Office/LibreOffice: "converts" by writing the two-page test PDF.</summary>
    private sealed class FakeOfficeConverter : IOfficeToPdfConverter
    {
        public int Calls { get; private set; }
        public string Name => "fake office";
        public bool CanConvert(string extension) => extension == ".docx";

        public Task ConvertAsync(string input, string output, CancellationToken cancellationToken)
        {
            Calls++;
            File.WriteAllText(output, MainWindowTests.MinimalPdf);
            return Task.CompletedTask;
        }
    }
}
