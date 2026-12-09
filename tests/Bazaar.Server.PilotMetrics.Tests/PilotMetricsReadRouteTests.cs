using System.Net;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Time.Testing;

namespace Bazaar.Server.PilotMetrics.Tests;

/// <summary><c>POST /company/pilot-metrics</c> on a real loopback Kestrel, over the service the module registers.</summary>
public sealed class PilotMetricsReadRouteTests : IAsyncLifetime
{
    private IResult? _refusal;
    private int _guardCalls;
    private WebApplication _app = null!;
    private HttpClient _http = null!;

    public async ValueTask InitializeAsync()
    {
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        builder.Logging.ClearProviders();
        builder.Services.AddSingleton<TimeProvider>(new FakeTimeProvider(Fixture.Now));
        builder.Services.AddSingleton<IVoteFlipSource>(new FakeFlips(MetricReading.Available(new VoteFlipFacts(2, 4, 1))));
        builder.Services.AddSingleton<IGuardTripSource>(new FakeGuards(MetricReading.Available(new GuardTripFacts(6))));
        builder.Services.AddSingleton<IThreadActivitySource>(new FakeThreads(MetricReading.Available(new ThreadFacts(40))));
        builder.Services.AddSingleton<IFakeSuccessSource>(new FakeFakeSuccess(MetricReading.Unavailable<FakeSuccessFacts>("check_runs missing")));
        new PilotMetricsComponent().AddServices(builder.Services, builder.Configuration);

        _app = builder.Build();
        _app.MapCompanyPilotMetrics(_ =>
        {
            _guardCalls++;
            return ValueTask.FromResult(_refusal);
        });
        await _app.StartAsync();
        _http = new HttpClient { BaseAddress = new Uri(_app.Urls.First()) };
    }

    public async ValueTask DisposeAsync()
    {
        _http.Dispose();
        await _app.DisposeAsync();
    }

    private async Task<HttpResponseMessage> Post(string body) =>
        await _http.PostAsync(PilotMetricsReadRoute.Path, new StringContent(body, Encoding.UTF8, "application/json"), TestContext.Current.CancellationToken);

    private static async Task<JsonElement> Json(HttpResponseMessage response) =>
        JsonElement.Parse(await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));

    [Theory]
    [InlineData("")]
    [InlineData("{}")]
    public async Task An_empty_or_empty_object_body_reports_the_default_window(string body)
    {
        using var response = await Post(body);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("application/json", response.Content.Headers.ContentType?.MediaType);
        var json = await Json(response);
        Assert.Equal(Fixture.Now, json.GetProperty("untilUtc").GetDateTimeOffset());
        Assert.Equal(Fixture.Now.AddDays(-14), json.GetProperty("fromUtc").GetDateTimeOffset());
        Assert.Equal(PilotMetricsService.Keys, json.GetProperty("metrics").EnumerateArray().Select(m => m.GetProperty("key").GetString()));
    }

    [Fact]
    public async Task Metrics_carry_exact_values_and_unavailable_metrics_carry_nulls_and_a_reason()
    {
        using var response = await Post("""{"fromUtc":"2026-12-01T00:00:00Z","untilUtc":"2026-12-08T00:00:00Z"}""");

        var json = await Json(response);
        Assert.Equal(new DateTimeOffset(2026, 12, 1, 0, 0, 0, TimeSpan.Zero), json.GetProperty("fromUtc").GetDateTimeOffset());
        var metrics = json.GetProperty("metrics").EnumerateArray().ToDictionary(m => m.GetProperty("key").GetString()!);

        var flip = metrics["vote_flip_rate"];
        Assert.True(flip.GetProperty("available").GetBoolean());
        Assert.Equal(1, flip.GetProperty("numerator").GetInt64());
        Assert.Equal(4, flip.GetProperty("denominator").GetInt64());
        Assert.Equal(0.25, flip.GetProperty("value").GetDouble());
        Assert.Equal(JsonValueKind.Null, flip.GetProperty("unavailableReason").ValueKind);

        Assert.Equal(15.0, metrics["guard_trips_per_100_threads"].GetProperty("value").GetDouble());

        var fake = metrics["fake_success_rate"];
        Assert.False(fake.GetProperty("available").GetBoolean());
        Assert.Equal("check_runs missing", fake.GetProperty("unavailableReason").GetString());
        Assert.Equal(JsonValueKind.Null, fake.GetProperty("numerator").ValueKind);
        Assert.Equal(JsonValueKind.Null, fake.GetProperty("value").ValueKind);

        var tokens = metrics["tokens_per_outcome"];
        Assert.False(tokens.GetProperty("available").GetBoolean());
        Assert.NotEqual(JsonValueKind.Null, tokens.GetProperty("unavailableReason").ValueKind);
    }

    [Theory]
    [InlineData("[]")]
    [InlineData("not json")]
    [InlineData("\"text\"")]
    [InlineData("""{"fromUtc":5}""")]
    [InlineData("""{"fromUtc":"yesterday"}""")]
    [InlineData("""{"untilUtc":{}}""")]
    [InlineData("""{"fromUtc":"2026-12-08T00:00:00Z","untilUtc":"2026-12-01T00:00:00Z"}""")]
    [InlineData("""{"fromUtc":"2026-12-01T00:00:00Z","untilUtc":"2026-12-01T00:00:00Z"}""")]
    [InlineData("""{"fromUtc":"2026-01-01T00:00:00Z","untilUtc":"2026-12-01T00:00:00Z"}""")]
    public async Task A_bad_body_answers_400(string body)
    {
        using var response = await Post(body);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal("bad_request", (await Json(response)).GetProperty("error").GetString());
    }

    [Fact]
    public async Task A_body_over_four_kilobytes_answers_400()
    {
        using var response = await Post("{\"pad\":\"" + new string('x', 5000) + "\"}");

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task A_refused_guard_result_is_returned_as_it_is_and_nothing_is_read()
    {
        _refusal = Results.Text("""{"error":"owner_only"}""", "application/json", statusCode: StatusCodes.Status403Forbidden);

        using var response = await Post("{}");

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Equal(1, _guardCalls);
    }

    [Fact]
    public async Task Other_methods_do_not_reach_the_route()
    {
        using var response = await _http.GetAsync(PilotMetricsReadRoute.Path, TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.MethodNotAllowed, response.StatusCode);
        Assert.Equal(0, _guardCalls);
    }
}
