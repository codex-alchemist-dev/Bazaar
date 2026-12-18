using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Text.Json.Nodes;
using Bazaar.Contracts.Gateway;
using Bazaar.Server.Agents.Data;
using Bazaar.Server.Agents.Turns;
using Bazaar.Server.Agents.Turns.Tools;
using Bazaar.Server.Gateway;
using Bazaar.Testing.Kit;

namespace Bazaar.Server.Agents.SelfContext.Tests;

/// <summary>The real turn runner with the real context tools: the agent reads its history, drops old memory, and the next model call no longer carries it.</summary>
public sealed class RunnerTests
{
    private const string _manifest = """{"sections":[{"section":"System","items":[{}]},{"section":"Memory","items":[{}]},{"section":"Inbox","items":[{}]}]}""";

    [Fact]
    public async Task An_edited_history_is_what_the_next_model_call_sees()
    {
        IAgentStoreSet stores = new InMemoryAgentStores();
        var agent = await stores.NewAgentAsync(TestContext.Current.CancellationToken);
        Assert.True(await stores.Inbox.EnqueueAsync(new InboxEnqueue(agent, "mention", 1, Guid.CreateVersion7(), 1), TestContext.Current.CancellationToken));
        var item = Assert.Single(await stores.Inbox.PeekDueAsync(agent, 5, TestContext.Current.CancellationToken));

        var registry = new SelfContextRegistry();
        var options = new SelfContextOptions { MirrorEverySteps = 1000 };
        var host = new SelfContextHost(registry, options, () => new WorkingNoteMirror(() => null, null, options, Microsoft.Extensions.Logging.Abstractions.NullLogger.Instance));
        var gateway = new ScriptedGateway();
        var runner = new TurnRunner(
            stores.Leases, stores.Inbox, stores.Turns, stores.Steps, gateway, new FixedAssembler(), new ToolRouter(registry), new NullPosts(), TimeProvider.System,
            new TurnRunnerOptions
            {
                Meter = false,
                ToolCatalogue = [ContextReadTool.Definition, ContextReplaceTool.Definition],
            },
            selfContext: host);

        var outcome = await runner.RunAsync(
            new TurnRunRequest(agent, Guid.CreateVersion7(), TurnRole.Actor, "mention", [item.InboxItemId], "h", "route",
                [SelfContextToolNames.Read, SelfContextToolNames.Replace], TriggerGcId: "gc")
            { Profile = HarnessProfile.Freehand },
            TestContext.Current.CancellationToken);

        Assert.Equal(TurnEndReason.FinalMessage, outcome.Reason);
        var last = gateway.Requests[^1].Messages;
        Assert.DoesNotContain(last, m => m.Text.StartsWith("old memory", StringComparison.Ordinal));
        Assert.Contains(last, m => m.Role == ModelRole.System && m.Text == "soul");
        Assert.Contains(last, m => m.Text == "inbox: hi");
        // This step's own call and its result stay after the edited history.
        Assert.Equal(ModelRole.Tool, last[^1].Role);
        Assert.Contains("\"ok\":true", last[^1].Text, StringComparison.Ordinal);
        Assert.True(last.Count < gateway.Requests[^2].Messages.Count + 2);
    }

    private sealed class FixedAssembler : ITurnContextAssembler
    {
        public Task<ContextPlan> BuildAsync(TurnContextRequest request, CancellationToken cancellationToken) =>
            Task.FromResult(new ContextPlan(
                [new ModelMessage(ModelRole.System, "soul"), new ModelMessage(ModelRole.User, "old memory " + new string('m', 800)), new ModelMessage(ModelRole.User, "inbox: hi")],
                _manifest));
    }

    private sealed class NullPosts : IAgentPostSink
    {
        public Task PostAsync(Guid agentId, Guid turnId, string gcId, string text, CancellationToken cancellationToken) => Task.CompletedTask;
    }

    private sealed class ToolRouter(SelfContextRegistry registry) : IToolDispatcher
    {
        public async Task<ToolDispatchResult> InvokeAsync(ToolDispatchRequest request, CancellationToken cancellationToken)
        {
            var context = new ToolCallContext(request.AgentId, request.SessionId, request.TurnId);
            using var args = JsonDocument.Parse(request.Call.ArgumentsJson);
            IContextualTool tool = request.Call.Name == SelfContextToolNames.Read ? new ContextReadTool(registry) : new ContextReplaceTool(registry);
            return new ToolDispatchResult(ToolDispatchOutcome.Executed, await tool.ExecuteAsync(args.RootElement.Clone(), context, cancellationToken));
        }
    }

    /// <summary>Call 1 reads the history, call 2 drops the old memory message (index 1) using the hash it read, call 3 answers.</summary>
    private sealed class ScriptedGateway : IModelGateway
    {
        private readonly List<ModelRequest> _requests = [];

        public IReadOnlyList<ModelRequest> Requests => _requests;

        public Task<EmbeddingResult> EmbedAsync(EmbeddingRequest request, CancellationToken cancellationToken) => throw new NotSupportedException();

        public async IAsyncEnumerable<ModelEvent> CallAsync(ModelRequest request, [EnumeratorCancellation] CancellationToken cancellationToken)
        {
            _requests.Add(request);
            await Task.Yield();
            var n = _requests.Count;
            if (n >= 3)
            {
                yield return new ModelEvent.TextDelta("done");
                yield return new ModelEvent.UsageReported(new GatewayTokenUsage(10, 0, 0, 0, 5, 0));
                yield return new ModelEvent.Done(StopReason.EndTurn, "m");
                yield break;
            }

            var (name, args) = n == 1
                ? (SelfContextToolNames.Read, "{}")
                : (SelfContextToolNames.Replace, $$"""{"base_hash":"{{(string)JsonNode.Parse(request.Messages[^1].Text)!["hash"]!}}","drop":[1]}""");
            yield return new ModelEvent.ToolCallStart($"c{n}", name);
            yield return new ModelEvent.ToolCallArgsDelta($"c{n}", args);
            yield return new ModelEvent.ToolCallEnd($"c{n}");
            yield return new ModelEvent.UsageReported(new GatewayTokenUsage(10, 0, 0, 0, 5, 0));
            yield return new ModelEvent.Done(StopReason.ToolUse, "m");
        }
    }
}
