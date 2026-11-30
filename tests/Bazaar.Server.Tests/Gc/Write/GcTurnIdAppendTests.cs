using System.Text;
using Bazaar.Contracts.Gc;
using Bazaar.Server.Gc.Body;
using Bazaar.Server.Gc.Postgres;
using Bazaar.Server.Gc.Write;
using Npgsql;

namespace Bazaar.Server.Tests.Gc.Write;

/// <summary>Database-free checks on the turn link (doc 01 "Turn link on a message", PROPOSED). Validation runs before any connection is opened.</summary>
public sealed class GcTurnIdAppendValidationTests
{
    private static readonly Guid _author = Guid.CreateVersion7();

    private static MessageBody Body(string text) => new(Encoding.UTF8.GetBytes(text), PlaintextGcBodyCodec.PlaintextKeyId);

    [Theory]
    [InlineData(AuthorKind.Human)]
    [InlineData(AuthorKind.Owner)]
    [InlineData(AuthorKind.System)]
    public async Task A_turn_id_on_a_non_agent_message_is_refused_before_any_database_work(AuthorKind kind)
    {
        // The data source is never opened: validation fails first.
        var writer = new GcLogWriter(NpgsqlDataSource.Create("Host=127.0.0.1;Port=1"), notifier: null!);
        var request = new AppendRequest(Guid.CreateVersion7(), GcEventKinds.Message, kind, _author, SourceTrust.MemberHuman, "t-1")
        {
            Message = Body("hi"),
            TurnId = Guid.CreateVersion7(),
        };

        await Assert.ThrowsAsync<ArgumentException>(() => writer.AppendAsync(request, TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task A_turn_id_on_an_edit_is_refused_before_any_database_work()
    {
        var writer = new GcLogWriter(NpgsqlDataSource.Create("Host=127.0.0.1;Port=1"), notifier: null!);
        var request = new AppendRequest(Guid.CreateVersion7(), GcEventKinds.MessageEdit, AuthorKind.Agent, _author, SourceTrust.Agent, "t-2")
        {
            MessageId = Guid.CreateVersion7(),
            Version = 2,
            Message = Body("edit"),
            TurnId = Guid.CreateVersion7(),
        };

        await Assert.ThrowsAsync<ArgumentException>(() => writer.AppendAsync(request, TestContext.Current.CancellationToken));
    }
}

/// <summary>The stored turn link. These need Docker (<see cref="GcTestSkip"/>) and were not run where they were written.</summary>
public sealed class GcTurnIdAppendTests(GcDb db) : IClassFixture<GcDb>
{
    private static readonly Guid _author = Guid.CreateVersion7();

    private static MessageBody Body(string text) => new(Encoding.UTF8.GetBytes(text), PlaintextGcBodyCodec.PlaintextKeyId);

    [Fact]
    public async Task An_agent_message_stores_its_turn_id_and_other_messages_store_null()
    {
        GcTestSkip.WithoutDatabase();
        var gc = await db.CreateGcAsync();
        var writer = new GcLogWriter(db.DataSource, new RecordingNotifier());
        var ct = TestContext.Current.CancellationToken;
        var turn = Guid.CreateVersion7();

        var agent = await writer.AppendAsync(new AppendRequest(gc, GcEventKinds.Message, AuthorKind.Agent, _author, SourceTrust.Agent, "a-1")
        {
            Message = Body("from a turn"),
            TurnId = turn,
        }, ct);
        var human = await writer.AppendAsync(new AppendRequest(gc, GcEventKinds.Message, AuthorKind.Human, Guid.CreateVersion7(), SourceTrust.MemberHuman, "h-1")
        {
            Message = Body("from a human"),
        }, ct);

        var turns = await new PgGcMessageTurnSource(db.DataSource)
            .GetTurnsAsync(gc, [agent.MessageId!.Value, human.MessageId!.Value], ct);

        Assert.Equal(turn, Assert.Single(turns).Value);
        Assert.Equal(agent.MessageId, Assert.Single(turns).Key);
    }

    [Fact]
    public async Task A_repeated_key_keeps_the_original_row_and_its_turn_id()
    {
        GcTestSkip.WithoutDatabase();
        var gc = await db.CreateGcAsync();
        var writer = new GcLogWriter(db.DataSource, new RecordingNotifier());
        var ct = TestContext.Current.CancellationToken;
        var turn = Guid.CreateVersion7();
        AppendRequest Request(Guid? t) => new(gc, GcEventKinds.Message, AuthorKind.Agent, _author, SourceTrust.Agent, "dup-1") { Message = Body("same"), TurnId = t };

        var first = await writer.AppendAsync(Request(turn), ct);
        var repeat = await writer.AppendAsync(Request(Guid.CreateVersion7()), ct);

        Assert.True(repeat.Duplicate);
        var turns = await new PgGcMessageTurnSource(db.DataSource).GetTurnsAsync(gc, [first.MessageId!.Value], ct);
        Assert.Equal(turn, turns[first.MessageId.Value]);
    }
}
