using Bazaar.Server.Kodo;
using Bazaar.Server.Rollout.Kodo;
using Cdax.Kodo.Contracts;
using Microsoft.Extensions.Configuration;

namespace Bazaar.Server.Rollout.Tests;

public sealed class KodoAdapterTests
{
    private static readonly DateTimeOffset _now = new(2026, 12, 9, 10, 0, 0, TimeSpan.Zero);
    private static readonly RolloutKodoOptions _local = new("install-1", "1.2.3");
    private readonly FakeKodoStatus _status = new();
    private readonly FakeControlHandler _handler = new();
    private readonly FakeMembership _ring = new();
    private readonly string _id = RolloutIds.ReleaseId("stable", "1.2.3")!;

    private KodoSlotRollbackRequester Requester(RolloutKodoOptions? options = null) =>
        new(_status, _handler, _ring, options ?? _local, new FixedTime(_now));

    private RolloutRollbackRequest Request(params string[] rings) => new(_id, "1.2.3", "stable", rings.Length == 0 ? ["canary"] : rings, "digest");

    [Fact]
    public async Task The_rollback_goes_through_kodos_rollback_control_with_a_stable_key()
    {
        _ring.Rings["install-1"] = "canary";
        _status.Offer("rollback", true);

        Assert.Equal(RolloutRollbackOutcome.Accepted, await Requester().RequestRollbackAsync(Request(), TestContext.Current.CancellationToken));
        Assert.Equal(RolloutRollbackOutcome.Accepted, await Requester().RequestRollbackAsync(Request(), TestContext.Current.CancellationToken));

        Assert.Equal(2, _handler.Requests.Count);
        Assert.All(_handler.Requests, r => Assert.Equal("rollback", r.Control));
        Assert.Equal(_handler.Requests[0].IdempotencyKey, _handler.Requests[1].IdempotencyKey);
        Assert.InRange(_handler.Requests[0].IdempotencyKey.Length, 8, 128);
        Assert.All(_handler.Requests[0].IdempotencyKey, c => Assert.True(char.IsAsciiLetterOrDigit(c) || c is '-' or '_'));
        Assert.Equal(KodoSlotRollbackRequester.CallerKind, _handler.Requests[0].Caller.Kind);
    }

    [Fact]
    public async Task A_rollback_waiting_for_the_owners_approval_stays_waiting()
    {
        _ring.Rings["install-1"] = "canary";
        _status.Offer("rollback", true);
        _handler.Answer = new KodoControlOutcome(true, "approval_pending", "wait");

        Assert.Equal(RolloutRollbackOutcome.Waiting, await Requester().RequestRollbackAsync(Request(), TestContext.Current.CancellationToken));
    }

