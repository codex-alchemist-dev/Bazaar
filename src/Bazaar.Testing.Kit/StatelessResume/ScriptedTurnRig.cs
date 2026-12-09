using System.Collections.Concurrent;
using System.Runtime.CompilerServices;
using Bazaar.Contracts.Gateway;
using Bazaar.Server.Agents;
using Bazaar.Server.Agents.Data;
using Bazaar.Server.Agents.Turns;
using Bazaar.Server.Gateway;

namespace Bazaar.Testing.Kit.StatelessResume;

/// <summary>
/// One scripted turn over a store set: the model asks for <c>lookup</c> (idempotent) and <c>send</c> (not idempotent), then answers.
/// Five steps: model, tool, tool, model, post. The model's answer is a pure function of the request, so a re-issued call after a
/// kill answers as the first one did.
/// </summary>
internal sealed class ScriptedTurnRig(IAgentStoreSet stores, Guid agentId, Guid inboxItemId)
{
    public const string GcId = "gc-resume-1";
    public const string FinalText = "All done.";
    public const string Lookup = "lookup";
    public const string Send = "send";

    public IAgentStoreSet Stores { get; } = stores;

    public Guid AgentId { get; } = agentId;

    public Guid InboxItemId { get; } = inboxItemId;

    public ScriptedGateway Gateway { get; } = new();

    public CountingToolDispatcher Tools { get; } = new();

    public DedupingPostSink Posts { get; } = new();

    public static async Task<ScriptedTurnRig> CreateAsync(IAgentStoreSet stores, CancellationToken ct)
    {
        var agent = await stores.NewAgentAsync(ct);
        Assert.True(await stores.Inbox.EnqueueAsync(new InboxEnqueue(agent, "mention", 1, Guid.CreateVersion7(), 1), ct));
        var item = Assert.Single(await stores.Inbox.PeekDueAsync(agent, 5, ct));
        return new ScriptedTurnRig(stores, agent, item.InboxItemId);
    }

    public static TurnRunnerOptions Options() => new()
    {
        ToolCatalogue =
        [
            new ModelToolDefinition(Lookup, "Looks a thing up.", """{"type":"object"}"""),
            new ModelToolDefinition(Send, "Sends a message.", """{"type":"object"}"""),
        ],
        IdempotentTools = [Lookup],
    };

    /// <summary>A runner with no memory of any other: every part it holds is passed in, and it keeps no state between runs.</summary>
    public TurnRunner NewRunner(ITurnFaultInjector? faults = null, ITurnNoticeSink? notices = null) => new(
        Stores.Leases,
        Stores.Inbox,
        Stores.Turns,
        Stores.Steps,
        Gateway,
        new FixedAssembler(),
        Tools,
        Posts,
        TimeProvider.System,
        Options(),
        faults: faults,
        notices: notices);

    public TurnRunRequest Request(string holder) =>
        new(AgentId, Guid.CreateVersion7(), TurnRole.Actor, "mention", [InboxItemId], holder, "route", [Lookup, Send], TriggerGcId: GcId);

    /// <summary>
    /// The completed steps of a turn, in order, as text: kind, request hash and response. Abandoned and unknown steps are left out, as
    /// they are an audit trail of the run that died and not part of what the turn did.
    /// </summary>
    public async Task<IReadOnlyList<string>> TranscriptAsync(Guid turnId, CancellationToken ct) =>
        (await Stores.Steps.ListAsync(turnId, ct))
            .Where(s => s.Status == TurnStepStatus.Completed)
            .Select(s => $"{s.Kind}|{s.RequestHash}|{s.ResponseJson}")
            .ToArray();

    private sealed class FixedAssembler : ITurnContextAssembler
    {
        public Task<ContextPlan> BuildAsync(TurnContextRequest request, CancellationToken cancellationToken) =>
            Task.FromResult(new ContextPlan([new ModelMessage(ModelRole.User, "hello")], "{}"));
    }
}

/// <summary>Answers by what the request holds: no tool results yet means the two tool calls, both results means the final text.</summary>
internal sealed class ScriptedGateway : IModelGateway
{
    private readonly ConcurrentQueue<ModelRequest> _requests = new();

    public IReadOnlyList<ModelRequest> Requests => _requests.ToArray();

    public Task<EmbeddingResult> EmbedAsync(EmbeddingRequest request, CancellationToken cancellationToken) =>
        throw new NotSupportedException("The scripted gateway does not embed.");

    public async IAsyncEnumerable<ModelEvent> CallAsync(ModelRequest request, [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        _requests.Enqueue(request);
        await Task.Yield();
        if (request.Messages.Any(m => m.Role == ModelRole.Tool))
        {
            yield return new ModelEvent.TextDelta(ScriptedTurnRig.FinalText);
            yield return new ModelEvent.UsageReported(new GatewayTokenUsage(10, 0, 0, 0, 5, 0));
            yield return new ModelEvent.Done(StopReason.EndTurn, "scripted-model");
            yield break;
        }

        foreach (var (id, name) in new[] { ("c1", ScriptedTurnRig.Lookup), ("c2", ScriptedTurnRig.Send) })
        {
            yield return new ModelEvent.ToolCallStart(id, name);
            yield return new ModelEvent.ToolCallArgsDelta(id, "{}");
            yield return new ModelEvent.ToolCallEnd(id);
        }

        yield return new ModelEvent.UsageReported(new GatewayTokenUsage(10, 0, 0, 0, 5, 0));
        yield return new ModelEvent.Done(StopReason.ToolUse, "scripted-model");
    }
}

/// <summary>Counts how often each tool really ran. A result depends only on the call, so a run again answers as the first did.</summary>
internal sealed class CountingToolDispatcher : IToolDispatcher
{
    private readonly ConcurrentDictionary<string, int> _runs = new();

    public int RunsOf(string tool) => _runs.GetValueOrDefault(tool);

    public Task<ToolDispatchResult> InvokeAsync(ToolDispatchRequest request, CancellationToken cancellationToken)
    {
        _runs.AddOrUpdate(request.Call.Name, 1, (_, n) => n + 1);
        return Task.FromResult(new ToolDispatchResult(ToolDispatchOutcome.Executed, $$"""{"ran":"{{request.Call.Name}}:{{request.Call.Id}}"}"""));
    }
}

/// <summary>A post sink that, like the production one (client message id per turn), writes one post per turn and GC however often it is asked.</summary>
internal sealed class DedupingPostSink : IAgentPostSink
{
    private readonly ConcurrentDictionary<(Guid Turn, string Gc), string> _posts = new();

    public int Attempts { get; private set; }

    public IReadOnlyList<string> Distinct => _posts.Values.ToArray();

    public Task PostAsync(Guid agentId, Guid turnId, string gcId, string text, CancellationToken cancellationToken)
    {
        Attempts++;
        _posts.TryAdd((turnId, gcId), text);
        return Task.CompletedTask;
    }
}
