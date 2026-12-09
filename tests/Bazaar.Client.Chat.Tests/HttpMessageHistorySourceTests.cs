using System.Threading;
using System.Net;
using Bazaar.Client.Abstractions.Server;

namespace Bazaar.Client.Chat.Tests;

public class HttpMessageHistorySourceTests
{
    private static readonly Guid _gc = Guid.Parse("0196a6f0-0000-7000-8000-000000000001");
    private static readonly Guid _message = Guid.Parse("0196a6f0-0000-7000-8000-000000000003");
    private static readonly Guid _editor = Guid.Parse("0196a6f0-0000-7000-8000-000000000002");
    // The resilience breaker is process-wide and keyed by the upstream authority. Each test instance gets its own loopback port, so a
    // 500 or 401 case that trips the breaker cannot leak into a later 403 or 404 case.
    private static int _nextPort = 16000;

    private readonly ServerEndpoint _endpoint = new(new Uri($"http://localhost:{Interlocked.Increment(ref _nextPort)}/"), "tok");

    private static string Body() => $$"""
        {"gcId":"{{_gc}}","messageId":"{{_message}}","edited":true,"versions":[
          {"versionNo":1,"text":"first","editedAt":"2026-11-30T10:00:00+00:00","editorId":"{{_editor}}"},
          {"versionNo":2,"text":"second","editedAt":"2026-11-30T10:05:00+00:00","editorId":"{{_editor}}"}]}
        """;

    [Fact]
    public async Task Gets_the_route_with_the_bearer_token_and_reads_versions_oldest_first()
    {
        var handler = new StubHandler(HttpStatusCode.OK, Body());
        var source = HttpMessageHistorySource.Create(_endpoint, handler);

        var history = await source.GetHistoryAsync(_gc, _message, TestContext.Current.CancellationToken);

        Assert.NotNull(history);
        Assert.Equal(HttpMethod.Get, handler.Method);
        Assert.Equal($"/gc/{_gc}/messages/{_message}/versions", handler.Path);
        Assert.Equal("Bearer tok", handler.Authorization);
        Assert.True(history.Edited);
        Assert.Equal([1, 2], history.Versions.Select(v => v.VersionNo).ToArray());
        Assert.Equal("first", history.Versions[0].Text);
        Assert.Equal(_editor, history.Versions[1].EditorId);
        Assert.Equal(new DateTimeOffset(2026, 11, 30, 10, 5, 0, TimeSpan.Zero), history.Versions[1].EditedAt);
    }

    [Fact]
    public async Task Reads_the_credential_again_for_every_request()
    {
        var token = "one";
        var handler = new StubHandler(HttpStatusCode.OK, Body());
        var source = new HttpMessageHistorySource(new HttpClient(handler) { BaseAddress = _endpoint.BaseAddress }, () => token);

        await source.GetHistoryAsync(_gc, _message, TestContext.Current.CancellationToken);
        Assert.Equal("Bearer one", handler.Authorization);

        token = "two";
        await source.GetHistoryAsync(_gc, _message, TestContext.Current.CancellationToken);
        Assert.Equal("Bearer two", handler.Authorization);
    }

    [Theory]
    [InlineData(HttpStatusCode.NotFound)]
    [InlineData(HttpStatusCode.Forbidden)]
    public async Task A_refused_or_unknown_message_reads_as_no_history(HttpStatusCode status)
    {
        var source = HttpMessageHistorySource.Create(_endpoint, new StubHandler(status, "{}"));

        Assert.Null(await source.GetHistoryAsync(_gc, _message, TestContext.Current.CancellationToken));
    }

    [Theory]
    [InlineData(HttpStatusCode.Unauthorized)]
    [InlineData(HttpStatusCode.InternalServerError)]
    public async Task Other_failures_throw_so_the_caller_treats_them_as_no_data(HttpStatusCode status)
    {
        var source = HttpMessageHistorySource.Create(_endpoint, new StubHandler(status, "{}"));

        await Assert.ThrowsAsync<HttpRequestException>(async () => await source.GetHistoryAsync(_gc, _message, TestContext.Current.CancellationToken));
    }

    private sealed class StubHandler(HttpStatusCode status, string body) : HttpMessageHandler
    {
        public HttpMethod? Method { get; private set; }

        public string? Path { get; private set; }

        public string? Authorization { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Method = request.Method;
            Path = request.RequestUri?.AbsolutePath;
            Authorization = request.Headers.Authorization?.ToString();
            return Task.FromResult(new HttpResponseMessage(status) { Content = new StringContent(body, System.Text.Encoding.UTF8, "application/json") });
        }
    }
}
