using Bazaar.Server.Identity;
using Bazaar.Server.Identity.Leases;
using Bazaar.Server.Security.Approvals;
using Bazaar.Server.Security.Policy;
using Bazaar.Server.Security.Taint;
using Microsoft.Extensions.Time.Testing;

namespace Bazaar.Server.Tests.Identity.Leases;

public sealed class IdentityServiceTests
{
    private const string _agent = "agent-a";
    private const string _otherAgent = "agent-b";
    private const string _service = "github";

    private static readonly DateTimeOffset _start = new(2026, 10, 30, 9, 0, 0, TimeSpan.Zero);

    private static AccessRequest Read(string agent = _agent) =>
        new(agent, _service, "read_issues", "triage");

    private static AccessRequest Write(string agent = _agent) =>
        new(agent, _service, "write_comment", "reply");

    private static Harness Build(Func<AccessRequest, ToolTier>? tierFor = null, IIdentityAudit? audit = null, params ILeaseObserver[] observers)
    {
        var time = new FakeTimeProvider(_start);
        var agents = new FakeAgentState();
        var directory = new InMemoryCredentialDirectory();
        directory.Add(_agent, _service, new CredentialId(Guid.CreateVersion7()));
        var leases = new InMemoryCredentialLeaseStore(time);
        var recorder = new RecordingAudit();
        var approvals = new FakeApprovals();
        var store = new InMemoryApprovalStore();
        var enqueuer = new OwnerApprovalEnqueuer(store, new InMemoryRateBucketStore(), time: time);
        var queue = new OwnerApprovalFiler(() => enqueuer, () => store, leases, time);
        var service = new IdentityService(
            new IdentityOptions(),
            agents,
            directory,
            leases,
            audit ?? recorder,
            approvals,
            time,
            tierFor,
            observers,
            approvalQueue: queue);
        return new Harness(service, agents, leases, recorder, approvals, time, store);
    }

