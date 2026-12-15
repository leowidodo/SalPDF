// Copyright (C) 2026 Leo R Widodo
// SPDX-License-Identifier: AGPL-3.0-or-later

using System.Net.Http.Headers;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace SalPDF.Assistant.Providers;

/// <summary>
/// OpenAI Chat Completions: GET /v1/models (no capability information, so models are filtered by name) and
/// POST /v1/chat/completions. The key goes in the Authorization header.
/// </summary>
public class OpenAiProvider(HttpClient http) : IAiProvider
{
    public const string DefaultBaseUrl = "https://api.openai.com/v1/";

    protected HttpClient Http { get; } = http;

    public virtual string Id => "openai";

    public virtual string DisplayName => "OpenAI";

    public virtual Uri KeyPage { get; } = new("https://platform.openai.com/api-keys");

    public virtual bool RequiresKey => true;

    public virtual bool RequiresBaseUrl => false;

    protected virtual string BaseUrl(AiCredentials credentials) => DefaultBaseUrl;

    // Families that are not text chat models.
    private static readonly string[] Excluded =
    [
        "embedding", "tts", "whisper", "dall-e", "image", "moderation", "realtime", "audio", "transcribe", "search",
        "instruct", "computer-use", "babbage", "davinci", "codex", "sora",
    ];

    internal static bool IsChatModel(string id)
    {
        var lower = id.ToLowerInvariant();
        var family = lower.StartsWith("gpt-", StringComparison.Ordinal) || lower.StartsWith("chatgpt-", StringComparison.Ordinal)
            || (lower.Length > 1 && lower[0] == 'o' && char.IsDigit(lower[1]));
        if (!family || lower.StartsWith("gpt-3.5", StringComparison.Ordinal)) return false;
        return !Excluded.Any(e => lower.Contains(e, StringComparison.Ordinal));
    }

    protected virtual bool Keep(string id) => IsChatModel(id);

    private HttpRequestMessage Request(HttpMethod method, string path, AiCredentials credentials, string? json = null)
    {
        var request = new HttpRequestMessage(method, BaseUrl(credentials) + path);
        if (!string.IsNullOrEmpty(credentials.ApiKey)) request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", credentials.ApiKey);
        if (json is not null) request.Content = ProviderHttp.Json(json);
        return request;
    }

    public async Task<IReadOnlyList<AiModelInfo>> VerifyAsync(AiCredentials credentials, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(credentials);
        using var request = Request(HttpMethod.Get, "models", credentials);
        using var document = await ProviderHttp.GetJsonAsync(Http, request, credentials.ApiKey, DisplayName, cancellationToken).ConfigureAwait(false);
        var models = new List<AiModelInfo>();
        if (document.RootElement.TryGetProperty("data", out var data) && data.ValueKind == JsonValueKind.Array)
            foreach (var model in data.EnumerateArray())
                if (model.String("id") is { } id && Keep(id))
                    models.Add(new AiModelInfo(id, id));
        return [.. models.DistinctBy(m => m.Id).OrderByDescending(m => m.Id, StringComparer.OrdinalIgnoreCase)];
    }

    internal static string Body(AiRequest request)
    {
        var messages = new JsonArray((JsonNode)new JsonObject { ["role"] = "system", ["content"] = request.SystemPrompt });
        foreach (var message in request.Messages)
            messages.Add((JsonNode)new JsonObject { ["role"] = message.Role == AiRole.User ? "user" : "assistant", ["content"] = message.Text });
        return new JsonObject { ["model"] = request.Model, ["messages"] = messages }.ToJsonString();
    }

    public async Task<string> CompleteAsync(AiRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        using var message = Request(HttpMethod.Post, "chat/completions", request.Credentials, Body(request));
        using var document = await ProviderHttp.GetJsonAsync(Http, message, request.Credentials.ApiKey, DisplayName, cancellationToken).ConfigureAwait(false);
        if (document.RootElement.TryGetProperty("choices", out var choices) && choices.ValueKind == JsonValueKind.Array && choices.GetArrayLength() > 0)
        {
            var choice = choices[0];
            if (choice.TryGetProperty("message", out var answer))
            {
                if (answer.String("content") is { Length: > 0 } text) return text;
                if (answer.String("refusal") is { Length: > 0 } refusal) throw new AiProviderException(AiErrorKind.Refused, DisplayName, refusal);
            }
            if (choice.String("finish_reason") == "content_filter") throw new AiProviderException(AiErrorKind.Refused, DisplayName);
        }
        throw new AiProviderException(AiErrorKind.Provider, DisplayName, "Empty answer.");
    }
}

/// <summary>
/// A server that speaks the OpenAI API at an address the user gives: a local model (Ollama, LM Studio, llama.cpp) keeps
/// the document on the computer; gateways such as OpenRouter work too. Every model the server lists is offered.
/// </summary>
public sealed class OpenAiCompatibleProvider(HttpClient http) : OpenAiProvider(http)
{
    public override string Id => "openai-compatible";

    public override string DisplayName => "OpenAI-compatible";

    public override Uri KeyPage { get; } = new("https://ollama.com/");

    public override bool RequiresKey => false;

    public override bool RequiresBaseUrl => true;

    protected override string BaseUrl(AiCredentials credentials)
    {
        var url = credentials.BaseUrl?.Trim();
        if (string.IsNullOrEmpty(url) || !Uri.TryCreate(url, UriKind.Absolute, out var uri) || uri.Scheme is not ("http" or "https"))
            throw new AiProviderException(AiErrorKind.BadRequest, DisplayName, "Enter the server address, e.g. http://localhost:11434/v1");
        return url.TrimEnd('/') + "/";
    }

    protected override bool Keep(string id) => !id.Contains("embed", StringComparison.OrdinalIgnoreCase);
}
