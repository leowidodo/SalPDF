// Copyright (C) 2026 Leo R Widodo
// SPDX-License-Identifier: AGPL-3.0-or-later

using System.Collections.ObjectModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using SalPDF.Assistant;
using SalPDF.Assistant.Providers;
using SalPDF.UI.Resources;
using SalPDF.UI.Services;

namespace SalPDF.UI.ViewModels;

/// <summary>
/// AI settings: provider, API key (verified against the provider, which lists the models), model and the switch. The
/// saved key is only ever shown masked; it is stored encrypted by the OS (DPAPI, Keychain, Secret Service).
/// </summary>
public sealed partial class AssistantSettingsDialogViewModel : DialogViewModel, IDisposable
{
    private readonly AssistantService _service;
    private readonly Action<Uri>? _openLink;
    private CancellationTokenSource? _verify;
    private CancellationTokenSource? _pendingVerify;
    private bool _opened; // set once the constructor filled in the saved configuration

    /// <summary>How long after the last keystroke a typed or pasted key is checked (and its models listed).</summary>
    internal static readonly TimeSpan TypingPause = TimeSpan.FromMilliseconds(900);

    public AssistantSettingsDialogViewModel(AssistantService service, Action<Uri>? openLink = null)
    {
        ArgumentNullException.ThrowIfNull(service);
        _service = service;
        _openLink = openLink;
        Providers = [.. service.Providers.All.Select(p => new Choice<IAiProvider>(p, p.DisplayName))];
        Provider = Providers.FirstOrDefault(p => p.Value == service.Provider) ?? Providers[0];
        BaseUrl = service.BaseUrl ?? "";
        Active = service.IsActive || service.Provider is null;
        if (service.Model is { } model && service.Provider == Provider.Value)
        {
            Models.Add(new AiModelInfo(model, model));
            Model = Models[0];
        }
        // With a saved key the provider's models are listed at once, so another model can be chosen and saved.
        _opened = true;
        if (CanListWithoutTyping) ModelsLoading = VerifyCommand.ExecuteAsync(null);
    }

    /// <summary>The model list being fetched for the saved key when the dialog opened (completed when there is none).</summary>
    public Task ModelsLoading { get; private set; } = Task.CompletedTask;

    /// <summary>The saved key (or no key at all) is enough to list the models of the chosen provider.</summary>
    private bool CanListWithoutTyping => ApiKey.Length == 0 && (UsesSavedKey || (_service.Provider == Provider.Value && !Provider.Value.RequiresKey));

    public override string Title => Strings.AiSettingsTitle;

    public override string AcceptText => Strings.AiSave;

