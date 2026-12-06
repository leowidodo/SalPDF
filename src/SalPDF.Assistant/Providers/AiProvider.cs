// Copyright (C) 2026 Leo R Widodo
// SPDX-License-Identifier: AGPL-3.0-or-later

namespace SalPDF.Assistant.Providers;

/// <summary>A model the user can choose (chat models only).</summary>
public sealed record AiModelInfo(string Id, string Name)
{
    public override string ToString() => Name;
}

public enum AiRole
{
    User,
    Assistant,
}

/// <summary>One turn of a conversation, the same for every provider.</summary>
public sealed record AiMessage(AiRole Role, string Text);

/// <summary>Where and with what a provider is called: the API key (empty for a local server without one) and, for an
/// OpenAI-compatible server, its base URL.</summary>
public sealed record AiCredentials(string ApiKey, string? BaseUrl = null);

/// <param name="SystemPrompt">The instructions; the document goes in the first user message.</param>
public sealed record AiRequest(AiCredentials Credentials, string Model, string SystemPrompt, IReadOnlyList<AiMessage> Messages,
    int MaxOutputTokens = 16000);

public enum AiErrorKind
{
    InvalidKey,
    QuotaExceeded,
    RateLimited,
    ModelNotFound,
    Network,
    Timeout,
    BadRequest,
    Refused,
    Provider,
}

/// <summary>
/// A failure of an AI provider. <see cref="Detail"/> is the provider's own message with anything that looks like a key
/// removed (<see cref="SecretScrubber"/>), safe to show and to log; the UI words the message from <see cref="Kind"/>.
/// </summary>
public sealed class AiProviderException : Exception
{
    public AiProviderException()
    {
    }

    public AiProviderException(string message) : base(message)
    {
    }

    public AiProviderException(string message, Exception innerException) : base(message, innerException)
    {
    }

    public AiProviderException(AiErrorKind kind, string provider, string? detail = null, int status = 0)
        : base($"{provider}: {kind}{(status > 0 ? $" (HTTP {status})" : "")}{(string.IsNullOrEmpty(detail) ? "" : ": " + detail)}")
    {
        Kind = kind;
        Provider = provider;
        Detail = detail ?? "";
        Status = status;
    }

    public AiErrorKind Kind { get; } = AiErrorKind.Provider;

    public string Provider { get; } = "";

    public string Detail { get; } = "";

    public int Status { get; }
}

/// <summary>
/// An AI provider. All calls go to the provider the user configured, with the user's own key, only when the user asks
/// (verify, send a question); SalPDF has no server of its own in between.
/// </summary>
public interface IAiProvider
{
    /// <summary>Fixed code stored in the settings, e.g. <c>openai</c>.</summary>
    string Id { get; }

    string DisplayName { get; }

    /// <summary>Where the user creates an API key.</summary>
    Uri KeyPage { get; }

    /// <summary>Whether a key is required (a local OpenAI-compatible server may need none).</summary>
    bool RequiresKey { get; }

    /// <summary>Whether the user enters the server address (OpenAI-compatible servers).</summary>
    bool RequiresBaseUrl { get; }

    /// <summary>Checks the key and returns the chat models it can use, best first.</summary>
    Task<IReadOnlyList<AiModelInfo>> VerifyAsync(AiCredentials credentials, CancellationToken cancellationToken);

    /// <summary>Sends the conversation and returns the answer.</summary>
    Task<string> CompleteAsync(AiRequest request, CancellationToken cancellationToken);
}

/// <summary>The providers SalPDF offers, created with one shared <see cref="HttpClient"/>.</summary>
public sealed class AiProviderRegistry
{
    public AiProviderRegistry(HttpClient http)
    {
        ArgumentNullException.ThrowIfNull(http);
        All = [new OpenAiProvider(http), new AnthropicProvider(http), new GeminiProvider(http), new OpenAiCompatibleProvider(http)];
    }

    public IReadOnlyList<IAiProvider> All { get; }

    public IAiProvider? Find(string? id) => All.FirstOrDefault(p => string.Equals(p.Id, id, StringComparison.OrdinalIgnoreCase));
}
