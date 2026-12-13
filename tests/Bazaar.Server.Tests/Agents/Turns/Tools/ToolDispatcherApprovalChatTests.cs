using System.Security.Cryptography;
using System.Text;
using Bazaar.Approvals;
using Bazaar.Contracts.Gateway;
using Bazaar.LoopGuard.Abstractions;
using Bazaar.Server.Agents;
using Bazaar.Server.Agents.LoopGuard;
using Bazaar.Server.Agents.Turns;
using Bazaar.Server.Agents.Turns.Posting;
using Bazaar.Server.Agents.Turns.Tools;
using Bazaar.Server.Gc.Body;
using Bazaar.Server.Gc.Mentions;
using Bazaar.Server.Gc.Write;
using Bazaar.Server.GcPing;
using Bazaar.Server.Security.Approvals;
using Bazaar.Server.Security.ApprovalNotices;
using Bazaar.Server.Security.Policy;
using Bazaar.Server.Security.Taint;
using Bazaar.Server.Tests.Security.Policy;
using Bazaar.Souls.Abstractions;

namespace Bazaar.Server.Tests.Agents.Turns.Tools;

/// <summary>
/// The Tier 2 approval chat lines through the real dispatcher, broker, notifier, agent pinger and agent post sink (docs 01 and 15; owner
/// rule: GCs are visual). The log writer is a recording fake, so the assertion is on the exact GC events the sink appends. The same lines
/// over a real host are asserted in <c>ApprovalChatLinesTests</c> for the outcome side; the host has no Tier 2 tool to file one.
/// </summary>
public sealed class ToolDispatcherApprovalChatTests : IDisposable
{
    private const string DeviceId = "device-1";
    private static readonly Guid _agentId = Guid.Parse("0196a6f0-0000-7000-8000-000000000701");
    private static readonly Guid _ownerId = Guid.Parse("0196a6f0-0000-7000-8000-000000000702");
    private static readonly Guid _gcId = Guid.Parse("0196a6f0-0000-7000-8000-000000000703");
    private static readonly SoulRef _soul = new(Guid.Parse("0196a6f0-0000-7000-8000-000000000704"), 1);
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private readonly ECDsa _key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
    private readonly InMemoryApprovalStore _store = new();
    private readonly ApprovalService _service;
    private readonly RecordingLog _log = new();
    private readonly SystemPings _system = new();
    private readonly ToolDispatcher _dispatcher;

    public ToolDispatcherApprovalChatTests()
    {
        var keys = new InMemoryOwnerKeyRegistry();
        keys.Register(new OwnerDeviceKey("owner", DeviceId, _key.ExportSubjectPublicKeyInfo()));
        var roster = new GcMentionRoster(_ownerId, [new GcMentionMember(_agentId, "ada"), new GcMentionMember(_ownerId, "dom")]);
        var sink = new GcAgentPostSink(_log, new PlaintextGcBodyCodec(), new AllowGuard(), new Souls(), new Directory(roster), new Inbox());
        var notifier = new GcApprovalNotifier(new AgentPinger(sink, new Directory(roster)), _system);
        _service = new ApprovalService(_store, keys, new InMemoryRateBucketStore(), new ApprovalOptions(), notifier);
        _dispatcher = new ToolDispatcher(
            new FakeToolRegistry(("repo.push", new FakeTool(_ => Task.FromResult("{}")))),
            new ToolPolicyEngine(PolicyFixtures.Standard(), new InMemoryRateBucketStore(), PolicyOptions.Default),
            new FakeSessionTaintStore(SessionTaint.Clean),
            new FakeInFlightCallStore(),
            new FakeAuditLog(),
            new FixedClock(PolicyFixtures._now),
            grants: new ApprovalServiceToolGrantBroker(_service, _store, notifier));
    }

    public void Dispose() => _key.Dispose();

