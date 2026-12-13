using Microsoft.Extensions.Time.Testing;

namespace Bazaar.RyuseiFuda.Revive.Tests;

public sealed class RevivePassTests
{
    private sealed class FakeWorld : IReviveWorld
    {
        public readonly Dictionary<Guid, ReviveCard> Cards = [];
        public readonly HashSet<Guid> Resting = [];
        public readonly HashSet<Guid> Queued = [];
        public readonly HashSet<Guid> Denied = [];
        public readonly HashSet<string> Keys = [];
        public readonly List<(Guid Agent, Guid Task, int N)> Written = [];
        public readonly List<(Guid Task, long Version, string Reason)> Reassigned = [];
        public bool RefuseReassign;

        public Task<IReadOnlyList<ReviveCard>> ReadInProgressAsync(IReadOnlyCollection<Guid> projectIds, CancellationToken ct) =>
            Task.FromResult<IReadOnlyList<ReviveCard>>([.. Cards.Values]);

        public Task<bool> IsActiveAsync(Guid agentId, CancellationToken ct) => Task.FromResult(!Resting.Contains(agentId));

        public Task<bool> HasQueuedWorkAsync(Guid agentId, CancellationToken ct) => Task.FromResult(Queued.Contains(agentId));

        public bool WakeAllowed(Guid agentId) => !Denied.Contains(agentId);

        public Task<bool> ReassignAsync(Guid taskId, long expectedVersion, string reason, CancellationToken ct)
        {
            if (RefuseReassign)
            {
                return Task.FromResult(false);
            }

            Reassigned.Add((taskId, expectedVersion, reason));
            Cards.Remove(taskId);
            return Task.FromResult(true);
        }

        public Task<bool> EnqueueReviveAsync(Guid agentId, Guid taskId, int n, CancellationToken ct)
        {
            if (!Keys.Add(ReviveKey.Build(taskId, n)))
            {
                return Task.FromResult(false);
            }

            Written.Add((agentId, taskId, n));
            return Task.FromResult(true);
        }
    }

    private readonly FakeTimeProvider _time = new(DateTimeOffset.Parse("2026-12-12T10:00:00Z", System.Globalization.CultureInfo.InvariantCulture));
    private readonly FakeWorld _world = new();
    private readonly ReviveOptions _options = new() { Enabled = true, IdleGap = TimeSpan.FromMinutes(10) };

    private readonly InMemoryReviveLedger _ledger = new();

    private sealed class FakeExclusions : ICardOfferExclusions
    {
        public readonly List<(Guid Task, Guid Agent, DateTimeOffset Until)> Entries = [];

        public Task ExcludeAsync(Guid taskId, Guid agentId, DateTimeOffset until, CancellationToken ct)
        {
            Entries.Add((taskId, agentId, until));
            return Task.CompletedTask;
        }

        public Task<IReadOnlySet<(Guid TaskId, Guid AgentId)>> ListActiveAsync(DateTimeOffset now, CancellationToken ct) =>
            Task.FromResult<IReadOnlySet<(Guid TaskId, Guid AgentId)>>(new HashSet<(Guid TaskId, Guid AgentId)>());
    }

    private sealed class FakeNotices : IReviveNotices
    {
        public readonly List<string> Said = [];
        public bool Throw;

        public Task ResumeAsync(ReviveCard card, int n, TimeSpan idleFor, CancellationToken ct)
        {
            Said.Add($"resume {n} {card.TaskId}");
            return Throw ? throw new InvalidOperationException("chat down") : Task.CompletedTask;
        }

        public Task HandBackAsync(ReviveCard card, int resumes, string reason, CancellationToken ct)
        {
            Said.Add($"handback {resumes} {reason}");
            return Throw ? throw new InvalidOperationException("chat down") : Task.CompletedTask;
        }
    }

    private RevivePass Pass() => new(_world, _options, _time, _ledger);

    private (Guid Task, Guid Agent) AddCard(long version = 1)
    {
        var task = Guid.NewGuid();
        var agent = Guid.NewGuid();
        _world.Cards[task] = new ReviveCard(task, agent, version, _time.GetUtcNow());
        return (task, agent);
    }

    [Fact]
    public async Task Waits_for_the_idle_gap_then_writes_one_wake()
    {
        var (task, agent) = AddCard();
        using var pass = Pass();
        await pass.RunAsync(TestContext.Current.CancellationToken);
        _time.Advance(TimeSpan.FromMinutes(9));
        Assert.Equal(0, (await pass.RunAsync(TestContext.Current.CancellationToken)).Revived);
        _time.Advance(TimeSpan.FromMinutes(2));
        Assert.Equal(1, (await pass.RunAsync(TestContext.Current.CancellationToken)).Revived);
        Assert.Equal([(agent, task, 1)], _world.Written);
        Assert.Equal(0, (await pass.RunAsync(TestContext.Current.CancellationToken)).Revived);
    }

