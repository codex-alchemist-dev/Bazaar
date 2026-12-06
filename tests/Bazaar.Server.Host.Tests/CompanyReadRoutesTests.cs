using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using Bazaar.Contracts.Gc;
using Bazaar.Http.RateLimiting;
using Bazaar.Server.Agents.Data;
using Bazaar.Server.Calendar;
using Bazaar.Server.Company.Http;
using Bazaar.Server.Gc.Read;
using Bazaar.Server.Http.Auth;
using Bazaar.Server.Interrupts;
using Bazaar.Server.Observatory;
using Bazaar.Server.Org;
using Bazaar.Server.Settings;
using Bazaar.Server.Wire.Connection;
using Cdax.Settings;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Bazaar.Server.Host.Tests;

public sealed class CompanyReadRoutesTests
{
    private sealed class OneToken : IConnectionAuthenticator
    {
        public ValueTask<AuthResult> AuthenticateAsync(HelloCredential? credential, DeviceInfo device, CancellationToken cancellationToken) =>
            ValueTask.FromResult(credential?.Value switch
            {
                "good" => AuthResult.Success(new PrincipalRef(Guid.NewGuid(), "human")),
                "owner" => AuthResult.Success(new PrincipalRef(Guid.NewGuid(), "owner")),
                "alice" => AuthResult.Success(new PrincipalRef(OneFrame.AgentId, "agent")),
                _ => AuthResult.Fail("unknown"),
            });
    }

    private sealed class EmptyRelations : IOrgRelationReader
    {
        public Task<IReadOnlyList<OrgRelation>> ListAllAsync(bool includeEnded, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<OrgRelation>>([]);
    }

    private sealed class OneFrame : IInterruptStackReader
    {
        public static readonly Guid AgentId = Guid.Parse("00000000-0000-7000-8000-0000000000a1");

        public Task<IReadOnlyList<InterruptFrame>> ListLiveFramesAsync(CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<InterruptFrame>>(
                [new InterruptFrame(Guid.NewGuid(), AgentId, null, InterruptSource.Owner, "look at this", Guid.NewGuid(), InterruptFrameState.Active, DateTimeOffset.UnixEpoch, null, 1)]);
    }

    /// <summary>Counts pushes and pops so a refused write is seen to reach nothing.</summary>
    private sealed class CountingStack : IInterruptStackService
    {
        public int Calls;

        public Task<InterruptFrame> PushAsync(
            Guid agentId, Guid authorId, InterruptSource source, string reason, Guid gcId, DateTimeOffset? ttlAt = null, bool emergency = false,
            CancellationToken ct = default)
        {
            Calls++;
            return Task.FromResult(new InterruptFrame(Guid.NewGuid(), agentId, null, source, reason, gcId, InterruptFrameState.Active, DateTimeOffset.UnixEpoch, ttlAt, 1, emergency));
        }

        public Task<InterruptFrame?> PopAsync(Guid agentId, Guid frameId, CancellationToken ct = default)
        {
            Calls++;
            return Task.FromResult<InterruptFrame?>(null);
        }

        public Task<IReadOnlyList<InterruptFrame>> GetStackAsync(Guid agentId, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<InterruptFrame>>([]);
    }

    private sealed class OneAgent : IAgentDirectoryReader
    {
        public Task<IReadOnlyList<AgentListing>> ListActiveAgentsAsync(CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<AgentListing>>([new AgentListing(OneFrame.AgentId, "Alice")]);
    }

    private sealed class EmptyCalendar : ICalendarService
    {
        public Task<CalendarResult> CreateAsync(CalendarDraft draft, CalendarActor actor, Guid noticeGcId, CancellationToken ct = default) => throw new NotSupportedException();

        public Task<CalendarResult> UpdateAsync(Guid id, long expectedVersion, CalendarDraft draft, CalendarActor actor, Guid noticeGcId, CancellationToken ct = default) => throw new NotSupportedException();

