using System.Security.Cryptography;
using Bazaar.Approvals;
using Bazaar.Contracts.Gateway;
using Bazaar.Server.Agents;
using Bazaar.Server.Agents.Turns;
using Bazaar.Server.Agents.Turns.Tools;
using Bazaar.Server.Security.Approvals;
using Bazaar.Server.Security.Policy;
using Bazaar.Server.Security.Taint;
using Bazaar.Server.Tests.Security.Policy;

namespace Bazaar.Server.Tests.Agents.Turns.Tools;

/// <summary>
/// Tier 2 grants through the general dispatcher (doc 15, "Approval flow"): the real policy engine, the real approval service and
/// the broker, with an owner device key that signs the decisions the way the phone does.
/// </summary>
public sealed class ToolDispatcherGrantTests : IDisposable
{
    private const string DeviceId = "device-1";

    private static readonly Guid _agentId = Guid.Parse("0196a6f0-0000-7000-8000-000000000601");
    private static readonly Guid _turnId = Guid.Parse("0196a6f0-0000-7000-8000-000000000602");
    private static readonly Guid _sessionId = Guid.Parse("0196a6f0-0000-7000-8000-000000000603");
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private readonly ECDsa _key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
    private readonly InMemoryApprovalStore _store = new();
    private readonly ApprovalService _service;
    private readonly FakeAuditLog _audit = new();

    public ToolDispatcherGrantTests()
    {
        var keys = new InMemoryOwnerKeyRegistry();
        keys.Register(new OwnerDeviceKey("owner", DeviceId, _key.ExportSubjectPublicKeyInfo()));
        _service = new ApprovalService(_store, keys, new InMemoryRateBucketStore(), new ApprovalOptions());
    }

    public void Dispose() => _key.Dispose();

    private sealed class Notices : IApprovalNotifier
    {
        public readonly List<(Guid Id, Guid? Gc, string? Note, Guid? Turn)> Filed = [];

        public ValueTask FiledAsync(ApprovalRequest request, Guid? turnId, CancellationToken ct = default)
        {
            Filed.Add((request.Id, request.GcId, request.Note, turnId));
            return ValueTask.CompletedTask;
        }

        public ValueTask DecidedAsync(ApprovalRequest request, ApprovalOutcomeKind outcome, CancellationToken ct = default) => ValueTask.CompletedTask;
    }

    private ToolDispatcher Dispatcher(SessionTaint taint, FakeTool tool, string name, bool withBroker = true, IApprovalNotifier? notifier = null) =>
        new(
            new FakeToolRegistry((name, tool)),
            new ToolPolicyEngine(PolicyFixtures.Standard(), new InMemoryRateBucketStore(), PolicyOptions.Default),
            new FakeSessionTaintStore(taint),
            new FakeInFlightCallStore(),
            _audit,
            new FixedClock(PolicyFixtures._now),
            grants: withBroker ? new ApprovalServiceToolGrantBroker(_service, _store, notifier) : null);

    private static ToolDispatchRequest Request(string tool, string args = "{}", string callId = "call-1") =>
        new(_agentId, _turnId, _sessionId, TurnRole.Actor, new ModelToolCall(callId, tool, args), Idempotent: false);

    private async Task<ApprovalRequest> OnlyRowAsync(ApprovalStatus expected)
    {
        var rows = await _store.ListAllAsync();
        var row = Assert.Single(rows);
        Assert.Equal(expected, row.Status);
        return row;
    }

    private async Task DecideAsync(ApprovalRequest row, ApprovalDecision decision)
    {
        var message = ApprovalSignature.Message(row.Id, decision, row.ArgsHash, row.ExpiresAt, DeviceId);
        var signature = _key.SignData(message, HashAlgorithmName.SHA256, DSASignatureFormat.IeeeP1363FixedFieldConcatenation);
        var result = await _service.DecideAsync(row.Id, decision, DeviceId, signature, PolicyFixtures._now.AddMinutes(1), Ct);
        Assert.Equal(ApprovalService.DecisionOutcome.Recorded, result.Outcome);
    }

    [Fact]
    public async Task An_unapproved_tier_2_call_stays_pending_and_files_one_owner_request()
    {
        var tool = new FakeTool(_ => Task.FromResult("{}"));
        var dispatcher = Dispatcher(SessionTaint.Clean, tool, "repo.push");

        var first = await dispatcher.InvokeAsync(Request("repo.push"), Ct);
        var again = await dispatcher.InvokeAsync(Request("repo.push", callId: "call-2"), Ct);

        Assert.Equal(ToolDispatchOutcome.PendingApproval, first.Outcome);
        Assert.Equal(ToolDispatchOutcome.PendingApproval, again.Outcome);
        Assert.Equal(0, tool.RunCount);
        var row = await OnlyRowAsync(ApprovalStatus.Pending);
        Assert.Equal(_agentId.ToString("D"), row.AgentId);
        Assert.Equal("repo.push", row.Tool);
        Assert.Equal(Convert.ToHexStringLower(row.ArgsHash), first.ApprovalArgsHash);
        Assert.All(_audit.Entries, e => Assert.Contains($"\"approval_id\":\"{row.Id:D}\"", e.Payload));
    }