    [Fact]
    public async Task Skips_a_resting_agent_a_denied_wake_and_queued_work()
    {
        var (_, resting) = AddCard();
        var (_, denied) = AddCard();
        var (_, busy) = AddCard();
        _world.Resting.Add(resting);
        _world.Denied.Add(denied);
        _world.Queued.Add(busy);
        using var pass = Pass();
        await pass.RunAsync(TestContext.Current.CancellationToken);
        _time.Advance(TimeSpan.FromHours(1));
        Assert.Equal(0, (await pass.RunAsync(TestContext.Current.CancellationToken)).Revived);
        Assert.Empty(_world.Written);
    }

    [Fact]
    public async Task Queued_work_restarts_the_idle_gap()
    {
        var (_, agent) = AddCard();
        using var pass = Pass();
        await pass.RunAsync(TestContext.Current.CancellationToken);
        _time.Advance(TimeSpan.FromMinutes(9));
        _world.Queued.Add(agent);
        await pass.RunAsync(TestContext.Current.CancellationToken);
        _world.Queued.Clear();
        _time.Advance(TimeSpan.FromMinutes(1));
        await pass.RunAsync(TestContext.Current.CancellationToken);
        _time.Advance(TimeSpan.FromMinutes(9));
        await pass.RunAsync(TestContext.Current.CancellationToken);
        Assert.Empty(_world.Written);
        _time.Advance(TimeSpan.FromMinutes(2));
        Assert.Equal(1, (await pass.RunAsync(TestContext.Current.CancellationToken)).Revived);
    }

    [Fact]
    public async Task A_card_that_moves_on_is_not_resumed()
    {
        var (task, _) = AddCard();
        using var pass = Pass();
        await pass.RunAsync(TestContext.Current.CancellationToken);
        _time.Advance(TimeSpan.FromMinutes(20));
        _world.Cards.Remove(task);
        Assert.Equal(0, (await pass.RunAsync(TestContext.Current.CancellationToken)).Revived);
        Assert.Empty(_world.Written);
    }

    private async Task<List<int>> RunMinutesAsync(RevivePass pass, int minutes)
    {
        // The minute at which each resume was written, stepping one minute at a time.
        var at = new List<int>();
        for (var m = 1; m <= minutes; m++)
        {
            _time.Advance(TimeSpan.FromMinutes(1));
            if ((await pass.RunAsync(TestContext.Current.CancellationToken)).Revived > 0)
            {
                at.Add(m);
            }
        }

        return at;
    }

    [Fact]
    public async Task An_unproductive_resume_doubles_the_gap_and_a_changed_card_resets_it()
    {
        _options.MaxResumesPerAgentPerHour = 10;
        var (task, agent) = AddCard();
        using var pass = Pass();
        await pass.RunAsync(TestContext.Current.CancellationToken);

        // Gap 10: resume at 10, then 21 (idle starts the minute after), then the gap doubles to 20, then 40.
        var at = await RunMinutesAsync(pass, 100);
        Assert.Equal([10, 21, 42, 83], at);

        // The card changes: the gap is back to the base.
        _world.Cards[task] = new ReviveCard(task, agent, 2, _time.GetUtcNow());
        var after = await RunMinutesAsync(pass, 12);
        Assert.Equal([10], after);
    }

    [Fact]
    public async Task Caps_per_card_per_day_and_per_agent_per_hour()
    {
        _options.IdleGap = TimeSpan.FromMinutes(1);
        _options.MaxGap = TimeSpan.FromMinutes(1);
        _options.MaxResumesPerCardPerDay = 3;
        _options.MaxResumesPerAgentPerHour = 2;
        _options.ReassignAfter = TimeSpan.Zero;
        AddCard();
        using var pass = Pass();
        await pass.RunAsync(TestContext.Current.CancellationToken);
        for (var i = 0; i < 6; i++)
        {
            _time.Advance(TimeSpan.FromMinutes(2));
            await pass.RunAsync(TestContext.Current.CancellationToken);
        }

        // Two in the first hour (agent cap); the third needs the hour to roll over.
        Assert.Equal(2, _world.Written.Count);
        _time.Advance(TimeSpan.FromHours(1));
        await pass.RunAsync(TestContext.Current.CancellationToken);
        Assert.Equal(3, _world.Written.Count);
        _time.Advance(TimeSpan.FromHours(1));
        await pass.RunAsync(TestContext.Current.CancellationToken);
        Assert.Equal(3, _world.Written.Count);
        _time.Advance(TimeSpan.FromHours(23));
        await pass.RunAsync(TestContext.Current.CancellationToken);
        _time.Advance(TimeSpan.FromMinutes(2));
        await pass.RunAsync(TestContext.Current.CancellationToken);
        Assert.Equal(4, _world.Written.Count);
    }