        public Task<CalendarResult> ConfirmAsync(Guid id, long expectedVersion, CalendarActor actor, Guid noticeGcId, CancellationToken ct = default) => throw new NotSupportedException();

        public Task<CalendarResult> CancelAsync(Guid id, long expectedVersion, CalendarActor actor, Guid noticeGcId, CancellationToken ct = default) => throw new NotSupportedException();

        public Task<CalendarEventRecord?> GetAsync(Guid id, CancellationToken ct = default) => Task.FromResult<CalendarEventRecord?>(null);

        public Task<IReadOnlyList<CalendarEventRecord>> ListOverlappingAsync(DateTimeOffset from, DateTimeOffset until, Guid? agentId, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<CalendarEventRecord>>([]);

        public ValueTask<string?> OpenTitleAsync(CalendarEventRecord record, CancellationToken ct = default) => ValueTask.FromResult<string?>(null);
    }

    /// <summary>Counts calendar writes so a refused write is seen to reach nothing; an accepted one answers as applied.</summary>
    private sealed class CountingCalendarWrites : ICalendarService
    {
        public int Writes;

        public Task<CalendarResult> CreateAsync(CalendarDraft draft, CalendarActor actor, Guid noticeGcId, CancellationToken ct = default)
        {
            Writes++;
            return Task.FromResult(new CalendarResult(CalendarOutcome.Applied, new CalendarEventRecord
            {
                Id = Guid.NewGuid(),
                Kind = draft.Kind,
                TitleKeyId = Guid.Empty,
                TitleCiphertext = [],
                StartsAt = draft.StartsAt,
                EndsAt = draft.EndsAt,
                AllDay = draft.AllDay,
                Tz = draft.Tz,
                AffectsAvailability = false,
                Status = CalendarStatus.Confirmed,
                Version = 1,
            }));
        }

        public Task<CalendarResult> UpdateAsync(Guid id, long expectedVersion, CalendarDraft draft, CalendarActor actor, Guid noticeGcId, CancellationToken ct = default) => throw new NotSupportedException();

        public Task<CalendarResult> ConfirmAsync(Guid id, long expectedVersion, CalendarActor actor, Guid noticeGcId, CancellationToken ct = default) => throw new NotSupportedException();

        public Task<CalendarResult> CancelAsync(Guid id, long expectedVersion, CalendarActor actor, Guid noticeGcId, CancellationToken ct = default) => throw new NotSupportedException();

        public Task<CalendarEventRecord?> GetAsync(Guid id, CancellationToken ct = default) => throw new NotSupportedException();

        public Task<IReadOnlyList<CalendarEventRecord>> ListOverlappingAsync(DateTimeOffset from, DateTimeOffset until, Guid? agentId, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<CalendarEventRecord>>([]);

        public ValueTask<string?> OpenTitleAsync(CalendarEventRecord record, CancellationToken ct = default) => ValueTask.FromResult<string?>(null);
    }

    /// <summary>Knows every GC, so the write route's notice check passes in these host tests.</summary>
    private sealed class AnyGc : IGcLogReader
    {
        public Task<long> GetHeadSeqAsync(Guid gcId, CancellationToken ct) => Task.FromResult(0L);

        public IAsyncEnumerable<GcEvent> ReadAsync(Guid gcId, long afterSeq, int limit, GcPrincipal viewer, CancellationToken ct) => throw new NotSupportedException();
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

    /// <summary>Serves the setting as "agent" so the test can see the host's setting wiring reach the response.</summary>
    private sealed class AgentTimezoneSettings : ISettingStore
    {
        public Task<T> GetAsync<T>(SettingKey<T> key, string scopeId = "", CancellationToken cancellationToken = default) =>
            Task.FromResult(ReferenceEquals(key, CalendarSettings.DisplayTimezoneKey) ? (T)(object)DisplayTimezone.Agent : key.Default);

