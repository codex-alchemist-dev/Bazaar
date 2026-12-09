using Bazaar.Contracts.Kanban;
using Bazaar.Contracts.Wire;
using Bazaar.Contracts.Wire.Codec;
using Bazaar.RyuseiFuda.Kanban;
using Bazaar.RyuseiFuda.Kanban.Wire;
using Bazaar.RyuseiFuda.Postgres;
using Bazaar.Server.Wire.Connection;
using Bazaar.Testing.Postgres;

namespace Bazaar.Server.Tests.Kanban.Data;

/// <summary>
/// The owner board commands <c>board.create</c>, <c>board.card.create</c> and <c>board.edge</c> over the real task service and
/// board directory (doc 12, Owner board commands [PROPOSED]).
/// </summary>
public sealed class BoardOwnerCommandsTests(KanbanDb db) : IClassFixture<KanbanDb>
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

    private static readonly FakeConnection _owner = new(new PrincipalRef(Guid.CreateVersion7(), "owner"));
    private static readonly FakeConnection _agent = new(new PrincipalRef(Guid.CreateVersion7(), "agent"));

    private static WireRequestContext Request<T>(IWireConnection connection, string type, T payload) =>
        new(connection, new Envelope(1, type, EnvelopeKind.Request, "req-1", null, null, null, null, _codec.EncodePayload(payload)));

    private static T Decode<T>(string type, WireReply reply)
    {
        Assert.True(reply.IsOk, reply.Error?.Message);
        return _codec.DecodePayload<T>(new Envelope(1, type, EnvelopeKind.Response, "req-1", "req-1", null, null, null, reply.Payload));
    }

    private BoardCreateHandler CreateHandler() => new(new BoardDirectoryRepository(db.DataSource));

    private BoardCardCreateHandler CardHandler() => new(RyuseiFudaPostgresFactory.CreateTaskService(db.DataSource, Bazaar.Server.Tests.Souls.SoulDb.Shared));

    private BoardEdgeHandler EdgeHandler() => new(RyuseiFudaPostgresFactory.CreateTaskService(db.DataSource, Bazaar.Server.Tests.Souls.SoulDb.Shared));

    private async Task<KanbanBoardCreateReply> CreateBoardAsync(Guid project, string name) =>
        Decode<KanbanBoardCreateReply>(WireTypes.BoardCreate,
            await CreateHandler().HandleAsync(Request(_owner, WireTypes.BoardCreate, new KanbanBoardCreateRequest(project, name)), Ct));

    private async Task<KanbanCardCreateReply> PinAsync(Guid project, Guid gc, Guid message, string title) =>
        Decode<KanbanCardCreateReply>(WireTypes.BoardCardCreate,
            await CardHandler().HandleAsync(Request(_owner, WireTypes.BoardCardCreate, new KanbanCardCreateRequest(project, gc, message, title)), Ct));

    private async Task<KanbanEdgeReply> EdgeAsync(Guid project, Guid blocker, Guid blocked, bool remove) =>
        Decode<KanbanEdgeReply>(WireTypes.BoardEdge,
            await EdgeHandler().HandleAsync(Request(_owner, WireTypes.BoardEdge, new KanbanEdgeRequest(project, blocker, blocked, remove)), Ct));

    private async Task<long> CountAsync(string sql, params object[] args)
    {
        await using var cmd = db.DataSource.CreateCommand(sql);
        foreach (var arg in args)
        {
            cmd.Parameters.AddWithValue(arg);
        }

        return (long)(await cmd.ExecuteScalarAsync(Ct))!;
    }

    private async Task<string?> BoardNameAsync(Guid project)
    {
        await using var cmd = db.DataSource.CreateCommand("SELECT name FROM kanban_project WHERE project_id = $1");
        cmd.Parameters.AddWithValue(project);
        return (string?)await cmd.ExecuteScalarAsync(Ct);
    }

    // ---- Checks that never reach the database ----

    private static TaskService OfflineTasks() =>
        RyuseiFudaPostgresFactory.CreateTaskService(Npgsql.NpgsqlDataSource.Create("Host=127.0.0.1;Port=1;Database=bazaar"), Bazaar.Server.Tests.Souls.SoulDb.Shared);

    private sealed class NoBoards : IBoardDirectoryWriter
    {
        public int Calls { get; private set; }

        public Task UpsertBoardAsync(Guid boardId, string name, CancellationToken ct = default)
        {
            Calls++;
            return Task.CompletedTask;
        }
    }

    [Fact]
    public async Task A_non_owner_principal_gets_not_found_from_all_three_commands()
    {
        var boards = new NoBoards();
        var tasks = OfflineTasks();
        var id = Guid.CreateVersion7();

        var create = await new BoardCreateHandler(boards).HandleAsync(
            Request(_agent, WireTypes.BoardCreate, new KanbanBoardCreateRequest(id, "Roadmap")), Ct);
        var card = await new BoardCardCreateHandler(tasks).HandleAsync(
            Request(_agent, WireTypes.BoardCardCreate, new KanbanCardCreateRequest(id, id, id, "T")), Ct);
        var edge = await new BoardEdgeHandler(tasks).HandleAsync(
            Request(_agent, WireTypes.BoardEdge, new KanbanEdgeRequest(id, id, id, false)), Ct);

        Assert.Equal(WireErrorCodes.NotFound, create.Error?.Code);
        Assert.Equal(WireErrorCodes.NotFound, card.Error?.Code);
        Assert.Equal(WireErrorCodes.NotFound, edge.Error?.Code);
        Assert.Equal(0, boards.Calls);
    }

    [Fact]
    public async Task A_malformed_payload_is_a_bad_request()
    {
        var handler = new BoardCreateHandler(new NoBoards());
        var context = new WireRequestContext(_owner,
            new Envelope(1, WireTypes.BoardCreate, EnvelopeKind.Request, "req-1", null, null, null, null, System.Text.Encoding.UTF8.GetBytes("\"not an object\"")));

        var reply = await handler.HandleAsync(context, Ct);

        Assert.Equal(WireErrorCodes.BadRequest, reply.Error?.Code);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public async Task A_blank_board_name_is_invalid_and_stores_nothing(string name)
    {
        var boards = new NoBoards();

        var reply = Decode<KanbanBoardCreateReply>(WireTypes.BoardCreate, await new BoardCreateHandler(boards).HandleAsync(
            Request(_owner, WireTypes.BoardCreate, new KanbanBoardCreateRequest(Guid.CreateVersion7(), name)), Ct));

        Assert.Equal(KanbanBoardCreateStatuses.Invalid, reply.Status);
        Assert.Null(reply.ProjectId);
        Assert.Equal(0, boards.Calls);
    }

    [Fact]
    public async Task A_board_name_over_120_characters_is_invalid_but_120_is_accepted()
    {
        var boards = new NoBoards();
        var handler = new BoardCreateHandler(boards);

        var tooLong = Decode<KanbanBoardCreateReply>(WireTypes.BoardCreate, await handler.HandleAsync(
            Request(_owner, WireTypes.BoardCreate, new KanbanBoardCreateRequest(Guid.CreateVersion7(), new string('x', 121))), Ct));
        var exact = Decode<KanbanBoardCreateReply>(WireTypes.BoardCreate, await handler.HandleAsync(
            Request(_owner, WireTypes.BoardCreate, new KanbanBoardCreateRequest(Guid.CreateVersion7(), new string('x', 120))), Ct));

        Assert.Equal(KanbanBoardCreateStatuses.Invalid, tooLong.Status);
        Assert.Equal(KanbanBoardCreateStatuses.Applied, exact.Status);
        Assert.Equal(1, boards.Calls);
    }

    [Fact]
    public async Task Card_and_edge_requests_with_empty_ids_or_a_blank_title_are_invalid()
    {
        var tasks = OfflineTasks();
        var id = Guid.CreateVersion7();

        var noIds = Decode<KanbanCardCreateReply>(WireTypes.BoardCardCreate, await new BoardCardCreateHandler(tasks).HandleAsync(
            Request(_owner, WireTypes.BoardCardCreate, new KanbanCardCreateRequest(Guid.Empty, id, id, "T")), Ct));
        var blank = Decode<KanbanCardCreateReply>(WireTypes.BoardCardCreate, await new BoardCardCreateHandler(tasks).HandleAsync(
            Request(_owner, WireTypes.BoardCardCreate, new KanbanCardCreateRequest(id, id, id, "  ")), Ct));
        var edge = Decode<KanbanEdgeReply>(WireTypes.BoardEdge, await new BoardEdgeHandler(tasks).HandleAsync(
            Request(_owner, WireTypes.BoardEdge, new KanbanEdgeRequest(id, Guid.Empty, id, false)), Ct));

        Assert.Equal(KanbanCardCreateStatuses.Invalid, noIds.Status);
        Assert.Equal(KanbanCardCreateStatuses.Invalid, blank.Status);
        Assert.Equal(KanbanEdgeStatuses.Invalid, edge.Status);
    }

    // ---- On real PostgreSQL ----

    [Fact]
    public async Task Board_create_inserts_trims_renames_and_is_idempotent()
    {
        SkipWithoutDatabase();
        var project = Guid.CreateVersion7();

        var first = await CreateBoardAsync(project, "  Roadmap  ");
        var again = await CreateBoardAsync(project, "Roadmap");
        Assert.Equal(KanbanBoardCreateStatuses.Applied, first.Status);
        Assert.Equal(project, first.ProjectId);
        Assert.Equal(project, again.ProjectId);
        Assert.Equal("Roadmap", await BoardNameAsync(project));
        Assert.Equal(1, await CountAsync("SELECT count(*) FROM kanban_project WHERE project_id = $1", project));

        await CreateBoardAsync(project, "Renamed");
        Assert.Equal("Renamed", await BoardNameAsync(project));
        Assert.Equal(1, await CountAsync("SELECT count(*) FROM kanban_project WHERE project_id = $1", project));
    }

    [Fact]
    public async Task Board_create_with_an_empty_id_generates_one_and_returns_it()
    {
        SkipWithoutDatabase();

        var reply = await CreateBoardAsync(Guid.Empty, "Generated");

        Assert.Equal(KanbanBoardCreateStatuses.Applied, reply.Status);
        Assert.NotNull(reply.ProjectId);
        Assert.NotEqual(Guid.Empty, reply.ProjectId);
        Assert.Equal("Generated", await BoardNameAsync(reply.ProjectId.Value));
    }

    [Fact]
    public async Task Card_create_refuses_an_unknown_message_and_a_message_from_another_gc()
    {
        SkipWithoutDatabase();
        var project = Guid.CreateVersion7();
        var (gc, message) = await db.CreateGcWithMessageAsync();
        var (otherGc, _) = await db.CreateGcWithMessageAsync();

        var unknown = await PinAsync(project, gc, Guid.CreateVersion7(), "T");
        var elsewhere = await PinAsync(project, otherGc, message, "T");

        Assert.Equal(KanbanCardCreateStatuses.Refused, unknown.Status);
        Assert.Null(unknown.TaskId);
        Assert.Equal(KanbanCardCreateStatuses.Refused, elsewhere.Status);
        Assert.Equal(0, await CountAsync("SELECT count(*) FROM tasks WHERE project_id = $1", project));
    }

    [Fact]
    public async Task Create_board_pin_two_cards_and_link_them_persists_rows_and_refuses_a_cycle()
    {
        SkipWithoutDatabase();
        var project = Guid.CreateVersion7();
        var (gc, message) = await db.CreateGcWithMessageAsync();
        var secondMessage = await AddMessageAsync(gc);

        var board = await CreateBoardAsync(project, "Launch");
        var a = await PinAsync(project, gc, message, " First ");
        var b = await PinAsync(project, gc, secondMessage, "Second");

        Assert.Equal(KanbanBoardCreateStatuses.Applied, board.Status);
        Assert.Equal(KanbanCardCreateStatuses.Created, a.Status);
        Assert.Equal(KanbanCardCreateStatuses.Created, b.Status);
        Assert.Equal(1, await CountAsync("SELECT count(*) FROM kanban_project WHERE project_id = $1", project));
        Assert.Equal(2, await CountAsync("SELECT count(*) FROM tasks WHERE project_id = $1 AND state = 'backlog'", project));
        Assert.Equal(1, await CountAsync("SELECT count(*) FROM tasks WHERE id = $1 AND title = 'First'", a.TaskId!.Value));

        // a blocks b.
        var added = await EdgeAsync(project, a.TaskId!.Value, b.TaskId!.Value, remove: false);
        Assert.Equal(KanbanEdgeStatuses.Added, added.Status);
        Assert.Equal(1, await CountAsync("SELECT count(*) FROM task_edges WHERE blocker_id = $1 AND blocked_id = $2", a.TaskId.Value, b.TaskId.Value));

        // b blocks a would close a cycle: refused, nothing written.
        var cycle = await EdgeAsync(project, b.TaskId.Value, a.TaskId.Value, remove: false);
        Assert.Equal(KanbanEdgeStatuses.Cycle, cycle.Status);
        Assert.NotEmpty(cycle.CyclePath);
        Assert.Equal(1, await CountAsync("SELECT count(*) FROM task_edges WHERE blocker_id IN ($1, $2)", a.TaskId.Value, b.TaskId.Value));

        // Adding the same edge twice is a duplicate; removing it works, then it is not present.
        Assert.Equal(KanbanEdgeStatuses.Duplicate, (await EdgeAsync(project, a.TaskId.Value, b.TaskId.Value, remove: false)).Status);
        Assert.Equal(KanbanEdgeStatuses.Removed, (await EdgeAsync(project, a.TaskId.Value, b.TaskId.Value, remove: true)).Status);
        Assert.Equal(KanbanEdgeStatuses.NotPresent, (await EdgeAsync(project, a.TaskId.Value, b.TaskId.Value, remove: true)).Status);
        Assert.Equal(0, await CountAsync("SELECT count(*) FROM task_edges WHERE blocker_id IN ($1, $2)", a.TaskId.Value, b.TaskId.Value));
    }

    [Fact]
    public async Task An_edge_between_cards_on_other_boards_than_the_request_names_is_invalid()
    {
        SkipWithoutDatabase();
        var project = Guid.CreateVersion7();
        var other = Guid.CreateVersion7();
        var (gc, message) = await db.CreateGcWithMessageAsync();
        var a = await PinAsync(project, gc, message, "A");
        var b = await PinAsync(other, gc, await AddMessageAsync(gc), "B");

        var wrongBoard = await EdgeAsync(project, a.TaskId!.Value, b.TaskId!.Value, remove: false);

        Assert.Equal(KanbanEdgeStatuses.Invalid, wrongBoard.Status);
        Assert.Equal(0, await CountAsync("SELECT count(*) FROM task_edges WHERE blocker_id = $1", a.TaskId.Value));
    }

    private async Task<Guid> AddMessageAsync(Guid gc)
    {
        var id = Guid.CreateVersion7();
        var seq = await CountAsync("SELECT coalesce(max(first_seq), 0) + 1 FROM gc_message WHERE gc_id = $1", gc);
        await using var cmd = db.DataSource.CreateCommand("INSERT INTO gc_message (gc_id, message_id, first_seq, author_id) VALUES ($1, $2, $3, $4)");
        cmd.Parameters.AddWithValue(gc);
        cmd.Parameters.AddWithValue(id);
        cmd.Parameters.AddWithValue(seq);
        cmd.Parameters.AddWithValue(Guid.CreateVersion7());
        await cmd.ExecuteNonQueryAsync(Ct);
        return id;
    }
}