    [Fact]
    public async Task A_request_from_a_gc_turn_records_the_chat_and_note_and_tells_the_chat_once()
    {
        var notices = new Notices();
        var gc = Guid.NewGuid();
        var dispatcher = Dispatcher(SessionTaint.Clean, new FakeTool(_ => Task.FromResult("{}")), "repo.push", notifier: notices);
        var call = Request("repo.push") with { GcId = gc.ToString("D") };

        await dispatcher.InvokeAsync(call, Ct);
        await dispatcher.InvokeAsync(call with { Call = new ModelToolCall("call-2", "repo.push", "{}") }, Ct);

        var row = await OnlyRowAsync(ApprovalStatus.Pending);
        Assert.Equal(gc, row.GcId);
        Assert.Equal("OwnerApprovalRequired", row.Note);
        var filed = Assert.Single(notices.Filed);
        Assert.Equal((row.Id, (Guid?)gc, (Guid?)_turnId), (filed.Id, filed.Gc, filed.Turn));
    }

    [Fact]
    public async Task An_owner_approved_tier_2_call_runs_once_and_the_grant_is_consumed()
    {
        var tool = new FakeTool(_ => Task.FromResult("""{"pushed":true}"""));
        var dispatcher = Dispatcher(SessionTaint.Clean, tool, "repo.push");
        await dispatcher.InvokeAsync(Request("repo.push"), Ct);
        await DecideAsync(await OnlyRowAsync(ApprovalStatus.Pending), ApprovalDecision.Approve);

        var ran = await dispatcher.InvokeAsync(Request("repo.push", callId: "call-2"), Ct);

        Assert.Equal(ToolDispatchOutcome.Executed, ran.Outcome);
        Assert.Equal("""{"pushed":true}""", ran.ResultJson);
        Assert.Equal(1, tool.RunCount);
        await OnlyRowAsync(ApprovalStatus.Consumed);

        // Single use: the same call again needs a new approval.
        var third = await dispatcher.InvokeAsync(Request("repo.push", callId: "call-3"), Ct);
        Assert.Equal(ToolDispatchOutcome.PendingApproval, third.Outcome);
        Assert.Equal(1, tool.RunCount);
    }

    [Fact]
    public async Task A_denied_request_does_not_run_the_call()
    {
        var tool = new FakeTool(_ => Task.FromResult("{}"));
        var dispatcher = Dispatcher(SessionTaint.Clean, tool, "repo.push");
        await dispatcher.InvokeAsync(Request("repo.push"), Ct);
        await DecideAsync(await OnlyRowAsync(ApprovalStatus.Pending), ApprovalDecision.Deny);

        var result = await dispatcher.InvokeAsync(Request("repo.push", callId: "call-2"), Ct);

        Assert.Equal(ToolDispatchOutcome.PendingApproval, result.Outcome);
        Assert.Equal(0, tool.RunCount);
    }

    [Fact]
    public async Task An_approval_for_other_arguments_does_not_cover_the_call()
    {
        var tool = new FakeTool(_ => Task.FromResult("{}"));
        var dispatcher = Dispatcher(SessionTaint.Clean, tool, "repo.push");
        await dispatcher.InvokeAsync(Request("repo.push", """{"branch":"a"}"""), Ct);
        await DecideAsync(await OnlyRowAsync(ApprovalStatus.Pending), ApprovalDecision.Approve);

        var other = await dispatcher.InvokeAsync(Request("repo.push", """{"branch":"b"}""", "call-2"), Ct);

        Assert.Equal(ToolDispatchOutcome.PendingApproval, other.Outcome);
        Assert.Equal(0, tool.RunCount);
        Assert.Equal(2, (await _store.ListAllAsync()).Count);
    }

    [Fact]
    public async Task A_hard_tainted_tier_2_call_runs_only_with_its_own_approval()
    {
        var tool = new FakeTool(_ => Task.FromResult("{}"));
        var clean = Dispatcher(SessionTaint.Clean, tool, "repo.push");
        await clean.InvokeAsync(Request("repo.push"), Ct);
        await DecideAsync(await OnlyRowAsync(ApprovalStatus.Pending), ApprovalDecision.Approve);

        // The approval was bound to a clean session. The hash includes the taint sources, so a hard session is not covered.
        var hard = Dispatcher(PolicyFixtures.Hard(), tool, "repo.push");
        var blocked = await hard.InvokeAsync(Request("repo.push", callId: "call-2"), Ct);
        Assert.Equal(ToolDispatchOutcome.PendingApproval, blocked.Outcome);
        Assert.Equal("HardTaintTier2", blocked.Reason);
        Assert.Equal(0, tool.RunCount);

        var hardRow = (await _store.ListAllAsync()).Single(r => r.Status == ApprovalStatus.Pending);
        await DecideAsync(hardRow, ApprovalDecision.Approve);
        var ran = await hard.InvokeAsync(Request("repo.push", callId: "call-3"), Ct);
        Assert.Equal(ToolDispatchOutcome.Executed, ran.Outcome);
        Assert.Equal(1, tool.RunCount);
    }

    [Fact]
    public async Task A_denied_tool_files_nothing_and_never_runs()
    {
        var tool = new FakeTool(_ => Task.FromResult("{}"));
        var result = await Dispatcher(SessionTaint.Clean, tool, "secret.export").InvokeAsync(Request("secret.export"), Ct);

        Assert.Equal(ToolDispatchOutcome.Denied, result.Outcome);
        Assert.Empty(await _store.ListAllAsync());
        Assert.Equal(0, tool.RunCount);
    }

    [Fact]
    public async Task Without_a_broker_a_tier_2_call_stays_pending_and_files_nothing()
    {
        var tool = new FakeTool(_ => Task.FromResult("{}"));
        var result = await Dispatcher(SessionTaint.Clean, tool, "repo.push", withBroker: false).InvokeAsync(Request("repo.push"), Ct);

        Assert.Equal(ToolDispatchOutcome.PendingApproval, result.Outcome);
        Assert.Empty(await _store.ListAllAsync());
        Assert.Equal(0, tool.RunCount);
    }
}