    [Fact]
    public async Task A_filed_request_is_said_by_the_agent_in_the_gc_with_the_approval_attached_and_the_decision_is_said_back()
    {
        var call = new ToolDispatchRequest(_agentId, Guid.NewGuid(), Guid.NewGuid(), TurnRole.Actor, new ModelToolCall("call-1", "repo.push", "{}"), Idempotent: false)
            with
        { GcId = _gcId.ToString("D") };

        var result = await _dispatcher.InvokeAsync(call, Ct);
        await _dispatcher.InvokeAsync(call with { Call = new ModelToolCall("call-2", "repo.push", "{}") }, Ct);

        Assert.Equal(ToolDispatchOutcome.PendingApproval, result.Outcome);
        var row = Assert.Single(await _store.ListAllAsync());
        var filed = Assert.Single(_log.Requests);
        Assert.Equal((_gcId, _agentId), (filed.GcId, filed.AuthorId));
        var text = Encoding.UTF8.GetString(filed.Message!.BodyCiphertext.Span);
        Assert.StartsWith("@dom ", text, StringComparison.Ordinal);
        Assert.Contains("approval needed: repo.push", text, StringComparison.Ordinal);
        var attached = Assert.Single(filed.Refs);
        Assert.Equal(("approval", row.Id.ToString("D")), (attached.Kind, attached.Id));

        var message = ApprovalSignature.Message(row.Id, ApprovalDecision.Approve, row.ArgsHash, row.ExpiresAt, DeviceId);
        var signature = _key.SignData(message, HashAlgorithmName.SHA256, DSASignatureFormat.IeeeP1363FixedFieldConcatenation);
        var decided = await _service.DecideAsync(row.Id, ApprovalDecision.Approve, DeviceId, signature, PolicyFixtures._now.AddMinutes(1), Ct);

        Assert.Equal(ApprovalService.DecisionOutcome.Recorded, decided.Outcome);
        var outcome = Assert.Single(_system.Posts);
        Assert.Equal(_gcId, outcome.Gc);
        Assert.Contains(outcome.Parts, p => p is MentionPart m && m.PrincipalId == _agentId);
        Assert.Contains(outcome.Parts.OfType<TextPart>(), t => t.Value.Contains("approved repo.push", StringComparison.Ordinal));
    }

    private sealed class RecordingLog : IGcLogWriter
    {
        public List<AppendRequest> Requests { get; } = [];

        public Task<AppendResult> AppendAsync(AppendRequest request, CancellationToken ct)
        {
            Requests.Add(request);
            return Task.FromResult(new AppendResult(request.GcId, Requests.Count, Guid.NewGuid(), Duplicate: false, DateTimeOffset.UnixEpoch));
        }

        public Task<IReadOnlyList<AppendResult>> AppendManyAsync(IReadOnlyList<AppendRequest> requests, CancellationToken ct) => throw new NotSupportedException();
    }

    private sealed class AllowGuard : ILoopGuard
    {
        public GuardVerdict Check(LoopEvent loopEvent) => GuardVerdict.Ok;

        public bool ScoredWakeWithinCap(string agentId) => true;
    }

    private sealed class Souls : ISoulBindings
    {
        public ValueTask<SoulRef?> ResolveAsync(Guid id, CancellationToken cancellationToken) => ValueTask.FromResult<SoulRef?>(id == _agentId ? _soul : null);

        public ValueTask<bool> IsValidStampAsync(Guid id, SoulRef stamp, CancellationToken cancellationToken) => ValueTask.FromResult(id == _agentId && stamp == _soul);
    }

    private sealed class Directory(GcMentionRoster roster) : IGcMentionDirectory
    {
        public Task<GcMentionRoster> LoadAsync(Guid gcId, CancellationToken ct) => Task.FromResult(roster);
    }

    private sealed class Inbox : IInboxRowWriter
    {
        public Task<int> WriteAsync(IReadOnlyList<InboxRow> rows, CancellationToken ct) => Task.FromResult(rows.Count);

        public Task<int> WriteAsync(System.Data.Common.DbTransaction tx, IReadOnlyList<InboxRow> rows, CancellationToken ct) => Task.FromResult(rows.Count);
    }

    private sealed class SystemPings : IGcPinger
    {
        public List<(Guid Gc, IReadOnlyList<PingPart> Parts)> Posts { get; } = [];

        public Task<GcMentionRoster> MembersAsync(Guid gcId, CancellationToken ct) => Task.FromResult(new GcMentionRoster(_ownerId, []));

        public Task<PingResult> PostAsync(Guid gcId, Guid sealAsAgentId, string key, IReadOnlyList<PingPart> parts, CancellationToken ct)
        {
            Posts.Add((gcId, parts));
            return Task.FromResult(new PingResult(true, false, 1, [], []));
        }

        public Task<bool> JoinAsync(Guid gcId, Guid principalId, string key, CancellationToken ct) => Task.FromResult(true);
    }
}