    public IReadOnlyList<Choice<IAiProvider>> Providers { get; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowsBaseUrl), nameof(KeyPlaceholder), nameof(KeyHint))]
    public partial Choice<IAiProvider> Provider { get; set; }

    [ObservableProperty]
    public partial string ApiKey { get; set; } = "";

    [ObservableProperty]
    public partial string BaseUrl { get; set; }

    public bool ShowsBaseUrl => Provider.Value.RequiresBaseUrl;

    /// <summary>Whether the saved key belongs to the chosen provider (a key of another provider is not offered).</summary>
    private bool UsesSavedKey => _service.HasKey && _service.Provider == Provider.Value;

    /// <summary>The saved key, masked, as the box's placeholder: typing a new one replaces it.</summary>
    public string KeyPlaceholder => UsesSavedKey ? _service.KeyMask! : Provider.Value.RequiresKey ? Strings.AiKeyPlaceholder : Strings.AiKeyOptional;

    public string KeyHint => _service.KeyStoreIsPersistent ? Strings.AiKeyStoredByOs : Strings.AiKeySessionOnly;

    public ObservableCollection<AiModelInfo> Models { get; } = [];

    [ObservableProperty]
    public partial AiModelInfo? Model { get; set; }

    [ObservableProperty]
    public partial bool Active { get; set; }

    [ObservableProperty]
    public partial bool IsVerifying { get; private set; }

    /// <summary>"Key valid: 12 models" or the provider's refusal, in words.</summary>
    [ObservableProperty]
    public partial string? VerifyMessage { get; private set; }

    [ObservableProperty]
    public partial bool VerifyFailed { get; private set; }

    /// <summary>The key and models were checked since the last change.</summary>
    [ObservableProperty]
    public partial bool Verified { get; private set; }

    public bool CanForget => _service.HasKey;

    partial void OnProviderChanged(Choice<IAiProvider> value)
    {
        Reset();
        if (_opened && CanListWithoutTyping) ScheduleVerify(TimeSpan.Zero);
    }

    partial void OnApiKeyChanged(string value)
    {
        Reset();
        // A whole key typed or pasted: checked after a short pause, which also lists its models.
        if (_opened && value.Trim().Length >= 20) ScheduleVerify(TypingPause);
    }

    partial void OnBaseUrlChanged(string value) => Reset();
    partial void OnModelChanged(AiModelInfo? value) => Revalidate();
    partial void OnActiveChanged(bool value) => Revalidate();

    private void Reset()
    {
        _pendingVerify?.Cancel();
        _verify?.Cancel();
        IsVerifying = false;
        Verified = false;
        VerifyMessage = null;
        VerifyFailed = false;
        // A model of the saved configuration stays valid while nothing it depends on changed.
        var unchanged = Provider.Value == _service.Provider && ApiKey.Length == 0 && (BaseUrl ?? "") == (_service.BaseUrl ?? "");
        if (!unchanged || _service.Model is null)
        {
            Models.Clear();
            Model = null;
        }
        Revalidate();
    }

    private async void ScheduleVerify(TimeSpan delay)
    {
        _pendingVerify?.Cancel();
        var pending = _pendingVerify = new CancellationTokenSource();
        try
        {
            if (delay > TimeSpan.Zero) await Task.Delay(delay, pending.Token);
            if (!pending.IsCancellationRequested) await VerifyCommand.ExecuteAsync(null);
        }
        catch (OperationCanceledException)
        {
        }
    }

    [RelayCommand]
    private async Task VerifyAsync()
    {
        _pendingVerify?.Cancel();
        if (Provider.Value.RequiresKey && ApiKey.Trim().Length == 0 && !UsesSavedKey)
        {
            Fail(Strings.AiKeyMissing);
            return;
        }
        // A superseded check is only cancelled: it may still be using its token.
        _verify?.Cancel();
        var cts = _verify = new CancellationTokenSource();
        IsVerifying = true;
        VerifyMessage = Strings.AiVerifying;
        VerifyFailed = false;
        try
        {
            var models = await _service.VerifyAsync(Provider.Value, ApiKey, BaseUrl, cts.Token);
            if (cts.IsCancellationRequested) return;
            if (models.Count == 0)
            {
                Fail(Strings.AiNoModels);
                return;
            }
            var previous = Model?.Id ?? _service.Model;
            Models.Clear();
            foreach (var model in models) Models.Add(model);
            Model = Models.FirstOrDefault(m => m.Id == previous) ?? Models[0];
            Verified = true;
            VerifyMessage = string.Format(CultureInfo.CurrentCulture, Strings.AiVerified, models.Count);
        }
        catch (AiProviderException ex) when (!cts.IsCancellationRequested)
        {
            Fail(AssistantText.Error(ex));
        }
        catch (OperationCanceledException)
        {
        }
        finally
        {
            if (_verify == cts) IsVerifying = false;
            Revalidate();
        }
    }

    private void Fail(string message)
    {
        VerifyFailed = true;
        VerifyMessage = message;
        Verified = false;
    }

    [RelayCommand]
    private void OpenKeyPage() => _openLink?.Invoke(Provider.Value.KeyPage);

    [RelayCommand]
    private void ForgetKey()
    {
        _service.ForgetKey();
        ApiKey = "";
        Active = false;
        Models.Clear();
        Model = null;
        OnPropertyChanged(nameof(CanForget));
        OnPropertyChanged(nameof(KeyPlaceholder));
        Revalidate();
    }

    /// <summary>A new or changed key must be verified; an unchanged configuration can just be switched on or off.</summary>
    public override string? Problem
    {
        get
        {
            if (IsVerifying) return null;
            if (Model is null) return Strings.AiVerifyFirst;
            var unchanged = Provider.Value == _service.Provider && ApiKey.Length == 0 && (BaseUrl ?? "") == (_service.BaseUrl ?? "")
                && (UsesSavedKey || !Provider.Value.RequiresKey);
            return Verified || unchanged ? null : Strings.AiVerifyFirst;
        }
    }

    /// <summary>Saves (after the dialog was accepted).</summary>
    public KeyStorage Save() => _service.Save(Provider.Value, ApiKey, BaseUrl, Model!.Id, Active);

    public void Dispose()
    {
        _pendingVerify?.Cancel();
        _pendingVerify?.Dispose();
        _pendingVerify = null;
        _verify?.Cancel();
        _verify?.Dispose();
        _verify = null;
    }
}

/// <summary>One message in the assistant panel.</summary>
public sealed partial class ChatMessageViewModel(AiRole role, string text, bool isError = false) : ObservableObject
{
    public AiRole Role { get; } = role;

    public string Text { get; } = text;

    public bool IsUser => Role == AiRole.User;