        public Task<SettingWriteResult> SetAsync<T>(SettingKey<T> key, T value, SettingActor actor, string scopeId = "", CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public Task<SettingWriteResult> SetJsonAsync(string key, JsonElement value, SettingActor actor, string scopeId = "", CancellationToken cancellationToken = default) => throw new NotSupportedException();
    }

    private static async Task<(WebApplication App, HttpClient Client)> StartAsync(CountingStack? stack = null, ICalendarService? calendar = null)
    {
        var builder = WebApplication.CreateSlimBuilder();
        builder.WebHost.UseTestServer();
        builder.Services.AddBazaarWire(builder.Configuration);
        builder.Services.AddBazaarHttpRateLimiting(builder.Configuration);
        builder.Services.AddSingleton<Bazaar.Server.Http.Auth.IHttpCallerAuthenticator, Bazaar.Server.Http.Auth.HttpCallerAuthenticator>();
        builder.Services.AddSingleton<IAgentDirectoryReader, OneAgent>();
        builder.Services.AddBazaarCompanyReadOptions();
        builder.Services.AddSingleton<IConnectionAuthenticator, OneToken>();
        builder.Services.AddSingleton<IOrgRelationReader, EmptyRelations>();
        builder.Services.AddSingleton<ICalendarService>(calendar ?? new EmptyCalendar());
        builder.Services.AddSingleton<IGcLogReader, AnyGc>();
        builder.Services.AddSingleton<IInterruptStackReader, OneFrame>();
        builder.Services.AddSingleton<IInterruptStackService>(stack ?? new CountingStack());
        builder.Services.AddSingleton<ISettingStore, AgentTimezoneSettings>();
        builder.Services.AddSingleton<IObservatoryService, FixedObservatory>();
        var app = builder.Build();
        app.MapBazaarCompanyReadRoutes();
        await app.StartAsync(TestContext.Current.CancellationToken);
        return (app, app.GetTestClient());
    }

    private static HttpRequestMessage Post(string path, string? token)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, path) { Content = new StringContent("{}") };
        if (token is not null)
        {
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        }

        return request;
    }

    [Theory]
    [InlineData("/company/org")]
    [InlineData("/company/calendar")]
    [InlineData("/company/interrupts")]
    [InlineData("/company/observatory")]
    [InlineData("/company/observatory/chip")]
    public async Task Routes_answer_401_without_a_bearer_and_with_a_bad_one(string path)
    {
        var (app, client) = await StartAsync();
        await using (app)
        {
            var none = await client.SendAsync(Post(path, null), TestContext.Current.CancellationToken);
            Assert.Equal(HttpStatusCode.Unauthorized, none.StatusCode);

            var bad = await client.SendAsync(Post(path, "bad"), TestContext.Current.CancellationToken);
            Assert.Equal(HttpStatusCode.Unauthorized, bad.StatusCode);
        }
    }

    [Fact]
    public async Task Org_route_answers_200_with_a_bearer()
    {
        var (app, client) = await StartAsync();
        await using (app)
        {
            var response = await client.SendAsync(Post("/company/org", "good"), TestContext.Current.CancellationToken);
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            using var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
            Assert.Equal(0, doc.RootElement.GetProperty("edges").GetArrayLength());
        }
    }

    [Theory]
    [InlineData("/company/org/loans")]
    [InlineData("/company/org/relations/reports-to")]
    public async Task Org_write_routes_answer_401_without_a_bearer(string path)
    {
        var (app, client) = await StartAsync();
        await using (app)
        {
            var none = await client.SendAsync(PostBody(path, null, "{}"), TestContext.Current.CancellationToken);
            Assert.Equal(HttpStatusCode.Unauthorized, none.StatusCode);
        }
    }

