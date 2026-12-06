// Copyright (C) 2026 Leo R Widodo
// SPDX-License-Identifier: AGPL-3.0-or-later

using System.Globalization;
using SalPDF.Assistant;
using SalPDF.Assistant.Providers;

namespace SalPDF.UI.Services;

/// <summary>What saving the AI settings did with the key.</summary>
public enum KeyStorage
{
    /// <summary>Encrypted in the OS key store.</summary>
    Saved,

    /// <summary>The OS store refused it or there is none: kept for this session only.</summary>
    SessionOnly,

    /// <summary>No key (a provider that needs none).</summary>
    None,
}

/// <summary>
/// The AI assistant's configuration and calls. Offline by default: nothing is sent until the user configured a provider
/// with their own key, switched the assistant on, agreed once per provider to send document text, and asked a question.
/// The key lives in the OS key store (<see cref="ISecretStore"/>) and in memory; only its last four characters are shown.
/// </summary>
public sealed class AssistantService : IDisposable
{
    internal const string KeyName = "ai-api-key";

    private readonly SettingsStore _settings;
    private readonly ISecretStore _secrets;
    private readonly ILog _log;
    private readonly HttpClient _http;
    private string? _key;
    private bool _keyLoaded;

    public AssistantService(SettingsStore settings, ISecretStore secrets, ILog log, HttpMessageHandler? handler = null)
    {
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentNullException.ThrowIfNull(secrets);
        ArgumentNullException.ThrowIfNull(log);
        _settings = settings;
        _secrets = secrets;
        _log = log;
        // Generous: an answer about a long document can take a minute or two.
        _http = handler is null ? new HttpClient() : new HttpClient(handler, disposeHandler: false);
        _http.Timeout = TimeSpan.FromMinutes(4);
        Providers = new AiProviderRegistry(_http);
    }

    public AiProviderRegistry Providers { get; }

    private AssistantSettings Current => _settings.Current.Assistant;

    public bool KeyStoreIsPersistent => _secrets.IsPersistent;

    public IAiProvider? Provider => Providers.Find(Current.Provider);

    public string? Model => Current.Model;

    public string? BaseUrl => Current.BaseUrl;

    public bool IsActive => Current.Active;

    /// <summary>"••••••••abcd" for the saved key, or null when none is saved.</summary>
    public string? KeyMask => HasKey ? SecretScrubber.Mask(Current.KeyLast4) : null;

    public bool HasKey => !string.IsNullOrEmpty(StoredKey());

    /// <summary>Configured, switched on and with a key where the provider needs one: the assistant can answer.</summary>
    public bool IsReady => IsActive && Provider is { } provider && !string.IsNullOrEmpty(Model) && (!provider.RequiresKey || HasKey);

    /// <summary>The saved key, read once from the OS store and then kept in memory.</summary>
    internal string? StoredKey()
    {
        if (!_keyLoaded)
        {
            _key = _secrets.Read(KeyName);
            _keyLoaded = true;
        }
        return _key;
    }

    /// <summary>Checks a key (or the saved one, when <paramref name="apiKey"/> is empty) and lists its chat models.</summary>
    public Task<IReadOnlyList<AiModelInfo>> VerifyAsync(IAiProvider provider, string? apiKey, string? baseUrl, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(provider);
        var key = string.IsNullOrWhiteSpace(apiKey) ? StoredKey() ?? "" : apiKey.Trim();
        _log.Info($"AI: verifying a key for {provider.Id}.");
        return provider.VerifyAsync(new AiCredentials(key, baseUrl), cancellationToken);
    }

    /// <summary>Saves the configuration; a new <paramref name="apiKey"/> replaces the saved one (empty keeps it).</summary>
    public KeyStorage Save(IAiProvider provider, string? apiKey, string? baseUrl, string model, bool active)
    {
        ArgumentNullException.ThrowIfNull(provider);
        ArgumentException.ThrowIfNullOrWhiteSpace(model);
        var storage = HasKey ? (_secrets.IsPersistent ? KeyStorage.Saved : KeyStorage.SessionOnly) : KeyStorage.None;
        if (!string.IsNullOrWhiteSpace(apiKey))
        {
            var key = apiKey.Trim();
            _key = key;
            _keyLoaded = true;
            Current.KeyLast4 = SecretScrubber.Last4(key);
            storage = KeyStorage.SessionOnly;
            if (_secrets.IsPersistent)
            {
                try
                {
                    _secrets.Write(KeyName, key);
                    storage = KeyStorage.Saved;
                }
                catch (SecretStoreException ex)
                {
                    _log.Warn($"AI: the key could not be stored in the OS key store, kept for this session: {ex.Message}");
                }
            }
        }
        if (Current.Provider != provider.Id) Current.Consented.Remove(provider.Id);
        Current.Provider = provider.Id;
        Current.Model = model;
        Current.BaseUrl = provider.RequiresBaseUrl ? baseUrl?.Trim() : null;
        Current.Active = active;
        _settings.Save();
        _log.Info($"AI: configured {provider.Id} / {model}, {(active ? "on" : "off")}, key {storage}.");
        return storage;
    }

    /// <summary>Removes the key from the OS store and switches the assistant off.</summary>
    public void ForgetKey()
    {
        try
        {
            _secrets.Delete(KeyName);
        }
        catch (SecretStoreException ex)
        {
            _log.Warn($"AI: the key could not be removed from the OS key store: {ex.Message}");
        }
        _key = null;
        _keyLoaded = true;
        Current.KeyLast4 = null;
        Current.Active = false;
        _settings.Save();
        _log.Info("AI: key removed.");
    }

    public bool HasConsent => Current.Provider is { } id && Current.Consented.Contains(id);

    public void GiveConsent()
    {
        if (Current.Provider is not { } id || Current.Consented.Contains(id)) return;
        Current.Consented.Add(id);
        _settings.Save();
        _log.Info($"AI: the user agreed to send document text to {id}.");
    }

    public (double X, double Y) ButtonPosition => (Current.ButtonX, Current.ButtonY);

    public void SaveButtonPosition(double x, double y)
    {
        Current.ButtonX = x;
        Current.ButtonY = y;
        _settings.Save();
    }

    /// <summary>Asks the configured model about <paramref name="document"/>.</summary>
    public async Task<string> AskAsync(DocumentContext document, IReadOnlyList<AiMessage> conversation, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(document);
        ArgumentNullException.ThrowIfNull(conversation);
        if (!IsReady || Provider is not { } provider || Model is not { } model)
            throw new InvalidOperationException("The AI assistant is not configured.");
        var system = AssistantPrompt.System(document, CultureInfo.CurrentUICulture);
        // Never the content: only sizes go to the log.
        _log.Info($"AI: asking {provider.Id}/{model} ({document.Text.Length} characters of document, {conversation.Count} message(s)).");
        return await provider.CompleteAsync(new AiRequest(new AiCredentials(StoredKey() ?? "", BaseUrl), model, system, conversation),
            cancellationToken).ConfigureAwait(false);
    }

    public void Dispose() => _http.Dispose();
}
