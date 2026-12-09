using System.Text.Json;
using Bazaar.Contracts.Kanban;
using Bazaar.Contracts.Wire;
using Bazaar.Contracts.Wire.Codec;
using Bazaar.RyuseiFuda.Kanban;
using Bazaar.RyuseiFuda.Kanban.Data;
using Bazaar.RyuseiFuda.Kanban.Wire;
using Bazaar.RyuseiFuda.Postgres;
using Bazaar.Server.Agents.Turns.Tools;
using Bazaar.Server.Wire.Connection;
using Bazaar.Testing.Postgres;

namespace Bazaar.Server.Tests.Kanban.Data;

/// <summary>The two ways to write an acceptance list: the <c>kanban.add_criteria</c> agent tool and the owner's <c>board.criteria.add</c> command (doc 12, Acceptance contract).</summary>
public sealed class AcceptanceCriteriaEntryTests(KanbanDb db) : IClassFixture<KanbanDb>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static void SkipWithoutDatabase() =>
        Assert.SkipWhen(PgSource.IsUnsupportedHost, "Windows without BAZAAR_TEST_PG: no test PostgreSQL available.");

    private static readonly JsonWireCodec _codec = new();

    private sealed class FakeConnection(PrincipalRef principal) : IWireConnection
    {
        public Guid ConnectionId { get; } = Guid.CreateVersion7();
        public PrincipalRef Principal { get; } = principal;
        public string DeviceId => "test";
        public string DeviceClass => "test";
        public IWireCodec Codec => _codec;
        public IReadOnlyList<StreamCursor> HelloCursors => [];
        public Bazaar.Server.Wire.Sync.ISubscriptionSession? Subscriptions => null;
        public CancellationToken Closed => CancellationToken.None;
        public bool TryEnqueueEvent(Envelope envelope) => true;
        public bool TryEnqueueLagged(Lagged lagged) => true;
        public ValueTask CloseAsync(int closeCode, string reason) => ValueTask.CompletedTask;
    }

    private TaskService Service() => RyuseiFudaPostgresFactory.CreateTaskService(db.DataSource, Bazaar.Server.Tests.Souls.SoulDb.Shared);

    private async Task<(Guid Project, Guid Card)> AddCardAsync(TaskState state = TaskState.Backlog, Guid? assignee = null)
    {
        var (gc, _) = await db.CreateGcWithMessageAsync();
        var project = Guid.CreateVersion7();
        var id = Guid.CreateVersion7();
        await using var conn = await db.DataSource.OpenConnectionAsync(Ct);
        await using var tx = await conn.BeginTransactionAsync(Ct);
        await new TaskRepository(db.DataSource).InsertAsync(tx, new NewTask(id, project, "Card", state, assignee, TaskGate.None, gc, null, null), Ct);
        await tx.CommitAsync(Ct);
        return (project, id);
    }

    private static async Task<KanbanCriteriaAddReply> SendAsync(BoardCriteriaAddHandler handler, FakeConnection who, KanbanCriteriaAddRequest body)
    {
        var context = new WireRequestContext(who, new Envelope(1, WireTypes.BoardCriteriaAdd, EnvelopeKind.Request, "req-1", null, null, null, null, _codec.EncodePayload(body)));
        var reply = await handler.HandleAsync(context, Ct);
        Assert.True(reply.IsOk, reply.Error?.Message);
        return _codec.DecodePayload<KanbanCriteriaAddReply>(new Envelope(1, WireTypes.BoardCriteriaAdd, EnvelopeKind.Response, "req-1", "req-1", null, null, null, reply.Payload));
    }

    [Fact]
    public async Task The_owner_command_adds_criteria_and_refuses_started_cards_and_bad_input()
    {
        SkipWithoutDatabase();
        var service = Service();
        var handler = new BoardCriteriaAddHandler(service);
        var owner = new FakeConnection(new PrincipalRef(Guid.CreateVersion7(), "owner"));
        var (project, card) = await AddCardAsync();

        var added = await SendAsync(handler, owner, new KanbanCriteriaAddRequest(project, card, [new KanbanCriterionInput("builds", ["run it"], "gate")]));
        Assert.Equal(KanbanCriteriaStatuses.Added, added.Status);
        var stored = Assert.Single(await service.GetAcceptanceCriteriaAsync(card, Ct));
        Assert.Equal(added.CriterionIds[0], stored.Id);
        Assert.False(stored.Passes);

        Assert.Equal(KanbanCriteriaStatuses.Invalid, (await SendAsync(handler, owner, new KanbanCriteriaAddRequest(project, card, []))).Status);
        Assert.Equal(KanbanCriteriaStatuses.Invalid, (await SendAsync(handler, owner, new KanbanCriteriaAddRequest(project, card, [new KanbanCriterionInput("x", [], "nobody")]))).Status);
        Assert.Equal(KanbanCriteriaStatuses.Invalid, (await SendAsync(handler, owner, new KanbanCriteriaAddRequest(Guid.CreateVersion7(), card, [new KanbanCriterionInput("x", [], "gate")]))).Status);

        var (startedProject, started) = await AddCardAsync(TaskState.InProgress);
        Assert.Equal(KanbanCriteriaStatuses.Refused, (await SendAsync(handler, owner, new KanbanCriteriaAddRequest(startedProject, started, [new KanbanCriterionInput("x", [], "gate")]))).Status);
    }

    [Fact]
    public async Task A_non_owner_principal_gets_not_found()
    {
        SkipWithoutDatabase();
        var handler = new BoardCriteriaAddHandler(Service());
        var agent = new FakeConnection(new PrincipalRef(Guid.CreateVersion7(), "agent"));
        var (project, card) = await AddCardAsync();
        var context = new WireRequestContext(agent, new Envelope(1, WireTypes.BoardCriteriaAdd, EnvelopeKind.Request, "req-1", null, null, null, null,
            _codec.EncodePayload(new KanbanCriteriaAddRequest(project, card, [new KanbanCriterionInput("x", [], "gate")]))));

        var reply = await handler.HandleAsync(context, Ct);

        Assert.False(reply.IsOk);
        Assert.Empty(await Service().GetAcceptanceCriteriaAsync(card, Ct));
    }

    [Fact]
    public async Task The_owner_lists_a_board_s_criteria_and_other_principals_get_not_found()
    {
        SkipWithoutDatabase();
        var service = Service();
        var handler = new BoardCriteriaListHandler(service);
        var owner = new FakeConnection(new PrincipalRef(Guid.CreateVersion7(), "owner"));
        var (project, card) = await AddCardAsync();
        await AddCardAsync();
        await SendAsync(new BoardCriteriaAddHandler(service), owner, new KanbanCriteriaAddRequest(project, card,
            [new KanbanCriterionInput("builds", ["run it"], "gate"), new KanbanCriterionInput("reads well", [], "reviewer")]));

        WireRequestContext Ask(FakeConnection who, Guid projectId) => new(who, new Envelope(1, WireTypes.BoardCriteriaList, EnvelopeKind.Request, "req-1", null, null, null, null,
            _codec.EncodePayload(new KanbanCriteriaListRequest(projectId))));

        var reply = await handler.HandleAsync(Ask(owner, project), Ct);
        Assert.True(reply.IsOk, reply.Error?.Message);
        var body = _codec.DecodePayload<KanbanCriteriaListReply>(new Envelope(1, WireTypes.BoardCriteriaList, EnvelopeKind.Response, "req-1", "req-1", null, null, null, reply.Payload));
        var only = Assert.Single(body.Cards);
        Assert.Equal(card, only.CardId);
        Assert.Equal(["builds", "reads well"], only.Criteria.Select(c => c.Text));
        Assert.Equal(["gate", "reviewer"], only.Criteria.Select(c => c.VerifiedBy));
        Assert.All(only.Criteria, c => Assert.False(c.Passes));

        var agent = new FakeConnection(new PrincipalRef(Guid.CreateVersion7(), "agent"));
        Assert.False((await handler.HandleAsync(Ask(agent, project), Ct)).IsOk);
        Assert.False((await handler.HandleAsync(Ask(owner, Guid.Empty), Ct)).IsOk);
        var empty = await handler.HandleAsync(Ask(owner, Guid.CreateVersion7()), Ct);
        Assert.Empty(_codec.DecodePayload<KanbanCriteriaListReply>(new Envelope(1, WireTypes.BoardCriteriaList, EnvelopeKind.Response, "req-1", "req-1", null, null, null, empty.Payload)).Cards);
    }

    private static async Task<JsonElement> RunAsync(KanbanAddCriteriaTool tool, Guid agent, string argsJson) =>
        JsonElement.Parse(await tool.ExecuteAsync(JsonElement.Parse(argsJson), new ToolCallContext(agent, Guid.CreateVersion7(), Guid.CreateVersion7()), Ct));

    [Fact]
    public async Task The_agent_tool_writes_the_list_as_the_calling_agent_and_the_assignee_is_refused()
    {
        SkipWithoutDatabase();
        var tool = new KanbanAddCriteriaTool(Service());
        var planner = Guid.CreateVersion7();
        var assignee = Guid.CreateVersion7();
        var (_, card) = await AddCardAsync(TaskState.Ready, assignee);
        var args = $$"""{"taskId":"{{card:D}}","criteria":[{"text":"builds","steps":["run the build"],"verifiedBy":"gate"},{"text":"reads well","verifiedBy":"reviewer"}]}""";

        var refused = await RunAsync(tool, assignee, args);
        Assert.False(refused.GetProperty("ok").GetBoolean());
        Assert.Equal("not_authorised", refused.GetProperty("status").GetString());

        var added = await RunAsync(tool, planner, args);
        Assert.True(added.GetProperty("ok").GetBoolean());
        Assert.Equal(2, added.GetProperty("criterionIds").GetArrayLength());
        var list = await Service().GetAcceptanceCriteriaAsync(card, Ct);
        Assert.Equal(["builds", "reads well"], list.Select(c => c.Text));
        Assert.Equal(AcceptanceVerifier.Reviewer, list[1].VerifiedBy);
        Assert.Equal(new TaskActor(TaskActorKind.Agent, planner).ToText(), list[0].CreatedBy);

        var bad = await RunAsync(tool, planner, $$"""{"taskId":"{{card:D}}","criteria":[{"text":"x","verifiedBy":"me"}]}""");
        Assert.Equal("invalid_arguments", bad.GetProperty("status").GetString());
    }

    [Fact]
    public void No_agent_tool_sets_a_pass_flag()
    {
        var tools = typeof(TaskService).Assembly.GetTypes().Where(t => typeof(IContextualTool).IsAssignableFrom(t) && !t.IsAbstract);
        Assert.All(tools, t => Assert.DoesNotContain(t.GetFields(System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance),
            f => f.FieldType == typeof(IAcceptanceVerdictSink)));
        Assert.DoesNotContain(tools, t => t.Name.Contains("Pass", StringComparison.Ordinal));
    }
}