    [Fact]
    public async Task The_daily_cap_belongs_to_the_card_so_a_new_owner_does_not_reset_it()
    {
        _options.IdleGap = TimeSpan.FromMinutes(1);
        _options.MaxGap = TimeSpan.FromMinutes(1);
        _options.MaxResumesPerCardPerDay = 2;
        _options.MaxResumesPerAgentPerHour = 10;
        _options.ReassignAfter = TimeSpan.FromDays(30);
        var (task, _) = AddCard();
        using var pass = Pass();
        await pass.RunAsync(TestContext.Current.CancellationToken);
        for (var i = 0; i < 4; i++)
        {
            _time.Advance(TimeSpan.FromMinutes(2));
            await pass.RunAsync(TestContext.Current.CancellationToken);
        }

        Assert.Equal(2, _world.Written.Count);

        // Another agent takes the card over; the day's two resumes still count against the card.
        _world.Cards[task] = new ReviveCard(task, Guid.NewGuid(), 2, _time.GetUtcNow());
        for (var i = 0; i < 4; i++)
        {
            _time.Advance(TimeSpan.FromMinutes(2));
            await pass.RunAsync(TestContext.Current.CancellationToken);
        }

        Assert.Equal(2, _world.Written.Count);
    }

    [Fact]
    public async Task At_most_the_pass_cap_per_pass()
    {
        _options.MaxResumesPerPass = 2;
        for (var i = 0; i < 4; i++)
        {
            AddCard();
        }

        using var pass = Pass();
        await pass.RunAsync(TestContext.Current.CancellationToken);
        _time.Advance(TimeSpan.FromMinutes(11));
        Assert.Equal(2, (await pass.RunAsync(TestContext.Current.CancellationToken)).Revived);
        Assert.Equal(2, (await pass.RunAsync(TestContext.Current.CancellationToken)).Revived);
    }

    [Fact]
    public async Task A_restart_keeps_the_caps_the_numbers_and_the_reassign_clock()
    {
        _options.IdleGap = TimeSpan.FromMinutes(1);
        _options.MaxGap = TimeSpan.FromMinutes(1);
        _options.MaxResumesPerAgentPerHour = 10;
        _options.ReassignAfter = TimeSpan.FromHours(2);
        _options.MinResumesBeforeReassign = 3;
        _options.MaxResumesPerCardPerDay = 100;
        var (task, _) = AddCard();
        var ct = TestContext.Current.CancellationToken;

        // Three resumes by the first "process"; then a fresh pass over the same ledger numbers the next one 4 and, past the timeout, hands the card back.
        using (var first = Pass())
        {
            await first.RunAsync(ct);
            for (var i = 0; i < 12; i++)
            {
                _time.Advance(TimeSpan.FromMinutes(2));
                await first.RunAsync(ct);
            }
        }

        var written = _world.Written.Count;
        Assert.True(written >= 3);
        using var second = Pass();
        await second.RunAsync(ct);
        _time.Advance(TimeSpan.FromMinutes(2));
        await second.RunAsync(ct);
        Assert.Equal(written + 1, _world.Written.Count);
        Assert.Equal(written + 1, _world.Written[^1].N);
        _time.Advance(TimeSpan.FromHours(3));
        Assert.Equal(1, (await second.RunAsync(ct)).Reassigned);
        Assert.Equal(task, Assert.Single(_world.Reassigned).Task);
    }

    [Fact]
    public async Task The_ledger_refuses_a_number_that_is_already_taken()
    {
        var ct = TestContext.Current.CancellationToken;
        var task = Guid.NewGuid();
        var row = new ReviveRecord(task, 1, Guid.NewGuid(), 1, _time.GetUtcNow());
        Assert.True(await _ledger.TryAddAsync(row, ct));
        Assert.False(await _ledger.TryAddAsync(row, ct));
        Assert.Single(await _ledger.ListForTasksAsync([task], ct));
    }

    [Fact]
    public void Key_round_trips_and_rejects_other_keys()
    {
        var id = Guid.NewGuid();
        Assert.True(ReviveKey.TryParse(ReviveKey.Build(id, 7), out var task, out var n));
        Assert.Equal((id, 7), (task, n));
        Assert.False(ReviveKey.TryParse($"kanban:assign:{id:D}:3", out _, out _));
        Assert.False(ReviveKey.TryParse(null, out _, out _));
    }

