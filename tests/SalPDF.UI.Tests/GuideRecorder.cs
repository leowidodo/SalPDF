// Copyright (C) 2026 SalSoftware
// SPDX-License-Identifier: AGPL-3.0-or-later

using System.IO.Compression;
using System.Net;
using System.Runtime.CompilerServices;
using System.Text;
using System.Xml.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using SalPDF.Core.Editing;
using SalPDF.Engine;
using SalPDF.Engine.MuPdf;
using SalPDF.UI.Resources;
using SalPDF.UI.Services;
using SalPDF.UI.ViewModels;
using SalPDF.UI.Views;
using Xunit;
using static SalPDF.UI.Tests.TestSupport;
using TextBlock = Avalonia.Controls.TextBlock;

namespace SalPDF.UI.Tests;

/// <summary>
/// Makes the pictures of the guide (<c>guide/images</c>) by using the application as its reader would. Run it again when
/// the screens change: <c>SalPDF.UI.Tests.exe -explicit only -class "SalPDF.UI.Tests.GuideRecorder"</c>, with
/// <c>SALPDF_TESSDATA</c> pointing at the OCR data. No request leaves the computer and nothing real is shown.
/// </summary>
public sealed partial class GuideRecorder : IDisposable
{
    private readonly TempFolder _temp = new();
    private string _language = "en";

    public void Dispose()
    {
        MainWindowViewModel.UseLanguage("en");
        _temp.Dispose();
    }

    internal static string Root([CallerFilePath] string file = "") => Path.GetFullPath(Path.Combine(Path.GetDirectoryName(file)!, "..", "..", "guide"));

    private static readonly Dictionary<string, (string Id, string En)> SampleNames = new()
    {
        ["proposal"] = ("Proposal Festival", "Festival Proposal"),
        ["sponsor"] = ("Sponsor", "Sponsors"),
        ["prices"] = ("Daftar Harga", "Price List"),
        ["scan"] = ("Kuitansi Scan", "Scanned Receipt"),
        ["signed"] = ("Surat Bertanda Tangan", "Signed Letter"),
    };

    private bool Indonesian => _language == "id";
    private string Say(string id, string en) => Indonesian ? id : en;

    /// <summary>A copy of a sample, so that saving never touches the original.</summary>
    private string Sample(string key)
    {
        var name = (Indonesian ? SampleNames[key].Id : SampleNames[key].En) + ".pdf";
        var copy = Path.Combine(_temp.Path, name);
        if (!File.Exists(copy)) File.Copy(Path.Combine(Root(), "samples", _language, name), copy);
        return copy;
    }

    /// <summary>The window itself, with the file pickers answered (they belong to the OS).</summary>
    private sealed class Answers(MainWindow window) : IMainWindowInteractions
    {
        public Queue<IReadOnlyList<string>> Files { get; } = new();
        public string? SaveAs { get; set; }
        public Window? Opened { get; private set; }

        public Task<IReadOnlyList<string>> PickFilesAsync(FileKind kind, bool multiple) => Task.FromResult(Files.Dequeue());
        public Task<string?> PickSaveFileAsync(FileKind kind, string suggestedName) => Task.FromResult(SaveAs);
        public Task<string?> PickFolderAsync() => Task.FromResult<string?>(null);
        public Task<bool> ShowDialogAsync(DialogViewModel dialog) => ((IMainWindowInteractions)window).ShowDialogAsync(dialog);
        public Task<SaveChoice> AskSaveChangesAsync(string documentName) => Task.FromResult(SaveChoice.DontSave);
        public Task ShowMessageAsync(string message) => ((IMainWindowInteractions)window).ShowMessageAsync(message);
        public IDisposable ShowProgress(ProgressViewModel progress) => ((IMainWindowInteractions)window).ShowProgress(progress);
        public Task<bool> ConfirmAsync(string message) => ((IMainWindowInteractions)window).ConfirmAsync(message);
        public Task SetClipboardTextAsync(string text) => Task.CompletedTask;
        public Task ShowAboutAsync() => Task.CompletedTask;
        public void ShowPresentation(DocumentViewModel document) => (Opened = new PresentationWindow(document)).Show();
        public void OpenNewWindow() { }

        public void ShowInNewWindow(DocumentViewModel document)
        {
            // As MainWindow does it, only without the list of open windows, which belongs to the running application.
            var model = new MainWindowViewModel(window.Model().Services with { StartupFiles = [] }, window.Model().Settings) { RenderScaling = window.RenderScaling };
            var next = new MainWindow(model) { Width = window.Width, Height = window.Height };
            model.Interactions = next;
            Opened = next;
            model.Adopt(document);
            next.Show();
        }

        public void JoinWindows() { }
        public void Reveal(string path) { }
        public void OpenLink(Uri address) { }
    }

    private sealed class Drags : IWindowDrags
    {
        public Dictionary<Window, (Action<WindowDrag> Moved, Action<bool> Ended)> Watched { get; } = [];
        public void Watch(Window window, Action<WindowDrag> moved, Action<bool> ended) => Watched[window] = (moved, ended);
    }

    private sealed class PrinterOnTheDesk : IPrintService
    {
        public bool IsSupported => true;
        public bool HasProperties => true;
        public bool HasSystemDialog => true;

        public Task<IReadOnlyList<PrinterInfo>> GetPrintersAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<PrinterInfo>>([new PrinterInfo("Office Printer", true)]);

        public Task PrintAsync(PrintRequest request, IProgress<double>? progress = null, CancellationToken cancellationToken = default) => Task.CompletedTask;

        public Task<PrinterPaper?> GetPaperAsync(string printerName, PrinterSetup? setup = null, CancellationToken cancellationToken = default) =>
            Task.FromResult<PrinterPaper?>(new PrinterPaper(
                new Core.Printing.PaperInfo(595, 842, new PdfRect(12, 12, 571, 818)),
                new Core.Printing.PaperInfo(842, 595, new PdfRect(12, 12, 818, 571))) { CanDuplex = true });
    }

