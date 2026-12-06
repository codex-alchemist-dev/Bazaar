using System.Net;
using System.Text;
using System.Text.Json;
using Bazaar.Contracts.Gc;
using Bazaar.Server.Gc;
using Bazaar.Server.Gc.Read;
using Bazaar.Server.Gc.Write;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Time.Testing;

namespace Bazaar.Server.Calendar.Tests;

/// <summary>
/// The owner's calendar write routes on a loopback Kestrel (docs/design/24 section 4). The real <see cref="CalendarService"/> runs
/// over an in-memory event store, a recording GC writer and a GC existence fake, so the routes are tested without PostgreSQL.
/// </summary>
public sealed class CalendarWriteRouteTests
{
    private static readonly Guid _owner = Guid.Parse("00000000-0000-7000-8000-0000000000b1");
    private static readonly DateTimeOffset _now = new(2026, 10, 29, 9, 0, 0, TimeSpan.Zero);

    /// <summary>Keeps rows in memory. Each write runs under one lock, which is enough for these single-request tests.</summary>
    private sealed class MemoryEvents : ICalendarEventStore
    {
        private readonly Dictionary<Guid, CalendarEventRecord> _rows = [];

        public int Count => _rows.Count;

        public Task<CalendarEventRecord?> GetAsync(Guid id, CancellationToken ct) => Task.FromResult(_rows.GetValueOrDefault(id));

        public Task<IReadOnlyList<CalendarEventRecord>> ListOverlappingAsync(DateTimeOffset from, DateTimeOffset until, Guid? agentId, CancellationToken ct) =>
            Task.FromResult<IReadOnlyList<CalendarEventRecord>>(
                _rows.Values.Where(r => r.StartsAt < until && r.EndsAt > from && (agentId is null || r.AgentId == agentId)).ToList());

        public async Task<T> WriteAsync<T>(Func<ICalendarEventWrite, Task<T>> work, CancellationToken ct) => await work(new Write(this));

        private sealed class Write(MemoryEvents store) : ICalendarEventWrite
        {
            public Task<CalendarEventRecord?> GetForUpdateAsync(Guid id, CancellationToken ct) => Task.FromResult(store._rows.GetValueOrDefault(id));

            public Task InsertAsync(CalendarEventRecord record, CancellationToken ct)
            {
                store._rows.Add(record.Id, record);
                return Task.CompletedTask;
            }

            public Task<bool> UpdateAsync(CalendarEventRecord record, long expectedVersion, CancellationToken ct)
            {
                if (!store._rows.TryGetValue(record.Id, out var stored) || stored.Version != expectedVersion)
                {
                    return Task.FromResult(false);
                }

                store._rows[record.Id] = record;
                return Task.FromResult(true);
            }
        }
    }

    /// <summary>Records every GC line the service appends. A repeat of a client message id is not expected in these tests.</summary>
    private sealed class RecordingGcWriter : IGcLogWriter
    {
        public List<AppendRequest> Lines { get; } = [];

        public Task<AppendResult> AppendAsync(AppendRequest request, CancellationToken ct)
        {
            Lines.Add(request);
            return Task.FromResult(new AppendResult(request.GcId, Lines.Count, Guid.NewGuid(), Duplicate: false, _now));
        }

        public Task<IReadOnlyList<AppendResult>> AppendManyAsync(IReadOnlyList<AppendRequest> requests, CancellationToken ct) => throw new NotSupportedException();
    }

    /// <summary>Knows only the GCs it was given. It answers the existence check the notice GC needs; it does not model GC access.</summary>
    private sealed class KnownGcs(IEnumerable<Guid> gcs) : IGcLogReader
    {
        private readonly HashSet<Guid> _gcs = [.. gcs];

        public Task<long> GetHeadSeqAsync(Guid gcId, CancellationToken ct) =>
            _gcs.Contains(gcId) ? Task.FromResult(0L) : throw new GcNotFoundException(gcId);

        public IAsyncEnumerable<GcEvent> ReadAsync(Guid gcId, long afterSeq, int limit, GcPrincipal viewer, CancellationToken ct) =>
            throw new NotSupportedException();
    }

