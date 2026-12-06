// Copyright (C) 2026 Leo R Widodo
// SPDX-License-Identifier: AGPL-3.0-or-later

using System.Net;
using System.Text;

namespace SalPDF.Assistant.Tests;

/// <summary>Answers HTTP requests from a script and records them: no request ever leaves the test.</summary>
public sealed class FakeHttp : HttpMessageHandler
{
    private readonly Func<HttpRequestMessage, string?, (HttpStatusCode Status, string Body)> _answer;

    public FakeHttp(Func<HttpRequestMessage, string?, (HttpStatusCode, string)> answer) => _answer = answer;

    public List<(HttpRequestMessage Request, string? Body)> Requests { get; } = [];

    public static FakeHttp Always(HttpStatusCode status, string body) => new((_, _) => (status, body));

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var body = request.Content is null ? null : await request.Content.ReadAsStringAsync(cancellationToken);
        Requests.Add((request, body));
        var (status, text) = _answer(request, body);
        return new HttpResponseMessage(status) { Content = new StringContent(text, Encoding.UTF8, "application/json") };
    }

    public HttpClient Client() => new(this, disposeHandler: false);
}
