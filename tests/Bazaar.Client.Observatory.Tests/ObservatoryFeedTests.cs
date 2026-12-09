using System.Net;
using System.Text;

namespace Bazaar.Client.Observatory.Tests;

public sealed class ObservatoryFeedTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private sealed class StubHandler(Func<HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
    {
        public List<(HttpMethod Method, string Path, string? Auth, string Body)> Seen { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var body = request.Content is null ? "" : await request.Content.ReadAsStringAsync(cancellationToken);
            Seen.Add((request.Method, request.RequestUri!.AbsolutePath, request.Headers.Authorization?.ToString(), body));
            return respond(request);
        }
    }

    private static HttpObservatoryFeed Feed(StubHandler handler, string? token = "tok") =>
        new(new HttpClient(handler) { BaseAddress = new Uri("https://bazaar.test/") }, () => token);

    private static HttpResponseMessage Ok(string json) => new(HttpStatusCode.OK) { Content = new StringContent(json, Encoding.UTF8, "application/json") };

    private const string _card = """{"sections":[{"title":"Usage today","items":[{"label":"Calls","value":"3"},{"label":"Cost","value":"unknown"}]},{"title":"Lanes","items":[]}]}""";

    [Fact]
    public async Task Reads_the_card_with_a_post_and_the_bearer_credential()
    {
        var handler = new StubHandler(_ => Ok(_card));

        var snapshot = await Feed(handler).ReadAsync(Ct);

        Assert.Equal(ObservatoryFeedStatus.Available, snapshot.Status);
        Assert.Equal(["Usage today", "Lanes"], snapshot.Sections.Select(s => s.Title));
        Assert.Equal([new ObservatoryRow("Calls", "3"), new ObservatoryRow("Cost", "unknown")], snapshot.Sections[0].Rows);
        Assert.Equal((HttpMethod.Post, "/company/observatory", "Bearer tok", "{}"), handler.Seen.Single());
    }

    [Fact]
    public async Task Sends_no_authorization_header_without_a_credential()
    {
        var handler = new StubHandler(_ => Ok(_card));

        await Feed(handler, token: null).ReadAsync(Ct);

        Assert.Null(handler.Seen.Single().Auth);
    }

    [Theory]
    [InlineData(HttpStatusCode.NotFound, ObservatoryFeedStatus.ModuleAbsent)]
    [InlineData(HttpStatusCode.ServiceUnavailable, ObservatoryFeedStatus.ModuleAbsent)]
    [InlineData(HttpStatusCode.Forbidden, ObservatoryFeedStatus.Forbidden)]
    [InlineData(HttpStatusCode.Unauthorized, ObservatoryFeedStatus.Forbidden)]
    [InlineData(HttpStatusCode.InternalServerError, ObservatoryFeedStatus.Unreachable)]
    public async Task A_failure_maps_to_a_status_instead_of_throwing(HttpStatusCode code, ObservatoryFeedStatus status)
    {
        var snapshot = await Feed(new StubHandler(_ => new HttpResponseMessage(code))).ReadAsync(Ct);

        Assert.Equal(status, snapshot.Status);
        Assert.Empty(snapshot.Sections);
    }

    [Theory]
    [InlineData("not json")]
    [InlineData("[]")]
    [InlineData("""{"sections":"x"}""")]
    [InlineData("""{"sections":[{"title":"A","items":[{"label":"x"}]}]}""")]
    public async Task A_body_that_is_not_the_card_shape_is_unreachable(string body)
    {
        var snapshot = await Feed(new StubHandler(_ => Ok(body))).ReadAsync(Ct);

        Assert.Equal(ObservatoryFeedStatus.Unreachable, snapshot.Status);
    }

    [Fact]
    public async Task A_network_failure_is_unreachable()
    {
        var snapshot = await Feed(new StubHandler(_ => throw new HttpRequestException("down"))).ReadAsync(Ct);

        Assert.Equal(ObservatoryFeedStatus.Unreachable, snapshot.Status);
    }
}
