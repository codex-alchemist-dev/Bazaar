using System.Net;

namespace Bazaar.Server.Notifications.Fcm.Tests;

/// <summary>An in-memory HTTP handler: it answers queued responses and records what was sent. No network is used.</summary>
internal sealed class FakeHttpHandler : HttpMessageHandler
{
    private readonly Queue<Func<HttpRequestMessage, HttpResponseMessage>> _responses = new();

    /// <summary>The requests that reached the handler, in order.</summary>
    public List<SentRequest> Sent { get; } = [];

    /// <summary>Queues a response with a status, a body and optional headers.</summary>
    public void Respond(HttpStatusCode status, string body, params (string Name, string Value)[] headers) =>
        _responses.Enqueue(request =>
        {
            var response = new HttpResponseMessage(status)
            {
                Content = new StringContent(body),
                RequestMessage = request,
            };
            foreach (var (name, value) in headers)
            {
                response.Headers.TryAddWithoutValidation(name, value);
            }

            return response;
        });

    /// <summary>Queues a response whose final request URI is <paramref name="finalUri"/>, as if the client had followed a redirect.</summary>
    public void RespondAsRedirectedTo(Uri finalUri) =>
        _responses.Enqueue(request => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent("{}"),
            RequestMessage = new HttpRequestMessage(HttpMethod.Post, finalUri),
        });

    /// <summary>Queues a transport failure.</summary>
    public void Fail(Exception exception) => _responses.Enqueue(_ => throw exception);

    /// <inheritdoc />
    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var body = request.Content is null ? string.Empty : await request.Content.ReadAsStringAsync(cancellationToken);
        Sent.Add(new SentRequest(
            request.Method,
            request.RequestUri!,
            request.Headers.Authorization?.ToString(),
            request.Content?.Headers.ContentType?.ToString(),
            body));

        if (_responses.Count == 0)
        {
            throw new InvalidOperationException("No fake response is queued.");
        }

        return _responses.Dequeue()(request);
    }
}

/// <summary>One request the fake handler received.</summary>
internal sealed record SentRequest(HttpMethod Method, Uri Uri, string? Authorization, string? ContentType, string Body);