    /// <summary>A running host with the write routes mapped, and the parts a test inspects.</summary>
    private sealed class WriteServer(WebApplication app, HttpClient client, MemoryEvents events, RecordingGcWriter gcWriter) : IAsyncDisposable
    {
        public HttpClient Client { get; } = client;

        public MemoryEvents Events { get; } = events;

        public RecordingGcWriter GcWriter { get; } = gcWriter;

        public async ValueTask DisposeAsync()
        {
            Client.Dispose();
            await app.DisposeAsync();
        }
    }

    private static async Task<WriteServer> StartAsync(Guid gc, CalendarViewer? viewer)
    {
        var time = new FakeTimeProvider(_now);
        var events = new MemoryEvents();
        var gcWriter = new RecordingGcWriter();
        var service = new CalendarService(events, new ReversingBodyCodec(), gcWriter);

        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        builder.Logging.ClearProviders();
        builder.Services.AddSingleton<ICalendarService>(service);
        builder.Services.AddSingleton<IGcLogReader>(new KnownGcs([gc]));
        builder.Services.AddSingleton<TimeProvider>(time);
        if (viewer is not null)
            builder.Services.AddSingleton(viewer);

        var app = builder.Build();
        app.MapCompanyCalendarWrites(_ => ValueTask.FromResult<IResult?>(null));
        await app.StartAsync(TestContext.Current.CancellationToken);
        return new WriteServer(app, new HttpClient { BaseAddress = new Uri(app.Urls.First()) }, events, gcWriter);
    }

    private static CalendarViewer Owner => new(_owner, IsCompanyOwner: true);

    private static async Task<HttpResponseMessage> PostJson(HttpClient client, string path, string body) =>
        await client.PostAsync(path, new StringContent(body, Encoding.UTF8, "application/json"), TestContext.Current.CancellationToken);

    private static string Release(Guid gc, string title = "v1.0 cut") =>
        $$"""{"kind":"release","title":"{{title}}","startsAt":"2026-11-02T00:00:00Z","endsAt":"2026-11-03T00:00:00Z","tz":"UTC","noticeGcId":"{{gc}}"}""";

    private static async Task<JsonElement> ReadJsonAsync(HttpResponseMessage response)
    {
        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
        return document.RootElement.Clone();
    }

    private static Guid EventId(JsonElement answer) => Guid.Parse(answer.GetProperty("event").GetProperty("id").GetString()!);

    private static DateTimeOffset Utc(int month, int day) => new(2026, month, day, 0, 0, 0, TimeSpan.Zero);

    /// <summary>The GC lines the service appended for one event, as (change, version).</summary>
    private static List<(string Change, long Version)> LinesFor(RecordingGcWriter writer, Guid id)
    {
        var prefix = $"calendar:{id:D}:";
        return writer.Lines
            .Where(l => l.ClientMsgId.StartsWith(prefix, StringComparison.Ordinal))
            .Select(l =>
            {
                var parts = l.ClientMsgId[prefix.Length..].Split(':');
                return (parts[1], long.Parse(parts[0], System.Globalization.CultureInfo.InvariantCulture));
            })
            .ToList();
    }

    [Fact]
    public async Task Create_answers_201_and_the_event_reads_back_from_the_service()
    {
        var gc = Guid.CreateVersion7();
        await using var server = await StartAsync(gc, Owner);

        using var response = await PostJson(server.Client, CalendarWriteRoute.CreatePath, Release(gc));

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var answer = await ReadJsonAsync(response);
        Assert.Equal("applied", answer.GetProperty("outcome").GetString());
        Assert.Equal(JsonValueKind.Null, answer.GetProperty("reason").ValueKind);
        var evt = answer.GetProperty("event");
        Assert.Equal("v1.0 cut", evt.GetProperty("title").GetString());
        Assert.Equal("release", evt.GetProperty("kind").GetString());
        Assert.Equal("confirmed", evt.GetProperty("status").GetString());
        Assert.Equal(1, evt.GetProperty("version").GetInt64());

        var stored = await server.Events.GetAsync(EventId(answer), TestContext.Current.CancellationToken);
        Assert.NotNull(stored);
        Assert.Equal(CalendarStatus.Confirmed, stored.Status);
        Assert.Equal(("created", 1L), Assert.Single(LinesFor(server.GcWriter, stored.Id)));
        Assert.Equal(gc, server.GcWriter.Lines.Single().GcId);
    }