    public bool IsAnswer => Role == AiRole.Assistant && !IsError;

    public bool IsError { get; } = isError;
}

/// <summary>
/// The AI assistant of one document: a floating button over the pages (dragged anywhere, remembered) that opens a chat
/// panel. Questions are answered from the document's text (with OCR for scanned pages) by the provider the user
/// configured. Nothing is sent before the user agreed, once per provider, to send document text there.
/// </summary>
public sealed partial class AssistantViewModel : ObservableObject, IDisposable
{
    private AssistantService _service;
    private readonly Func<CancellationToken, Task<DocumentContext>> _readDocument;
    private readonly Func<Task<bool>> _openSettings;
    private readonly Func<string, Task>? _copy;
    private DocumentContext? _document;
    private CancellationTokenSource? _running;
    private string? _pendingQuestion;

    /// <param name="readDocument">Reads the document as shown (edits included) into a context.</param>
    /// <param name="openSettings">Shows the AI settings; true when saved.</param>
    public AssistantViewModel(AssistantService service, Func<CancellationToken, Task<DocumentContext>> readDocument,
        Func<Task<bool>> openSettings, Func<string, Task>? copy = null)
    {
        ArgumentNullException.ThrowIfNull(service);
        ArgumentNullException.ThrowIfNull(readDocument);
        ArgumentNullException.ThrowIfNull(openSettings);
        _service = service;
        _readDocument = readDocument;
        _openSettings = openSettings;
        _copy = copy;
        Messages.CollectionChanged += (_, _) => OnPropertyChanged(nameof(IsEmpty));
    }

    /// <summary>The document moved to another window, whose service answers from now on (the old one closes with its window).</summary>
    internal void MoveTo(AssistantService service) => _service = service;

    public ObservableCollection<ChatMessageViewModel> Messages { get; } = [];