    /// <summary>Stands in for the provider: two models and one answer.</summary>
    private sealed class Provider(string answer) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var json = request.RequestUri!.AbsolutePath.EndsWith("/models", StringComparison.Ordinal)
                ? """{"data":[{"id":"gpt-5"},{"id":"gpt-5-mini"}]}"""
                : "{\"choices\":[{\"message\":{\"content\":\"" + answer + "\"}}]}";
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(json, Encoding.UTF8, "application/json") });
        }
    }

    /// <summary>A key store that remembers, as Windows, macOS and Linux have one.</summary>
    private sealed class KeyStore : Assistant.ISecretStore
    {
        private readonly Dictionary<string, string> _values = [];
        public bool IsPersistent => true;
        public string? Read(string name) => _values.GetValueOrDefault(name);
        public void Write(string name, string secret) => _values[name] = secret;
        public void Delete(string name) => _values.Remove(name);
    }

    private const string PretendKey = "sk-example-0000-not-a-real-key";

    private async Task<(GuideFilm Film, MainWindow Window, MainWindowViewModel Model, Answers Ui)> Start(string guide, string language,
        Func<AppServices, AppServices>? configure = null, params string[] samples)
    {
        _language = language;
        MainWindowViewModel.UseLanguage(language);
        System.Globalization.CultureInfo.CurrentCulture = new(language == "id" ? "id-ID" : "en-GB"); // dates and numbers, as the OS sets them
        var settings = new SettingsStore(Path.Combine(_temp.Path, "settings"), NullLog.Instance);
        settings.Load();
        settings.Current.Language = language;
        var (window, model) = Show(() => new MuPdfEngine(), settings: settings, configure: s => (configure?.Invoke(s) ?? s) with
        {
            OcrDataDirectory = Environment.GetEnvironmentVariable("SALPDF_TESSDATA"),
        });
        window.SetRenderScaling(GuideFilm.Scale);
        (window.Width, window.Height) = (GuideFilm.Width / GuideFilm.Scale, GuideFilm.Height / GuideFilm.Scale);
        var ui = new Answers(window);
        model.Interactions = ui;
        Dispatcher.UIThread.RunJobs();
        foreach (var sample in samples) await model.OpenPathAsync(Sample(sample));
        if (samples.Length > 0)
        {
            model.SelectedDocument = model.Documents[0];
            await Drawn(model.SelectedDocument!);
        }
        var film = new GuideFilm(Path.Combine(Root(), "images", language, guide), window);
        await GuideFilm.Pump(300);
        return (film, window, model, ui);
    }

    /// <summary>The page in view and the thumbnails are there.</summary>
    private static async Task Drawn(DocumentViewModel document, int page = 0)
    {
        await GuideFilm.Until(() => document.Pages[page].Image is not null, "the page");
        await GuideFilm.Pump(250);
    }

    /// <summary>Page <paramref name="page"/> at this zoom, scrolled down by <paramref name="down"/>.</summary>
    private static async Task View(Window window, DocumentViewModel document, int page, double zoom, double down)
    {
        document.SetZoom(zoom, ZoomMode.Custom);
        document.GoToPageNumber((page + 1).ToString(System.Globalization.CultureInfo.InvariantCulture));
        await GuideFilm.Pump(250);
        var scroller = window.GetVisualDescendants().OfType<ScrollViewer>().First(s => s.Name == "Scroller" && s.IsEffectivelyVisible);
        scroller.Offset += new Vector(0, down);
        await GuideFilm.Pump(250);
        await Drawn(document, page);
    }

    private static Border Surface(Window window, DocumentViewModel document, int page = 0) =>
        window.GetVisualDescendants().OfType<Border>().First(b => b.Name == "PageSurface" && b.DataContext == document.Pages[page]);

    /// <summary>A place on a page (points), in the picture.</summary>
    private static Point OnPage(GuideFilm film, Window window, DocumentViewModel document, double x, double y, int page = 0)
    {
        var k = document.Pages[page].PointsToDip;
        return film.Place(window, Surface(window, document, page).TranslatePoint(new Point(x * k, y * k), window)!.Value);
    }

    private static Rect OnPage(GuideFilm film, Window window, DocumentViewModel document, Rect area, int page = 0) =>
        new(OnPage(film, window, document, area.X, area.Y, page), OnPage(film, window, document, area.Right, area.Bottom, page));

    /// <summary>Where a phrase stands on a page (points).</summary>
    private static Rect Phrase(string file, int page, string phrase)
    {
        using var engine = new MuPdfEngine();
        using var document = engine.Open(file);
        foreach (var line in TextRuns.JoinLines(document.ExtractText(page)).Blocks.SelectMany(b => b.Lines))
        {
            var at = line.Text.IndexOf(phrase, StringComparison.Ordinal);
            if (at < 0) continue;
            var (first, last) = (line.Chars[at].Bounds, line.Chars[at + phrase.Length - 1].Bounds);
            return new Rect(new Point(first.X, first.Y), new Point(last.Right, last.Bottom));
        }
        throw new InvalidOperationException("not on the page: " + phrase);
    }

    private static ListBox Thumbnails(Window window) => window.GetVisualDescendants().OfType<ListBox>().First(l => l.Name == "Thumbnails" && l.IsEffectivelyVisible);

    private static Point Thumbnail(GuideFilm film, Window window, int index, double down = 0.5)
    {
        var item = Thumbnails(window).ContainerFromIndex(index)!;
        return film.Place(window, item.TranslatePoint(new Point(item.Bounds.Width / 2, item.Bounds.Height * down), window)!.Value);
    }

    private static Rect Grown(Rect area, double by = 5) => area.Inflate(by);

    /// <summary>Opens a tab of the ribbon, goes to its button and marks both.</summary>
    private static async Task Ribbon(GuideFilm film, string tab, string button, bool click = true, int after = 700)
    {
        var strip = film.Find(tab);
        await film.Move(film.Box(strip).Center, 600);
        await film.Click(350);
        await GuideFilm.Pump(150);
        var target = film.Find(button);
        await film.Move(film.Box(target).Center, 600);
        film.Picture(Grown(film.Box(film.Find(tab)), 2), film.Box(target));
        if (click) await film.Click(after);
    }

    private static Control ByContent<T>(GuideFilm film, string name) where T : Control => film.Named<T>(name);

    [AvaloniaTheory(Explicit = true), InlineData("id"), InlineData("en")]
    public async Task EditText(string language)
    {
        var (film, window, model, _) = await Start("edit-text", language, null, "proposal");
        var document = model.SelectedDocument!;
        document.ThumbnailsVisible = false;
        await View(window, document, 0, 1.0, 420);
        var file = Sample("proposal");
        film.Step();
        film.Shot(500);
        var date = Phrase(file, 0, "14");
        await film.Move(OnPage(film, window, document, new Rect(date.Right - 0.5, date.Center.Y, 0, 0)).Position);
        film.Down();
        film.Up();
        await GuideFilm.Until(() => document.Typing?.Behind is not null && window.FocusManager!.GetFocusedElement() is ParagraphEditor, "the caret");
        film.Shot(900);
        film.Picture(Grown(OnPage(film, window, document, Phrase(file, 0, Say("14 Maret", "14 March")))));

        film.Step();
        await film.Key(PhysicalKey.Backspace, after: 350);
        await film.Key(PhysicalKey.Backspace, after: 450);
        await film.Type("21", 350);
        film.Picture(Grown(OnPage(film, window, document, Phrase(file, 0, Say("14 Maret", "14 March")))));
        film.Shot(900);

        film.Step();
        await film.Key(PhysicalKey.Escape, after: 200);
        var words = Phrase(file, 0, Say("Dua puluh kedai kopi", "Twenty coffee makers"));
        await film.Move(OnPage(film, window, document, new Rect(words.X + 0.5, words.Center.Y, 0, 0)).Position);
        await film.Click(300);
        await GuideFilm.Pump(700); // a second press at once would be a double click, which selects a word
        await GuideFilm.Until(() => document.Typing?.Behind is not null && window.FocusManager!.GetFocusedElement() is ParagraphEditor, "the paragraph");
        film.Down();
        await film.Move(OnPage(film, window, document, new Rect(words.Right, words.Center.Y, 0, 0)).Position, 700, 8);
        film.Up();
        await GuideFilm.Pump(200);
        film.Shot(700);
        await film.Key(PhysicalKey.B, RawInputModifiers.Control, 900);
        film.Picture(film.Box(film.Named<Border>("TypingBar")), Grown(OnPage(film, window, document, words)));

        film.Step();
        await film.Press(film.Find(Strings.Save), picture: true, after: 1200);
        await GuideFilm.Until(() => !document.Session.IsModified, "saved");
        Phrase(file, 0, Say("21 Maret", "21 March"));
        film.Done();
    }

    [AvaloniaTheory(Explicit = true), InlineData("id"), InlineData("en")]
    public async Task EditScan(string language)
    {
        var (film, window, model, _) = await Start("edit-scan", language, null, "scan");
        var document = model.SelectedDocument!;
        document.ThumbnailsVisible = false;
        await View(window, document, 0, 1.0, 70);
        film.Step();
        film.Shot(500);
        await Ribbon(film, Strings.TabHome, Strings.EditText);

        film.Step();
        // "KW-0148": right of the first row's colon.
        var number = new Rect(198, 122, 90, 24);
        await film.Move(OnPage(film, window, document, number.X, number.Y));
        film.Down();
        await film.Move(OnPage(film, window, document, number.Right, number.Bottom), 800, 8);
        film.Picture(Grown(OnPage(film, window, document, number), 3));
        film.Up();
        film.Shot(400);
        await GuideFilm.Until(() => document.Editor is { } e && e.Text.Length > 3, "the text read");
        await GuideFilm.Pump(200);

        film.Step();
        film.Shot(1100);
        var read = document.Editor!.Text;
        Assert.Contains("0148", read, StringComparison.Ordinal);
        await film.Key(PhysicalKey.End, after: 0);
        await film.Key(PhysicalKey.Backspace, after: 350);
        await film.Type("9", 700);
        var bold = film.Top.GetVisualDescendants().OfType<ToggleButton>().First(b => b.IsEffectivelyVisible && b.Content is TextBlock { Text: "B" } or "B");
        if (bold.IsChecked == true) await film.Press(bold, after: 800);
        film.Picture(Grown(film.Box(film.Named<TextBox>("EditorBox")), 3), Grown(film.Box(bold), 1));

        film.Step();
        await film.Press(film.Find(Strings.EditorFinish), picture: true);
        await GuideFilm.Until(() => document.Editor is null && document.Pages[0].Image is not null, "the page");
        await GuideFilm.Pump(400);
        film.Shot(1500);
        film.Done();
    }

    [AvaloniaTheory(Explicit = true), InlineData("id"), InlineData("en")]
    public async Task Insert(string language)
    {
        var (film, window, model, ui) = await Start("insert", language, null, "proposal");
        var document = model.SelectedDocument!;
        document.ThumbnailsVisible = false;
        await View(window, document, 0, 0.7, 350);
        ui.Files.Enqueue([Path.Combine(Root(), "samples", "logo.png")]);
        PageObject Image() => document.Session.Pages[0].Objects!.Single(o => o.Kind == PageObjectKind.Image);
        Rect Bounds(PageObject o) => OnPage(film, window, document, new Rect(o.Bounds.X, o.Bounds.Y, o.Bounds.Width, o.Bounds.Height));

        film.Step();
        film.Shot(500);
        await Ribbon(film, Strings.TabEdit, Strings.InsertImage);
        await GuideFilm.Until(() => document.ObjectSelection is not null && document.Pages[0].Image is not null, "the picture");
        await GuideFilm.Pump(300);
        film.Shot(700);

        film.Step();
        var box = Bounds(Image());
        await film.Move(box.BottomRight, 600);
        film.Down();
        await film.Move(box.BottomRight - new Point(box.Width * 0.5, box.Height * 0.5), 800, 8);
        film.Up();
        await GuideFilm.Pump(500);
        film.Shot(400);
        await film.Move(Bounds(Image()).Center, 500);
        film.Down();
        await film.Move(OnPage(film, window, document, 455, 455), 900, 10);
        film.Up();
        await GuideFilm.Pump(500);
        film.Shot(600);
        film.Picture(Grown(Bounds(Image()), 4));

        film.Step();
        await film.Press(film.Named<Button>("ObjectRemoveBackground"), after: 0);
        await GuideFilm.Until(() => film.Top is DialogWindow, "the dialog");
        await GuideFilm.Pump(500);
        film.Shot(900);
        var accept = film.Top.GetVisualDescendants().OfType<Button>().First(b => b.IsDefault);
        await film.Move(film.Box(accept).Center);
        film.Picture(film.Box(film.Named<Slider>("BackgroundTolerance")), film.Box(accept));
        await film.Click(0);
        await GuideFilm.Until(() => film.Top == window && document.Pages[0].Image is not null, "the background gone");
        await GuideFilm.Pump(700);
        film.Shot(1300);

        film.Step();
        await film.Press(film.Find(Strings.InsertTextBox));
        await film.Move(OnPage(film, window, document, 60, 690));
        await film.Click(300);
        await GuideFilm.Until(() => document.ObjectSelection is { IsEditing: true }, "the text box");
        await film.Type(Say("Bawa cangkir sendiri", "Bring your own cup"), 60);
        await GuideFilm.Pump(300);
        film.Shot(500);
        film.Picture(Grown(film.Box(film.Find(Strings.InsertTextBox)), 0), Grown(film.Box(film.Named<TextBox>("ObjectEditorBox")), 3), film.Box(film.Named<Border>("ObjectToolbar")));
        await film.Key(PhysicalKey.Escape, after: 300);

        film.Step();
        await film.Press(film.Find(Strings.InsertShape));
        await GuideFilm.Pump(200);
        var star = window.GetVisualDescendants().OfType<Control>().First(c => c is MenuItem or Button && c.IsEffectivelyVisible && AboutShape(c, "Star"));
        await film.Press(star);
        await film.Move(OnPage(film, window, document, 430, 640));
        film.Down();
        await film.Move(OnPage(film, window, document, 510, 716), 800, 10);
        film.Up();
        await GuideFilm.Until(() => document.Session.Pages[0].Objects!.Count == 3, "the star");
        await GuideFilm.Pump(500);
        film.Shot(1200);
        film.Picture(film.Box(film.Find(Strings.InsertShape)), Grown(Bounds(document.Session.Pages[0].Objects!.Single(o => o.Kind == PageObjectKind.Shape)), 4));
        film.Done();

        static bool AboutShape(Control c, string shape) => (c switch { MenuItem m => m.CommandParameter, Button b => b.CommandParameter, _ => null }) as string is { } name && name.StartsWith(shape, StringComparison.Ordinal);
    }

    [AvaloniaTheory(Explicit = true), InlineData("id"), InlineData("en")]
    public async Task SelectArea(string language)
    {
        DocumentViewModel.AreaClipboard = null;
        var (film, window, model, _) = await Start("select-area", language, null, "proposal");
        var document = model.SelectedDocument!;
        document.ThumbnailsVisible = false;
        await View(window, document, 2, 0.9, 190);
        var contact = Phrase(Sample("proposal"), 2, Say("Kontak panitia: Rani, 0800-000-000", "Contact: Rani, 0800 000 000")).Inflate(new Thickness(6, 5));
        film.Step();
        film.Shot(500);
        await Ribbon(film, Strings.TabEdit, Strings.AreaTool);

        film.Step();
        await film.Move(OnPage(film, window, document, contact.X, contact.Y, 2));
        film.Down();
        await film.Move(OnPage(film, window, document, contact.Right, contact.Bottom, 2), 900, 10);
        film.Up();
        await GuideFilm.Pump(150);
        film.Shot(600);
        film.Picture(Grown(OnPage(film, window, document, contact, 2)));

        film.Step();
        await film.Move(OnPage(film, window, document, contact.X + 60, contact.Center.Y, 2), 500);
        film.Down();
        await film.Move(OnPage(film, window, document, contact.X + 62, contact.Center.Y + 40, 2), 240, 4);
        await GuideFilm.Until(() => document.AreaSelection is { IsFloating: true }, "the piece");
        await film.Move(OnPage(film, window, document, contact.X + 290, contact.Center.Y + 70, 2), 1000, 12);
        film.Up();
        await GuideFilm.Pump(200);
        film.Shot(500);
        film.Picture(Grown(OnPage(film, window, document, contact.Translate(new Vector(230, 70)), 2)));
        await film.Key(PhysicalKey.Enter, after: 0);
        await GuideFilm.Until(() => document.AreaSelection is null && document.Pages[2].Image is not null, "moved");
        await GuideFilm.Pump(600);
        film.Shot(900);

        film.Step();
        var moved = contact.Translate(new Vector(230, 70));
        await film.Move(OnPage(film, window, document, moved.X - 2, moved.Y - 2, 2));
        film.Down();
        await film.Move(OnPage(film, window, document, moved.Right + 2, moved.Bottom + 2, 2), 700, 8);
        film.Up();
        await GuideFilm.Pump(150);
        film.Shot(700);
        await film.Key(PhysicalKey.Delete, after: 0);
        await GuideFilm.Until(() => document.Session.Pages[2].AreaEdits.Count == 3 && document.Pages[2].Image is not null, "erased");
        await GuideFilm.Pump(600);
        film.Shot(1200);
        film.Picture(Grown(OnPage(film, window, document, moved, 2)));
        film.Done();
    }

    [AvaloniaTheory(Explicit = true), InlineData("id"), InlineData("en")]
    public async Task Organize(string language)
    {
        var (film, window, model, ui) = await Start("organize", language, null, "proposal", "sponsor");
        var (document, sponsor) = (model.Documents[0], model.Documents[1]);
        foreach (var d in model.Documents) d.SetPanelWidth(DocumentViewModel.PanelMargin + 64);
        document.FitPageCommand.Execute(null);
        await GuideFilm.Until(() => document.Pages.All(p => p.Thumbnail is not null), "thumbnails", 6000, optional: true);
        await GuideFilm.Pump(400);

        film.Step();
        film.Shot(600);
        await film.Move(Thumbnail(film, window, 2));
        film.Down();
        await film.Move(Thumbnail(film, window, 1, 0.3), 1600, 20);
        for (var i = 0; i < 4; i++) { await GuideFilm.Pump(50); film.Shot(70); }
        film.Picture(Grown(film.Place(window, new Rect(Thumbnails(window).TranslatePoint(default, window)!.Value, Thumbnails(window).Bounds.Size)), 0));
        film.Up();
        for (var i = 0; i < 6; i++) { await GuideFilm.Pump(50); film.Shot(70); }
        film.Shot(700);
        Assert.Equal("13245", string.Concat(document.Session.Pages.Select(p => p.SourcePageIndex + 1)));

        film.Step();
        await film.Press(Tabs(window)[1]);
        await Drawn(sponsor);
        sponsor.FitPageCommand.Execute(null);
        await GuideFilm.Pump(400);
        film.Shot(400);
        await film.Move(Thumbnail(film, window, 1));
        film.Picture(film.Box(Tabs(window)[1]), film.Box(Thumbnails(window).ContainerFromIndex(1)!));
        await film.Click(500);
        await film.Key(PhysicalKey.C, RawInputModifiers.Control, 700);

        film.Step();
        await film.Press(Tabs(window)[0]);
        await GuideFilm.Pump(300);
        film.Shot(300);
        var item = Thumbnails(window).ContainerFromIndex(2)!;
        await film.Move(film.Place(window, item.TranslatePoint(new Point(item.Bounds.Width / 2, 1), window)!.Value));
        await film.Click(900);
        film.Picture(Grown(film.Box(film.Named<Border>("PageDropLine")), 6));
        await film.Key(PhysicalKey.V, RawInputModifiers.Control, 0);
        await GuideFilm.Until(() => document.Pages.Count == 6 && document.Pages[2].Thumbnail is not null, "pasted");
        for (var i = 0; i < 6; i++) { await GuideFilm.Pump(50); film.Shot(70); }
        await GuideFilm.Pump(400);
        film.Shot(900);

        film.Step();
        var names = Indonesian ? new[] { "Bab 1", "Bab 2", "Bab 3", "Bab 10" } : ["Chapter 1", "Chapter 2", "Chapter 3", "Chapter 10"];
        ui.Files.Enqueue([.. names.Select(n =>
        {
            var copy = Path.Combine(Directory.CreateDirectory(Path.Combine(_temp.Path, Say("Skripsi", "Thesis"))).FullName, n + ".pdf");
            File.Copy(Sample("sponsor"), copy, true);
            return copy;
        })]);
        await film.Press(film.Find(Strings.TabPages));
        await film.Press(film.Find(Strings.CombineFiles), after: 0);
        await GuideFilm.Until(() => film.Top is DialogWindow, "the dialog");
        await GuideFilm.Pump(400);
        film.Shot(700);
        await film.Press(film.Find(Strings.AddFiles), after: 0);
        await GuideFilm.Pump(400);
        film.Shot(1400);
        var files = film.Top.GetVisualDescendants().OfType<ListBox>().First();
        await film.Move(film.Box(files).Center);
        film.Picture(film.Box(film.Find(Strings.AddFiles)), film.Box(files));
        await film.Key(PhysicalKey.Escape, after: 400);

        film.Step();
        await film.Press(film.Find(Strings.CompressPdf), after: 0);
        await GuideFilm.Until(() => film.Top is DialogWindow, "the dialog");
        await GuideFilm.Pump(400);
        film.Shot(900);
        var balanced = film.Top.GetVisualDescendants().OfType<RadioButton>().Where(r => r.IsEffectivelyVisible).ElementAt(2);
        await film.Move(film.Box(balanced).Center);
        film.Picture(film.Box(balanced), film.Box(film.Top.GetVisualDescendants().OfType<Button>().First(b => b.IsDefault)));
        film.Shot(1200);
        await film.Key(PhysicalKey.Escape, after: 0);
        film.Done();
    }

    private static List<TabItem> Tabs(Window window) =>
        [.. window.GetVisualDescendants().OfType<TabStripPanel>().Single().GetVisualDescendants().OfType<TabItem>()];

    [AvaloniaTheory(Explicit = true), InlineData("id"), InlineData("en")]
    public async Task Windows(string language)
    {
        var drags = new Drags();
        var (film, window, model, ui) = await Start("windows", language, s => s with { WindowDrags = drags }, "proposal", "sponsor");
        foreach (var d in model.Documents) d.ThumbnailsVisible = false;
        var sponsor = model.Documents[1];
        // Two windows have to fit beside each other: each a little smaller than the picture.
        const double k = 0.98;
        void Small(Window w)
        {
            w.SetRenderScaling(k);
            (w.Width, w.Height) = (900, 600);
            Dispatcher.UIThread.RunJobs();
        }
        var middle = new Rect(180, 74, 0, 0);
        Small(window);
        film.Windows[0] = (window, middle);
        film.TitleBars = true;
        model.SelectedDocument = sponsor;
        await GuideFilm.Pump(300);
        sponsor.FitPageCommand.Execute(null);
        model.Documents[0].FitPageCommand.Execute(null);
        await Drawn(sponsor);

        film.Step();
        film.Shot(900);
        film.Picture(Grown(film.Box(Tabs(window)[0]), 1), Grown(film.Box(Tabs(window)[1]), 1));

        film.Step();
        await film.Move(film.Box(Tabs(window)[1]).Center - new Point(20, 0));
        film.Picture(film.Box(Tabs(window)[1]));
        await film.DoubleClick(0);
        await GuideFilm.Until(() => ui.Opened is not null && model.Documents.Count == 1, "the second window");
        var second = (MainWindow)ui.Opened!;
        Small(second);
        film.Windows.Add((second, middle.Translate(new Vector(60, 40))));
        await GuideFilm.Pump(300);
        sponsor.FitPageCommand.Execute(null);
        await Drawn(sponsor);
        await Drawn(model.Documents[0]);
        film.Shot(700);
        for (var i = 1; i <= 10; i++)
        {
            var t = i / 10.0 * (i / 10.0) * (3 - 2 * i / 10.0);
            film.Windows[0] = (window, new Rect(180 - 172 * t, 74 - 38 * t, 0, 0));
            film.Windows[1] = (second, new Rect(240 + 330 * t, 114 + 20 * t, 0, 0));
            film.Shot(70);
        }
        film.Shot(1200);

        film.Step();
        // By its title bar, which belongs to the OS and so is above the window.
        var title = new Point(400, -14);
        await film.Move(film.Place(second, title));
        var start = film.Windows[1].Place!.Value;
        var tabs = window.GetVisualDescendants().OfType<TabStripPanel>().Single();
        var over = film.Place(window, tabs.TranslatePoint(new Point(520, tabs.Bounds.Height / 2), window)!.Value);
        var way = over - film.At;
        film.Shot(120, press: true);
        for (var i = 1; i <= 16; i++)
        {
            var t = i / 16.0 * (i / 16.0) * (3 - 2 * i / 16.0);
            film.Windows[1] = (second, start.Translate(way * t));
            film.Carry(film.Place(second, title));
            if (i == 16)
            {
                drags.Watched[second].Moved(new WindowDrag(window.PointToScreen(tabs.TranslatePoint(new Point(520, tabs.Bounds.Height / 2), window)!.Value), w => w == window));
                await GuideFilm.Pump(80);
            }
            film.Shot(80);
        }
        film.Shot(900);
        film.Picture(Grown(film.Place(window, new Rect(tabs.TranslatePoint(default, window)!.Value, new Size(window.Bounds.Width - 8, tabs.Bounds.Height))), 0));

        film.Step();
        drags.Watched[second].Ended(true);
        await GuideFilm.Until(() => model.Documents.Count == 2 && !second.IsVisible, "joined");
        film.Windows.RemoveAt(1);
        await GuideFilm.Pump(600);
        await Drawn(model.SelectedDocument!);
        film.Shot(1500);
        film.Picture(Grown(film.Box(Tabs(window)[0]), 1), Grown(film.Box(Tabs(window)[1]), 1));
        film.Done();
    }

    [AvaloniaTheory(Explicit = true), InlineData("id"), InlineData("en")]
    public async Task Print(string language)
    {
        var (film, window, model, _) = await Start("print", language, s => s with { Printing = new PrinterOnTheDesk() }, "proposal");
        film.Step();
        film.Shot(600);
        await film.Key(PhysicalKey.P, RawInputModifiers.Control, 0);
        await GuideFilm.Until(() => film.Top is DialogWindow, "the dialog");
        var dialog = (PrintDialogViewModel)film.Top.DataContext!;
        await dialog.PaperTask;
        await dialog.PreviewTask;
        await GuideFilm.Pump(400);
        film.Shot(900);
        await film.Press(film.Find(Strings.PrintActualSize), picture: true);

        film.Step();
        var subset = film.Top.GetVisualDescendants().OfType<ComboBox>().First(c => c.ItemsSource == dialog.Subsets);
        await film.Press(subset);
        await GuideFilm.Pump(200);
        film.Shot(700);
        await film.Move(film.Box(film.Find(Strings.PrintOddPages)).Center);
        film.Picture(Grown(film.Box(subset), 2), Grown(film.Box(film.Find(Strings.PrintOddPages)), 0));
        await film.Click(0);
        await GuideFilm.Pump(200);
        await dialog.PreviewTask;
        await GuideFilm.Pump(200);
        film.Shot(700);

        film.Step();
        var sides = film.Named<ComboBox>("PrintSides");
        await film.Press(sides);
        await film.Press(film.Find(Strings.PrintLongEdge));
        var colour = film.Named<ComboBox>("PrintColor");
        await film.Press(colour);
        await film.Press(film.Find(Strings.PrintGrayscale), after: 0);
        await GuideFilm.Pump(200);
        await dialog.PreviewTask;
        await GuideFilm.Pump(300);
        film.Shot(900);
        film.Picture(film.Box(sides), film.Box(colour));

        film.Step();
        var accept = film.Top.GetVisualDescendants().OfType<Button>().First(b => b.IsDefault);
        await film.Move(film.Box(accept).Center);
        film.Picture(film.Box(film.Top.GetVisualDescendants().OfType<PrintPreview>().Single()), film.Box(accept));
        film.Shot(1200);
        await film.Key(PhysicalKey.Escape, after: 0);
        film.Done();
    }

    [AvaloniaTheory(Explicit = true), InlineData("id"), InlineData("en")]
    public async Task Theme(string language)
    {
        var (film, window, model, _) = await Start("theme", language, null, "proposal");
        try
        {
            film.Step();
            film.Shot(500);
            var button = window.FindControl<Button>("ThemeButton")!;
            await film.Press(button, picture: true, after: 900);

            film.Step();
            Button Choice(string id) => film.Top.GetVisualDescendants().Concat(window.GetVisualDescendants()).OfType<Button>()
                .First(b => b.Classes.Contains("theme") && ((ThemeChoice)b.DataContext!).Theme.Id == id && b.IsEffectivelyVisible);
            await film.Move(film.Box(Choice("sunset")).Center);
            await film.Click(1100);
            await film.Move(film.Box(Choice("ocean")).Center);
            await film.Click(900);
            film.Picture(film.Box(Choice("ocean")));
            film.Shot(700);

            film.Step();
            await film.Key(PhysicalKey.Escape, after: 900);
            film.Picture();
            Assert.Equal("ocean", model.Settings.Current.Theme);
            film.Done();
        }
        finally
        {
            Themes.AppTheme.Apply(Application.Current!, Themes.AppTheme.Default);
        }
    }

    [AvaloniaTheory(Explicit = true), InlineData("id"), InlineData("en")]
    public async Task Present(string language)
    {
        var (film, window, model, ui) = await Start("present", language, null, "proposal");
        film.Step();
        film.Shot(500);
        var button = film.Find(Strings.Presentation);
        await film.Press(button, picture: true, after: 200);
        var show = (PresentationWindow)ui.Opened!;
        show.WindowState = WindowState.Normal;
        show.SetRenderScaling(GuideFilm.Scale);
        (show.Width, show.Height) = (GuideFilm.Width / GuideFilm.Scale, GuideFilm.Height / GuideFilm.Scale);
        film.Windows.Add((show, new Rect(0, 0, 0, 0)));
        await GuideFilm.Pump(1200);
        film.Shot(900);

        film.Step();
        await film.Move(new Point(620, 560));
        await film.Click(0);
        await GuideFilm.Pump(900);
        film.Shot(900);
        await film.Key(PhysicalKey.ArrowRight, after: 0);
        await GuideFilm.Pump(900);
        film.Shot(1000);
        Assert.Equal(2, show.PageIndex);
        film.Picture();

        film.Step();
        film.HideMouse(true);
        await film.Key(PhysicalKey.L, RawInputModifiers.Control, 0);
        var row = new Point(690, 330);
        await film.Move(row, 500, 8);
        film.Shot(400);
        for (var i = 1; i <= 14; i++)
        {
            film.Carry(row + new Point(Math.Sin(i / 14.0 * Math.PI * 2) * 70, Math.Sin(i / 14.0 * Math.PI * 4) * 16));
            await film.Move(film.At, 80, 1);
        }
        film.Shot(600);
        film.Picture(new Rect(film.At.X - 34, film.At.Y - 34, 68, 68));

        film.Step();
        await film.Key(PhysicalKey.Escape, after: 0);
        film.HideMouse(false);
        film.Shot(800);
        await film.Key(PhysicalKey.Escape, after: 0);
        film.Windows.RemoveAt(1);
        await GuideFilm.Pump(500);
        film.Shot(1200);
        film.Picture();
        film.Done();
    }

    /// <summary>Converting: the dialog, and the finished file as the program for it would show it.</summary>
    private async Task Convert(string guide, string language, string sample, string button, string extension, Func<GuideFilm, DialogWindow, Control[]> choices, Func<string, Window> result)
    {
        var (film, window, model, ui) = await Start(guide, language, null, sample);
        var document = model.SelectedDocument!;
        ui.SaveAs = Path.Combine(_temp.Path, Path.GetFileNameWithoutExtension(Sample(sample)) + extension);
        if (sample == "proposal") await View(window, document, 2, 0.75, 0);
        film.Step();
        film.Shot(500);
        await Ribbon(film, Strings.TabConvert, button, after: 0);
        await GuideFilm.Until(() => film.Top is DialogWindow, "the dialog");
        await GuideFilm.Pump(400);

        film.Step();
        film.Shot(900);
        var marks = choices(film, (DialogWindow)film.Top);
        await film.Move(film.Box(marks[0]).Center);
        film.Picture([.. marks.Select(m => Grown(film.Box(m), 3))]);
        film.Shot(800);

        film.Step();
        var accept = film.Top.GetVisualDescendants().OfType<Button>().First(b => b.IsDefault);
        await film.Press(accept, after: 100);
        await GuideFilm.Until(() => File.Exists(ui.SaveAs) && film.Top == window, "the converted file");
        await GuideFilm.Pump(600);
        film.Shot(600);
        var made = result(ui.SaveAs);
        made.Show();
        await GuideFilm.Pump(400);
        film.Windows.Add((made, null));
        film.Shot(1800);
        film.Picture();
        film.Done();
        made.Close();
    }

    [AvaloniaTheory(Explicit = true), InlineData("id"), InlineData("en")]
    public Task ToWord(string language) => Convert("to-word", language, "proposal", Strings.ResourceManager.GetString("ConvertToWord", new System.Globalization.CultureInfo(language))!, ".docx",
        (_, dialog) => [dialog.GetVisualDescendants().OfType<ComboBox>().First(c => c.IsEffectivelyVisible)], WordResult);

    /// <summary>The page of the made document as Word itself draws it (exported to PDF by the script that calls the recorder), or its text.</summary>
    private Window WordResult(string docx)
    {
        var folder = Environment.GetEnvironmentVariable("SALPDF_GUIDE_WORD") ?? throw new InvalidOperationException("SALPDF_GUIDE_WORD: a folder where <language>.docx is written and <language>.pdf is looked for");
        File.Copy(docx, Path.Combine(folder, _language + ".docx"), true);
        var pdf = Path.Combine(folder, _language + ".pdf");
        if (!File.Exists(pdf)) return Sheet(Path.GetFileName(docx), new TextBlock { Text = "-" });
        using var engine = new MuPdfEngine();
        using var document = engine.Open(pdf);
        var bitmap = document.Render(2, 110);
        var image = new Avalonia.Media.Imaging.WriteableBitmap(new PixelSize(bitmap.Width, bitmap.Height), new Vector(96, 96), Avalonia.Platform.PixelFormat.Bgra8888, Avalonia.Platform.AlphaFormat.Opaque);
        using (var target = image.Lock())
            for (var y = 0; y < bitmap.Height; y++)
                System.Runtime.InteropServices.Marshal.Copy(bitmap.Pixels, y * bitmap.Stride, target.Address + y * target.RowBytes, bitmap.Width * 4);
        return Sheet(Path.GetFileName(docx), new Image { Source = image, Width = 880, Height = 880.0 * bitmap.Height / bitmap.Width, Stretch = Stretch.Fill, VerticalAlignment = VerticalAlignment.Top, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(-60, -40, -60, 0) });
    }

    [AvaloniaTheory(Explicit = true), InlineData("id"), InlineData("en")]
    public Task ToExcel(string language) => Convert("to-excel", language, "prices", Strings.ResourceManager.GetString("ConvertToExcel", new System.Globalization.CultureInfo(language))!, ".xlsx",
        (_, dialog) => [dialog.GetVisualDescendants().OfType<ComboBox>().First(c => c.IsEffectivelyVisible)], ExcelResult);

    /// <summary>The cells of the made workbook, read back from it, in a plain grid with column letters and row numbers.</summary>
    private Window ExcelResult(string xlsx)
    {
        XNamespace x = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";
        using var zip = ZipFile.OpenRead(xlsx);
        XDocument Part(string name) { using var s = zip.GetEntry(name)!.Open(); return XDocument.Load(s); }
        var shared = zip.GetEntry("xl/sharedStrings.xml") is null ? [] : Part("xl/sharedStrings.xml").Root!.Elements(x + "si").Select(s => string.Concat(s.Descendants(x + "t").Select(t => t.Value))).ToList();
        var grid = new Grid { Background = Brushes.White };
        var rows = Part("xl/worksheets/sheet1.xml").Descendants(x + "row").Take(24).ToList();
        var columns = rows.SelectMany(r => r.Elements(x + "c")).Select(Column).DefaultIfEmpty(1).Max();
        grid.ColumnDefinitions.Add(new ColumnDefinition(44, GridUnitType.Pixel));
        var sheet = Part("xl/worksheets/sheet1.xml").Root!;
        double Number(XElement e, string name, double none) => (string?)e.Attribute(name) is { } v ? double.Parse(v, System.Globalization.CultureInfo.InvariantCulture) : none;
        for (var c = 1; c <= columns; c++)
        {
            var width = sheet.Descendants(x + "col").FirstOrDefault(e => Number(e, "min", 0) <= c && Number(e, "max", 0) >= c) is { } col ? Number(col, "width", 9) : 9;
            grid.ColumnDefinitions.Add(new ColumnDefinition(width * 7 + 5, GridUnitType.Pixel));
        }
        grid.RowDefinitions.Add(new RowDefinition(24, GridUnitType.Pixel));
        foreach (var row in rows) grid.RowDefinitions.Add(new RowDefinition(Number(row, "ht", 15) * 96 / 72, GridUnitType.Pixel));
        void Cell(int row, int column, string text, bool head, bool right, int span = 1)
        {
            var cell = new Border
            {
                BorderBrush = new SolidColorBrush(Color.Parse("#D5DAE0")),
                BorderThickness = new Thickness(0, 0, 1, 1),
                Background = head ? new SolidColorBrush(Color.Parse("#F1F3F5")) : Brushes.White,
                Child = new TextBlock { Text = text, FontSize = 13, Margin = new Thickness(7, 0), VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = head ? HorizontalAlignment.Center : right ? HorizontalAlignment.Right : HorizontalAlignment.Left },
            };
            Grid.SetRow(cell, row);
            Grid.SetColumn(cell, column);
            Grid.SetColumnSpan(cell, span);
            grid.Children.Add(cell);
        }
        for (var c = 0; c <= columns; c++) Cell(0, c, c == 0 ? "" : ((char)('A' + c - 1)).ToString(), true, false);
        for (var r = 0; r < rows.Count; r++)
        {
            Cell(r + 1, 0, (string)rows[r].Attribute("r")!, true, false);
            var cells = rows[r].Elements(x + "c").ToDictionary(Column);
            for (var c = 1; c <= columns; c++)
            {
                var (text, number) = ("", false);
                if (cells.TryGetValue(c, out var cell))
                {
                    var value = (string?)cell.Element(x + "v") ?? "";
                    var type = (string?)cell.Attribute("t");
                    number = type is null or "n" && value.Length > 0;
                    text = type switch
                    {
                        "s" => shared[int.Parse(value, System.Globalization.CultureInfo.InvariantCulture)],
                        "inlineStr" => string.Concat(cell.Descendants(x + "t").Select(t => t.Value)),
                        _ => value.Length > 0 && double.TryParse(value, System.Globalization.CultureInfo.InvariantCulture, out var n)
                            ? n.ToString(n == Math.Floor(n) ? "#,0" : "#,0.00", new System.Globalization.CultureInfo(_language)) : value,
                    };
                }
                var free = text.Length > 0 && !number && Enumerable.Range(c + 1, Math.Max(0, columns - c)).All(n => !cells.TryGetValue(n, out var e) || e.Element(x + "v") is null && !e.Descendants(x + "t").Any());
                Cell(r + 1, c, text, false, number, free ? columns - c + 1 : 1);
                if (free) break;
            }
        }
        return Sheet(Path.GetFileName(xlsx), grid);

        static int Column(XElement cell) => ((string)cell.Attribute("r")!).TakeWhile(char.IsLetter).Aggregate(0, (n, c) => n * 26 + c - 'A' + 1);
    }

    /// <summary>A plain window around a made file: no other program's look is imitated.</summary>
    private static Window Sheet(string name, Control content) => new()
    {
        Width = 760,
        Height = 520,
        Background = Brushes.White,
        Content = new DockPanel
        {
            Children =
            {
                Docked(new Border
                {
                    Background = new SolidColorBrush(Color.Parse("#2B3440")), Padding = new Thickness(16, 10),
                    Child = new TextBlock { Text = name, Foreground = Brushes.White, FontSize = 14, FontWeight = FontWeight.SemiBold },
                }),
                new Border { ClipToBounds = true, Child = content },
            },
        },
    };

    private static Control Docked(Control control)
    {
        DockPanel.SetDock(control, Dock.Top);
        return control;
    }

    [AvaloniaTheory(Explicit = true), InlineData("id"), InlineData("en")]
    public async Task RestructureScan(string language)
    {
        var (film, window, model, ui) = await Start("restructure-scan", language, null, "scan");
        ui.SaveAs = Path.Combine(_temp.Path, Say("Kuitansi berteks.pdf", "Receipt with text.pdf"));
        film.Step();
        film.Shot(500);
        await Ribbon(film, Strings.TabConvert, Strings.RestructureScan, after: 0);
        await GuideFilm.Until(() => film.Top is DialogWindow, "the dialog");
        await GuideFilm.Until(() => film.Top.GetVisualDescendants().OfType<Image>().First(i => i.Name == "RestructureResultImage").Source is not null, "the result");
        await GuideFilm.Pump(500);

        film.Step();
        film.Shot(1800);
        await film.Move(film.Box(film.Named<Image>("RestructureResultImage")).Center);
        film.Picture(film.Box(film.Named<Image>("RestructureOriginal")), film.Box(film.Named<Image>("RestructureResultImage")));

        film.Step();
        var accept = film.Top.GetVisualDescendants().OfType<Button>().First(b => b.IsDefault);
        await film.Press(accept, after: 100);
        await GuideFilm.Until(() => film.Top == window && model.Documents.Count == 2, "the new document");
        var made = model.SelectedDocument!;
        made.ThumbnailsVisible = false;
        await View(window, made, 0, 1.0, 60);
        film.Shot(700);
        made.IsSelectTool = true;
        await film.Move(OnPage(film, window, made, 58, 128));
        film.Down();
        await film.Move(OnPage(film, window, made, 330, 214), 900, 10);
        film.Up();
        await GuideFilm.Pump(200);
        film.Shot(1200);
        film.Picture(Grown(OnPage(film, window, made, new Rect(56, 118, 290, 108))));
        film.Done();
    }

    [AvaloniaTheory(Explicit = true), InlineData("id"), InlineData("en")]
    public async Task Protect(string language)
    {
        var (film, window, model, _) = await Start("protect", language, null, "proposal");
        var document = model.SelectedDocument!;
        film.Step();
        film.Shot(500);
        await Ribbon(film, Strings.TabProtect, Strings.PasswordSecurity, after: 0);
        await GuideFilm.Until(() => film.Top is DialogWindow, "the dialog");
        await GuideFilm.Pump(400);

        film.Step();
        film.Shot(600);
        var boxes = film.Top.GetVisualDescendants().OfType<TextBox>().Where(b => b.IsEffectivelyVisible).ToList();
        await film.Press(boxes[0], after: 200);
        await film.Type(Say("kopi pagi di teras", "coffee on the porch"), 45);
        await film.Press(boxes[1], after: 200);
        await film.Type(Say("kopi pagi di teras", "coffee on the porch"), 45);
        var accept = film.Top.GetVisualDescendants().OfType<Button>().First(b => b.IsDefault);
        await film.Move(film.Box(accept).Center);
        film.Picture(Grown(film.Box(boxes[0]), 2), Grown(film.Box(boxes[1]), 2), film.Box(accept));
        await film.Click(0);
        await GuideFilm.Until(() => film.Top == window, "accepted");
        await GuideFilm.Pump(300);
        film.Shot(500);
        await film.Key(PhysicalKey.S, RawInputModifiers.Control, 0);
        await GuideFilm.Until(() => !document.Session.IsModified && document.Pages[0].Image is not null, "saved");
        await GuideFilm.Pump(300);
        film.Shot(900);

        film.Step();
        await film.Press(film.Find(Strings.RestrictCopyPrint), after: 0);
        await GuideFilm.Until(() => film.Top is DialogWindow, "the dialog");
        await GuideFilm.Pump(400);
        film.Shot(1000);
        await film.Move(film.Box(film.Named<CheckBox>("ForbidCopyBox")).Center);
        film.Picture(film.Box(film.Named<CheckBox>("ForbidCopyBox")), film.Box(film.Named<CheckBox>("ForbidPrintBox")));
        await film.Key(PhysicalKey.Escape, after: 300);

        film.Step();
        await film.Press(film.Find(Strings.TabPages));
        await film.Press(film.Find(Strings.CompressPdf), after: 0);
        await GuideFilm.Until(() => film.Top is DialogWindow, "the dialog");
        await GuideFilm.Pump(400);
        film.Shot(700);
        var smallest = film.Top.GetVisualDescendants().OfType<RadioButton>().ElementAt(3);
        await film.Press(smallest, after: 1200);
        film.Picture(film.Box(smallest));
        await film.Key(PhysicalKey.Escape, after: 0);
        film.Done();
    }

    [AvaloniaTheory(Explicit = true), InlineData("id"), InlineData("en")]
    public async Task Watermark(string language)
    {
        var (film, window, model, _) = await Start("watermark", language, null, "proposal");
        var document = model.SelectedDocument!;
        document.ThumbnailsVisible = false;
        await View(window, document, 1, 0.62, 60);
        async Task<WatermarkDialogViewModel> Dialog()
        {
            await GuideFilm.Until(() => film.Top is DialogWindow, "the dialog");
            await GuideFilm.Pump(400);
            return (WatermarkDialogViewModel)film.Top.DataContext!;
        }
        film.Step();
        film.Shot(500);
        await Ribbon(film, Strings.TabProtect, Strings.AddWatermark, after: 0);

        film.Step();
        var dialog = await Dialog();
        film.Shot(700);
        var text = film.Named<TextBox>("FirstInput");
        await film.Press(text, after: 200);
        await film.Key(PhysicalKey.A, RawInputModifiers.Control);
        await film.Type(Say("DRAF", "DRAFT"), 130);
        var colour = film.Top.GetVisualDescendants().OfType<ComboBox>().First(c => c.IsEffectivelyVisible);
        await film.Press(colour);
        var red = film.Top.GetVisualDescendants().OfType<ComboBoxItem>().Where(i => i.IsEffectivelyVisible).ElementAt(1);
        await film.Press(red);
        var size = film.Top.GetVisualDescendants().OfType<NumericUpDown>().First(c => c.IsEffectivelyVisible);
        await film.Press(size, after: 200);
        await film.Key(PhysicalKey.A, RawInputModifiers.Control);
        await film.Type("120", 200);
        await film.Key(PhysicalKey.Tab, after: 500);
        film.Picture(Grown(film.Box(text), 2), Grown(film.Box(size), 2), Grown(film.Box(colour), 2));

        film.Step();
        var layouts = film.Top.GetVisualDescendants().OfType<RadioButton>().Where(r => r.IsEffectivelyVisible).Where(r => r.GroupName == "layout").ToList();
        await film.Move(film.Box(layouts[1]).Center);
        film.Shot(400);
        await film.Move(film.Box(layouts[0]).Center);
        film.Shot(500);
        film.Picture([.. layouts.Select(l => Grown(film.Box(l), 2))]);

        film.Step();
        var flatten = film.Top.GetVisualDescendants().OfType<CheckBox>().First(c => c.IsEffectivelyVisible);
        await film.Move(film.Box(flatten).Center);
        film.Shot(600);
        var accept = film.Top.GetVisualDescendants().OfType<Button>().First(b => b.IsDefault);
        await film.Move(film.Box(accept).Center);
        film.Picture(Grown(film.Box(flatten), 2), film.Box(accept));
        await film.Click(0);
        await GuideFilm.Until(() => film.Top == window, "accepted");
        await GuideFilm.Pump(900);
        await Drawn(document, 1);
        film.Shot(1800);
        film.Done();
        Assert.True(dialog.Text is "DRAF" or "DRAFT");
    }

    [AvaloniaTheory(Explicit = true), InlineData("id"), InlineData("en")]
    public async Task Signatures(string language)
    {
        var (film, window, model, _) = await Start("signatures", language, null, "signed");
        await GuideFilm.Until(() => window.GetVisualDescendants().OfType<Border>().Any(b => b.Name == "SignatureBanner" && b.IsEffectivelyVisible), "the signature read");
        await GuideFilm.Pump(400);
        film.Step();
        film.Shot(1200);
        film.Picture(film.Box(film.Named<Border>("SignatureBanner")));

        model.SelectedDocument!.SetPanelWidth(300);
        film.Step();
        await film.Press(film.Named<Button>("SignatureBannerButton"), picture: true, after: 400);
        await GuideFilm.Pump(400);
        film.Shot(400);

        film.Step();
        film.Shot(2200);
        film.Picture(film.Box(film.Named<ScrollViewer>("SignatureList")));
        film.Done();
    }

    [AvaloniaTheory(Explicit = true), InlineData("id"), InlineData("en")]
    public async Task AiKey(string language)
    {
        using var http = new Provider("");
        var (film, window, model, _) = await Start("ai-key", language, s => s with { AssistantHttpHandler = http, Secrets = new KeyStore() }, "proposal");
        film.Step();
        film.Shot(500);
        await Ribbon(film, Strings.TabHome, Strings.AiSettings, after: 0);
        await GuideFilm.Until(() => film.Top is DialogWindow, "the dialog");
        await GuideFilm.Pump(400);

        film.Step();
        film.Shot(700);
        var provider = film.Named<ComboBox>("AiProvider");
        var get = film.Find(Strings.AiGetKey);
        await film.Move(film.Box(provider).Center);
        await film.Move(film.Box(get).Center);
        film.Picture(film.Box(provider), film.Box(get));
        await film.Click(900);

        film.Step();
        var box = film.Named<TextBox>("FirstInput");
        await film.Press(box, after: 300);
        box.Text = PretendKey; // pasted
        film.Shot(300);
        var dialog = (AssistantSettingsDialogViewModel)film.Top.DataContext!;
        await GuideFilm.Until(() => dialog.Verified, "checked");
        await GuideFilm.Pump(200);
        film.Shot(1000);
        film.Picture(film.Box(box), Grown(film.Box(film.Named<TextBlock>("AiVerifyMessage")), 4));

        film.Step();
        var modelBox = film.Named<ComboBox>("AiModel");
        await film.Move(film.Box(modelBox).Center);
        film.Shot(300);
        var accept = film.Top.GetVisualDescendants().OfType<Button>().First(b => b.IsDefault);
        await film.Move(film.Box(accept).Center);
        film.Picture(film.Box(modelBox), film.Box(film.Named<ToggleSwitch>("AiActive")), film.Box(accept));
        await film.Click(0);
        await GuideFilm.Until(() => film.Top == window, "saved");
        await GuideFilm.Pump(300);
        film.Shot(900);
        film.Done();
    }

    [AvaloniaTheory(Explicit = true), InlineData("id"), InlineData("en")]
    public async Task AiAsk(string language)
    {
        using var http = new Provider(language == "id"
            ? "Total anggaran festival adalah **Rp20.500.000** (halaman 3).\\n\\nBiaya terbesar:\\n- **Sewa taman:** 6.000.000\\n- **Tenda:** 5.400.000\\n- **Panggung dan suara:** 4.500.000"
            : "The festival budget comes to **2,050.00** in total (page 3).\\n\\nThe largest costs:\\n- **Park rental:** 600.00\\n- **Tents:** 540.00\\n- **Stage and sound:** 450.00");
        var (film, window, model, ui) = await Start("ai-ask", language, s => s with { AssistantHttpHandler = http, Secrets = new KeyStore() }, "proposal");
        // Set up beforehand, as the other guide shows.
        var setup = model.OpenAssistantSettingsForGuide();
        await GuideFilm.Until(() => film.Top is DialogWindow, "the settings");
        var settings = (AssistantSettingsDialogViewModel)film.Top.DataContext!;
        settings.ApiKey = PretendKey;
        await GuideFilm.Until(() => settings.Verified, "checked");
        film.Top.Close(true);
        await setup;
        var document = model.SelectedDocument!;
        document.ThumbnailsVisible = false;
        await View(window, document, 2, 0.8, 0);
        await GuideFilm.Pump(300);

        film.Step();
        film.Shot(600);
        await film.Press(film.Named<Border>("AssistantFab"), picture: true, after: 300);
        await GuideFilm.Pump(300);
        film.Shot(500);

        film.Step();
        await film.Press(film.Named<TextBox>("AssistantInput"), after: 200);
        await film.Type(Say("Berapa total anggarannya, dan apa biaya terbesarnya?", "What is the total budget, and what costs the most?"), 35);
        film.Picture(film.Box(film.Named<TextBox>("AssistantInput")));
        await film.Key(PhysicalKey.Enter, after: 0);
        await GuideFilm.Until(() => document.Assistant.NeedsConsent, "the question");
        await GuideFilm.Pump(300);

        film.Step();
        film.Shot(1500);
        await film.Press(film.Named<Button>("AssistantConsentAccept"), picture: true, after: 100);

        film.Step();
        await GuideFilm.Until(() => !document.Assistant.IsBusy && document.Assistant.Messages.Count == 2, "the answer");
        await GuideFilm.Pump(600);
        film.Shot(2000);
        film.Picture(film.Box(film.Named<ScrollViewer>("AssistantScroll")));
        film.Done();
    }
}

internal static class GuideRecorderExtensions
{
    public static MainWindowViewModel Model(this Window window) => (MainWindowViewModel)window.DataContext!;

    public static Task OpenAssistantSettingsForGuide(this MainWindowViewModel model) => model.AssistantSettingsCommand.ExecuteAsync(null);
}
