using Bazaar.Server.Security.Approvals;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Time.Testing;

namespace Bazaar.Server.Kodo.Tests;

public sealed class KodoResponderTests
{
    private static readonly CancellationToken _ct = TestContext.Current.CancellationToken;
    private static readonly KodoCaller _owner = new(Guid.NewGuid(), "owner");

    private sealed class Store(FakeTimeProvider time) : IOwnerApprovalEnqueuer, IApprovalStore
    {
        public Dictionary<Guid, ApprovalRequest> Rows { get; } = [];

        private readonly Dictionary<string, Guid> _byKey = [];

        public Task<Guid> EnqueueAsync(OwnerApprovalEnqueueRequest request, CancellationToken ct = default)
        {
            if (!_byKey.TryGetValue(request.ActionKey, out Guid id))
            {
                id = Guid.NewGuid();
                _byKey[request.ActionKey] = id;
                Rows[id] = new ApprovalRequest(id, request.AgentId, Guid.Empty, request.Tool, null, [], request.Summary, [], ApprovalStatus.Pending, time.GetUtcNow(), time.GetUtcNow().AddHours(24));
            }

            return Task.FromResult(id);
        }

        public Task InsertAsync(ApprovalRequest request, CancellationToken ct = default) => throw new NotSupportedException();

        public Task<ApprovalRequest?> GetAsync(Guid id, CancellationToken ct = default) => Task.FromResult(Rows.GetValueOrDefault(id));

        public Task<bool> TryReplaceAsync(Guid id, ApprovalStatus expected, ApprovalRequest updated, CancellationToken ct = default)
        {
            if (Rows[id].Status != expected)
            {
                return Task.FromResult(false);
            }

            Rows[id] = updated;
            return Task.FromResult(true);
        }

        public void Decide(ApprovalStatus status, bool signed = true) =>
            Rows[Rows.Keys.Single()] = Rows.Values.Single() with
            {
                Status = status,
                DecidedBy = "owner",
                DeviceId = "dev",
                DecidedAt = time.GetUtcNow(),
                Signature = signed ? [1, 2, 3] : null,
            };
    }

    private sealed class Runner(string control, KodoActionResult result) : IKodoActionRunner
    {
        public int Runs { get; private set; }

        public string Control => control;

        public ValueTask<KodoActionResult> RunAsync(KodoActionRequest request, CancellationToken cancellationToken)
        {
            Runs++;
            return ValueTask.FromResult(result);
        }
    }

    private static (KodoResponder Responder, Store Store, Runner Runner) Build(KodoActionResult? result = null)
    {
        var time = new FakeTimeProvider(new DateTimeOffset(2026, 11, 30, 6, 0, 0, TimeSpan.Zero));
        var store = new Store(time);
        var runner = new Runner("restart", result ?? KodoActionResult.Handed("ok"));
        return (new KodoResponder(store, store, [runner], time), store, runner);
    }

    private static KodoControlRequest Request(string control = "restart", string key = "key-0000001") => new(control, key, _owner);

    [Fact]
    public async Task First_request_files_an_approval_and_runs_nothing()
    {
        var (responder, store, runner) = Build();

        var outcome = await responder.HandleAsync(Request(), _ct);

        Assert.True(outcome.Accepted);
        Assert.Equal("approval_pending", outcome.Code);
        Assert.Equal(0, runner.Runs);
        Assert.Equal("kodo.control.restart", Assert.Single(store.Rows.Values).Tool);
    }

    [Fact]
    public async Task A_resend_while_pending_makes_no_second_approval()
    {
        var (responder, store, runner) = Build();

        await responder.HandleAsync(Request(), _ct);
        var outcome = await responder.HandleAsync(Request(), _ct);

        Assert.Equal("approval_pending", outcome.Code);
        Assert.Single(store.Rows);
        Assert.Equal(0, runner.Runs);
    }

    [Fact]
    public async Task A_signed_approval_runs_the_runner_once_and_a_repeat_runs_nothing()
    {
        var (responder, store, runner) = Build();
        await responder.HandleAsync(Request(), _ct);
        store.Decide(ApprovalStatus.Approved);

        var first = await responder.HandleAsync(Request(), _ct);
        var again = await responder.HandleAsync(Request(), _ct);

        Assert.True(first.Accepted);
        Assert.Equal("started", first.Code);
        Assert.Equal("already_run", again.Code);
        Assert.Equal(1, runner.Runs);
    }

