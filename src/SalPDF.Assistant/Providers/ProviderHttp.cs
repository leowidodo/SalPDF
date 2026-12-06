// Copyright (C) 2026 Leo R Widodo
// SPDX-License-Identifier: AGPL-3.0-or-later

using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace SalPDF.Assistant.Providers;

/// <summary>Removes anything that looks like an API key from a text before it is shown or logged.</summary>
public static partial class SecretScrubber
{
    [GeneratedRegex(@"(sk-[A-Za-z0-9_\-\*\.]{6,}|AIza[0-9A-Za-z_\-]{10,}|Bearer\s+[A-Za-z0-9_\-\.]+)")]
    private static partial Regex KeyLike();

    public static string Scrub(string? text, string? apiKey = null)
    {
        if (string.IsNullOrEmpty(text)) return "";
        var result = text;
        if (!string.IsNullOrEmpty(apiKey) && apiKey.Length >= 4) result = result.Replace(apiKey, "[hidden]", StringComparison.Ordinal);
        result = KeyLike().Replace(result, "[hidden]");
        return result.Length > 300 ? result[..300] + "…" : result;
    }

    /// <summary>The last four characters of a key, the only part SalPDF ever shows (or stores in plain text).</summary>
    public static string Last4(string? apiKey)
    {
        var key = (apiKey ?? "").Trim();
        return key.Length <= 8 ? "" : key[^4..];
    }

    /// <summary>"••••••••abcd".</summary>
    public static string Mask(string? last4) => "••••••••" + (last4 ?? "");
}

/// <summary>HTTP shared by the providers: timeouts, network errors and status codes as <see cref="AiErrorKind"/>.</summary>
internal static class ProviderHttp
{
    public static StringContent Json(string json) => new(json, Encoding.UTF8, "application/json");

    public static async Task<(int Status, string Body)> SendAsync(HttpClient http, HttpRequestMessage request, string apiKey,
        string provider, CancellationToken cancellationToken)
    {
        try
        {
            using var response = await http.SendAsync(request, cancellationToken).ConfigureAwait(false);
            var body = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
            return ((int)response.StatusCode, body);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            throw new AiProviderException(AiErrorKind.Timeout, provider);
        }
        catch (HttpRequestException ex)
        {
            throw new AiProviderException(AiErrorKind.Network, provider, SecretScrubber.Scrub(ex.Message, apiKey));
        }
    }

    /// <summary>The provider's error message and codes (OpenAI, Anthropic and Google error bodies).</summary>
    public static (string Message, string Code) ReadError(string body)
    {
        try
        {
            using var document = JsonDocument.Parse(body);
            var root = document.RootElement;
            if (root.ValueKind == JsonValueKind.Array && root.GetArrayLength() > 0) root = root[0];
            if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("error", out var error)) return ("", "");
            if (error.ValueKind == JsonValueKind.String) return (error.GetString() ?? "", "");
            var message = error.TryGetProperty("message", out var m) && m.ValueKind == JsonValueKind.String ? m.GetString() ?? "" : "";
            var codes = new List<string>();
            foreach (var name in (string[])["code", "status", "type"])
                if (error.TryGetProperty(name, out var c) && c.ValueKind is JsonValueKind.String or JsonValueKind.Number)
                    codes.Add(c.ToString());
            if (error.TryGetProperty("details", out var details) && details.ValueKind == JsonValueKind.Array)
                foreach (var detail in details.EnumerateArray())
                    if (detail.ValueKind == JsonValueKind.Object && detail.TryGetProperty("reason", out var r) && r.ValueKind == JsonValueKind.String)
                        codes.Add(r.GetString()!);
            return (message, string.Join(' ', codes));
        }
        catch (JsonException)
        {
            return ("", "");
        }
    }

    public static AiProviderException Map(int status, string body, string apiKey, string provider)
    {
        var (raw, code) = ReadError(body);
        var all = (code + " " + raw).ToLowerInvariant();
        var detail = SecretScrubber.Scrub(raw, apiKey);
        AiErrorKind kind;
        if (status == 401 || all.Contains("api_key_invalid", StringComparison.Ordinal) || all.Contains("invalid api key", StringComparison.Ordinal)
            || all.Contains("invalid x-api-key", StringComparison.Ordinal) || all.Contains("incorrect api key", StringComparison.Ordinal)
            || all.Contains("api key not valid", StringComparison.Ordinal) || all.Contains("authentication_error", StringComparison.Ordinal)
            || all.Contains("unauthenticated", StringComparison.Ordinal))
            kind = AiErrorKind.InvalidKey;
        else if (status == 429 && (all.Contains("quota", StringComparison.Ordinal) || all.Contains("insufficient", StringComparison.Ordinal)
            || all.Contains("credit", StringComparison.Ordinal) || all.Contains("billing", StringComparison.Ordinal)
            || all.Contains("resource_exhausted", StringComparison.Ordinal)))
            kind = AiErrorKind.QuotaExceeded;
        else if (status is 429 or 529) kind = AiErrorKind.RateLimited;
        else if (status == 404 || all.Contains("model_not_found", StringComparison.Ordinal) || all.Contains("not_found_error", StringComparison.Ordinal))
            kind = AiErrorKind.ModelNotFound;
        else if (status == 403) kind = AiErrorKind.InvalidKey;
        else if (status is 400 or 413 or 422) kind = AiErrorKind.BadRequest;
        else kind = AiErrorKind.Provider;
        return new AiProviderException(kind, provider, detail, status);
    }

    public static async Task<JsonDocument> GetJsonAsync(HttpClient http, HttpRequestMessage request, string apiKey, string provider,
        CancellationToken cancellationToken)
    {
        var (status, body) = await SendAsync(http, request, apiKey, provider, cancellationToken).ConfigureAwait(false);
        if (status is < 200 or >= 300) throw Map(status, body, apiKey, provider);
        try
        {
            return JsonDocument.Parse(body);
        }
        catch (JsonException ex)
        {
            throw new AiProviderException(AiErrorKind.Provider, provider, SecretScrubber.Scrub(ex.Message, apiKey), status);
        }
    }

    public static string? String(this JsonElement element, string name) =>
        element.ValueKind == JsonValueKind.Object && element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString() : null;
}