    [Fact]
    public async Task Create_keeps_the_title_sealed_in_the_store()
    {
        var gc = Guid.CreateVersion7();
        await using var server = await StartAsync(gc, Owner);

        var answer = await ReadJsonAsync(await PostJson(server.Client, CalendarWriteRoute.CreatePath, Release(gc, "Quarterly review")));

        var stored = await server.Events.GetAsync(EventId(answer), TestContext.Current.CancellationToken);
        Assert.NotEqual(Encoding.UTF8.GetBytes("Quarterly review"), stored!.TitleCiphertext);
        Assert.DoesNotContain("Quarterly review", server.GcWriter.Lines.Single().PayloadJson ?? string.Empty, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Update_with_a_stale_version_is_409_and_changes_nothing()
    {
        var gc = Guid.CreateVersion7();
        await using var server = await StartAsync(gc, Owner);
        var id = EventId(await ReadJsonAsync(await PostJson(server.Client, CalendarWriteRoute.CreatePath, Release(gc))));

        var body = $$"""{"expectedVersion":99,"kind":"release","title":"Stale","startsAt":"2026-11-02T00:00:00Z","endsAt":"2026-11-03T00:00:00Z","tz":"UTC","noticeGcId":"{{gc}}"}""";
        using var response = await PostJson(server.Client, $"/company/calendar/events/{id}/update", body);

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        var answer = await ReadJsonAsync(response);
        Assert.Equal("conflict", answer.GetProperty("outcome").GetString());
        Assert.Equal(1, answer.GetProperty("event").GetProperty("version").GetInt64());
        Assert.Equal("v1.0 cut", answer.GetProperty("event").GetProperty("title").GetString());
        Assert.Equal(1L, (await server.Events.GetAsync(id, TestContext.Current.CancellationToken))!.Version);
        Assert.Single(LinesFor(server.GcWriter, id));
    }

    [Fact]
    public async Task Update_at_the_current_version_is_200_and_writes_an_updated_line()
    {
        var gc = Guid.CreateVersion7();
        await using var server = await StartAsync(gc, Owner);
        var id = EventId(await ReadJsonAsync(await PostJson(server.Client, CalendarWriteRoute.CreatePath, Release(gc))));

        var body = $$"""{"expectedVersion":1,"kind":"release","title":"v1.0 final","startsAt":"2026-11-02T00:00:00Z","endsAt":"2026-11-04T00:00:00Z","tz":"UTC","noticeGcId":"{{gc}}"}""";
        using var response = await PostJson(server.Client, $"/company/calendar/events/{id}/update", body);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var answer = await ReadJsonAsync(response);
        Assert.Equal("v1.0 final", answer.GetProperty("event").GetProperty("title").GetString());
        Assert.Equal(2, answer.GetProperty("event").GetProperty("version").GetInt64());
        Assert.Equal(new[] { ("created", 1L), ("updated", 2L) }, LinesFor(server.GcWriter, id));
    }

    [Fact]
    public async Task Confirm_takes_a_proposed_vacation_to_confirmed_and_a_second_confirm_is_422()
    {
        var agent = Guid.CreateVersion7();
        var gc = Guid.CreateVersion7();
        await using var server = await StartAsync(gc, Owner);
        // The owner route cannot create a proposed vacation (the owner's own vacation starts confirmed), so the agent's request is
        // written through the service first; the route then confirms it.
        var request = await new CalendarService(server.Events, new ReversingBodyCodec(), server.GcWriter).CreateAsync(
            new CalendarDraft
            {
                Kind = CalendarKind.Vacation,
                Title = "Leave",
                StartsAt = Utc(11, 2),
                EndsAt = Utc(11, 5),
                Tz = "UTC",
                AgentId = agent,
            },
            new CalendarActor(AuthorKind.Agent, agent),
            gc,
            TestContext.Current.CancellationToken);
        var id = request.Event!.Id;
        Assert.Equal(CalendarStatus.Proposed, request.Event.Status);

        using var confirmed = await PostJson(server.Client, $"/company/calendar/events/{id}/confirm", $$"""{"expectedVersion":1,"noticeGcId":"{{gc}}"}""");
        Assert.Equal(HttpStatusCode.OK, confirmed.StatusCode);
        Assert.Equal("confirmed", (await ReadJsonAsync(confirmed)).GetProperty("event").GetProperty("status").GetString());

        using var again = await PostJson(server.Client, $"/company/calendar/events/{id}/confirm", $$"""{"expectedVersion":2,"noticeGcId":"{{gc}}"}""");
        Assert.Equal(HttpStatusCode.UnprocessableEntity, again.StatusCode);
        Assert.Equal("invalid", (await ReadJsonAsync(again)).GetProperty("outcome").GetString());
    }

    [Fact]
    public async Task Cancel_keeps_the_row_as_a_cancelled_status_and_a_second_cancel_is_422()
    {
        var gc = Guid.CreateVersion7();
        await using var server = await StartAsync(gc, Owner);
        var id = EventId(await ReadJsonAsync(await PostJson(server.Client, CalendarWriteRoute.CreatePath, Release(gc))));
        var before = server.Events.Count;

        using var cancelled = await PostJson(server.Client, $"/company/calendar/events/{id}/cancel", $$"""{"expectedVersion":1,"noticeGcId":"{{gc}}"}""");

        Assert.Equal(HttpStatusCode.OK, cancelled.StatusCode);
        Assert.Equal("cancelled", (await ReadJsonAsync(cancelled)).GetProperty("event").GetProperty("status").GetString());
        var row = await server.Events.GetAsync(id, TestContext.Current.CancellationToken);
        Assert.NotNull(row);
        Assert.Equal(CalendarStatus.Cancelled, row.Status);
        Assert.Equal(before, server.Events.Count);
        Assert.Equal(("cancelled", 2L), LinesFor(server.GcWriter, id)[^1]);

        using var again = await PostJson(server.Client, $"/company/calendar/events/{id}/cancel", $$"""{"expectedVersion":2,"noticeGcId":"{{gc}}"}""");
        Assert.Equal(HttpStatusCode.UnprocessableEntity, again.StatusCode);
    }

    [Fact]
    public async Task An_inverted_range_is_422_and_writes_nothing()
    {
        var gc = Guid.CreateVersion7();
        await using var server = await StartAsync(gc, Owner);
        var body = $$"""{"kind":"release","title":"Backwards","startsAt":"2026-11-05T00:00:00Z","endsAt":"2026-11-02T00:00:00Z","tz":"UTC","noticeGcId":"{{gc}}"}""";

        using var response = await PostJson(server.Client, CalendarWriteRoute.CreatePath, body);

        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        Assert.Equal("invalid", (await ReadJsonAsync(response)).GetProperty("outcome").GetString());
        Assert.Equal(0, server.Events.Count);
        Assert.Empty(server.GcWriter.Lines);
    }

    [Fact]
    public async Task A_notice_gc_that_does_not_exist_is_422_and_writes_nothing()
    {
        var gc = Guid.CreateVersion7();
        await using var server = await StartAsync(gc, Owner);

        using var response = await PostJson(server.Client, CalendarWriteRoute.CreatePath, Release(Guid.CreateVersion7()));

        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        Assert.Equal("invalid", (await ReadJsonAsync(response)).GetProperty("outcome").GetString());
        Assert.Equal(0, server.Events.Count);
        Assert.Empty(server.GcWriter.Lines);
    }

    [Fact]
    public async Task A_non_owner_and_an_anonymous_caller_are_403_and_nothing_is_written()
    {
        var gc = Guid.CreateVersion7();
        await using var agentServer = await StartAsync(gc, new CalendarViewer(Guid.CreateVersion7(), IsCompanyOwner: false));
        await using var anonymousServer = await StartAsync(gc, viewer: null);

        using var asAgent = await PostJson(agentServer.Client, CalendarWriteRoute.CreatePath, Release(gc));
        using var anonymous = await PostJson(anonymousServer.Client, CalendarWriteRoute.CreatePath, Release(gc));

        Assert.Equal(HttpStatusCode.Forbidden, asAgent.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, anonymous.StatusCode);
        Assert.Equal("owner_only", (await ReadJsonAsync(asAgent)).GetProperty("error").GetString());
        Assert.Equal(0, agentServer.Events.Count);
        Assert.Equal(0, anonymousServer.Events.Count);
    }

    [Theory]
    [InlineData("nope")]
    [InlineData("[]")]
    [InlineData("""{"kind":"release","title":"x","startsAt":"2026-11-02T00:00:00Z","endsAt":"2026-11-03T00:00:00Z","tz":"UTC"}""")]
    [InlineData("""{"kind":"birthday","title":"x","startsAt":"2026-11-02T00:00:00Z","endsAt":"2026-11-03T00:00:00Z","tz":"UTC","noticeGcId":"GC"}""")]
    [InlineData("""{"kind":"release","title":"x","startsAt":"tomorrow","endsAt":"2026-11-03T00:00:00Z","tz":"UTC","noticeGcId":"GC"}""")]
    [InlineData("""{"kind":"release","title":5,"startsAt":"2026-11-02T00:00:00Z","endsAt":"2026-11-03T00:00:00Z","tz":"UTC","noticeGcId":"GC"}""")]
    [InlineData("""{"kind":"release","title":"x","startsAt":"2026-11-02T00:00:00Z","endsAt":"2026-11-03T00:00:00Z","tz":"UTC","noticeGcId":"not-a-guid"}""")]
    [InlineData("""{"kind":"release","title":"x","startsAt":"2026-11-02T00:00:00Z","endsAt":"2026-11-03T00:00:00Z","tz":"UTC","agentId":5,"noticeGcId":"GC"}""")]
    public async Task A_malformed_create_body_is_400_and_writes_nothing(string template)
    {
        var gc = Guid.CreateVersion7();
        await using var server = await StartAsync(gc, Owner);

        using var response = await PostJson(server.Client, CalendarWriteRoute.CreatePath, template.Replace("GC", gc.ToString()));

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal("bad_request", (await ReadJsonAsync(response)).GetProperty("error").GetString());
        Assert.Equal(0, server.Events.Count);
        Assert.Empty(server.GcWriter.Lines);
    }

    [Theory]
    [InlineData("""{"expectedVersion":0,"noticeGcId":"GC"}""")]
    [InlineData("""{"expectedVersion":"1","noticeGcId":"GC"}""")]
    [InlineData("""{"expectedVersion":1}""")]
    [InlineData("""{"expectedVersion":1,"noticeGcId":"not-a-guid"}""")]
    public async Task A_malformed_confirm_body_is_400_and_changes_nothing(string template)
    {
        var gc = Guid.CreateVersion7();
        await using var server = await StartAsync(gc, Owner);
        var id = EventId(await ReadJsonAsync(await PostJson(server.Client, CalendarWriteRoute.CreatePath, Release(gc))));

        using var response = await PostJson(server.Client, $"/company/calendar/events/{id}/confirm", template.Replace("GC", gc.ToString()));

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal(1L, (await server.Events.GetAsync(id, TestContext.Current.CancellationToken))!.Version);
    }

    [Fact]
    public async Task A_malformed_event_id_in_the_path_is_400()
    {
        var gc = Guid.CreateVersion7();
        await using var server = await StartAsync(gc, Owner);

        using var response = await PostJson(server.Client, "/company/calendar/events/not-a-guid/cancel", $$"""{"expectedVersion":1,"noticeGcId":"{{gc}}"}""");

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task An_unknown_event_id_is_404()
    {
        var gc = Guid.CreateVersion7();
        await using var server = await StartAsync(gc, Owner);

        using var response = await PostJson(server.Client, $"/company/calendar/events/{Guid.CreateVersion7()}/cancel", $$"""{"expectedVersion":1,"noticeGcId":"{{gc}}"}""");

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.Equal("not_found", (await ReadJsonAsync(response)).GetProperty("outcome").GetString());
    }
}
