using System.Collections.Concurrent;
using Bazaar.Contracts.Gateway;
using Bazaar.Server.Agents;
using Bazaar.Server.Agents.Data;
using Bazaar.Server.Agents.Inbox;
using Bazaar.Server.Agents.Turns;
using Bazaar.Server.Agents.Turns.Start;
using Bazaar.Server.Agents.Turns.Tools;
using Bazaar.Server.Security.Policy;
using Bazaar.Server.Security.Taint;
using Bazaar.Server.Tests.Security.Policy;

namespace Bazaar.Server.Tests.Agents.Turns.Tools;

/// <summary>
/// Doc 06, "Session key": hard taint set in one turn of a card still gates the next turn of the same card, and reaches no other card
/// and no wake without a card. The real <see cref="TurnStarter"/> picks the session, and the real <see cref="ToolDispatcher"/> and
/// <see cref="ToolPolicyEngine"/> decide; the scheduler hands every wake a fresh session id, as it does in production.
/// </summary>
public sealed class TaskSessionTaintTests
{
    private static readonly Guid _agent = Guid.CreateVersion7();

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static readonly ToolCapability _capture = new(
        "screen.capture", ToolTier.Autonomous, CapabilityClass.Read, SessionRoles.Reader | SessionRoles.Actor, ResultTaint: ToolResultTaint.Hard);

    [Fact]
    public async Task Hard_taint_of_turn_one_blocks_the_guarded_tool_in_turn_two_of_the_same_card_only()
    {
        var store = new KeyedTaintStore();
        var push = new FakeTool(_ => Task.FromResult("{}"));
        var dispatcher = new ToolDispatcher(
            new FakeToolRegistry(("screen.capture", new FakeTool(_ => Task.FromResult("""{"frame":1}"""))), ("repo.push", push)),
            new ToolPolicyEngine(CapabilityRegistry.Create([PolicyFixtures._tier2, _capture]), new InMemoryRateBucketStore(), new PolicyOptions(Tier2WhenUntainted.HardTaintOnly)),
            store,
            new FakeInFlightCallStore(),
            new FakeAuditLog(),
            new FixedClock(PolicyFixtures._now));
        var cardA = Guid.CreateVersion7();
        var cardB = Guid.CreateVersion7();

        // Turn 1 of card A reads something hard-tainted.
        Assert.Equal(ToolDispatchOutcome.Executed, await TurnAsync(dispatcher, CardWake(cardA, 1), "screen.capture"));
        // Turn 2 of card A, on a fresh scheduler session: the guarded tool is held for approval.
        Assert.Equal(ToolDispatchOutcome.PendingApproval, await TurnAsync(dispatcher, CardWake(cardA, 2), "repo.push"));
        Assert.Equal(0, push.RunCount);
        // Another card, and a wake that names no card, are clean.
        Assert.Equal(ToolDispatchOutcome.Executed, await TurnAsync(dispatcher, CardWake(cardB, 1), "repo.push"));
        Assert.Equal(ToolDispatchOutcome.Executed, await TurnAsync(dispatcher, [new InboxRow(Guid.CreateVersion7(), "mention", 4, null, null, null)], "repo.push"));
        Assert.Equal(2, push.RunCount);
    }

    private static InboxRow[] CardWake(Guid card, int n) =>
        [new InboxRow(Guid.CreateVersion7(), InboxKind.Assignment, 4, null, null, $"kanban:assign:{card:D}:{n}")];

    /// <summary>Starts one turn through the real starter; the runner dispatches one tool call in the session the starter chose.</summary>
    private static async Task<ToolDispatchOutcome> TurnAsync(ToolDispatcher dispatcher, InboxRow[] due, string tool)
    {
        var runner = new DispatchingRunner(dispatcher, tool);
        var starter = new TurnStarter(new Reader(due), new Depths(), runner, new TurnStarterOptions());
        await starter.StartAsync(
            new TurnStartRequest(_agent, Guid.CreateVersion7(), TurnRole.Actor, "holder", string.Empty, [tool], 5), Ct);
        return runner.Outcome;
    }

    private sealed class DispatchingRunner(ToolDispatcher dispatcher, string tool) : ITurnRunner
    {
        public ToolDispatchOutcome Outcome { get; private set; }

        public async Task<TurnRunOutcome> RunAsync(TurnRunRequest request, CancellationToken cancellationToken)
        {
            var call = new ModelToolCall("call-" + Guid.NewGuid().ToString("N"), tool, "{}");
            var result = await dispatcher.InvokeAsync(
                new ToolDispatchRequest(request.AgentId, Guid.CreateVersion7(), request.SessionId, request.Role, call, Idempotent: false), cancellationToken);
            Outcome = result.Outcome;
            return new TurnRunOutcome(Guid.CreateVersion7(), TurnEndReason.FinalMessage, "done", 1);
        }
    }

    private sealed class Reader(IReadOnlyList<InboxRow> rows) : IDueInboxReader
    {
        public Task<IReadOnlyList<InboxRow>> PeekDueAsync(Guid agentId, int limit, CancellationToken ct) => Task.FromResult(rows);
    }

    private sealed class Depths : IWakeChainDepthSource
    {
        public Task<int?> ChainDepthAsync(string inboxKind, string? sourceRef, CancellationToken ct) => Task.FromResult<int?>(null);
    }

    /// <summary>One taint per session id, never lowered, like the Postgres store.</summary>
    private sealed class KeyedTaintStore : ISessionTaintStore
    {
        private readonly ConcurrentDictionary<Guid, SessionTaint> _taint = new();

        public Task<SessionTaint> LoadAsync(Guid sessionId, CancellationToken cancellationToken) =>
            Task.FromResult(_taint.GetValueOrDefault(sessionId, SessionTaint.Clean));

        public Task SaveAsync(Guid sessionId, SessionTaint taint, CancellationToken cancellationToken)
        {
            _taint[sessionId] = taint;
            return Task.CompletedTask;
        }
    }
}