    [Theory]
    [InlineData("good")]
    [InlineData("alice")]
    public async Task Org_write_routes_refuse_a_non_owner_with_403_before_reading_the_body(string token)
    {
        var (app, client) = await StartAsync();
        await using (app)
        {
            var response = await client.SendAsync(PostBody("/company/org/relations/reports-to", token, "not json"), TestContext.Current.CancellationToken);
            Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        }
    }

    [Fact]
    public async Task Org_write_route_passes_the_owner_through_to_the_module_which_checks_the_body()
    {
        var (app, client) = await StartAsync();
        await using (app)
        {
            var response = await client.SendAsync(PostBody("/company/org/relations/reports-to", "owner", "{}"), TestContext.Current.CancellationToken);
            Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        }
    }

    [Fact]
    public async Task Observatory_card_answers_200_with_a_bearer()
    {
        var (app, client) = await StartAsync();
        await using (app)
        {
            var response = await client.SendAsync(Post("/company/observatory", "good"), TestContext.Current.CancellationToken);
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            using var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
            Assert.Equal("Usage today", Assert.Single(doc.RootElement.GetProperty("sections").EnumerateArray()).GetProperty("title").GetString());
        }
    }

    [Fact]
    public async Task Observatory_chip_answers_200_for_a_known_turn_and_404_for_an_unknown_one()
    {
        var (app, client) = await StartAsync();
        await using (app)
        {
            var known = await client.SendAsync(PostBody("/company/observatory/chip", "good", """{"turnId":"known"}"""), TestContext.Current.CancellationToken);
            Assert.Equal(HttpStatusCode.OK, known.StatusCode);
            using var doc = JsonDocument.Parse(await known.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
            Assert.Equal(0.5m, doc.RootElement.GetProperty("costUsd").GetDecimal());

            var unknown = await client.SendAsync(PostBody("/company/observatory/chip", "good", """{"turnId":"nope"}"""), TestContext.Current.CancellationToken);
            Assert.Equal(HttpStatusCode.NotFound, unknown.StatusCode);
        }
    }

    [Fact]
    public async Task Interrupts_route_answers_200_with_a_bearer()
    {
        var (app, client) = await StartAsync();
        await using (app)
        {
            var response = await client.SendAsync(Post("/company/interrupts", "good"), TestContext.Current.CancellationToken);
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            using var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
            var agent = Assert.Single(doc.RootElement.GetProperty("agents").EnumerateArray());
            Assert.Equal(OneFrame.AgentId.ToString(), agent.GetProperty("agentId").GetString());
            Assert.Equal("Alice", agent.GetProperty("name").GetString());
            Assert.Equal("owner", Assert.Single(agent.GetProperty("frames").EnumerateArray()).GetProperty("source").GetString());
        }
    }

    [Theory]
    [InlineData("good", "(private)")]
    [InlineData("owner", "look at this")]
    [InlineData("alice", "look at this")]
    public async Task Interrupts_route_opens_reasons_only_for_the_owner_and_the_agent_itself(string token, string expected)
    {
        var (app, client) = await StartAsync();
        await using (app)
        {
            var response = await client.SendAsync(Post("/company/interrupts", token), TestContext.Current.CancellationToken);
            using var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
            var frame = doc.RootElement.GetProperty("agents")[0].GetProperty("frames")[0];
            Assert.Equal(expected, frame.GetProperty("reason").GetString());
        }
    }

    private static HttpRequestMessage PostBody(string path, string? token, string body)
    {
        var request = Post(path, token);
        request.Content = new StringContent(body, System.Text.Encoding.UTF8, "application/json");
        return request;
    }

    private static readonly string _pushBody =
        $$"""{"agentId":"{{OneFrame.AgentId}}","gcId":"00000000-0000-7000-8000-0000000000c3","reason":"build is red"}""";

    [Theory]
    [InlineData("/company/interrupts/push")]
    [InlineData("/company/interrupts/pop")]
    public async Task Interrupt_write_routes_answer_401_without_a_bearer(string path)
    {
        var stack = new CountingStack();
        var (app, client) = await StartAsync(stack);
        await using (app)
        {
            var response = await client.SendAsync(PostBody(path, null, _pushBody), TestContext.Current.CancellationToken);
            Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
            Assert.Equal(0, stack.Calls);
        }
    }

    [Theory]
    [InlineData("good", "/company/interrupts/push")]
    [InlineData("alice", "/company/interrupts/push")]
    [InlineData("good", "/company/interrupts/pop")]
    [InlineData("alice", "/company/interrupts/pop")]
    public async Task Interrupt_write_routes_answer_403_to_a_non_owner(string token, string path)
    {
        var stack = new CountingStack();
        var (app, client) = await StartAsync(stack);
        await using (app)
        {
            var response = await client.SendAsync(PostBody(path, token, _pushBody), TestContext.Current.CancellationToken);
            Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
            Assert.Equal(0, stack.Calls);
        }
    }

    [Fact]
    public async Task Interrupt_push_answers_200_to_the_owner()
    {
        var stack = new CountingStack();
        var (app, client) = await StartAsync(stack);
        await using (app)
        {
            var response = await client.SendAsync(PostBody("/company/interrupts/push", "owner", _pushBody), TestContext.Current.CancellationToken);
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            Assert.Equal(1, stack.Calls);
        }
    }

    private static readonly string _createBody =
        $$"""{"kind":"release","title":"v1.0 cut","startsAt":"2026-11-02T00:00:00Z","endsAt":"2026-11-03T00:00:00Z","tz":"UTC","noticeGcId":"00000000-0000-7000-8000-0000000000c3"}""";

    [Theory]
    [InlineData("/company/calendar/events")]
    [InlineData("/company/calendar/events/00000000-0000-7000-8000-0000000000e1/update")]
    [InlineData("/company/calendar/events/00000000-0000-7000-8000-0000000000e1/confirm")]
    [InlineData("/company/calendar/events/00000000-0000-7000-8000-0000000000e1/cancel")]
    public async Task Calendar_write_routes_answer_401_without_a_bearer(string path)
    {
        var calendar = new CountingCalendarWrites();
        var (app, client) = await StartAsync(calendar: calendar);
        await using (app)
        {
            var response = await client.SendAsync(PostBody(path, null, _createBody), TestContext.Current.CancellationToken);
            Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
            Assert.Equal(0, calendar.Writes);
        }
    }

    [Theory]
    [InlineData("good")]
    [InlineData("alice")]
    public async Task Calendar_create_answers_403_to_a_non_owner(string token)
    {
        var calendar = new CountingCalendarWrites();
        var (app, client) = await StartAsync(calendar: calendar);
        await using (app)
        {
            var response = await client.SendAsync(PostBody("/company/calendar/events", token, _createBody), TestContext.Current.CancellationToken);
            Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
            Assert.Equal(0, calendar.Writes);
        }
    }

    [Fact]
    public async Task Calendar_create_answers_201_to_the_owner()
    {
        var calendar = new CountingCalendarWrites();
        var (app, client) = await StartAsync(calendar: calendar);
        await using (app)
        {
            var response = await client.SendAsync(PostBody("/company/calendar/events", "owner", _createBody), TestContext.Current.CancellationToken);
            Assert.Equal(HttpStatusCode.Created, response.StatusCode);
            Assert.Equal(1, calendar.Writes);
        }
    }

    [Fact]
    public async Task Calendar_route_answers_200_with_a_bearer_and_the_configured_timezone_mode()
    {
        var (app, client) = await StartAsync();
        await using (app)
        {
            var response = await client.SendAsync(Post("/company/calendar", "good"), TestContext.Current.CancellationToken);
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            using var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
            Assert.Equal("agent", doc.RootElement.GetProperty("displayTimezone").GetString());
        }
    }
}