    public bool IsEmpty => Messages.Count == 0;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowsButton))]
    public partial bool IsOpen { get; set; }

    public bool ShowsButton => !IsOpen;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(SendCommand))]
    public partial string Input { get; set; } = "";

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(SendCommand))]
    public partial bool IsBusy { get; private set; }

    [ObservableProperty]
    public partial string? BusyText { get; private set; }

    /// <summary>Waiting for the user to agree to send document text to the provider.</summary>
    [ObservableProperty]
    public partial bool NeedsConsent { get; private set; }

    public string ConsentText => string.Format(CultureInfo.CurrentCulture, Strings.AiConsent, _service.Provider?.DisplayName, _service.Model);

    /// <summary>"Gemini · gemini-3-pro" under the panel title.</summary>
    public string ModelText => _service.Provider is { } provider ? $"{provider.DisplayName} · {_service.Model}" : Strings.AiNotConfigured;

    /// <summary>Shown when the document is too long to send whole.</summary>
    [ObservableProperty]
    public partial string? ContextNote { get; private set; }

    public IReadOnlyList<string> Suggestions { get; } = [Strings.AiSuggestSummary, Strings.AiSuggestInvoice, Strings.AiSuggestKeyPoints];

    /// <summary>Where the floating button was left, as a share of the page area (negative: top right).</summary>
    public (double X, double Y) ButtonPosition => _service.ButtonPosition;

    public void SaveButtonPosition(double x, double y) => _service.SaveButtonPosition(x, y);

    /// <summary>The document changed: it is read again before the next question.</summary>
    public void DocumentChanged() => _document = null;

    /// <summary>The floating button was clicked: opens the panel, or the settings when the assistant is not set up.</summary>
    [RelayCommand]
    private async Task ToggleAsync()
    {
        if (IsOpen)
        {
            IsOpen = false;
            return;
        }
        if (!_service.IsReady && !await _openSettings()) return;
        if (!_service.IsReady) return;
        Refresh();
        IsOpen = true;
    }

    [RelayCommand]
    private void Close() => IsOpen = false;

    [RelayCommand]
    private async Task SettingsAsync()
    {
        if (await _openSettings()) Refresh();
        if (!_service.IsReady) IsOpen = false;
    }

    private void Refresh()
    {
        OnPropertyChanged(nameof(ModelText));
        OnPropertyChanged(nameof(ConsentText));
    }

    private bool CanSend() => !IsBusy && Input.Trim().Length > 0;

    [RelayCommand(CanExecute = nameof(CanSend))]
    private Task SendAsync()
    {
        var question = Input.Trim();
        Input = "";
        return AskAsync(question);
    }

    [RelayCommand]
    private Task SuggestAsync(string question) => IsBusy ? Task.CompletedTask : AskAsync(question);

    [RelayCommand]
    private Task AcceptConsentAsync()
    {
        _service.GiveConsent();
        NeedsConsent = false;
        var question = _pendingQuestion;
        _pendingQuestion = null;
        return question is null ? Task.CompletedTask : AskAsync(question);
    }

    [RelayCommand]
    private void DeclineConsent()
    {
        NeedsConsent = false;
        if (_pendingQuestion is { } question) Input = question;
        _pendingQuestion = null;
    }

    [RelayCommand]
    private void Stop() => _running?.Cancel();

    [RelayCommand]
    private void Clear()
    {
        _running?.Cancel();
        Messages.Clear();
    }

    [RelayCommand]
    private Task CopyAsync(ChatMessageViewModel message) =>
        // An answer is copied as plain text (no Markdown marks), ready for an e-mail or a document.
        _copy is null || message is null ? Task.CompletedTask : _copy(message.IsAnswer ? SalPDF.UI.Text.Markdown.ToPlainText(message.Text) : message.Text);

    /// <summary>The latest question's work, for tests.</summary>
    internal Task Running { get; private set; } = Task.CompletedTask;

    private Task AskAsync(string question)
    {
        if (!_service.IsReady)
        {
            Messages.Add(new ChatMessageViewModel(AiRole.Assistant, Strings.AiNotConfigured, isError: true));
            return Task.CompletedTask;
        }
        if (!_service.HasConsent)
        {
            _pendingQuestion = question;
            Refresh();
            NeedsConsent = true;
            return Task.CompletedTask;
        }
        return Running = RunAsync(question);
    }

    private async Task RunAsync(string question)
    {
        Messages.Add(new ChatMessageViewModel(AiRole.User, question));
        using var cts = _running = new CancellationTokenSource();
        IsBusy = true;
        try
        {
            if (_document is null)
            {
                BusyText = Strings.AiReadingDocument;
                _document = await _readDocument(cts.Token);
                ContextNote = _document.Truncated
                    ? string.Format(CultureInfo.CurrentCulture, Strings.AiDocumentTruncated, _document.IncludedPages, _document.Pages)
                    : null;
            }
            BusyText = Strings.AiThinking;
            // The conversation so far, without failed attempts, ending with this question.
            var conversation = Messages.Where(m => !m.IsError).Select(m => new AiMessage(m.Role, m.Text)).ToList();
            var answer = await _service.AskAsync(_document, conversation, cts.Token);
            Messages.Add(new ChatMessageViewModel(AiRole.Assistant, answer.Trim()));
        }
        catch (OperationCanceledException) when (cts.IsCancellationRequested)
        {
            Messages.Add(new ChatMessageViewModel(AiRole.Assistant, Strings.AiStopped, isError: true));
        }
        catch (AiProviderException ex)
        {
            Messages.Add(new ChatMessageViewModel(AiRole.Assistant, AssistantText.Error(ex), isError: true));
        }
        catch (UnauthorizedAccessException ex)
        {
            Messages.Add(new ChatMessageViewModel(AiRole.Assistant, ex.Message, isError: true)); // the file forbids copying
        }
#pragma warning disable CA1031 // Reading the document can fail in many ways (damaged page, OCR); the panel says so and stays usable.
        catch (Exception ex) when (ex is not OutOfMemoryException)
#pragma warning restore CA1031
        {
            Messages.Add(new ChatMessageViewModel(AiRole.Assistant, string.Format(CultureInfo.CurrentCulture, Strings.OperationFailed, ex.Message), isError: true));
        }
        finally
        {
            if (_running == cts) _running = null;
            IsBusy = false;
            BusyText = null;
        }
    }

    public void Dispose()
    {
        _running?.Cancel();
        _running = null;
    }
}

/// <summary>The words for a provider's failure.</summary>
internal static class AssistantText
{
    public static string Error(AiProviderException error)
    {
        var text = error.Kind switch
        {
            AiErrorKind.InvalidKey => Strings.AiErrorInvalidKey,
            AiErrorKind.QuotaExceeded => Strings.AiErrorQuota,
            AiErrorKind.RateLimited => Strings.AiErrorRateLimited,
            AiErrorKind.ModelNotFound => Strings.AiErrorModel,
            AiErrorKind.Network => Strings.AiErrorNetwork,
            AiErrorKind.Timeout => Strings.AiErrorTimeout,
            AiErrorKind.Refused => Strings.AiErrorRefused,
            AiErrorKind.BadRequest => Strings.AiErrorBadRequest,
            _ => Strings.AiErrorProvider,
        };
        var provider = string.Format(CultureInfo.CurrentCulture, text, error.Provider);
        return string.IsNullOrWhiteSpace(error.Detail) ? provider : $"{provider}\n({error.Detail})";
    }
}
