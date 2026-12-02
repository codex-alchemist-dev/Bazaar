using Bazaar.Client.Abstractions.Wire;
using Bazaar.Client.RyuseiFuda.Board;
using Bazaar.Contracts.Wire.Codec;
using Npgsql;

namespace Bazaar.Client.ServerE2E.Tests;

/// <summary>
/// The RyuseiFuda board commands end to end (docs/design/12 "Owner board commands" and "Client board commands"): the client's own
/// <see cref="WireKanbanBoardCommandClient"/> over a real WebSocket to the running <c>Bazaar.Server.Host</c> on Postgres, as the owner. It
/// creates a board, pins two cards from messages in a group chat, adds a blocker edge, and sees the reverse edge refused as a cycle. The rows
/// are checked in the host's database.
/// </summary>
public sealed class BoardCommandsAgainstRealServerTests(RealServerFixture server) : IClassFixture<RealServerFixture>
{
    private static readonly CancellationToken _ct = TestContext.Current.CancellationToken;

    [Fact]
    public async Task The_client_creates_a_board_pins_cards_and_adds_a_blocker_against_the_real_host()
    {
        Assert.SkipWhen(Bazaar.Testing.Postgres.PgSource.IsUnsupportedHost, "Windows without BAZAAR_TEST_PG: no test PostgreSQL available.");

        var first = Guid.CreateVersion7();
        var second = Guid.CreateVersion7();
        await using (var connection = await server.DataSource.OpenConnectionAsync(_ct))
        {
            foreach (var (message, seq) in new[] { (first, 9001L), (second, 9002L) })
            {
                await using var insert = new NpgsqlCommand("INSERT INTO gc_message (gc_id, message_id, first_seq, author_id) VALUES ($1, $2, $3, $4)", connection);
                insert.Parameters.Add(new NpgsqlParameter { Value = server.GcId });
                insert.Parameters.Add(new NpgsqlParameter { Value = message });
                insert.Parameters.Add(new NpgsqlParameter { Value = seq });
                insert.Parameters.Add(new NpgsqlParameter { Value = server.OwnerId });
                await insert.ExecuteNonQueryAsync(_ct);
            }
        }

        var wire = new WireClient(
            new WebSocketWireTransportFactory(server.SocketUri),
            new JsonWireCodec(),
            new InMemoryCursorStore(),
            new WireClientOptions { DeviceId = "e2e-board", DeviceClass = "linux", ClientBuild = "e2e", Credential = server.Token },
            TimeProvider.System);
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(_ct);
        var run = wire.RunAsync(stop.Token);
        try
        {
            var client = new WireKanbanBoardCommandClient(wire);
            var board = Assert.IsType<CreateBoardResult.Applied>(await client.CreateBoardAsync("E2E board", null, _ct)).ProjectId;
            var a = Assert.IsType<PinCardResult.Created>(await client.PinCardAsync(board, server.GcId, first, "Write the doc", _ct)).TaskId;
            var b = Assert.IsType<PinCardResult.Created>(await client.PinCardAsync(board, server.GcId, second, "Ship the doc", _ct)).TaskId;

            Assert.IsType<EdgeResult.Added>(await client.AddEdgeAsync(board, a, b, _ct));
            Assert.IsType<EdgeResult.Cycle>(await client.AddEdgeAsync(board, b, a, _ct));

            Assert.Equal(1L, await CountAsync($"SELECT count(*) FROM kanban_project WHERE project_id = '{board}' AND name = 'E2E board'"));
            Assert.Equal(2L, await CountAsync($"SELECT count(*) FROM tasks WHERE project_id = '{board}'"));
            Assert.Equal(1L, await CountAsync($"SELECT count(*) FROM task_edges WHERE blocker_id = '{a}' AND blocked_id = '{b}'"));
        }
        catch (Exception ex) when (ex is not Xunit.Sdk.XunitException)
        {
            throw new InvalidOperationException(ex.Message + "\nHost output:\n" + server.HostOutput, ex);
        }
        finally
        {
            await stop.CancelAsync();
            try { await run; } catch (OperationCanceledException) { }
        }
    }

    private async Task<long> CountAsync(string sql)
    {
        await using var command = server.DataSource.CreateCommand(sql);
        return (long)(await command.ExecuteScalarAsync(_ct))!;
    }
}