    [Fact]
    public async Task ThrowingAudit_Denies_AndIssuesNoLease()
    {
        var harness = Build(audit: new ThrowingAudit());

        var decision = await harness.Service.RequestAccessAsync(Read(), TestContext.Current.CancellationToken);

        Assert.IsType<Denied>(decision);
        Assert.Empty(await harness.Leases.ListActiveAsync(_agent, TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task AuditIsWrittenBeforeLeaseIsIssued()
    {
        var harness = Build();

        var decision = await harness.Service.RequestAccessAsync(Read(), TestContext.Current.CancellationToken);

        var granted = Assert.IsType<Granted>(decision);
        Assert.Single(harness.Audit.Entries);
        Assert.Equal("lease.issued", harness.Audit.Entries[0].Kind);
        Assert.Contains(granted.Lease.Value.ToString(), harness.Audit.Entries[0].Payload);
        Assert.DoesNotContain("secret", harness.Audit.Entries[0].Payload, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task QuarantinedAgent_IsDenied_AndItsLeasesAreRevoked()
    {
        var harness = Build();
        var granted = Assert.IsType<Granted>(await harness.Service.RequestAccessAsync(Read(), TestContext.Current.CancellationToken));

        harness.Agents.Quarantine(_agent);
        var decision = await harness.Service.RequestAccessAsync(Read(), TestContext.Current.CancellationToken);

        Assert.IsType<Denied>(decision);
        Assert.Null(await harness.Leases.GetAsync(granted.Lease, _agent, TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task MissingAccount_ReturnsHumanRequired()
    {
        var harness = Build();

        var decision = await harness.Service.RequestAccessAsync(Read(_otherAgent), TestContext.Current.CancellationToken);

        Assert.IsType<HumanRequired>(decision);
        Assert.Empty(harness.Audit.Entries);
    }

    [Fact]
    public async Task CookielessRequest_ForAnotherAgentsCredential_IsRefused()
    {
        var harness = Build();
        var granted = Assert.IsType<Granted>(await harness.Service.RequestAccessAsync(Read(), TestContext.Current.CancellationToken));

        // The lease belongs to _agent; a lookup naming another agent finds nothing.
        Assert.Null(await harness.Leases.GetAsync(granted.Lease, _otherAgent, TestContext.Current.CancellationToken));
        Assert.IsType<HumanRequired>(await harness.Service.RequestAccessAsync(Read(_otherAgent), TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task HardTaint_Tier2_IsDenied_EvenWithAnApproval()
    {
        var harness = Build();
        harness.Agents.SetTaint(_agent, TaintState.Hard);
        harness.Approvals.Grant(Guid.CreateVersion7());

        var decision = await harness.Service.RequestAccessAsync(Write(), TestContext.Current.CancellationToken);

        Assert.IsType<Denied>(decision);
        Assert.Empty(harness.Audit.Entries);
    }

    [Fact]
    public async Task HardTaint_EscalatesTier1ToTier2_AndDenies()
    {
        var harness = Build();
        harness.Agents.SetTaint(_agent, TaintState.Hard);

        var decision = await harness.Service.RequestAccessAsync(Read(), TestContext.Current.CancellationToken);

        Assert.IsType<Denied>(decision);
    }

    [Fact]
    public async Task SoftTaint_DoesNotBlockTier2_ItStillNeedsApproval()
    {
        var harness = Build();
        harness.Agents.SetTaint(_agent, TaintState.Soft);

        var decision = await harness.Service.RequestAccessAsync(Write(), TestContext.Current.CancellationToken);

        Assert.IsType<NeedsApproval>(decision);
    }

    [Fact]
    public async Task Tier2_WithoutApproval_NeedsApproval()
    {
        var harness = Build();

        var decision = await harness.Service.RequestAccessAsync(Write(), TestContext.Current.CancellationToken);

        var needs = Assert.IsType<NeedsApproval>(decision);
        Assert.Equal(ToolTier.OwnerApproves, needs.Tier);
        Assert.Empty(harness.Audit.Entries);

        // The id it returns is the id of a pending row in the owner approval queue, filed for this agent.
        var row = await harness.Store.GetAsync(needs.ApprovalId, TestContext.Current.CancellationToken);
        Assert.NotNull(row);
        Assert.Equal(ApprovalStatus.Pending, row.Status);
        Assert.Equal(_agent, row.AgentId);
        Assert.Equal(OwnerApprovalFiler.ToolName, row.Tool);
        Assert.Equal(Guid.Empty, row.SessionId);
    }

    [Fact]
    public async Task Tier2_Repeat_ReturnsTheSamePendingApproval_AndFilesNoSecondRow()
    {
        var harness = Build();

        var first = Assert.IsType<NeedsApproval>(await harness.Service.RequestAccessAsync(Write(), TestContext.Current.CancellationToken));
        var second = Assert.IsType<NeedsApproval>(await harness.Service.RequestAccessAsync(Write(), TestContext.Current.CancellationToken));

        Assert.Equal(first.ApprovalId, second.ApprovalId);
        Assert.Equal(1, harness.Store.Count);
    }

    [Fact]
    public async Task Tier2_ChangedPurpose_NeedsItsOwnApproval()
    {
        var harness = Build();

        var first = Assert.IsType<NeedsApproval>(await harness.Service.RequestAccessAsync(Write(), TestContext.Current.CancellationToken));
        var other = Assert.IsType<NeedsApproval>(await harness.Service.RequestAccessAsync(
            new AccessRequest(_agent, _service, "write_comment", "something else"), TestContext.Current.CancellationToken));

        Assert.NotEqual(first.ApprovalId, other.ApprovalId);
        Assert.Equal(2, harness.Store.Count);
    }

    [Fact]
    public async Task Tier2_OwnerApproval_IsFoundByTheNextRequest_IssuesOneLease_AndTheNextRequestFilesAFreshApproval()
    {
        var harness = Build();
        var needs = Assert.IsType<NeedsApproval>(await harness.Service.RequestAccessAsync(Write(), TestContext.Current.CancellationToken));
        await Decide(harness, needs.ApprovalId, ApprovalStatus.Approved);

        var granted = Assert.IsType<Granted>(await harness.Service.RequestAccessAsync(Write(), TestContext.Current.CancellationToken));
        Assert.Equal("lease.issued", Assert.Single(harness.Audit.Entries).Kind);
        Assert.Contains(needs.ApprovalId.ToString(), harness.Audit.Entries[0].Payload);
        Assert.NotNull(await harness.Leases.GetAsync(granted.Lease, _agent, TestContext.Current.CancellationToken));

        // The approval is single use: asking again files a new one instead of reusing it.
        var again = Assert.IsType<NeedsApproval>(await harness.Service.RequestAccessAsync(Write(), TestContext.Current.CancellationToken));
        Assert.NotEqual(needs.ApprovalId, again.ApprovalId);
    }

    [Fact]
    public async Task Tier2_OwnerDenial_Denies()
    {
        var harness = Build();
        var needs = Assert.IsType<NeedsApproval>(await harness.Service.RequestAccessAsync(Write(), TestContext.Current.CancellationToken));
        await Decide(harness, needs.ApprovalId, ApprovalStatus.Denied);

        Assert.IsType<Denied>(await harness.Service.RequestAccessAsync(Write(), TestContext.Current.CancellationToken));
        Assert.Empty(harness.Audit.Entries);
    }

    [Fact]
    public async Task Tier2_ExpiredApproval_FilesAFreshOne()
    {
        var harness = Build();
        var needs = Assert.IsType<NeedsApproval>(await harness.Service.RequestAccessAsync(Write(), TestContext.Current.CancellationToken));
        await Decide(harness, needs.ApprovalId, ApprovalStatus.Approved);
        harness.Time.Advance(TimeSpan.FromDays(30));

        var again = Assert.IsType<NeedsApproval>(await harness.Service.RequestAccessAsync(Write(), TestContext.Current.CancellationToken));

        Assert.NotEqual(needs.ApprovalId, again.ApprovalId);
        Assert.Empty(harness.Audit.Entries);
    }

    [Fact]
    public async Task Tier2_WithNoApprovalQueue_FailsClosed()
    {
        var time = new FakeTimeProvider(_start);
        var directory = new InMemoryCredentialDirectory();
        directory.Add(_agent, _service, new CredentialId(Guid.CreateVersion7()));
        var service = new IdentityService(
            new IdentityOptions(), new FakeAgentState(), directory, new InMemoryCredentialLeaseStore(time), new RecordingAudit(), new FakeApprovals(), time);

        Assert.IsType<Denied>(await service.RequestAccessAsync(Write(), TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task Tier2_WithNoApprovalStore_FailsClosed()
    {
        var time = new FakeTimeProvider(_start);
        var directory = new InMemoryCredentialDirectory();
        directory.Add(_agent, _service, new CredentialId(Guid.CreateVersion7()));
        var leases = new InMemoryCredentialLeaseStore(time);
        var queue = new OwnerApprovalFiler(() => null, () => null, leases, time);
        var service = new IdentityService(
            new IdentityOptions(), new FakeAgentState(), directory, leases, new RecordingAudit(), new FakeApprovals(), time, approvalQueue: queue);

        Assert.IsType<Denied>(await service.RequestAccessAsync(Write(), TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task Tier2_PurposeWithControlCharacters_IsFiledSanitised()
    {
        var harness = Build();

        var needs = Assert.IsType<NeedsApproval>(await harness.Service.RequestAccessAsync(
            new AccessRequest(_agent, _service, "write_comment", "line one\nline \"two\"\u0007"), TestContext.Current.CancellationToken));

        var row = await harness.Store.GetAsync(needs.ApprovalId, TestContext.Current.CancellationToken);
        Assert.NotNull(row);
        Assert.DoesNotContain('\u0007', row.PayloadJson);
    }

    private static async Task Decide(Harness harness, Guid approvalId, ApprovalStatus status)
    {
        var row = (await harness.Store.GetAsync(approvalId, TestContext.Current.CancellationToken))!;
        Assert.True(await harness.Store.TryReplaceAsync(
            approvalId, ApprovalStatus.Pending, row with { Status = status, DecidedBy = "owner", DecidedAt = harness.Time.GetUtcNow() }, TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task Tier2_WithApproval_IsGrantedOnce_AndTheApprovalIsSingleUse()
    {
        var harness = Build();
        var approval = Guid.CreateVersion7();
        harness.Approvals.Grant(approval);

        var first = await harness.Service.RequestAccessAsync(Write(), TestContext.Current.CancellationToken);
        Assert.IsType<Granted>(first);

        // The same approval cannot back a second lease.
        harness.Approvals.Grant(approval);
        var second = await harness.Service.RequestAccessAsync(Write(), TestContext.Current.CancellationToken);
        Assert.IsType<Denied>(second);
        Assert.Single(await harness.Leases.ListActiveAsync(_agent, TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task Grant_ExpiresAfterTheTtl()
    {
        var harness = Build();
        var granted = Assert.IsType<Granted>(await harness.Service.RequestAccessAsync(Read(), TestContext.Current.CancellationToken));

        Assert.Equal(_start.AddMinutes(15), granted.ExpiresAt);
        Assert.NotNull(await harness.Leases.GetAsync(granted.Lease, _agent, TestContext.Current.CancellationToken));

        harness.Time.Advance(TimeSpan.FromMinutes(15));

        Assert.Null(await harness.Leases.GetAsync(granted.Lease, _agent, TestContext.Current.CancellationToken));
        Assert.Empty(await harness.Leases.ListActiveAsync(_agent, TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task RevokeAgent_RemovesItsLeases_AndLeavesOthers()
    {
        var harness = Build();
        var mine = Assert.IsType<Granted>(await harness.Service.RequestAccessAsync(Read(), TestContext.Current.CancellationToken));

        await harness.Service.RevokeAsync(new AgentRevocation(_agent), TestContext.Current.CancellationToken);

        Assert.Null(await harness.Leases.GetAsync(mine.Lease, _agent, TestContext.Current.CancellationToken));
        Assert.Empty(await harness.Leases.ListActiveAsync(_agent, TestContext.Current.CancellationToken));
        Assert.Equal("lease.revoked", harness.Audit.Entries[^1].Kind);
    }

    [Fact]
    public async Task GlobalRevocation_RemovesEveryAgentsLeases()
    {
        var harness = Build();
        var mine = Assert.IsType<Granted>(await harness.Service.RequestAccessAsync(Read(), TestContext.Current.CancellationToken));

        await harness.Service.RevokeAsync(new GlobalRevocation(), TestContext.Current.CancellationToken);

        Assert.Null(await harness.Leases.GetAsync(mine.Lease, _agent, TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task DeniedTier_IsDenied()
    {
        var harness = Build(tierFor: _ => ToolTier.Denied);

        Assert.IsType<Denied>(await harness.Service.RequestAccessAsync(Read(), TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task HumanPerformsTier_ReturnsHumanRequired()
    {
        var harness = Build(tierFor: _ => ToolTier.HumanPerforms);

        Assert.IsType<HumanRequired>(await harness.Service.RequestAccessAsync(Read(), TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task DefaultTierMapping_TreatsWriteAndSpendAsTier2()
    {
        Assert.Equal(ToolTier.OwnerApproves, IdentityService.DefaultTierFor(new AccessRequest(_agent, _service, "Spend_credits", "x")));
        Assert.Equal(ToolTier.AutonomousWithNotice, IdentityService.DefaultTierFor(Read()));

        var harness = Build();
        Assert.IsType<Granted>(await harness.Service.RequestAccessAsync(Read(), TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task Observer_HearsAnIssuedLease_AfterAuditAndStore()
    {
        var observer = new RecordingObserver();
        var harness = Build(observers: observer);

        var decision = await harness.Service.RequestAccessAsync(Read(), TestContext.Current.CancellationToken);

        var granted = Assert.IsType<Granted>(decision);
        var lease = Assert.Single(observer.Issued);
        Assert.Equal(granted.Lease, lease.Id);
        Assert.Equal(_agent, lease.AgentId);
        Assert.Contains(harness.Audit.Entries, e => e.Kind == "lease.issued");
        Assert.NotNull(await harness.Leases.GetAsync(lease.Id, _agent, TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task Observer_IsNotToldOfADeniedRequest()
    {
        var observer = new RecordingObserver();
        var harness = Build(audit: new ThrowingAudit(), observers: observer);

        Assert.IsType<Denied>(await harness.Service.RequestAccessAsync(Read(), TestContext.Current.CancellationToken));

        Assert.Empty(observer.Issued);
    }

    [Fact]
    public async Task Observer_HearsAgentAndGlobalRevocation_AndAQuarantinedRequest()
    {
        var observer = new RecordingObserver();
        var harness = Build(observers: observer);

        await harness.Service.RevokeAsync(new AgentRevocation(_agent), TestContext.Current.CancellationToken);
        await harness.Service.RevokeAsync(new GlobalRevocation(), TestContext.Current.CancellationToken);
        harness.Agents.Quarantine(_otherAgent);
        await harness.Service.RequestAccessAsync(Read(_otherAgent), TestContext.Current.CancellationToken);

        Assert.Equal(3, observer.Revoked.Count);
        Assert.Equal(_agent, Assert.IsType<AgentRevocation>(observer.Revoked[0]).AgentId);
        Assert.IsType<GlobalRevocation>(observer.Revoked[1]);
        Assert.Equal(_otherAgent, Assert.IsType<AgentRevocation>(observer.Revoked[2]).AgentId);
    }

    [Fact]
    public async Task ThrowingObserver_NeverFailsTheDecision_AndTheNextObserverStillRuns()
    {
        var after = new RecordingObserver();
        var harness = Build(observers: [new ThrowingObserver(), after]);

        Assert.IsType<Granted>(await harness.Service.RequestAccessAsync(Read(), TestContext.Current.CancellationToken));
        await harness.Service.RevokeAsync(new AgentRevocation(_agent), TestContext.Current.CancellationToken);

        Assert.Single(after.Issued);
        Assert.Single(after.Revoked);
    }

    private sealed class RecordingObserver : ILeaseObserver
    {
        public List<CredentialLease> Issued { get; } = [];
        public List<RevocationScope> Revoked { get; } = [];

        public Task OnIssuedAsync(CredentialLease lease, CancellationToken ct)
        {
            Issued.Add(lease);
            return Task.CompletedTask;
        }

        public Task OnRevokedAsync(RevocationScope scope, CancellationToken ct)
        {
            Revoked.Add(scope);
            return Task.CompletedTask;
        }
    }

    private sealed class ThrowingObserver : ILeaseObserver
    {
        public Task OnIssuedAsync(CredentialLease lease, CancellationToken ct) => throw new InvalidOperationException("observer down");

        public Task OnRevokedAsync(RevocationScope scope, CancellationToken ct) => throw new InvalidOperationException("observer down");
    }

    private sealed record Harness(
        IdentityService Service,
        FakeAgentState Agents,
        InMemoryCredentialLeaseStore Leases,
        RecordingAudit Audit,
        FakeApprovals Approvals,
        FakeTimeProvider Time,
        InMemoryApprovalStore Store);

    private sealed class FakeAgentState : IAgentStateReader
    {
        private readonly Dictionary<string, TaintState> _taint = new(StringComparer.Ordinal);
        private readonly HashSet<string> _quarantined = new(StringComparer.Ordinal);

        public void SetTaint(string agentId, TaintState state) => _taint[agentId] = state;

        public void Quarantine(string agentId) => _quarantined.Add(agentId);

        public SessionTaint TaintFor(string agentId) =>
            new(_taint.GetValueOrDefault(agentId, TaintState.Clean), []);

        public bool IsQuarantined(string agentId) => _quarantined.Contains(agentId);
    }

    private sealed class RecordingAudit : IIdentityAudit
    {
        public List<(string Kind, string Payload)> Entries { get; } = [];

        public Task AppendAsync(string kind, string payloadJson, CancellationToken ct)
        {
            Entries.Add((kind, payloadJson));
            return Task.CompletedTask;
        }
    }

    private sealed class ThrowingAudit : IIdentityAudit
    {
        public Task AppendAsync(string kind, string payloadJson, CancellationToken ct) =>
            throw new InvalidOperationException("audit store unavailable");
    }

    private sealed class FakeApprovals : IAccessApprovalSource
    {
        private Guid? _next;

        public void Grant(Guid approvalId) => _next = approvalId;

        public Task<Guid?> FindApprovedAsync(AccessRequest request, CancellationToken ct = default)
        {
            var value = _next;
            _next = null;
            return Task.FromResult(value);
        }
    }
}
