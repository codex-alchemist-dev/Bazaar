using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using Bazaar.Host.Endpoints;
using Bazaar.Http.RateLimiting;
using Bazaar.Server.Observatory;
using Bazaar.Server.Wire.Connection;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Bazaar.Server.Host.Tests;

/// <summary>The Observatory routes come from the module's own <c>IModuleEndpoints</c> (docs/design/23 Client views; BAZAAR-COMPONENTS 3.2): present with the module, 404 without it.</summary>
public sealed class ObservatoryRoutesTests
{
    private sealed class OneToken : IConnectionAuthenticator
    {
        public ValueTask<AuthResult> AuthenticateAsync(HelloCredential? credential, DeviceInfo device, CancellationToken cancellationToken) =>
            ValueTask.FromResult(credential?.Value == "good" ? AuthResult.Success(new PrincipalRef(Guid.NewGuid(), "human")) : AuthResult.Fail("unknown"));
    }

    /// <summary>A fixed card and one chip for a known turn; any other turn is unknown, so the route answers 404.</summary>
    private sealed class FixedObservatory : IObservatoryService
    {
        public ValueTask<UsageSummary> SummarizeAsync(DateTimeOffset start, DateTimeOffset until, CancellationToken ct) => throw new NotSupportedException();

        public ValueTask<CostChip?> ChipAsync(string turnId, CancellationToken ct) =>
            ValueTask.FromResult<CostChip?>(turnId == "known" ? new CostChip("known", 1, 42, 0.5m, false, false) : null);

        public ValueTask<IReadOnlyList<LaneView>> LanesAsync(CancellationToken ct) => ValueTask.FromResult<IReadOnlyList<LaneView>>([]);

        public ValueTask<ObservatoryCard> CardAsync(CancellationToken ct) =>
            ValueTask.FromResult(new ObservatoryCard([new ObservatorySection("Usage today", [new ObservatoryItem("Calls", "1")])]));
    }

    private static async Task<(WebApplication App, HttpClient Client)> StartAsync(bool moduleOn)
    {
        var builder = WebApplication.CreateSlimBuilder();
        builder.WebHost.UseTestServer();
        builder.Services.AddBazaarWire(builder.Configuration);
        builder.Services.AddBazaarHttpRateLimiting(builder.Configuration);
        builder.Services.AddSingleton<Bazaar.Server.Http.Auth.IHttpCallerAuthenticator, Bazaar.Server.Http.Auth.HttpCallerAuthenticator>();
        builder.Services.AddSingleton<IConnectionAuthenticator, OneToken>();
        if (moduleOn)
        {
            // The component registers its routes; the fixed service stands in for the Postgres-backed readers.
            new ObservatoryComponent().AddServices(builder.Services, new ConfigurationBuilder().Build());
            builder.Services.AddSingleton<IObservatoryService, FixedObservatory>();
        }

        var app = builder.Build();
        app.MapBazaarModuleEndpoints();
        await app.StartAsync(TestContext.Current.CancellationToken);
        return (app, app.GetTestClient());
    }

    private static HttpRequestMessage Post(string path, string? token, string body = "{}")
    {
        var request = new HttpRequestMessage(HttpMethod.Post, path) { Content = new StringContent(body) };
        if (token is not null)
        {
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        }

        return request;
    }

    [Fact]
    public async Task Card_answers_200_with_a_bearer()
    {
        var (app, client) = await StartAsync(moduleOn: true);
        await using (app)
        {
            var response = await client.SendAsync(Post("/company/observatory", "good"), TestContext.Current.CancellationToken);
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            using var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
            Assert.Equal("Usage today", Assert.Single(doc.RootElement.GetProperty("sections").EnumerateArray()).GetProperty("title").GetString());
        }
    }

    [Theory]
    [InlineData(null)]
    [InlineData("wrong")]
    public async Task Card_and_chip_refuse_a_caller_without_a_valid_bearer(string? token)
    {
        var (app, client) = await StartAsync(moduleOn: true);
        await using (app)
        {
            var card = await client.SendAsync(Post("/company/observatory", token), TestContext.Current.CancellationToken);
            var chip = await client.SendAsync(Post("/company/observatory/chip", token, """{"turnId":"known"}"""), TestContext.Current.CancellationToken);
            Assert.Equal(HttpStatusCode.Unauthorized, card.StatusCode);
            Assert.Equal(HttpStatusCode.Unauthorized, chip.StatusCode);
        }
    }

    [Fact]
    public async Task Chip_answers_200_for_a_known_turn_and_404_for_an_unknown_one()
    {
        var (app, client) = await StartAsync(moduleOn: true);
        await using (app)
        {
            var known = await client.SendAsync(Post("/company/observatory/chip", "good", """{"turnId":"known"}"""), TestContext.Current.CancellationToken);
            Assert.Equal(HttpStatusCode.OK, known.StatusCode);
            using var doc = JsonDocument.Parse(await known.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
            Assert.Equal(0.5m, doc.RootElement.GetProperty("costUsd").GetDecimal());

            var unknown = await client.SendAsync(Post("/company/observatory/chip", "good", """{"turnId":"nope"}"""), TestContext.Current.CancellationToken);
            Assert.Equal(HttpStatusCode.NotFound, unknown.StatusCode);
        }
    }

    [Fact]
    public async Task A_switched_off_module_maps_no_routes()
    {
        var (app, client) = await StartAsync(moduleOn: false);
        await using (app)
        {
            var card = await client.SendAsync(Post("/company/observatory", "good"), TestContext.Current.CancellationToken);
            var chip = await client.SendAsync(Post("/company/observatory/chip", "good", """{"turnId":"known"}"""), TestContext.Current.CancellationToken);
            Assert.Equal(HttpStatusCode.NotFound, card.StatusCode);
            Assert.Equal(HttpStatusCode.NotFound, chip.StatusCode);
        }
    }
}
