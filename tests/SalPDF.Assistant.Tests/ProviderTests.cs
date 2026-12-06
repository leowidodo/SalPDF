// Copyright (C) 2026 Leo R Widodo
// SPDX-License-Identifier: AGPL-3.0-or-later

using System.Net;
using System.Text.Json;
using SalPDF.Assistant.Providers;
using Xunit;

namespace SalPDF.Assistant.Tests;

/// <summary>Each provider against recorded answers: the right address and headers, models filtered, answers and errors read.</summary>
public sealed class ProviderTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private const string Key = "sk-test-0123456789abcdefWXYZ";

    private static AiRequest Ask(string model, string question = "Total?") =>
        new(new AiCredentials(Key), model, "system prompt", [new AiMessage(AiRole.User, question)]);

    [Fact]
    public async Task OpenAi_ListsChatModels_AndAnswers()
    {
        using var http = new FakeHttp((request, _) => request.RequestUri!.AbsolutePath switch
        {
            "/v1/models" => (HttpStatusCode.OK, """{"data":[{"id":"gpt-6"},{"id":"text-embedding-4"},{"id":"gpt-6-mini"},{"id":"dall-e-4"},{"id":"o5"}]}"""),
            _ => (HttpStatusCode.OK, """{"choices":[{"message":{"role":"assistant","content":"Rp 16.749.900 (page 1)"}}]}"""),
        });
        using var client = http.Client();
        var provider = new OpenAiProvider(client);

        var models = await provider.VerifyAsync(new AiCredentials(Key), Ct);
        Assert.Equal(["o5", "gpt-6-mini", "gpt-6"], models.Select(m => m.Id));
        Assert.Equal("Bearer " + Key, http.Requests[0].Request.Headers.Authorization!.ToString());

        Assert.Equal("Rp 16.749.900 (page 1)", await provider.CompleteAsync(Ask("gpt-6"), Ct));
        var (request, body) = http.Requests[1];
        Assert.Equal("https://api.openai.com/v1/chat/completions", request.RequestUri!.ToString());
        using var json = JsonDocument.Parse(body!);
        Assert.Equal("gpt-6", json.RootElement.GetProperty("model").GetString());
        var messages = json.RootElement.GetProperty("messages");
        Assert.Equal("system", messages[0].GetProperty("role").GetString());
        Assert.Equal("Total?", messages[1].GetProperty("content").GetString());
    }

    [Fact]
    public async Task Anthropic_SendsItsHeaders_PagesTheModels_AndReadsTextBlocks()
    {
        var page = 0;
        using var http = new FakeHttp((request, _) =>
        {
            if (request.RequestUri!.AbsolutePath == "/v1/models")
                return page++ == 0
                    ? (HttpStatusCode.OK, """{"data":[{"id":"claude-sonnet-5-5","display_name":"Claude Sonnet 5.5"}],"has_more":true,"last_id":"claude-sonnet-5-5"}""")
                    : (HttpStatusCode.OK, """{"data":[{"id":"claude-opus-5-5","display_name":"Claude Opus 5.5"}],"has_more":false,"last_id":"claude-opus-5-5"}""");
            return (HttpStatusCode.OK, """{"content":[{"type":"text","text":"Nomor INV-2026001-797 "},{"type":"text","text":"(page 1)"}],"stop_reason":"end_turn"}""");
        });
        using var client = http.Client();
        var provider = new AnthropicProvider(client);

        var models = await provider.VerifyAsync(new AiCredentials(Key), Ct);
        Assert.Equal(["claude-opus-5-5", "claude-sonnet-5-5"], models.Select(m => m.Id)); // the default model first
        Assert.Equal("Claude Opus 5.5 (claude-opus-5-5)", models[0].Name);
        Assert.Contains("after_id=claude-sonnet-5-5", http.Requests[1].Request.RequestUri!.Query, StringComparison.Ordinal);

        Assert.Equal("Nomor INV-2026001-797 (page 1)", await provider.CompleteAsync(Ask("claude-opus-5-5"), Ct));
        var (request, body) = http.Requests[2];
        Assert.Equal("https://api.anthropic.com/v1/messages", request.RequestUri!.ToString());
        Assert.Equal(Key, request.Headers.GetValues("x-api-key").Single());
        Assert.Equal("2026-10-21", request.Headers.GetValues("anthropic-version").Single());
        Assert.Null(request.Headers.Authorization);
        using var json = JsonDocument.Parse(body!);
        Assert.Equal("system prompt", json.RootElement.GetProperty("system").GetString());
        Assert.Equal(16000, json.RootElement.GetProperty("max_tokens").GetInt32());
        Assert.False(json.RootElement.TryGetProperty("temperature", out _)); // rejected on API version 2026-10-21
        Assert.Equal("user", json.RootElement.GetProperty("messages")[0].GetProperty("role").GetString());
    }

    [Fact]
    public async Task Anthropic_Refusal_IsAnError_NotAnEmptyAnswer()
    {
        using var http = FakeHttp.Always(HttpStatusCode.OK,
            """{"content":[],"stop_reason":"refusal","stop_details":{"type":"refusal","category":"cyber","explanation":"declined"}}""");
        using var client = http.Client();
        var error = await Assert.ThrowsAsync<AiProviderException>(() => new AnthropicProvider(client).CompleteAsync(Ask("claude-opus-5-5"), Ct));
        Assert.Equal(AiErrorKind.Refused, error.Kind);
        Assert.Equal("declined", error.Detail);
    }

    [Fact]
    public async Task Gemini_KeepsTheKeyOutOfTheUrl_AndSkipsThoughts()
    {
        using var http = new FakeHttp((request, _) => request.Method == HttpMethod.Get
            ? (HttpStatusCode.OK, """
                {"models":[
                  {"name":"models/gemini-3-pro","displayName":"Gemini 3 Pro","supportedGenerationMethods":["generateContent","countTokens"]},
                  {"name":"models/gemini-embedding-2","supportedGenerationMethods":["embedContent"]},
                  {"name":"models/gemini-3-flash-image","supportedGenerationMethods":["generateContent"]}]}
                """)
            : (HttpStatusCode.OK, """{"candidates":[{"content":{"parts":[{"text":"thinking...","thought":true},{"text":"Total: 16.749.900"}]}}]}"""));
        using var client = http.Client();
        var provider = new GeminiProvider(client);

        var models = await provider.VerifyAsync(new AiCredentials(Key), Ct);
        Assert.Equal("gemini-3-pro", Assert.Single(models).Id);
        Assert.Equal("Total: 16.749.900", await provider.CompleteAsync(Ask("gemini-3-pro"), Ct));
        foreach (var (request, _) in http.Requests)
        {
            Assert.DoesNotContain(Key, request.RequestUri!.ToString(), StringComparison.Ordinal);
            Assert.Equal(Key, request.Headers.GetValues("x-goog-api-key").Single());
        }
        Assert.EndsWith("/models/gemini-3-pro:generateContent", http.Requests[1].Request.RequestUri!.AbsolutePath, StringComparison.Ordinal);
        using var json = JsonDocument.Parse(http.Requests[1].Body!);
        Assert.Equal("system prompt", json.RootElement.GetProperty("systemInstruction").GetProperty("parts")[0].GetProperty("text").GetString());
    }

    [Fact]
    public async Task OpenAiCompatible_UsesTheGivenServer_WithoutAKey()
    {
        using var http = FakeHttp.Always(HttpStatusCode.OK, """{"data":[{"id":"llama4:8b"},{"id":"nomic-embed-text"}]}""");
        using var client = http.Client();
        var provider = new OpenAiCompatibleProvider(client);
        Assert.False(provider.RequiresKey);
        Assert.True(provider.RequiresBaseUrl);

        var models = await provider.VerifyAsync(new AiCredentials("", "http://localhost:11434/v1/"), Ct);
        Assert.Equal("llama4:8b", Assert.Single(models).Id);
        Assert.Equal("http://localhost:11434/v1/models", http.Requests[0].Request.RequestUri!.ToString());
        Assert.Null(http.Requests[0].Request.Headers.Authorization);

        var error = await Assert.ThrowsAsync<AiProviderException>(() => provider.VerifyAsync(new AiCredentials("", "file:///etc/passwd"), Ct));
        Assert.Equal(AiErrorKind.BadRequest, error.Kind);
    }

    [Theory]
    [InlineData(401, """{"error":{"message":"Incorrect API key provided: sk-test-0123456789abcdefWXYZ","type":"invalid_request_error"}}""", AiErrorKind.InvalidKey)]
    [InlineData(400, """[{"error":{"code":400,"message":"API key not valid.","status":"INVALID_ARGUMENT","details":[{"reason":"API_KEY_INVALID"}]}}]""", AiErrorKind.InvalidKey)]
    [InlineData(429, """{"error":{"message":"You exceeded your current quota","type":"insufficient_quota"}}""", AiErrorKind.QuotaExceeded)]
    [InlineData(429, """{"error":{"message":"Rate limit reached"}}""", AiErrorKind.RateLimited)]
    [InlineData(529, """{"type":"error","error":{"type":"overloaded_error","message":"Overloaded"}}""", AiErrorKind.RateLimited)]
    [InlineData(404, """{"type":"error","error":{"type":"not_found_error","message":"model: claude-x"}}""", AiErrorKind.ModelNotFound)]
    [InlineData(500, "<html>oops</html>", AiErrorKind.Provider)]
    public async Task Errors_AreClassified_AndNeverShowTheKey(int status, string body, AiErrorKind kind)
    {
        using var http = FakeHttp.Always((HttpStatusCode)status, body);
        using var client = http.Client();
        var error = await Assert.ThrowsAsync<AiProviderException>(() => new OpenAiProvider(client).VerifyAsync(new AiCredentials(Key), Ct));
        Assert.Equal(kind, error.Kind);
        Assert.Equal(status, error.Status);
        Assert.DoesNotContain(Key, error.Message, StringComparison.Ordinal);
        Assert.DoesNotContain(Key, error.Detail, StringComparison.Ordinal);
    }

    [Fact]
    public async Task NetworkFailure_IsANetworkError()
    {
        using var http = new FakeHttp((_, _) => throw new HttpRequestException("No such host is known. (api.openai.com:443)"));
        using var client = http.Client();
        var error = await Assert.ThrowsAsync<AiProviderException>(() => new OpenAiProvider(client).VerifyAsync(new AiCredentials(Key), Ct));
        Assert.Equal(AiErrorKind.Network, error.Kind);
    }

    [Fact]
    public void Scrubber_HidesKeys_AndMasksAllButTheLastFour()
    {
        Assert.Equal("key [hidden] and [hidden]", SecretScrubber.Scrub("key sk-abcdefghijk and AIzaSyA1234567890abcdef"));
        Assert.Equal("WXYZ", SecretScrubber.Last4(Key));
        Assert.Equal("", SecretScrubber.Last4("short"));
        Assert.Equal("••••••••WXYZ", SecretScrubber.Mask("WXYZ"));
    }

    [Fact]
    public void Registry_OffersFourProviders()
    {
        using var client = new HttpClient();
        var registry = new AiProviderRegistry(client);
        Assert.Equal(["openai", "anthropic", "gemini", "openai-compatible"], registry.All.Select(p => p.Id));
        Assert.Same(registry.All[1], registry.Find("ANTHROPIC"));
        Assert.Null(registry.Find("unknown"));
        Assert.All(registry.All, p => Assert.Equal("https", p.KeyPage.Scheme));
    }
}
