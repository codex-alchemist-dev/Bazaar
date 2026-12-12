using Bazaar.Server.WorkLife;

namespace Bazaar.Server.Calendar.Tests;

/// <summary>The calendar gives the shift scheduler the vacation blocks that affect each agent (doc 09 WP8).</summary>
public class CalendarAgentEventsTests
{
    private static readonly Guid _ada = Guid.Parse("0196a6f0-0000-7000-8000-000000000401");
    private static readonly Guid _bob = Guid.Parse("0196a6f0-0000-7000-8000-000000000402");
    private static readonly DateTimeOffset _now = new(2026, 11, 23, 10, 0, 0, TimeSpan.Zero);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private sealed class FakeStore(params CalendarEventRecord[] rows) : ICalendarEventStore
    {
        public List<(DateTimeOffset From, DateTimeOffset Until, Guid? Agent)> Reads { get; } = [];

        public Task<CalendarEventRecord?> GetAsync(Guid id, CancellationToken ct) => Task.FromResult(rows.FirstOrDefault(r => r.Id == id));

        public Task<IReadOnlyList<CalendarEventRecord>> ListOverlappingAsync(DateTimeOffset from, DateTimeOffset until, Guid? agentId, CancellationToken ct)
        {
            Reads.Add((from, until, agentId));
            return Task.FromResult<IReadOnlyList<CalendarEventRecord>>([.. rows]);
        }

        public Task<T> WriteAsync<T>(Func<ICalendarEventWrite, Task<T>> work, CancellationToken ct) => throw new NotSupportedException();
    }

    private static CalendarEventRecord Vacation(Guid? agent, DateTimeOffset from, DateTimeOffset to, CalendarStatus status = CalendarStatus.Confirmed) => new()
    {
        Id = Guid.NewGuid(),
        Kind = CalendarKind.Vacation,
        TitleKeyId = Guid.Empty,
        TitleCiphertext = [],
        StartsAt = from,
        EndsAt = to,
        AllDay = false,
        Tz = "UTC",
        AgentId = agent,
        AffectsAvailability = true,
        Status = status,
        Version = 1,
    };

    [Fact]
    public async Task Each_agent_gets_its_own_confirmed_vacation_and_a_company_wide_one()
    {
        var store = new FakeStore(
            Vacation(_ada, _now.AddDays(1), _now.AddDays(5)),
            Vacation(null, _now.AddDays(10), _now.AddDays(12)),
            Vacation(_bob, _now.AddDays(2), _now.AddDays(3), CalendarStatus.Proposed));

        var result = await new CalendarAgentEvents(store).ListForAsync([_ada, _bob], _now, Ct);

        Assert.Equal(2, result[_ada].Count);
        Assert.All(result[_ada], e => Assert.True(e.AffectsAvailability));
        Assert.Single(result[_bob]);
        Assert.Equal(_now.AddDays(10), result[_bob][0].Start);
    }

    [Fact]
    public async Task One_read_covers_all_agents_around_now()
    {
        var store = new FakeStore(Vacation(_ada, _now, _now.AddDays(1)));

        await new CalendarAgentEvents(store).ListForAsync([_ada, _bob], _now, Ct);

        var read = Assert.Single(store.Reads);
        Assert.Null(read.Agent);
        Assert.Equal(_now - CalendarAgentEvents.PastWindow, read.From);
        Assert.Equal(_now + CalendarAgentEvents.FutureWindow, read.Until);
    }

    [Fact]
    public async Task No_agents_or_no_rows_read_nothing_and_return_nothing()
    {
        var store = new FakeStore();

        Assert.Empty(await new CalendarAgentEvents(store).ListForAsync([], _now, Ct));
        Assert.Empty(await new CalendarAgentEvents(store).ListForAsync([_ada], _now, Ct));
    }
}
