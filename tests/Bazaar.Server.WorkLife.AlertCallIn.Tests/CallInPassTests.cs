using Microsoft.Extensions.Time.Testing;

namespace Bazaar.Server.WorkLife.AlertCallIn.Tests;

public sealed class CallInPassTests
{
    private static readonly Guid _primary = Guid.NewGuid();
    private static readonly Guid _cover = Guid.NewGuid();

    private sealed class FakeWorld : ICallInWorld
    {
        public List<RedAlertFacts> Alerts { get; } = [];
        public Dictionary<Guid, CallInAgent> Agents { get; } = [];
        public Dictionary<Guid, Guid> Covers { get; } = [];
        public HashSet<(Guid, Guid)> Wakes { get; } = [];
        public HashSet<(Guid, Guid)> Pending { get; } = [];
        public HashSet<Guid> Turns { get; } = [];
        public List<Guid> ClockedIn { get; } = [];
        public List<Guid> ClockedOut { get; } = [];
        public List<CallInNote> Notes { get; } = [];

        public Task<IReadOnlyList<RedAlertFacts>> ListRedAlertsAsync(CancellationToken ct) => Task.FromResult<IReadOnlyList<RedAlertFacts>>([.. Alerts]);
        public Task<RedAlertFacts?> GetAlertAsync(Guid alertId, CancellationToken ct) => Task.FromResult(Alerts.FirstOrDefault(a => a.AlertId == alertId));
        public Task<Guid?> AgentForRoleAsync(string role, CancellationToken ct) => Task.FromResult<Guid?>(role == "ops" ? _primary : null);
        public Task<CallInAgent?> GetAgentAsync(Guid agentId, CancellationToken ct) => Task.FromResult(Agents.GetValueOrDefault(agentId));
        public Task<Guid?> CoverOfAsync(Guid agentId, CancellationToken ct) => Task.FromResult(Covers.TryGetValue(agentId, out var c) ? c : (Guid?)null);
        public Task<bool> EnqueueWakeAsync(Guid agentId, Guid alertId, CancellationToken ct)
        {
            var added = Wakes.Add((agentId, alertId));
            if (added)
            {
                Pending.Add((agentId, alertId));
            }

            return Task.FromResult(added);
        }

        public Task<bool> IsWakePendingAsync(Guid agentId, Guid alertId, CancellationToken ct) => Task.FromResult(Pending.Contains((agentId, alertId)));
        public Task<bool> HasLiveTurnAsync(Guid agentId, CancellationToken ct) => Task.FromResult(Turns.Contains(agentId));
        public Task ClockInAsync(Guid agentId, CancellationToken ct) { ClockedIn.Add(agentId); return Task.CompletedTask; }
        public Task ClockOutAsync(Guid agentId, CancellationToken ct) { ClockedOut.Add(agentId); return Task.CompletedTask; }
        public Task RecordAsync(CallInNote note, CancellationToken ct) { Notes.Add(note); return Task.CompletedTask; }
    }

    private static (CallInPass Pass, FakeWorld World, CallInRegistry Registry, FakeTimeProvider Time) Make(CallInOptions? options = null)
    {
        var time = new FakeTimeProvider(new DateTimeOffset(2026, 12, 13, 3, 0, 0, TimeSpan.Zero));
        var world = new FakeWorld();
        world.Agents[_primary] = new CallInAgent(_primary, false, false);
        world.Agents[_cover] = new CallInAgent(_cover, false, false);
        var registry = new CallInRegistry();
        return (new CallInPass(world, registry, options ?? new CallInOptions { Enabled = true }, time), world, registry, time);
    }

    private static RedAlertFacts Alert(DateTimeOffset now, int repeats, Guid? subject = null, string kind = "kodo.critical", bool open = true, string? role = null) =>
        new(Guid.NewGuid(), kind, subject, role, [.. Enumerable.Range(0, repeats).Select(i => now - TimeSpan.FromMinutes(i * 10))], open);

    [Fact]
    public async Task Three_repeats_in_the_window_call_in_the_primary_once_and_lift_its_rest()
    {
        var (pass, world, registry, time) = Make();
        var alert = Alert(time.GetUtcNow(), 3, _primary);
        world.Alerts.Add(alert);

        var r = await pass.RunAsync(TestContext.Current.CancellationToken);

        Assert.Equal(1, r.CalledIn);
        Assert.True(registry.IsCalledIn(_primary));
        Assert.Equal([_primary], world.ClockedIn);
        Assert.Contains(world.Notes, n => n is { Kind: "called_in", Reason: "primary" } && n.AlertId == alert.AlertId);

        // A second pass changes nothing: one wake per alert.
        Assert.Equal(0, (await pass.RunAsync(TestContext.Current.CancellationToken)).CalledIn);
        Assert.Single(world.Wakes);
    }

    [Fact]
    public async Task Two_repeats_or_repeats_outside_the_window_call_nobody()
    {
        var (pass, world, registry, time) = Make();
        world.Alerts.Add(Alert(time.GetUtcNow(), 2, _primary));
        world.Alerts.Add(new RedAlertFacts(Guid.NewGuid(), "kodo.critical", _primary, null,
            [time.GetUtcNow() - TimeSpan.FromHours(3), time.GetUtcNow() - TimeSpan.FromHours(2), time.GetUtcNow() - TimeSpan.FromMinutes(5)], true));

        Assert.Equal(0, (await pass.RunAsync(TestContext.Current.CancellationToken)).CalledIn);
        Assert.False(registry.IsCalledIn(_primary));
        Assert.Empty(world.Wakes);
    }

