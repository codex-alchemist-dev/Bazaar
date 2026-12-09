using System.Net;
using System.Text;
using System.Text.Json;
using Bazaar.Contracts.Gateway;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Time.Testing;

namespace Bazaar.Server.Observatory.Tests;

/// <summary>
/// <c>POST /company/observatory</c> and <c>POST /company/observatory/chip</c> on a real loopback Kestrel (doc 23, Client views).
/// The readers are fakes, so the routes are checked against the service the module really registers.
/// </summary>
public sealed class ObservatoryReadRouteTests : IAsyncLifetime
{
    private static readonly DateTimeOffset _now = new(2026, 11, 22, 12, 0, 0, TimeSpan.Zero);

    private readonly FakeUsage _usage = new();
    private IResult? _refusal;
    private int _guardCalls;
    private WebApplication _app = null!;
    private HttpClient _http = null!;

    public async ValueTask InitializeAsync()
    {
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        builder.Logging.ClearProviders();
        builder.Services.AddSingleton<TimeProvider>(new FakeTimeProvider(_now));
        builder.Services.AddSingleton<IUsageReader>(_usage);
        builder.Services.AddSingleton<IUsageCostCalculator>(new FakePrices());
        builder.Services.AddSingleton<ILaneReader>(new FakeLanes());
        new ObservatoryComponent().AddServices(builder.Services, builder.Configuration);

        _app = builder.Build();
        _app.MapCompanyObservatory(_ =>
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

    private async Task<HttpResponseMessage> Post(string path, string body) =>
        await _http.PostAsync(path, new StringContent(body, Encoding.UTF8, "application/json"), TestContext.Current.CancellationToken);

    private static GatewayUsageRecord Row(string turn, string agent = "a1", GatewayIdentity identity = GatewayIdentity.Native, long input = 100, UsageStatus status = UsageStatus.Success, DateTimeOffset? at = null, string model = "haiku") =>
        new(Guid.NewGuid(), at ?? _now, agent, turn, "anthropic", "key1", model, null, identity,
            new GatewayTokenUsage(input, 0, 0, 0, 50, 0), 10, status, null, null, false, null);

    [Fact]
    public async Task Card_answers_sections_for_the_utc_day()
    {
        _usage.Rows =
        [
            Row("t1", "a1", GatewayIdentity.Native, input: 100),
            Row("t2", "a2", GatewayIdentity.Pooled, input: 200, status: UsageStatus.Error),
            Row("old", "a1", at: _now.AddDays(-3)),
        ];

        using var response = await Post(ObservatoryReadRoute.CardPath, "{}");
        var text = await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("application/json", response.Content.Headers.ContentType?.MediaType);

        var card = JsonElement.Parse(text);
        var sections = card.GetProperty("sections").EnumerateArray().ToArray();
        Assert.Equal(["Usage today", "By source", "By agent", "Lanes"], sections.Select(s => s.GetProperty("title").GetString()));

        var today = sections[0].GetProperty("items").EnumerateArray().ToArray();
        Assert.Equal("Calls", today[0].GetProperty("label").GetString());
        Assert.Equal("2", today[0].GetProperty("value").GetString());
        Assert.Equal("Input tokens", today[1].GetProperty("label").GetString());
        Assert.Equal("300", today[1].GetProperty("value").GetString());
        Assert.Equal("Cost (est.)", today[3].GetProperty("label").GetString());
        Assert.Equal("Errors", today[4].GetProperty("label").GetString());

        Assert.Equal(["native", "pooled"], sections[1].GetProperty("items").EnumerateArray().Select(i => i.GetProperty("label").GetString()));
        Assert.Equal(["a1", "a2"], sections[2].GetProperty("items").EnumerateArray().Select(i => i.GetProperty("label").GetString()));
        Assert.Empty(sections[3].GetProperty("items").EnumerateArray());
        Assert.Equal("estimate", card.GetProperty("costBasis").GetString());
        Assert.Equal("no price provenance is available", card.GetProperty("costBasisReason").GetString());
    }

    [Fact]
    public async Task Card_accepts_an_empty_body()
    {
        using var response = await Post(ObservatoryReadRoute.CardPath, string.Empty);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    [Fact]
    public async Task Chip_answers_the_turn_cost_for_a_known_turn()
    {
        _usage.Rows = [Row("t1", input: 100), Row("t1", input: 50)];

        using var response = await Post(ObservatoryReadRoute.ChipPath, """{"turnId":"t1"}""");
        var chip = JsonElement.Parse(await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("t1", chip.GetProperty("turnId").GetString());
        Assert.Equal(2, chip.GetProperty("calls").GetInt32());
        Assert.Equal(250, chip.GetProperty("totalTokens").GetInt64());
        Assert.Equal(0.02m, chip.GetProperty("costUsd").GetDecimal());
        Assert.False(chip.GetProperty("isEstimate").GetBoolean());
        Assert.False(chip.GetProperty("longPrompt").GetBoolean());
        Assert.Equal("estimate", chip.GetProperty("costBasis").GetString());
        Assert.Equal("no price provenance is available", chip.GetProperty("costBasisReason").GetString());
    }

    [Fact]
    public async Task Chip_for_an_unknown_turn_is_404()
    {
        _usage.Rows = [Row("t1")];

        using var response = await Post(ObservatoryReadRoute.ChipPath, """{"turnId":"nope"}""");

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Fact]
    public async Task Chip_with_an_unpriced_row_answers_a_null_cost()
    {
        _usage.Rows = [Row("t1"), Row("t1", model: "mystery")];

        using var response = await Post(ObservatoryReadRoute.ChipPath, """{"turnId":"t1"}""");
        var chip = JsonElement.Parse(await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));

        Assert.Equal(JsonValueKind.Null, chip.GetProperty("costUsd").ValueKind);
    }

    [Theory]
    [InlineData("[]")]
    [InlineData("not json")]
    [InlineData("\"x\"")]
    public async Task Card_body_that_is_not_an_object_is_400(string body)
    {
        using var response = await Post(ObservatoryReadRoute.CardPath, body);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal(0, _usage.Calls);
    }

    [Theory]
    [InlineData("")]
    [InlineData("[]")]
    [InlineData("not json")]
    [InlineData("{}")]
    [InlineData("""{"turnId":5}""")]
    [InlineData("""{"turnId":"   "}""")]
    [InlineData("""{"turnId":null}""")]
    public async Task Chip_body_without_a_turn_id_is_400(string body)
    {
        using var response = await Post(ObservatoryReadRoute.ChipPath, body);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal(0, _usage.Calls);
    }

    [Fact]
    public async Task Guard_refusal_is_returned_and_nothing_is_read()
    {
        _refusal = Results.StatusCode(StatusCodes.Status401Unauthorized);

        using var card = await Post(ObservatoryReadRoute.CardPath, "{}");
        using var chip = await Post(ObservatoryReadRoute.ChipPath, """{"turnId":"t1"}""");

        Assert.Equal(HttpStatusCode.Unauthorized, card.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, chip.StatusCode);
        Assert.Equal(2, _guardCalls);
        Assert.Equal(0, _usage.Calls);
    }

    [Fact]
    public async Task Get_has_no_route()
    {
        using var response = await _http.GetAsync(ObservatoryReadRoute.CardPath, TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.MethodNotAllowed, response.StatusCode);
    }

    private sealed class FakeUsage : IUsageReader
    {
        public IReadOnlyList<GatewayUsageRecord> Rows { get; set; } = [];

        public int Calls { get; private set; }

        public ValueTask<IReadOnlyList<GatewayUsageRecord>> ReadRangeAsync(DateTimeOffset start, DateTimeOffset until, CancellationToken ct)
        {
            Calls++;
            return ValueTask.FromResult<IReadOnlyList<GatewayUsageRecord>>([.. Rows.Where(r => r.Timestamp >= start && r.Timestamp < until)]);
        }

        public ValueTask<IReadOnlyList<GatewayUsageRecord>> ReadTurnAsync(string turnId, CancellationToken ct)
        {
            Calls++;
            return ValueTask.FromResult<IReadOnlyList<GatewayUsageRecord>>([.. Rows.Where(r => r.TurnId == turnId)]);
        }
    }

    /// <summary>Prices every call at 0.01, except the model named "mystery", which has no price.</summary>
    private sealed class FakePrices : IUsageCostCalculator
    {
        public decimal? Price(GatewayUsageRecord record) => record.ModelId == "mystery" ? null : 0.01m;
    }

    private sealed class FakeLanes : ILaneReader
    {
        public ValueTask<IReadOnlyList<LaneSnapshot>> ReadAsync(CancellationToken ct) => ValueTask.FromResult<IReadOnlyList<LaneSnapshot>>([]);
    }
}