    [Theory]
    [InlineData("approval_denied", RolloutRollbackOutcome.Declined)]
    [InlineData("approval_expired", RolloutRollbackOutcome.Waiting)]
    [InlineData("responder_not_wired", RolloutRollbackOutcome.Waiting)]
    public async Task Refusals_map_to_a_final_or_a_waiting_outcome(string code, RolloutRollbackOutcome expected)
    {
        _ring.Rings["install-1"] = "canary";
        _status.Offer("rollback", true);
        _handler.Answer = KodoControlOutcome.Refuse(code, "no");

        Assert.Equal(expected, await Requester().RequestRollbackAsync(Request(), TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task A_control_that_is_not_offered_is_not_sent()
    {
        _ring.Rings["install-1"] = "canary";
        _status.Offer("rollback", false);

        Assert.Equal(RolloutRollbackOutcome.Waiting, await Requester().RequestRollbackAsync(Request(), TestContext.Current.CancellationToken));
        Assert.Empty(_handler.Requests);
    }

    [Theory]
    [InlineData("9.9.9", "canary")]
    [InlineData("1.2.3", "broad")]
    public async Task An_install_that_does_not_run_the_halted_build_or_is_outside_the_rings_does_nothing(string running, string ring)
    {
        _ring.Rings["install-1"] = ring;
        _status.Offer("rollback", true);

        Assert.Equal(RolloutRollbackOutcome.Declined, await Requester(new RolloutKodoOptions("install-1", running)).RequestRollbackAsync(Request(), TestContext.Current.CancellationToken));
        Assert.Empty(_handler.Requests);
    }

    [Fact]
    public async Task Without_an_install_id_nothing_is_rolled_back()
    {
        _status.Offer("rollback", true);

        Assert.Equal(RolloutRollbackOutcome.Declined, await Requester(new RolloutKodoOptions(null, "1.2.3")).RequestRollbackAsync(Request(), TestContext.Current.CancellationToken));
    }

    [Fact]
    public void The_key_changes_after_the_window_so_an_expired_approval_can_be_asked_again()
    {
        string first = KodoSlotRollbackRequester.KeyFor(_id, _now);
        Assert.Equal(first, KodoSlotRollbackRequester.KeyFor(_id, _now.AddMinutes(30)));
        Assert.NotEqual(first, KodoSlotRollbackRequester.KeyFor(_id, _now.AddHours(7)));
    }

    private KodoCohortSignalSource Source(RolloutKodoOptions? options = null) => new(_status, _ring, options ?? _local);

    [Fact]
    public async Task The_cohort_report_carries_the_red_probes_and_claims_no_client_data()
    {
        _ring.Rings["install-1"] = "canary";
        _status.Components = [new("host.disk.free", "red", "low", _now), new("db.ok", "green", null, _now), new("a.probe", "red", "x", _now)];

        RolloutCohortReport? report = await Source().GetCohortAsync("1.2.3", "stable", "canary", _now.AddHours(-1), _now, TestContext.Current.CancellationToken);

        Assert.NotNull(report);
        Assert.Equal(["a.probe", "host.disk.free"], report.RedCriticalProbes);
        Assert.Equal((1, 0L, 0L, 0m), (report.Devices, report.Sessions, report.Crashes, report.SloBurnRate));
    }

    [Theory]
    [InlineData("9.9.9", "canary")]
    [InlineData("1.2.3", "early")]
    public async Task A_cohort_this_server_is_not_in_has_no_data(string version, string ring)
    {
        _ring.Rings["install-1"] = "canary";

        Assert.Null(await Source().GetCohortAsync(version, "stable", ring, _now.AddHours(-1), _now, TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task Without_a_snapshot_or_an_install_id_there_is_no_data_and_the_baseline_is_always_unknown()
    {
        _ring.Rings["install-1"] = "canary";
        _status.Components = null;

        Assert.Null(await Source().GetCohortAsync("1.2.3", "stable", "canary", _now.AddHours(-1), _now, TestContext.Current.CancellationToken));
        Assert.Null(await Source(new RolloutKodoOptions(null, "1.2.3")).GetCohortAsync("1.2.3", "stable", "canary", _now.AddHours(-1), _now, TestContext.Current.CancellationToken));
        Assert.Null(await Source().GetBaselineAsync("1.2.2", "stable", "canary", _now.AddHours(-1), _now, TestContext.Current.CancellationToken));
    }

    [Fact]
    public void The_options_read_blank_values_as_absent()
    {
        RolloutKodoOptions options = RolloutKodoOptions.Read(new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { ["InstallId"] = " ", ["Version"] = "2.0.0" }).Build());

        Assert.Equal((null, "2.0.0"), (options.InstallId, options.Version));
    }

    private sealed class FakeControlHandler : IKodoControlHandler
    {
        internal List<KodoControlRequest> Requests { get; } = [];

        internal KodoControlOutcome Answer { get; set; } = KodoControlOutcome.Accept("ok");

        public ValueTask<KodoControlOutcome> HandleAsync(KodoControlRequest request, CancellationToken cancellationToken)
        {
            Requests.Add(request);
            return ValueTask.FromResult(Answer);
        }
    }

    private sealed class FakeKodoStatus : IKodoStatusSource
    {
        private readonly List<KodoControlDto> _controls = [];

        internal IReadOnlyList<KodoComponentDto>? Components { get; set; } = [];

        internal void Offer(string control, bool enabled) => _controls.Add(new KodoControlDto(control, enabled, enabled ? null : "frozen"));

        public bool Enabled => true;

        public KodoStatusSnapshotDto? Latest => Components is null
            ? null
            : new KodoStatusSnapshotDto(1, 1, new KodoStatusDto("healthy", null, 100, _now, _controls), null, Components);

        public IReadOnlyList<KodoJournalEntryView> RecentJournal(int limit) => [];

        public KodoJournalProofView? JournalProof(long sequence) => null;
    }

    private sealed class FixedTime(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }
}
