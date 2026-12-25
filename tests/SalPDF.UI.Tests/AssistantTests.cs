// Copyright (C) 2026 SalSoftware
// SPDX-License-Identifier: AGPL-3.0-or-later

using System.Net;
using System.Text;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using SalPDF.Assistant;
using SalPDF.Assistant.Providers;
using SalPDF.UI.Resources;
using SalPDF.UI.Services;
using SalPDF.UI.ViewModels;
using SalPDF.UI.Views;
using Xunit;
using static SalPDF.UI.Tests.TestSupport;

namespace SalPDF.UI.Tests;

/// <summary>
/// The AI assistant: settings (verify the key, pick a model, key kept by the OS store), the floating button that
/// opens the settings while nothing is set up, consent before the first question, and the chat. No request leaves the test.
/// </summary>
public sealed class AssistantTests
{
    private const string Key = "sk-test-0123456789abcdefWXYZ";

    /// <summary>An OpenAI-shaped server: two models, and an answer that quotes the question.</summary>
    private sealed class FakeOpenAi : HttpMessageHandler
    {
        public List<string> Bodies { get; } = [];
        public HttpStatusCode ModelsStatus { get; set; } = HttpStatusCode.OK;

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var body = request.Content is null ? "" : await request.Content.ReadAsStringAsync(cancellationToken);
            Bodies.Add(body);
            var json = request.RequestUri!.AbsolutePath.EndsWith("/models", StringComparison.Ordinal)
                ? ModelsStatus == HttpStatusCode.OK
                    ? """{"data":[{"id":"gpt-6"},{"id":"gpt-6-mini"}]}"""
                    : """{"error":{"message":"Incorrect API key provided","type":"invalid_request_error"}}"""
                : """{"choices":[{"message":{"content":"The invoice total is **1.250.000** (page 1).\n\n## Details\n- **Due:** 30 June (page 1)\n- **Status:** not paid"}}]}""";
            var status = request.Method == HttpMethod.Get ? ModelsStatus : HttpStatusCode.OK;
            return new HttpResponseMessage(status) { Content = new StringContent(json, Encoding.UTF8, "application/json") };
        }
    }

    private sealed class BrokenStore : ISecretStore
    {
        public bool IsPersistent => true;
        public string? Read(string name) => null;
        public void Write(string name, string secret) => throw new SecretStoreException("locked");
        public void Delete(string name) { }
    }

    private sealed class RecordingStore : ISecretStore
    {
        public Dictionary<string, string> Values { get; } = [];
        public bool IsPersistent => true;
        public string? Read(string name) => Values.GetValueOrDefault(name);
        public void Write(string name, string secret) => Values[name] = secret;
        public void Delete(string name) => Values.Remove(name);
    }

    [AvaloniaFact]
    public async Task Settings_VerifyListsModels_AndTheKeyGoesToTheOsStore_NotTheSettingsFile()
    {
        using var temp = new TempFolder();
        using var http = new FakeOpenAi();
        var store = new RecordingStore();
        var settings = new SettingsStore(temp.Path, NullLog.Instance);
        settings.Load();
        using var service = new AssistantService(settings, store, NullLog.Instance, http);
        var opened = new List<Uri>();
        using var dialog = new AssistantSettingsDialogViewModel(service, opened.Add);

        Assert.Equal("openai", dialog.Provider.Value.Id);
        Assert.Equal(Strings.AiVerifyFirst, dialog.Problem);
        await dialog.VerifyCommand.ExecuteAsync(null); // no key typed
        Assert.True(dialog.VerifyFailed);
        Assert.Equal(Strings.AiKeyMissing, dialog.VerifyMessage);

        dialog.OpenKeyPageCommand.Execute(null);
        Assert.Equal("platform.openai.com", Assert.Single(opened).Host);

        dialog.ApiKey = Key;
        await dialog.VerifyCommand.ExecuteAsync(null);
        Assert.True(dialog.Verified);
        Assert.Equal(["gpt-6-mini", "gpt-6"], dialog.Models.Select(m => m.Id));
        Assert.Null(dialog.Problem);
        dialog.Model = dialog.Models[1];

        var window = new DialogWindow(dialog);
        window.Show();
        Dispatcher.UIThread.RunJobs();
        Capture(window, "dialog-ai-settings");
        Assert.Same(Icons.Assistant, window.FindControl<IconLabel>("HeaderIcon")!.Icon);
        window.Close();

        Assert.Equal(KeyStorage.Saved, dialog.Save());
        Assert.Equal(Key, store.Values[AssistantService.KeyName]);
        Assert.True(service.IsReady);
        Assert.Equal("••••••••WXYZ", service.KeyMask);
        var file = string.Concat(Directory.EnumerateFiles(temp.Path, "*.json", SearchOption.AllDirectories).Select(File.ReadAllText));
        Assert.DoesNotContain(Key, file, StringComparison.Ordinal);
        Assert.Contains("WXYZ", file, StringComparison.Ordinal);

        // Opened again: the saved key is shown masked and the configuration can be switched off without a new check.
        using var again = new AssistantSettingsDialogViewModel(service);
        Assert.Equal("••••••••WXYZ", again.KeyPlaceholder);
        Assert.Equal("gpt-6", again.Model!.Id);
        // ...and the saved key lists the provider's models at once, so another one can be chosen and saved.
        await again.ModelsLoading;
        Assert.Equal(["gpt-6-mini", "gpt-6"], again.Models.Select(m => m.Id));
        Assert.Equal("gpt-6", again.Model!.Id);
        again.Model = again.Models[0];
        Assert.Null(again.Problem);
        again.Active = false;
        Assert.Null(again.Problem);
        again.ApiKey = "sk-other-key-000000000";
        Assert.Equal(Strings.AiVerifyFirst, again.Problem); // a new key must be checked first
        again.ForgetKeyCommand.Execute(null);
        Assert.Empty(store.Values);
        Assert.False(service.IsReady);
    }

    [AvaloniaFact]
    public async Task Settings_APastedKey_IsCheckedAfterAPause_AndListsTheModels()
    {
        using var http = new FakeOpenAi();
        var settings = new SettingsStore(null, NullLog.Instance);
        using var service = new AssistantService(settings, new RecordingStore(), NullLog.Instance, http);
        using var dialog = new AssistantSettingsDialogViewModel(service);
        Assert.Empty(dialog.Models);
        dialog.ApiKey = "sk-short"; // not a whole key: nothing sent
        dialog.ApiKey = Key;
        Assert.Empty(http.Bodies);
        for (var i = 0; i < 60 && !dialog.Verified; i++) await Task.Delay(50, TestContext.Current.CancellationToken);
        Assert.True(dialog.Verified);
        Assert.Single(http.Bodies); // one check, after the pause
        Assert.Equal(["gpt-6-mini", "gpt-6"], dialog.Models.Select(m => m.Id));
        dialog.Model = dialog.Models[1];
        Assert.Null(dialog.Problem);
        Assert.Equal(KeyStorage.Saved, dialog.Save());
        Assert.Equal("gpt-6", service.Model);
    }

    [AvaloniaFact]
    public async Task Settings_AWrongKey_SaysSo_AndAKeyStoreFailureKeepsTheKeyForTheSession()
    {
        using var http = new FakeOpenAi { ModelsStatus = HttpStatusCode.Unauthorized };
        var settings = new SettingsStore(null, NullLog.Instance);
        using var service = new AssistantService(settings, new BrokenStore(), NullLog.Instance, http);
        using var dialog = new AssistantSettingsDialogViewModel(service) { ApiKey = Key };
        await dialog.VerifyCommand.ExecuteAsync(null);
        Assert.True(dialog.VerifyFailed);
        Assert.StartsWith(string.Format(System.Globalization.CultureInfo.CurrentCulture, Strings.AiErrorInvalidKey, "OpenAI"),
            dialog.VerifyMessage, StringComparison.Ordinal);
        Assert.DoesNotContain(Key, dialog.VerifyMessage!, StringComparison.Ordinal);

        http.ModelsStatus = HttpStatusCode.OK;
        await dialog.VerifyCommand.ExecuteAsync(null);
        Assert.Equal(KeyStorage.SessionOnly, dialog.Save());
        Assert.True(service.IsReady); // usable now, asked again after a restart
    }

    [AvaloniaFact]
    public async Task FloatingButton_OpensTheSettingsFirst_ThenAsksConsent_ThenAnswers()
    {
        using var temp = new TempFolder();
        using var http = new FakeOpenAi();
        var ui = new FakeInteractions { Dialog = _ => false };
        var (window, viewModel) = Show(() => new FakeEngine(2), ui, configure: s => s with { AssistantHttpHandler = http });
        await viewModel.OpenPathAsync(temp.File("invoice.pdf"));
        var document = viewModel.SelectedDocument!;
        var view = await ViewOf(window);
        var fab = view.FindControl<Border>("AssistantFab")!;
        var panel = view.FindControl<Border>("AssistantPanel")!;
        Assert.True(fab.IsVisible);
        Assert.False(panel.IsVisible);
        var host = view.FindControl<Panel>("PagesHost")!;
        var fabAt = fab.TranslatePoint(default, host)!.Value;
        Assert.True(fabAt.X > host.Bounds.Width - 100 && fabAt.Y < 60, $"button at {fabAt}"); // top right

        // Not set up: the click opens the settings; cancelled, the panel stays closed.
        Click(window, Center(window, fab));
        await WaitUntilAsync(() => ui.Dialogs.Count == 1, "the settings");
        Assert.IsType<AssistantSettingsDialogViewModel>(ui.Dialogs[0]);
        Assert.False(document.Assistant.IsOpen);
        Assert.Empty(http.Bodies);

        // Set up in the dialog: the panel opens straight after.
        ui.Dialog = d =>
        {
            var settings = (AssistantSettingsDialogViewModel)d;
            settings.ApiKey = Key;
            settings.Models.Add(new AiModelInfo("gpt-6", "gpt-6"));
            settings.Model = settings.Models[0];
            return true;
        };
        await document.ToggleAssistantCommand.ExecuteAsync(null);
        Assert.True(document.Assistant.IsOpen);
        Dispatcher.UIThread.RunJobs();
        Assert.True(panel.IsVisible);
        Assert.False(fab.IsVisible);
        Assert.Equal("OpenAI · gpt-6", document.Assistant.ModelText);

        // The first question waits for consent; nothing is sent before it.
        document.Assistant.Input = "What is the invoice total?";
        await document.Assistant.SendCommand.ExecuteAsync(null);
        Assert.True(document.Assistant.NeedsConsent);
        // In a low window the questions to start with scroll; they do not run under the box that asks for consent.
        var height = window.Height;
        window.Height = 480;
        Dispatcher.UIThread.RunJobs();
        var questions = view.FindControl<ScrollViewer>("AssistantEmpty")!;
        var consentTop = view.FindControl<Border>("AssistantConsent")!.TranslatePoint(default, questions)!.Value.Y;
        Assert.True(questions.Bounds.Height <= consentTop + 0.5, $"{questions.Bounds.Height} above {consentTop}");
        window.Height = height;
        Assert.Empty(http.Bodies);
        Dispatcher.UIThread.RunJobs();
        Capture(window, "assistant-consent");
        Assert.True(view.FindControl<Border>("AssistantConsent")!.IsVisible);

        // The fake engine cannot snapshot the document: the failure is shown, the panel stays usable and nothing is sent.
        await document.Assistant.AcceptConsentCommand.ExecuteAsync(null);
        await document.Assistant.Running;
        Assert.Equal(2, document.Assistant.Messages.Count);
        Assert.True(document.Assistant.Messages[1].IsError);
        Assert.False(document.Assistant.IsBusy);
        Assert.DoesNotContain(http.Bodies, b => b.Length > 0);

        document.Assistant.CloseCommand.Execute(null);
        Dispatcher.UIThread.RunJobs();
        Assert.True(fab.IsVisible);
        await viewModel.DisposeAsync();
    }

    [AvaloniaFact]
    public async Task RealEngine_TheDocumentGoesAlong_AndTheAnswerIsShown()
    {
        if (!SalPDF.Engine.MuPdf.MuPdfEngine.IsAvailable)
        {
            Assert.False(Environment.GetEnvironmentVariable("SALPDF_REQUIRE_MUPDF") == "1", "salpdf_mupdf missing");
            Assert.Skip("Native salpdf_mupdf library not found.");
        }
        using var temp = new TempFolder();
        using var http = new FakeOpenAi();
        var (window, viewModel) = Show(() => new SalPDF.Engine.MuPdf.MuPdfEngine(), new FakeInteractions(),
            configure: s => s with { AssistantHttpHandler = http });
        viewModel.Assistant.Save(viewModel.Assistant.Providers.Find("openai")!, Key, null, "gpt-6", active: true);
        await viewModel.OpenPathAsync(temp.File("real.pdf", MainWindowTests.MinimalPdf));
        var assistant = viewModel.SelectedDocument!.Assistant;
        await viewModel.SelectedDocument.ToggleAssistantCommand.ExecuteAsync(null);
        Assert.True(assistant.IsOpen);

        assistant.Input = "What is the invoice total?";
        await assistant.SendCommand.ExecuteAsync(null);
        await assistant.AcceptConsentCommand.ExecuteAsync(null);
        await assistant.Running;
        Assert.Equal(2, assistant.Messages.Count);
        Assert.StartsWith("The invoice total is **1.250.000** (page 1).", assistant.Messages[1].Text, StringComparison.Ordinal);
        var sent = Assert.Single(http.Bodies, b => b.Length > 0);
        Assert.Contains("Halo dunia / Hello world", sent, StringComparison.Ordinal); // the page text went along
        Assert.Contains("page 1", sent, StringComparison.Ordinal);
        Assert.Contains("What is the invoice total?", sent, StringComparison.Ordinal);
        Dispatcher.UIThread.RunJobs();
        Capture(window, "assistant-chat");
        await assistant.SuggestCommand.ExecuteAsync(Strings.AiSuggestSummary); // consent is remembered
        await assistant.Running;
        Assert.Equal(4, assistant.Messages.Count);
        Assert.False(assistant.NeedsConsent);
        await viewModel.DisposeAsync();
    }

    [AvaloniaFact]
    public async Task Answer_IsShownFormatted_AndCopiedAsPlainText()
    {
        using var temp = new TempFolder();
        var ui = new FakeInteractions { Dialog = _ => false };
        var (window, viewModel) = Show(() => new FakeEngine(1), ui);
        viewModel.Assistant.Save(viewModel.Assistant.Providers.Find("openai")!, Key, null, "gpt-6", active: true);
        await viewModel.OpenPathAsync(temp.File("a.pdf"));
        var view = await ViewOf(window);
        var assistant = viewModel.SelectedDocument!.Assistant;
        await viewModel.SelectedDocument.ToggleAssistantCommand.ExecuteAsync(null);
        assistant.Messages.Add(new ChatMessageViewModel(AiRole.User, "Summarise this document"));
        assistant.Messages.Add(new ChatMessageViewModel(AiRole.Assistant, MarkdownTests.Answer));
        Dispatcher.UIThread.RunJobs();
        Capture(window, "assistant-answer");

        // The answer is shown formatted (no Markdown marks on screen) and copied as plain text.
        var answer = view.GetVisualDescendants().OfType<MarkdownView>().Single(m => m.Classes.Contains("answer") && m.IsEffectivelyVisible);
        var shown = string.Join("\n", answer.GetVisualDescendants().OfType<TextBlock>().Select(t => t.Inlines?.Count > 0
            ? string.Concat(t.Inlines.OfType<Avalonia.Controls.Documents.Run>().Select(r => r.Text)) : t.Text));
        Assert.Contains("Background & objective", shown, StringComparison.Ordinal);
        Assert.DoesNotContain("**", shown, StringComparison.Ordinal);
        Assert.DoesNotContain("##", shown, StringComparison.Ordinal);
        Assert.Contains(answer.GetVisualDescendants().OfType<Border>(), b => b.Classes.Contains("table"));
        await assistant.CopyCommand.ExecuteAsync(assistant.Messages[1]);
        Assert.Equal(SalPDF.UI.Text.Markdown.ToPlainText(MarkdownTests.Answer), ui.Clipboard);
        Assert.StartsWith("This document is the Poster Competition socialization", ui.Clipboard, StringComparison.Ordinal);

        await viewModel.DisposeAsync();
    }

    [AvaloniaFact]
    public async Task FloatingButton_CanBeDragged_AndKeepsItsPlace()
    {
        using var temp = new TempFolder();
        var settings = new SettingsStore(temp.Path, NullLog.Instance);
        settings.Load();
        var ui = new FakeInteractions { Dialog = _ => false };
        var (window, viewModel) = Show(() => new FakeEngine(1), ui, settings);
        await viewModel.OpenPathAsync(temp.File("a.pdf"));
        var view = await ViewOf(window);
        var fab = view.FindControl<Border>("AssistantFab")!;
        var start = Center(window, fab);
        var end = new Point(start.X - 300, start.Y + 250);
        window.MouseDown(start, MouseButton.Left);
        window.MouseMove(new Point(start.X - 150, start.Y + 120), RawInputModifiers.LeftMouseButton);
        window.MouseMove(end, RawInputModifiers.LeftMouseButton);
        window.MouseUp(end, MouseButton.Left);
        Dispatcher.UIThread.RunJobs();
        var moved = Center(window, fab);
        Assert.InRange(moved.X, end.X - 2, end.X + 2);
        Assert.InRange(moved.Y, end.Y - 2, end.Y + 2);
        Assert.Empty(ui.Dialogs); // a drag is not a click
        var (x, y) = settings.Current.Assistant is { } a ? (a.ButtonX, a.ButtonY) : default;
        Assert.InRange(x, 0, 1);
        Assert.InRange(y, 0, 1);
        await viewModel.DisposeAsync();
    }

    [AvaloniaFact]
    public async Task Errors_AreShownInThePanel_AndTheConversationGoesOn()
    {
        using var http = new FakeOpenAi();
        var settings = new SettingsStore(null, NullLog.Instance);
        using var service = new AssistantService(settings, new MemorySecretStore(), NullLog.Instance, http);
        service.Save(service.Providers.Find("openai")!, Key, null, "gpt-6", active: true);
        service.GiveConsent();
        var reads = 0;
        using var assistant = new AssistantViewModel(service, _ =>
        {
            reads++;
            return Task.FromResult(AssistantPrompt.Document("a.pdf", ["<!-- page 1 -->\n\nHello"]));
        }, () => Task.FromResult(false));

        await assistant.SuggestCommand.ExecuteAsync("Q1");
        await assistant.Running;
        await assistant.SuggestCommand.ExecuteAsync("Q2");
        await assistant.Running;
        Assert.Equal(1, reads); // the document is read once, again only after it changed
        assistant.DocumentChanged();
        await assistant.SuggestCommand.ExecuteAsync("Q3");
        await assistant.Running;
        Assert.Equal(2, reads);

        using var failing = new AssistantViewModel(service, _ => throw new InvalidOperationException("damaged page"), () => Task.FromResult(false));
        await failing.SuggestCommand.ExecuteAsync("Q");
        await failing.Running;
        Assert.True(failing.Messages[^1].IsError);
        Assert.False(failing.IsBusy);
    }

    private static async Task<DocumentView> ViewOf(Window window)
    {
        await WaitUntilAsync(() => window.GetVisualDescendants().OfType<DocumentView>().Any(v => v.FindControl<Border>("AssistantFab")?.Bounds.Width > 0),
            "the document view");
        return window.GetVisualDescendants().OfType<DocumentView>().Single();
    }

    private static Point Center(Window window, Control control) =>
        control.TranslatePoint(new Point(control.Bounds.Width / 2, control.Bounds.Height / 2), window)!.Value;

    private static void Click(Window window, Point at)
    {
        window.MouseDown(at, MouseButton.Left);
        window.MouseUp(at, MouseButton.Left);
        Dispatcher.UIThread.RunJobs();
    }
}
