using Bazaar.Contracts.Gateway;
using Bazaar.Server.Agents;
using Bazaar.Server.Agents.Postgres;
using Bazaar.Server.Agents.Turns;
using Bazaar.Server.Gateway;
using Bazaar.Server.Tests.Agents.Turns.Runner;
using Bazaar.Server.ThinkingGc;
using Npgsql;

namespace Bazaar.Server.Tests.Agents.Turns;

/// <summary>
/// Builds the consolidated <see cref="TurnRunner"/> over the Postgres agent stores, as the host does. The context assembler
/// defaults to one user message ("hello"), the post sink to a recording fake, and the clock to the system clock.
/// </summary>
internal static class PgTurnRunner
{
    public static TurnRunner Create(
        NpgsqlDataSource dataSource,
        IModelGateway gateway,
        IToolDispatcher dispatcher,
        TurnRunnerOptions? options = null,
        IThinkingRecorder? thinking = null,
        TurnActivityReporter? activity = null,
        ITurnContextAssembler? assembler = null,
        IAgentPostSink? posts = null,
        TimeProvider? time = null,
        IEnumerable<ITurnReplyTarget>? replyTargets = null,
        ITurnTokenBudget? budget = null) =>
        new(
            new LeaseRepository(dataSource),
            new InboxRepository(dataSource),
            new TurnRepository(dataSource, Bazaar.Server.Tests.Souls.SoulDb.Shared),
            new TurnStepRepository(dataSource, Bazaar.Server.Tests.Souls.SoulDb.Shared),
            gateway,
            assembler ?? new HelloAssembler(),
            dispatcher,
            posts ?? new FakePostSink(),
            time ?? TimeProvider.System,
            options ?? new TurnRunnerOptions(),
            running: null,
            activity,
            thinking,
            replyTargets,
            budget: budget);

    /// <summary>A run request for an actor turn of the default route, with no tool allowlist.</summary>
    public static TurnRunRequest Request(
        Guid agentId,
        IReadOnlyList<Guid>? items = null,
        string? triggerGcId = null,
        string holder = "turn-a") =>
        new(agentId, Guid.CreateVersion7(), TurnRole.Actor, "mention", items ?? [], holder, "agent-default", [], TriggerGcId: triggerGcId);

    /// <summary>The ids of the agent's pending inbox items, oldest first.</summary>
    public static async Task<IReadOnlyList<Guid>> PendingItemsAsync(NpgsqlDataSource dataSource, Guid agentId, CancellationToken ct)
    {
        await using var command = dataSource.CreateCommand(
            "SELECT inbox_item_id FROM inbox_item WHERE agent_id = $1 AND state = 'pending' ORDER BY created_at, inbox_item_id");
        command.Parameters.AddWithValue(agentId);
        await using var reader = await command.ExecuteReaderAsync(ct);
        var ids = new List<Guid>();
        while (await reader.ReadAsync(ct))
            ids.Add(reader.GetGuid(0));
        return ids;
    }

    /// <summary>The context every test gets unless it passes its own: one user message.</summary>
    internal sealed class HelloAssembler : ITurnContextAssembler
    {
        public Task<ContextPlan> BuildAsync(TurnContextRequest request, CancellationToken cancellationToken) =>
            Task.FromResult(new ContextPlan([new ModelMessage(ModelRole.User, "hello")], "{}"));
    }
}
