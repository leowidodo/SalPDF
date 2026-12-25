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
using SalPDF.UI.Guide;
using SalPDF.UI.Resources;
using SalPDF.UI.ViewModels;
using SalPDF.UI.Views;
using Xunit;
using static SalPDF.UI.Tests.TestSupport;
using Film = SalPDF.UI.Guide.GuideFilm;

namespace SalPDF.UI.Tests;

/// <summary>The guide in the application: its content is whole, and it opens where it is needed.</summary>
public sealed class GuideTests
{
    /// <summary>
    /// Both languages have the same guides with the same steps; every name of a button exists, every step has its picture
    /// inside the film, and every practice document and related guide is there.
    /// </summary>
    [AvaloniaFact]
    public void Content_IsWhole_InBothLanguages()
    {
        var books = new[] { GuideBook.Load("id"), GuideBook.Load("en") };
        Assert.Equal(16, books[0].Pages.Count);
        Assert.Equal(books[0].Pages.Select(p => (p.Id, p.Chapter, p.Steps.Count, p.Samples.Count, string.Join(' ', p.Related))),
            books[1].Pages.Select(p => (p.Id, p.Chapter, p.Steps.Count, p.Samples.Count, string.Join(' ', p.Related))));
        foreach (var book in books)
        {
            Assert.Equal(book.Pages.Select(p => p.Chapter).Distinct(), book.Chapters.Select(c => c.Id));
            foreach (var page in book.Pages)
            {
                Assert.All(page.Related, id => Assert.Contains(book.Pages, p => p.Id == id));
                Assert.NotEmpty(page.Notes);
                foreach (var text in page.Steps.Concat(page.Notes).Append(page.Problem))
                {
                    foreach (System.Text.RegularExpressions.Match key in System.Text.RegularExpressions.Regex.Matches(text, @"\{(\w+)\}"))
                        Assert.True(Strings.ResourceManager.GetString(key.Groups[1].Value, CultureInfo.InvariantCulture) is { Length: > 0 }, $"{page.Id}: {key.Value}");
                    Assert.DoesNotContain('{', GuideBook.Plain(text));
                    Assert.DoesNotContain('`', GuideBook.Plain(text));
                }
                foreach (var name in page.Samples)
                {
                    using var sample = book.OpenSample(name);
                    var start = new byte[5];
                    sample.ReadExactly(start);
                    Assert.Equal("%PDF-"u8.ToArray(), start);
                }
                var film = Film.Load(book.Language, page);
                Assert.True(page.Steps.Count == film.Stills.Count, $"{book.Language}/{page.Id}: one picture for each step");
                Assert.NotNull(film.Frames[0].Picture);
                var whole = new Rect(film.Size);
                foreach (var still in film.Stills)
                {
                    using var picture = film.Read(still.Picture);
                    Assert.Equal(film.Size, picture.Size);
                    Assert.All(still.Marks, m => Assert.True(whole.Inflate(6).Contains(m), $"{book.Language}/{page.Id}: {m}"));
                }
                Assert.NotEmpty(film.Stills[0].Marks);
                foreach (var frame in film.Frames.Where(f => f.Picture is not null))
                {
                    using var picture = film.Read(frame.Picture!);
                    Assert.True(whole.Contains(new Rect(frame.At, picture.Size)), $"{book.Language}/{page.Id}: {frame.Picture}");
                }
                for (var step = 0; step < film.StepStarts.Count; step++)
                {
                    var end = step + 1 < film.StepStarts.Count ? film.StepStarts[step + 1] : film.Length;
                    Assert.True(end - film.StepStarts[step] >= Film.ReadingTime(page.Steps[step]) - 0.01, $"{page.Id}: time to read step {step + 1}");
                }
            }
        }
    }

    [AvaloniaFact]
    public void Search_FindsByWhatPeopleCallIt()
    {
        var id = GuideBook.Load("id");
        Assert.Equal("watermark", id.Find("tanda air")[0].Id);
        Assert.Equal("protect", id.Find("kata sandi")[0].Id);
        Assert.Contains(id.Find("API KEY"), p => p.Id == "ai-key");
        Assert.Equal(16, id.Find("  ").Count);
        Assert.Empty(id.Find("zzzz"));
        Assert.Contains(GuideBook.Load("en").Find("password"), p => p.Id == "protect");
        Assert.Equal("en", GuideBook.Load("ja").Language);
    }

    /// <summary>F1 opens the guide of what is being done; a second time shows the same window; the guide does not hold the window.</summary>
    [AvaloniaFact]
    public async Task F1_OpensTheGuide_AtWhatIsBeingDone()
    {
        using var temp = new TempFolder();
        var (window, viewModel) = Show(() => new FakeEngine(3));
        viewModel.Interactions = window;
        window.KeyPressQwerty(PhysicalKey.F1, RawInputModifiers.None);
        var guide = Assert.IsType<GuideWindow>(GuideWindow.Current);
        try
        {
            Assert.Equal("edit-text", guide.Shown!.Id);
            await viewModel.OpenPathAsync(temp.File("doc.pdf"));
            viewModel.SelectedDocument!.IsAreaTool = true;
            viewModel.ShowGuideCommand.Execute(null); // the keyboard is in the guide now
            Assert.Same(guide, GuideWindow.Current);
            Assert.Equal("select-area", guide.Shown!.Id);

            // The film plays by itself, can be held, and a step can be chosen.
            var player = guide.Player!;
            Dispatcher.UIThread.RunJobs();
            Assert.True(player.IsPlaying);
            player.Pause();
            var film = Film.Load(GuideBook.Current.Language, guide.Shown);
            player.Seek(film.StepStarts[2]);
            Assert.Equal(2, player.Step);
            player.Seek(0);
            Assert.Equal(0, player.Step);

            guide.KeyPressQwerty(PhysicalKey.Escape, RawInputModifiers.None);
            Assert.Null(GuideWindow.Current);
        }
        finally
        {
            GuideWindow.Current?.Close();
        }
    }