    [Fact]
    public void Options_clamp_to_the_guard_and_validate()
    {
        var o = new ReviveOptions { MaxResumesPerAgentPerHour = 10 };
        Assert.True(o.ClampToGuard(30, 25));
        Assert.Equal(5, o.MaxResumesPerAgentPerHour);
        Assert.False(o.ClampToGuard(30, 0));
        Assert.Equal(TimeSpan.FromMinutes(60), new ReviveOptions().GapFor(2));
        Assert.Equal(TimeSpan.FromHours(8), new ReviveOptions().GapFor(20));
        Assert.Throws<InvalidOperationException>(() => new ReviveOptions { IdleGap = TimeSpan.Zero }.Validate());
    }

    [Fact]
    public async Task A_handed_back_card_excludes_its_old_owner_once_the_window_ends()
    {
        _options.ReassignAfter = TimeSpan.FromHours(2);
        _options.MinResumesBeforeReassign = 1;
        var (task, agent) = AddCard();
        var exclusions = new FakeExclusions();
        using var pass = new RevivePass(_world, _options, _time, _ledger, exclusions);

        await RunMinutesAsync(pass, 180);

        var reassigned = Assert.Single(_world.Reassigned);
        Assert.Equal(task, reassigned.Task);
        var excluded = Assert.Single(exclusions.Entries);
        Assert.Equal((task, agent), (excluded.Task, excluded.Agent));
        Assert.True(excluded.Until > _time.GetUtcNow(), "the exclusion runs past the moment of the hand-back");
    }

    [Fact]
    public async Task A_refused_hand_back_writes_no_exclusion_and_is_tried_again_on_a_later_pass()
    {
        _options.ReassignAfter = TimeSpan.FromHours(2);
        _options.MinResumesBeforeReassign = 1;
        _world.RefuseReassign = true;
        var (task, _) = AddCard();
        var exclusions = new FakeExclusions();
        using var pass = new RevivePass(_world, _options, _time, _ledger, exclusions);

        await RunMinutesAsync(pass, 180);

        Assert.Empty(_world.Reassigned);
        Assert.Empty(exclusions.Entries);
        Assert.Contains(task, _world.Cards.Keys);

        _world.RefuseReassign = false;
        await pass.RunAsync(TestContext.Current.CancellationToken);

        Assert.Single(_world.Reassigned);
        Assert.Single(exclusions.Entries);
    }

    [Fact]
    public async Task A_card_that_changes_before_the_window_ends_never_hands_back()
    {
        _options.ReassignAfter = TimeSpan.FromHours(2);
        _options.MinResumesBeforeReassign = 1;
        var (task, _) = AddCard(version: 1);
        using var pass = Pass();

        await RunMinutesAsync(pass, 60);
        _world.Cards[task] = _world.Cards[task] with { Version = 2, UpdatedAt = _time.GetUtcNow() };
        await RunMinutesAsync(pass, 90);

        Assert.Empty(_world.Reassigned);
        Assert.Contains(task, _world.Cards.Keys);
    }

    [Fact]
    public async Task A_zero_reassign_window_never_hands_back_however_long_the_card_stalls()
    {
        _options.ReassignAfter = TimeSpan.Zero;
        var (task, _) = AddCard();
        using var pass = Pass();

        await RunMinutesAsync(pass, 60 * 24 * 3);

        Assert.Empty(_world.Reassigned);
        Assert.Contains(task, _world.Cards.Keys);
    }

    [Fact]
    public async Task A_resume_and_a_hand_back_each_say_so_in_the_chat_and_a_failed_line_changes_nothing()
    {
        _options.IdleGap = TimeSpan.FromMinutes(1);
        _options.MaxGap = TimeSpan.FromMinutes(1);
        _options.MaxResumesPerAgentPerHour = 10;
        _options.MinResumesBeforeReassign = 2;
        _options.ReassignAfter = TimeSpan.FromMinutes(10);
        var notices = new FakeNotices { Throw = true };
        var (task, _) = AddCard();
        using var pass = new RevivePass(_world, _options, _time, _ledger, null, notices);
        await pass.RunAsync(TestContext.Current.CancellationToken);
        for (var i = 0; i < 30 && _world.Reassigned.Count == 0; i++)
        {
            _time.Advance(TimeSpan.FromMinutes(2));
            await pass.RunAsync(TestContext.Current.CancellationToken);
        }

        Assert.Single(_world.Reassigned);
        Assert.Equal(_world.Written.Count, notices.Said.Count(l => l.StartsWith("resume ", StringComparison.Ordinal)));
        Assert.Contains(notices.Said, l => l.StartsWith("resume 1 " + task, StringComparison.Ordinal));
        Assert.Single(notices.Said, l => l.StartsWith("handback ", StringComparison.Ordinal) && l.Contains("stalled: no progress", StringComparison.Ordinal));
    }
}
