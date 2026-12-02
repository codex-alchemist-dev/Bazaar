using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;

namespace Bazaar.Client.ServerE2E.Tests;

/// <summary>
/// The Constellation graph read route against the running <c>Bazaar.Server.Host</c> (docs/design/19 "Graph read route"): the route is
/// served for POST (the host's method gate lets it through), refuses a request without a token, and answers the owner in the pane's model shape.
/// </summary>
public sealed class ConstellationGraphAgainstRealServerTests(RealServerFixture server) : IClassFixture<RealServerFixture>
{
    private static readonly CancellationToken _ct = TestContext.Current.CancellationToken;

    private async Task<HttpResponseMessage> PostAsync(string? token)
    {
        using var http = new HttpClient { BaseAddress = server.HttpUri };
        using var request = new HttpRequestMessage(HttpMethod.Post, "constellation/graph") { Content = new StringContent("{}", Encoding.UTF8, "application/json") };
        if (token is not null) request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return await http.SendAsync(request, _ct);
    }

    [Fact]
    public async Task The_owner_reads_the_graph_in_the_pane_model_shape()
    {
        Assert.SkipWhen(Bazaar.Testing.Postgres.PgSource.IsUnsupportedHost, "Windows without BAZAAR_TEST_PG: no test PostgreSQL available.");

        using var response = await PostAsync(server.Token);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync(_ct));
        var root = json.RootElement;
        Assert.True(root.GetProperty("graphVersion").GetInt64() >= 0);
        Assert.Equal(JsonValueKind.Array, root.GetProperty("nodes").ValueKind);
        Assert.Equal(JsonValueKind.Array, root.GetProperty("edges").ValueKind);
    }

    [Fact]
    public async Task A_request_without_a_token_is_refused_not_answered_with_405()
    {
        Assert.SkipWhen(Bazaar.Testing.Postgres.PgSource.IsUnsupportedHost, "Windows without BAZAAR_TEST_PG: no test PostgreSQL available.");

        using var response = await PostAsync(null);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }
}