    /// <summary>Another language: the open guide stays at the same page in the new language, once.</summary>
    [AvaloniaFact]
    public void AnotherLanguage_KeepsTheGuideOpen()
    {
        var culture = (Strings.Culture, CultureInfo.CurrentUICulture, CultureInfo.DefaultThreadCurrentUICulture);
        try
        {
            MainWindowViewModel.UseLanguage("en");
            var (window, _) = Show(() => new FakeEngine(1));
            var english = GuideWindow.Open(window, "print");
            Assert.Equal("Print at actual size", english.Shown!.Title);
            MainWindowViewModel.UseLanguage("id");
            window.Relocalize();
            Dispatcher.UIThread.RunJobs();
            var indonesian = GuideWindow.Current!;
            Assert.NotSame(english, indonesian);
            Assert.False(english.IsVisible);
            Assert.Equal("Cetak dengan ukuran asli", indonesian.Shown!.Title);
        }
        finally
        {
            GuideWindow.Current?.Close();
            (Strings.Culture, CultureInfo.CurrentUICulture, CultureInfo.DefaultThreadCurrentUICulture) = culture;
        }
    }

    /// <summary>The practice documents open as copies, outside the recent documents, and only once.</summary>
    [AvaloniaFact]
    public async Task Practice_OpensCopies_NotInRecent()
    {
        var (_, viewModel) = Show(() => new FakeEngine(2));
        var book = GuideBook.Load("id");
        var page = book.Pages.First(p => p.Id == "windows");
        await viewModel.OpenPracticeAsync(book, page);
        Assert.Equal(["Proposal Festival.pdf", "Sponsor.pdf"], viewModel.Documents.Select(d => Path.GetFileName(d.FilePath)));
        Assert.Equal("Proposal Festival.pdf", Path.GetFileName(viewModel.SelectedDocument!.FilePath));
        Assert.Empty(viewModel.Recent);
        await viewModel.OpenPracticeAsync(book, page);
        Assert.Equal(2, viewModel.Documents.Count);
        var folder = Path.GetDirectoryName(viewModel.Documents[0].FilePath)!;
        foreach (var document in viewModel.Documents.ToList()) await viewModel.CloseTabCommand.ExecuteAsync(document);
        Directory.Delete(folder, recursive: true);
    }

    /// <summary>A dialog with a guide has the "?" in its header, F1 does the same; a dialog without one shows nothing.</summary>
    [AvaloniaFact]
    public void Dialogs_HaveTheQuestionMark_WhenThereIsAGuide()
    {
        var dialog = new DialogWindow(new WatermarkDialogViewModel(3, 0));
        dialog.Show();
        try
        {
            Dispatcher.UIThread.RunJobs();
            var help = dialog.FindControl<GuideButton>("GuideHelp")!;
            Assert.True(help.IsVisible);
            dialog.KeyPressQwerty(PhysicalKey.F1, RawInputModifiers.None);
            Assert.Equal("watermark", GuideWindow.Current!.Shown!.Id);
        }
        finally
        {
            GuideWindow.Current?.Close();
            dialog.Close();
        }
        var plain = new DialogWindow(new RotatePagesDialogViewModel(3, 0, []));
        plain.Show();
        Assert.False(plain.FindControl<GuideButton>("GuideHelp")!.IsVisible);
        plain.Close();
        Assert.All(new DialogViewModel[] { new SplitDialogViewModel(2), new PasswordSecurityDialogViewModel() },
            d => Assert.Contains(GuideBook.Load("en").Pages, p => p.Id == GuideBook.For(d)));
    }

    /// <summary>Pictures of the guide window for looking at (SALPDF_UI_CAPTURE_DIR).</summary>
    [AvaloniaTheory]
    [InlineData("id", "edit-text")]
    [InlineData("en", "to-excel")]
    [InlineData("ar", "print")]
    public void GuideWindow_ShowsEveryPart(string language, string page)
    {
        var culture = (Strings.Culture, CultureInfo.CurrentUICulture, CultureInfo.DefaultThreadCurrentUICulture);
        try
        {
            MainWindowViewModel.UseLanguage(language);
            var guide = new GuideWindow();
            guide.Go(page);
            guide.Show();
            Dispatcher.UIThread.RunJobs();
            var film = guide.Player!;
            film.Pause();
            film.Seek(6);
            Capture(guide, $"guide-{language}-top");
            var scroll = guide.FindControl<ScrollViewer>("Scroller")!;
            scroll.Offset = new Vector(0, 900);
            Dispatcher.UIThread.RunJobs();
            Capture(guide, $"guide-{language}-steps");
            scroll.Offset = new Vector(0, scroll.Extent.Height);
            Dispatcher.UIThread.RunJobs();
            Capture(guide, $"guide-{language}-end");
            var steps = guide.GetVisualDescendants().OfType<GuidePicture>().Count();
            Assert.Equal(guide.Shown!.Steps.Count + 1, steps);
            guide.Close();
        }
        finally
        {
            (Strings.Culture, CultureInfo.CurrentUICulture, CultureInfo.DefaultThreadCurrentUICulture) = culture;
        }
    }
}
