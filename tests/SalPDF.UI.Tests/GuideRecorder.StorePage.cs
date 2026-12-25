// Copyright (C) 2026 SalSoftware
// SPDX-License-Identifier: AGPL-3.0-or-later

using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using Avalonia.VisualTree;
using SalPDF.UI.Resources;
using SalPDF.UI.ViewModels;
using SalPDF.UI.Views;
using SkiaSharp;
using Xunit;
using TextBlock = Avalonia.Controls.TextBlock;

namespace SalPDF.UI.Tests;

public sealed partial class GuideRecorder
{
    private const double StoreScale = 1.25;
    private const int StoreWidth = 1920, StoreHeight = 1080;

    /// <summary>The screenshots of the Microsoft Store page (<c>packaging/msix/listing</c>), with the practice documents of the
    /// guide: <c>-method "SalPDF.UI.Tests.GuideRecorder.StorePage"</c>.</summary>
    [AvaloniaTheory(Explicit = true), InlineData("id"), InlineData("en")]
    public async Task StorePage(string language)
    {
        var (film, window, model, _) = await Start("store-page", language, null, "proposal", "prices", "sponsor");
        Directory.Delete(Path.Combine(Root(), "images", language, "store-page"), recursive: true); // no film here
        var target = Path.Combine(Root(), "..", "packaging", "msix", "listing", Say("id-ID", "en-US"));
        window.SetRenderScaling(StoreScale);
        (window.Width, window.Height) = (StoreWidth / StoreScale, StoreHeight / StoreScale);
        await GuideFilm.Pump(300);
        var document = model.SelectedDocument!;
        void Click(Point at)
        {
            window.MouseMove(at);
            window.MouseDown(at, MouseButton.Left);
            window.MouseUp(at, MouseButton.Left);
        }
        async Task Tab(string name)
        {
            var tab = film.Find(name);
            Click(tab.TranslatePoint(new Point(tab.Bounds.Width / 2, tab.Bounds.Height / 2), window)!.Value);
            window.MouseMove(new Point(window.Width / 2, window.Height - 4)); // nothing lights up under the mouse
            await GuideFilm.Pump(300);
        }
        void Save(string name, Window? dialog = null)
        {
            Dispatcher.UIThread.RunJobs();
            using var picture = Composed(window, dialog);
            Assert.Equal((StoreWidth, StoreHeight), (picture.Width, picture.Height));
            using var file = File.Create(Path.Combine(target, name + ".png"));
            picture.Encode(file, SKEncodedImageFormat.Png, 100);
        }

        // It still speaks of the document opened last, which is not the one on the picture.
        var status = window.FindControl<TextBlock>("StatusText")!;
        status.IsVisible = false;
        try
        {
            await View(window, document, 0, 1.0, 0);
            Save("1-view");

            await Tab(Strings.TabEdit);
            await View(window, document, 0, 1.25, 420);
            var file = Sample("proposal");
            var words = Phrase(file, 0, Say("14 Maret", "14 March"));
            var k = document.Pages[0].PointsToDip;
            Click(Surface(window, document).TranslatePoint(new Point((words.Right - 0.5) * k, words.Center.Y * k), window)!.Value);
            await GuideFilm.Until(() => document.Typing?.Behind is not null && window.FocusManager!.GetFocusedElement() is ParagraphEditor, "the caret");
            await GuideFilm.Pump(300);
            status.IsVisible = true;
            Save("2-edit-text");
            status.IsVisible = false;
            document.FinishTyping();

            await Tab(Strings.TabPages);
            await View(window, document, 0, 0.8, 0);
            Save("3-pages");

            model.SelectedDocument = model.Documents[1];
            await Drawn(model.SelectedDocument!);
            await View(window, model.SelectedDocument!, 0, 1.0, 0);
            await Tab(Strings.TabConvert);
            Save("4-convert");

            await Tab(Strings.TabProtect);
            model.SelectedDocument!.PasswordSecurityCommand.Execute(null);
            await GuideFilm.Until(() => window.OwnedWindows.Any(w => w is DialogWindow && w.IsVisible), "the dialog");
            await GuideFilm.Pump(400);
            var dialog = window.OwnedWindows.First(w => w is DialogWindow);
            Save("5-protect", dialog);
            dialog.Close();
            await GuideFilm.Pump(200);

            model.SelectedDocument = model.Documents[0];
            await Drawn(model.SelectedDocument!);
            await Tab(Strings.TabHome);
            Themes.AppTheme.Apply(Application.Current!, Themes.AppTheme.All.First(t => t.Id == "ocean"));
            await GuideFilm.Pump(300);
            Save("6-theme");
        }
        finally
        {
            Themes.AppTheme.Apply(Application.Current!, Themes.AppTheme.Default);
        }
    }

    /// <summary>The window, with a dialog in its middle above a slightly darker page.</summary>
    private static SKBitmap Composed(Window window, Window? dialog)
    {
        var picture = Pixels(window);
        if (dialog is null) return picture;
        dialog.SetRenderScaling(StoreScale);
        Dispatcher.UIThread.RunJobs();
        using var front = Pixels(dialog);
        using var canvas = new SKCanvas(picture);
        canvas.DrawColor(new SKColor(0, 0, 0, 90), SKBlendMode.SrcOver);
        canvas.DrawBitmap(front, (picture.Width - front.Width) / 2, (picture.Height - front.Height) / 2);
        return picture;
    }

    private static SKBitmap Pixels(Window window)
    {
        using var stream = new MemoryStream();
        using (var frame = window.CaptureRenderedFrame()!) frame.Save(stream, new PngBitmapEncoderOptions());
        stream.Position = 0;
        return SKBitmap.Decode(stream);
    }
}