    [Fact]
    public async Task An_approval_without_a_signature_refuses_and_runs_nothing()
    {
        var (responder, store, runner) = Build();
        await responder.HandleAsync(Request(), _ct);
        store.Decide(ApprovalStatus.Approved, signed: false);

        var outcome = await responder.HandleAsync(Request(), _ct);

        Assert.False(outcome.Accepted);
        Assert.Equal("approval_unsigned", outcome.Code);
        Assert.Equal(0, runner.Runs);
    }

    [Theory]
    [InlineData(ApprovalStatus.Denied, "approval_denied")]
    [InlineData(ApprovalStatus.Expired, "approval_expired")]
    public async Task A_denied_or_expired_approval_refuses(ApprovalStatus status, string code)
    {
        var (responder, store, runner) = Build();
        await responder.HandleAsync(Request(), _ct);
        store.Decide(status);

        var outcome = await responder.HandleAsync(Request(), _ct);

        Assert.False(outcome.Accepted);
        Assert.Equal(code, outcome.Code);
        Assert.Equal(0, runner.Runs);
    }

    [Fact]
    public async Task A_different_key_is_a_different_approval()
    {
        var (responder, store, _) = Build();

        await responder.HandleAsync(Request(key: "key-0000001"), _ct);
        await responder.HandleAsync(Request(key: "key-0000002"), _ct);

        Assert.Equal(2, store.Rows.Count);
    }

    [Fact]
    public async Task A_control_with_no_runner_is_refused_before_any_approval_is_filed()
    {
        var (responder, store, _) = Build();

        var outcome = await responder.HandleAsync(Request("rollback"), _ct);

        Assert.Equal("no_runner", outcome.Code);
        Assert.Empty(store.Rows);
    }

    [Fact]
    public async Task A_runner_that_cannot_start_refuses_and_the_grant_is_spent()
    {
        var (responder, store, runner) = Build(KodoActionResult.Failed("sentinel_unreachable", "no"));
        await responder.HandleAsync(Request(), _ct);
        store.Decide(ApprovalStatus.Approved);

        var outcome = await responder.HandleAsync(Request(), _ct);
        var again = await responder.HandleAsync(Request(), _ct);

        Assert.Equal("sentinel_unreachable", outcome.Code);
        Assert.Equal("already_run", again.Code);
        Assert.Equal(1, runner.Runs);
    }

    [Fact]
    public async Task Isolate_with_nothing_registered_says_so()
    {
        var result = await new IsolateRunner([]).RunAsync(new KodoActionRequest("isolate", "key-0000001", _owner), _ct);

        Assert.False(result.Started);
        Assert.Equal("nothing_to_isolate", result.Code);
    }

    [Fact]
    public async Task The_command_channel_writes_one_file_and_no_temp_file_is_left()
    {
        string dir = Path.Combine(Path.GetTempPath(), "kodo-cmd-" + Guid.NewGuid().ToString("N"));
        try
        {
            var channel = new FileSentinelCommandChannel(dir, TimeProvider.System);

            Assert.True(channel.TrySend("restart", "key-0000001"));

            string folder = Path.Combine(dir, FileSentinelCommandChannel.FolderName);
            string file = Assert.Single(Directory.GetFiles(folder));
            Assert.EndsWith(".json", file, StringComparison.Ordinal);
            Assert.Contains("\"restart\"", await File.ReadAllTextAsync(file, _ct), StringComparison.Ordinal);
        }
        finally
        {
            if (Directory.Exists(dir))
            {
                Directory.Delete(dir, true);
            }
        }
    }

    [Fact]
    public async Task The_unattended_restart_setting_skips_approval_for_restart_only()
    {
        var time = new FakeTimeProvider(new DateTimeOffset(2026, 11, 30, 6, 0, 0, TimeSpan.Zero));
        var store = new Store(time);
        var restart = new Runner("restart", KodoActionResult.Handed("ok"));
        var rollback = new Runner("rollback", KodoActionResult.Handed("ok"));
        var responder = new KodoResponder(store, store, [restart, rollback], time, Cdax.Kodo.Responder.UnattendedRecoveries.Parse(["host_restart"]));

        var restarted = await responder.HandleAsync(Request("restart"), _ct);
        var rolled = await responder.HandleAsync(Request("rollback"), _ct);

        Assert.Equal("started_unattended", restarted.Code);
        Assert.Equal(1, restart.Runs);
        Assert.Equal("approval_pending", rolled.Code);
        Assert.Equal(0, rollback.Runs);
        Assert.Equal("kodo.control.rollback", Assert.Single(store.Rows.Values).Tool);
    }

