using System.Net;
using System.Text;
using System.Text.Json;
using Bazaar.Server.Observatory;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Time.Testing;
using static Bazaar.Server.WorkLife.Reports.Tests.Fixtures;

namespace Bazaar.Server.WorkLife.Reports.Tests;

/// <summary><c>POST /company/work-life/shift-cost</c> on a real loopback Kestrel, with the module registered as it is in the host.</summary>
public sealed class ShiftCostRouteTests : IAsyncLifetime
{
    private static readonly DateTimeOffset _now = new(2026, 12, 9, 12, 0, 0, TimeSpan.Zero);
    private IResult? _refusal;
    private int _guardCalls;
    private WebApplication _app = null!;
    private HttpClient _http = null!;

    public ValueTask InitializeAsync() => StartAsync(withUsage: true);

    private async ValueTask StartAsync(bool withUsage)
    {
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        builder.Logging.ClearProviders();
        builder.Services.AddSingleton<TimeProvider>(new FakeTimeProvider(_now));
        if (withUsage)
        {
            builder.Services.AddSingleton<IUsageHourReader>(new FakeHours(Row(AgentA, Utc(2026, 12, 8, 10), 2000)));
            builder.Services.AddSingleton<IUsageCostCalculator>(new FakePrices());
            builder.Services.AddSingleton<Bazaar.Server.WorkLife.Scheduler.Abstractions.IAgentScheduleSource>(
                new FakeSchedules(Entry(AgentA, "UTC", """[{"days":"Mon-Fri","start":"09:00","end":"17:00"}]""")));
        }

        new WorkLifeReportsComponent().AddServices(builder.Services, builder.Configuration);
        _app = builder.Build();
        _app.MapShiftCostReport(_ =>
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
        await _http.PostAsync(ShiftCostRoute.Path, new StringContent(body, Encoding.UTF8, "application/json"), TestContext.Current.CancellationToken);

    [Fact]
    public async Task An_empty_body_uses_the_default_window_and_answers_the_report()
    {
        var response = await Post(string.Empty);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
        var root = json.RootElement;
        Assert.Equal("estimate", root.GetProperty("costBasis").GetString());
        Assert.Equal("no price provenance is available", root.GetProperty("costBasisReason").GetString());
        Assert.Equal(_now.AddDays(-14).ToUnixTimeSeconds(), root.GetProperty("fromUtc").GetDateTimeOffset().ToUnixTimeSeconds());
        Assert.Equal(2m, root.GetProperty("totals").GetProperty("inShift").GetProperty("costUsd").GetDecimal());
        Assert.Equal(JsonValueKind.Null, root.GetProperty("comparison").ValueKind);
        Assert.Equal(JsonValueKind.Null, root.GetProperty("totals").GetProperty("costPerAcceptedItem").GetProperty("value").ValueKind);
        Assert.Equal(1, _guardCalls);
    }

    [Theory]
    [InlineData("[]")]
    [InlineData("{not json")]
    [InlineData("\"text\"")]
    [InlineData("""{"fromUtc":"yesterday"}""")]
    [InlineData("""{"fromUtc":5}""")]
    [InlineData("""{"fromUtc":"2026-12-08T00:00:00Z","untilUtc":"2026-12-08T00:00:00Z"}""")]
    [InlineData("""{"fromUtc":"2026-12-09T00:00:00Z","untilUtc":"2026-12-08T00:00:00Z"}""")]
    [InlineData("""{"fromUtc":"2020-01-01T00:00:00Z","untilUtc":"2026-12-08T00:00:00Z"}""")]
    [InlineData("""{"agentIds":"a1"}""")]
    [InlineData("""{"agentIds":[""]}""")]
    [InlineData("""{"agentIds":[1]}""")]
    [InlineData("""{"arms":[{"label":"a","agentIds":["x"]}]}""")]
    [InlineData("""{"arms":[{"label":"a","agentIds":["x"]},{"label":"","agentIds":["y"]}]}""")]
    [InlineData("""{"arms":[{"label":"a","agentIds":["x"]},{"label":"b","agentIds":[]}]}""")]
    [InlineData("""{"arms":[{"label":"a","agentIds":["x"]},{"label":"b","agentIds":["X"]}]}""")]
    [InlineData("""{"arms":"two"}""")]
    public async Task A_bad_body_answers_400(string body)
    {
        var response = await Post(body);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task A_body_over_the_limit_answers_400()
    {
        var response = await Post("{\"agentIds\":[\"" + new string('a', 70_000) + "\"]}");

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task Two_arms_answer_a_comparison()
    {
        var body = $$"""{"fromUtc":"2026-12-08T00:00:00Z","untilUtc":"2026-12-09T00:00:00Z","arms":[{"label":"a","agentIds":["{{AgentA:D}}"]},{"label":"b","agentIds":["{{AgentB:D}}"]}]}""";
        var response = await Post(body);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
        var comparison = json.RootElement.GetProperty("comparison");
        Assert.Equal("inconclusive", comparison.GetProperty("verdict").GetString());
        Assert.Equal(20, comparison.GetProperty("costBarPct").GetInt32());
        Assert.Equal(2, json.RootElement.GetProperty("arms").GetArrayLength());
    }

    [Fact]
    public async Task A_guard_refusal_is_returned_and_the_report_does_not_run()
    {
        _refusal = Results.Text("""{"error":"unauthorized"}""", "application/json", statusCode: StatusCodes.Status401Unauthorized);

        var response = await Post("{}");

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task Without_a_usage_hour_reader_the_route_answers_503()
    {
        await DisposeAsync();
        await StartAsync(withUsage: false);

        var response = await Post("{}");

        Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
    }

    [Fact]
    public void Options_read_from_configuration_and_reject_bad_values()
    {
        var good = ShiftCostReportOptions.Read(new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Bazaar:WorkLifeReports:DefaultWindowDays"] = "7",
        }).Build());
        Assert.Equal(7, good.DefaultWindowDays);
        Assert.Equal(14, ShiftCostReportOptions.Read(new ConfigurationBuilder().Build()).DefaultWindowDays);

        Assert.Throws<InvalidOperationException>(() => ShiftCostReportOptions.Read(new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Bazaar:WorkLifeReports:GuardrailTolerancePct"] = "101",
        }).Build()));
    }
}
