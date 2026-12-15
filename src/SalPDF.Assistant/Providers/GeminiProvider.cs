// Copyright (C) 2026 Leo R Widodo
// SPDX-License-Identifier: AGPL-3.0-or-later

using System.Text.Json;
using System.Text.Json.Nodes;

namespace SalPDF.Assistant.Providers;

/// <summary>
/// Google Gemini over REST v1beta: GET /models (paged with pageToken) and POST /models/{model}:generateContent. The key
/// goes in the <c>x-goog-api-key</c> header, never in the URL, so it does not end up in logs of URLs.
/// </summary>
public sealed class GeminiProvider(HttpClient http) : IAiProvider
{
    private const string BaseUrl = "https://generativelanguage.googleapis.com/v1beta/";

    public string Id => "gemini";

    public string DisplayName => "Google Gemini";

    public Uri KeyPage { get; } = new("https://aistudio.google.com/apikey");

    public bool RequiresKey => true;

    public bool RequiresBaseUrl => false;

    private static readonly string[] Excluded =
    [
        "embedding", "tts", "image", "imagen", "veo", "live", "native-audio", "audio", "transcribe", "translate", "aqa",
        "robotics", "lyria", "deep-research", "learnlm", "gemma", "computer-use",
    ];

    internal static bool IsChatModel(string id, IEnumerable<string> methods)
    {
        var lower = id.ToLowerInvariant();
        return lower.StartsWith("gemini", StringComparison.Ordinal) && methods.Contains("generateContent")
            && !Excluded.Any(e => lower.Contains(e, StringComparison.Ordinal));
    }

    private static HttpRequestMessage Request(HttpMethod method, string path, string apiKey, string? json = null)
    {
        var request = new HttpRequestMessage(method, BaseUrl + path);
        request.Headers.Add("x-goog-api-key", apiKey);
        if (json is not null) request.Content = ProviderHttp.Json(json);
        return request;
    }

    public async Task<IReadOnlyList<AiModelInfo>> VerifyAsync(AiCredentials credentials, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(credentials);
        var models = new List<AiModelInfo>();
        string? pageToken = null;
        for (var page = 0; page < 10; page++)
        {
            var path = "models?pageSize=1000" + (pageToken is null ? "" : "&pageToken=" + Uri.EscapeDataString(pageToken));
            using var request = Request(HttpMethod.Get, path, credentials.ApiKey);
            using var document = await ProviderHttp.GetJsonAsync(http, request, credentials.ApiKey, DisplayName, cancellationToken).ConfigureAwait(false);
            var root = document.RootElement;
            if (root.TryGetProperty("models", out var list) && list.ValueKind == JsonValueKind.Array)
                foreach (var model in list.EnumerateArray())
                {
                    var name = model.String("name") ?? "";
                    var id = name.StartsWith("models/", StringComparison.Ordinal) ? name["models/".Length..] : name;
                    var methods = model.TryGetProperty("supportedGenerationMethods", out var m) && m.ValueKind == JsonValueKind.Array
                        ? m.EnumerateArray().Select(x => x.GetString() ?? "").ToList() : [];
                    if (!IsChatModel(id, methods)) continue;
                    var display = model.String("displayName");
                    models.Add(new AiModelInfo(id, string.IsNullOrWhiteSpace(display) ? id : $"{display} ({id})"));
                }
            pageToken = root.String("nextPageToken");
            if (string.IsNullOrEmpty(pageToken)) break;
        }
        return [.. models.DistinctBy(m => m.Id).OrderByDescending(m => m.Id, StringComparer.OrdinalIgnoreCase)];
    }

    internal static string Body(AiRequest request)
    {
        var contents = new JsonArray();
        foreach (var message in request.Messages)
            contents.Add((JsonNode)new JsonObject
            {
                ["role"] = message.Role == AiRole.User ? "user" : "model",
                ["parts"] = new JsonArray((JsonNode)new JsonObject { ["text"] = message.Text }),
            });
        return new JsonObject
        {
            ["systemInstruction"] = new JsonObject { ["parts"] = new JsonArray((JsonNode)new JsonObject { ["text"] = request.SystemPrompt }) },
            ["contents"] = contents,
        }.ToJsonString();
    }

    public async Task<string> CompleteAsync(AiRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        using var message = Request(HttpMethod.Post, $"models/{Uri.EscapeDataString(request.Model)}:generateContent",
            request.Credentials.ApiKey, Body(request));
        using var document = await ProviderHttp.GetJsonAsync(http, message, request.Credentials.ApiKey, DisplayName, cancellationToken).ConfigureAwait(false);
        var root = document.RootElement;
        if (root.TryGetProperty("promptFeedback", out var feedback) && feedback.String("blockReason") is { } blocked)
            throw new AiProviderException(AiErrorKind.Refused, DisplayName, blocked);
        if (root.TryGetProperty("candidates", out var candidates) && candidates.ValueKind == JsonValueKind.Array && candidates.GetArrayLength() > 0)
        {
            var candidate = candidates[0];
            var text = new List<string>();
            if (candidate.TryGetProperty("content", out var content) && content.TryGetProperty("parts", out var parts) && parts.ValueKind == JsonValueKind.Array)
                foreach (var part in parts.EnumerateArray())
                    if (part.String("text") is { } piece && !(part.TryGetProperty("thought", out var thought) && thought.ValueKind == JsonValueKind.True))
                        text.Add(piece);
            if (text.Count > 0) return string.Concat(text);
            if (candidate.String("finishReason") is "SAFETY" or "PROHIBITED_CONTENT" or "BLOCKLIST" or "RECITATION")
                throw new AiProviderException(AiErrorKind.Refused, DisplayName, candidate.String("finishReason"));
        }
        throw new AiProviderException(AiErrorKind.Provider, DisplayName, "Empty answer.");
    }
}
