using System.Text.Json;
using System.Text.Json.Nodes;
using Bazaar.Contracts.Gateway;
using Bazaar.Server.Agents.Turns.Tools;

namespace Bazaar.Server.Agents.SelfContext.Tests;

public sealed class TurnTests
{
    private static readonly ModelMessage _system = new(ModelRole.System, "soul");
    private static readonly ModelMessage _memory = new(ModelRole.User, "memory " + new string('m', 300));
    private static readonly ModelMessage _inbox = new(ModelRole.User, "inbox");

    private static (SelfContextRegistry Registry, ISelfContextTurn? Turn, ToolCallContext Context) Start(string[] allowlist, bool enabled = true, bool freehand = true)
    {
        var registry = new SelfContextRegistry();
        var options = new SelfContextOptions { Enabled = enabled, MirrorEverySteps = 1000 };
        var host = new SelfContextHost(registry, options, () => new WorkingNoteMirror(() => null, null, options, Microsoft.Extensions.Logging.Abstractions.NullLogger.Instance));
        var agent = Guid.CreateVersion7();
        var turnId = Guid.CreateVersion7();
        var turn = host.Begin(new SelfContextStart(agent, Guid.CreateVersion7(), turnId, freehand, allowlist, [_system, _inbox]));
        return (registry, turn, new ToolCallContext(agent, Guid.CreateVersion7(), turnId));
    }

    private static JsonElement Args(string json) => JsonElement.Parse(json);

    [Fact]
    public void A_turn_without_the_context_tools_has_no_working_context()
    {
        Assert.Null(Start(["search"]).Turn);
        Assert.Null(Start([SelfContextToolNames.Read], enabled: false).Turn);
        Assert.Null(Start([SelfContextToolNames.Read], freehand: false).Turn);
    }

    [Fact]
    public async Task Read_then_replace_keeps_the_edit_for_the_runner_once()
    {
        var (registry, turn, context) = Start([SelfContextToolNames.Read, SelfContextToolNames.Replace]);
        await turn!.RecordAsync([_system, _memory, _inbox], TestContext.Current.CancellationToken);

        var read = JsonNode.Parse(await new ContextReadTool(registry).ExecuteAsync(Args("{}"), context, TestContext.Current.CancellationToken))!;
        Assert.True((bool)read["ok"]!);
        var hash = (string)read["hash"]!;
        Assert.True((bool)read["messages"]![0]!["protected"]!);

        var reply = JsonNode.Parse(await new ContextReplaceTool(registry).ExecuteAsync(Args($$"""{"base_hash":"{{hash}}","drop":[1]}"""), context, TestContext.Current.CancellationToken))!;
        Assert.True((bool)reply["ok"]!, reply.ToJsonString());
        Assert.Equal(hash, (string)reply["before_hash"]!);
        Assert.NotEqual(hash, (string)reply["after_hash"]!);

        var taken = turn.TakeReplacement();
        Assert.Equal([_system, _inbox], taken);
        Assert.Null(turn.TakeReplacement());
    }

    [Fact]
    public async Task A_refused_edit_changes_nothing_and_says_why()
    {
        var (registry, turn, context) = Start([SelfContextToolNames.Replace]);
        await turn!.RecordAsync([_system, _memory, _inbox], TestContext.Current.CancellationToken);
        var hash = (string)JsonNode.Parse(await new ContextReadTool(registry).ExecuteAsync(Args("{}"), context, TestContext.Current.CancellationToken))!["hash"]!;

        var protectedDrop = JsonNode.Parse(await new ContextReplaceTool(registry).ExecuteAsync(Args($$"""{"base_hash":"{{hash}}","drop":[0]}"""), context, TestContext.Current.CancellationToken))!;
        Assert.False((bool)protectedDrop["ok"]!);
        Assert.Contains("protected", (string)protectedDrop["error"]!, StringComparison.Ordinal);

        var stale = JsonNode.Parse(await new ContextReplaceTool(registry).ExecuteAsync(Args("""{"base_hash":"old","drop":[1]}"""), context, TestContext.Current.CancellationToken))!;
        Assert.Contains("context.read again", (string)stale["error"]!, StringComparison.Ordinal);
        Assert.Null(turn.TakeReplacement());
    }

    [Fact]
    public async Task After_the_turn_ends_the_tools_find_no_context()
    {
        var (registry, turn, context) = Start([SelfContextToolNames.Read]);
        await turn!.RecordAsync([_system, _inbox], TestContext.Current.CancellationToken);
        await turn.EndAsync(TestContext.Current.CancellationToken);
        var read = JsonNode.Parse(await new ContextReadTool(registry).ExecuteAsync(Args("{}"), context, TestContext.Current.CancellationToken))!;
        Assert.False((bool)read["ok"]!);
    }
}