    [Fact]
    public async Task A_closed_alert_an_excluded_kind_and_an_alert_with_no_owning_agent_never_call_in()
    {
        var (pass, world, _, time) = Make();
        world.Alerts.Add(Alert(time.GetUtcNow(), 5, _primary, open: false));
        world.Alerts.Add(Alert(time.GetUtcNow(), 5, _primary, kind: "loop_guard.trip"));
        world.Alerts.Add(Alert(time.GetUtcNow(), 5, null));
        world.Alerts.Add(Alert(time.GetUtcNow(), 5, null, role: "owner"));

        Assert.Equal(0, (await pass.RunAsync(TestContext.Current.CancellationToken)).CalledIn);
        Assert.Empty(world.Wakes);
    }

    [Fact]
    public async Task The_owning_role_resolves_to_an_agent_when_no_subject_agent_is_named()
    {
        var (pass, world, registry, time) = Make();
        world.Alerts.Add(Alert(time.GetUtcNow(), 3, null, role: "ops"));

        Assert.Equal(1, (await pass.RunAsync(TestContext.Current.CancellationToken)).CalledIn);
        Assert.True(registry.IsCalledIn(_primary));
    }

    [Fact]
    public async Task A_primary_on_vacation_is_not_called_in_but_its_cover_is()
    {
        var (pass, world, registry, time) = Make();
        world.Agents[_primary] = new CallInAgent(_primary, false, true);
        world.Covers[_primary] = _cover;
        world.Alerts.Add(Alert(time.GetUtcNow(), 3, _primary));

        await pass.RunAsync(TestContext.Current.CancellationToken);

        Assert.False(registry.IsCalledIn(_primary));
        Assert.True(registry.IsCalledIn(_cover));
        Assert.Contains(world.Notes, n => n is { Kind: "called_in", Reason: "cover" });
    }

    [Fact]
    public async Task With_no_usable_cover_nobody_wakes_and_a_note_says_so()
    {
        var (pass, world, registry, time) = Make();
        world.Agents[_primary] = new CallInAgent(_primary, true, false); // retired
        world.Alerts.Add(Alert(time.GetUtcNow(), 3, _primary));

        await pass.RunAsync(TestContext.Current.CancellationToken);

        Assert.Empty(world.Wakes);
        Assert.False(registry.IsCalledIn(_primary));
        Assert.Contains(world.Notes, n => n is { Kind: "skipped", Reason: "no_agent" });
    }

    [Fact]
    public async Task The_skipped_note_is_written_once_per_alert_however_many_passes_run()
    {
        var (pass, world, _, time) = Make();
        world.Agents[_primary] = new CallInAgent(_primary, true, false); // retired
        world.Alerts.Add(Alert(time.GetUtcNow(), 3, _primary));

        for (var i = 0; i < 4; i++)
        {
            await pass.RunAsync(TestContext.Current.CancellationToken);
        }

        Assert.Single(world.Notes, n => n.Kind == "skipped");
    }

    [Fact]
    public async Task The_agent_rests_again_after_its_turn_and_only_once_two_passes_saw_it_quiet()
    {
        var (pass, world, registry, time) = Make();
        var alert = Alert(time.GetUtcNow(), 3, _primary);
        world.Alerts.Add(alert);
        await pass.RunAsync(TestContext.Current.CancellationToken);

        // Wake still pending: held.
        await pass.RunAsync(TestContext.Current.CancellationToken);
        Assert.True(registry.IsCalledIn(_primary));

        // Claimed and running: held.
        world.Pending.Clear();
        world.Turns.Add(_primary);
        await pass.RunAsync(TestContext.Current.CancellationToken);
        Assert.True(registry.IsCalledIn(_primary));

        // Turn ended: the first quiet pass only notes it (a gap between claim and lease must not release), the second releases.
        world.Turns.Clear();
        await pass.RunAsync(TestContext.Current.CancellationToken);
        Assert.True(registry.IsCalledIn(_primary));
        var r = await pass.RunAsync(TestContext.Current.CancellationToken);
        Assert.Equal(1, r.Released);
        Assert.False(registry.IsCalledIn(_primary));
        Assert.Equal([_primary], world.ClockedOut);
        Assert.Contains(world.Notes, n => n is { Kind: "released", Reason: "turn_done" });

        // The alert is still open and repeated, but its wake exists and was handled: no second call-in.
        Assert.Equal(0, (await pass.RunAsync(TestContext.Current.CancellationToken)).CalledIn);
        Assert.Single(world.Wakes);
    }

    [Fact]
    public async Task Acknowledging_the_alert_releases_the_agent_at_once()
    {
        var (pass, world, registry, time) = Make();
        var alert = Alert(time.GetUtcNow(), 3, _primary);
        world.Alerts.Add(alert);
        await pass.RunAsync(TestContext.Current.CancellationToken);

        world.Alerts[0] = alert with { Open = false };
        var r = await pass.RunAsync(TestContext.Current.CancellationToken);

        Assert.Equal(1, r.Released);
        Assert.False(registry.IsCalledIn(_primary));
        Assert.Contains(world.Notes, n => n is { Kind: "released", Reason: "alert_closed" });
    }

    [Fact]
    public async Task A_restart_adopts_a_call_in_whose_wake_is_still_pending()
    {
        var (pass, world, registry, time) = Make();
        var alert = Alert(time.GetUtcNow(), 3, _primary);
        world.Alerts.Add(alert);
        world.Wakes.Add((_primary, alert.AlertId));
        world.Pending.Add((_primary, alert.AlertId));

        await pass.RunAsync(TestContext.Current.CancellationToken);

        Assert.True(registry.IsCalledIn(_primary));
        Assert.Single(world.Wakes);
    }
}