    [Fact]
    public void The_unattended_setting_accepts_only_the_two_names_and_refuses_the_whole_list_otherwise()
    {
        var good = KodoServiceCollectionExtensions.ReadOptions(new ConfigurationBuilder().AddInMemoryCollection(
            new Dictionary<string, string?> { ["Bazaar:Kodo:Settings:kodo.recover.unattended"] = "host_restart,slot_switch" }).Build().GetSection("Bazaar:Kodo"));
        var bad = KodoServiceCollectionExtensions.ReadOptions(new ConfigurationBuilder().AddInMemoryCollection(
            new Dictionary<string, string?> { ["Bazaar:Kodo:Settings:kodo.recover.unattended"] = "host_restart,rollback" }).Build().GetSection("Bazaar:Kodo"));

        Assert.Equal(2, good.UnattendedRecoveries.Count);
        Assert.Empty(bad.UnattendedRecoveries);
        Assert.Contains(bad.SettingErrors, e => e.StartsWith("kodo.recover.unattended", StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_runner_that_owns_its_approval_is_not_gated_twice_and_pending_is_accepted()
    {
        var time = new FakeTimeProvider(new DateTimeOffset(2026, 11, 30, 6, 0, 0, TimeSpan.Zero));
        var store = new Store(time);
        var runner = new OwnApprovalRunner();
        var responder = new KodoResponder(store, store, [runner], time);

        var outcome = await responder.HandleAsync(Request("incidentExit"), _ct);

        Assert.True(outcome.Accepted);
        Assert.Equal("approval_pending", outcome.Code);
        Assert.Empty(store.Rows);
    }

    private sealed class OwnApprovalRunner : IKodoActionRunner
    {
        public string Control => "incidentExit";

        public bool OwnsApproval => true;

        public ValueTask<KodoActionResult> RunAsync(KodoActionRequest request, CancellationToken cancellationToken) =>
            ValueTask.FromResult(KodoActionResult.AwaitingApproval("wait"));
    }

    [Fact]
    public async Task The_gate_is_pending_then_approved_only_with_a_signature_and_never_on_a_mismatch()
    {
        var time = new FakeTimeProvider(new DateTimeOffset(2026, 11, 30, 6, 0, 0, TimeSpan.Zero));
        var store = new Store(time);
        var gate = new OwnerApprovalGate(store, store, time);
        var request = new Cdax.Kodo.Responder.ApprovalRequest("run-1", "rb", 1, "exit", "incident.exit", "digest-1", Cdax.Kodo.Responder.RunbookRisk.High, true, false, "incidentExit");

        var first = await gate.RequestAsync(request, _ct);
        var again = await gate.RequestAsync(request, _ct);
        store.Decide(ApprovalStatus.Approved, signed: false);
        var unsigned = await gate.RequestAsync(request, _ct);
        store.Decide(ApprovalStatus.Approved, signed: true);
        var signed = await gate.RequestAsync(request, _ct);

        Assert.Equal(Cdax.Kodo.Responder.ApprovalDecision.Pending, first.Decision);
        Assert.Equal(first.ApprovalId, again.ApprovalId);
        Assert.Single(store.Rows);
        Assert.False(unsigned.StepUpSatisfied);
        Assert.Equal(Cdax.Kodo.Responder.ApprovalDecision.Approved, signed.Decision);
        Assert.True(signed.StepUpSatisfied);
        Assert.Equal("digest-1", signed.RequestDigest);
    }

    [Fact]
    public async Task Incident_exit_with_no_controller_or_no_incident_says_so()
    {
        var none = await new IncidentExitRunner(null).RunAsync(new KodoActionRequest("incidentExit", "key-0000001", _owner), _ct);

        Assert.False(none.Started);
        Assert.Equal("no_incident_support", none.Code);
    }
}
