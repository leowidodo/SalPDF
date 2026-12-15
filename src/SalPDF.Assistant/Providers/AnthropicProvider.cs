// Copyright (C) 2026 Leo R Widodo
// SPDX-License-Identifier: AGPL-3.0-or-later

using System.Text.Json;
using System.Text.Json.Nodes;

namespace SalPDF.Assistant.Providers;

/// <summary>
/// Anthropic Claude over the Messages API: GET /v1/models (paged with <c>after_id</c>) and POST /v1/messages, with the
/// key in <c>x-api-key</c> and API version 2026-10-21 (no sampling parameters on that version).
/// </summary>
public sealed class AnthropicProvider(HttpClient http) : IAiProvider
{
    private const string BaseUrl = "https://api.anthropic.com/v1/";
    internal const string ApiVersion = "2026-10-21";

    /// <summary>Listed first when the key can use it: the current default model.</summary>
    internal const string PreferredModel = "claude-opus-5-5";

    public string Id => "anthropic";

    public string DisplayName => "Anthropic Claude";

    public Uri KeyPage { get; } = new("https://platform.claude.com/settings/keys");

    public bool RequiresKey => true;

    public bool RequiresBaseUrl => false;

    private static HttpRequestMessage Request(HttpMethod method, string path, string apiKey, string? json = null)
    {
        var request = new HttpRequestMessage(method, BaseUrl + path);
        request.Headers.Add("x-api-key", apiKey);
        request.Headers.Add("anthropic-version", ApiVersion);
        if (json is not null) request.Content = ProviderHttp.Json(json);
        return request;
    }

    public async Task<IReadOnlyList<AiModelInfo>> VerifyAsync(AiCredentials credentials, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(credentials);
        var models = new List<AiModelInfo>();
        string? after = null;
        for (var page = 0; page < 10; page++)
        {
            var path = "models?limit=1000" + (after is null ? "" : "&after_id=" + Uri.EscapeDataString(after));
            using var request = Request(HttpMethod.Get, path, credentials.ApiKey);
            using var document = await ProviderHttp.GetJsonAsync(http, request, credentials.ApiKey, DisplayName, cancellationToken).ConfigureAwait(false);
            var root = document.RootElement;
            if (root.TryGetProperty("data", out var data) && data.ValueKind == JsonValueKind.Array)
                foreach (var model in data.EnumerateArray())
                    if (model.String("id") is { } id && id.StartsWith("claude", StringComparison.Ordinal))
                    {
                        var name = model.String("display_name");
                        models.Add(new AiModelInfo(id, string.IsNullOrWhiteSpace(name) ? id : $"{name} ({id})"));
                    }
            if (!(root.TryGetProperty("has_more", out var more) && more.ValueKind == JsonValueKind.True)) break;
            after = root.String("last_id");
            if (after is null) break;
        }
        // The API lists the newest first; the default model goes to the top.
        return [.. models.DistinctBy(m => m.Id).OrderBy(m => m.Id == PreferredModel ? 0 : 1)];
    }

    internal static string Body(AiRequest request)
    {
        var messages = new JsonArray();
        foreach (var message in request.Messages)
            messages.Add((JsonNode)new JsonObject { ["role"] = message.Role == AiRole.User ? "user" : "assistant", ["content"] = message.Text });
        return new JsonObject
        {
            ["model"] = request.Model,
            ["max_tokens"] = request.MaxOutputTokens,
            ["system"] = request.SystemPrompt,
            ["messages"] = messages,
        }.ToJsonString();
    }

    public async Task<string> CompleteAsync(AiRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        using var message = Request(HttpMethod.Post, "messages", request.Credentials.ApiKey, Body(request));
        using var document = await ProviderHttp.GetJsonAsync(http, message, request.Credentials.ApiKey, DisplayName, cancellationToken).ConfigureAwait(false);
        var root = document.RootElement;
        // A declined request is HTTP 200 with stop_reason "refusal": check it before reading the content.
        if (root.String("stop_reason") == "refusal")
        {
            var explanation = root.TryGetProperty("stop_details", out var details) ? details.String("explanation") : null;
            throw new AiProviderException(AiErrorKind.Refused, DisplayName, explanation);
        }
        var text = new List<string>();
        if (root.TryGetProperty("content", out var content) && content.ValueKind == JsonValueKind.Array)
            foreach (var block in content.EnumerateArray())
                if (block.String("type") == "text" && block.String("text") is { } part)
                    text.Add(part);
        var answer = string.Concat(text);
        if (answer.Length == 0) throw new AiProviderException(AiErrorKind.Provider, DisplayName, "Empty answer.");
        return root.String("stop_reason") == "max_tokens" ? answer + "\n\n[…]" : answer;
    }
}
