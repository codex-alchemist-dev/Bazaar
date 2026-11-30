using Bazaar.Server.Gc.Read;
using Bazaar.Server.Observatory;
using Npgsql;

namespace Bazaar.Server.Gc.Postgres;

/// <summary>
/// What the turn that wrote a message cost (doc 02 badges, doc 23 cost chip). The message row's <c>turn_id</c> (doc 01 "Turn link
/// on a message", PROPOSED) names the agent turn; the Observatory prices that turn's usage rows at read time, and the total is
/// the message's cost. A message with no turn (a human, owner or system message, or one written before the column existed), a
/// turn with no usage rows and a turn with any unpriced call have no cost: never a stand-in zero. Without an Observatory every
/// cost is unknown and no query is made.
/// </summary>
/// <remarks>
/// Callers only reach this after the stream and history reads have passed the GC access check, so cost never leaves for a reader who
/// cannot see the message. The unit is <c>usd</c>, the currency the gateway price table is in.
/// </remarks>
public sealed class ObservatoryGcMessageCostSource(IGcMessageTurnSource turns, IObservatoryService? observatory) : IGcMessageCostSource
{
    /// <summary>The unit of every cost this source returns.</summary>
    public const string UsdUnit = "usd";

    /// <inheritdoc />
    public async ValueTask<IReadOnlyDictionary<Guid, GcMessageCost>> GetCostsAsync(Guid gcId, IReadOnlyCollection<Guid> messageIds, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(messageIds);
        var costs = new Dictionary<Guid, GcMessageCost>();
        if (observatory is null || messageIds.Count == 0)
            return costs;

        var turnByMessage = await turns.GetTurnsAsync(gcId, messageIds, ct).ConfigureAwait(false);

        // One chip per distinct turn; the gateway stores the turn id as the "D" form of the same Guid.
        var byTurn = new Dictionary<Guid, GcMessageCost?>();
        foreach (var (messageId, turnId) in turnByMessage)
        {
            if (!byTurn.TryGetValue(turnId, out var cost))
            {
                var chip = await observatory.ChipAsync(turnId.ToString("D"), ct).ConfigureAwait(false);
                cost = chip?.CostUsd is { } amount ? new GcMessageCost(amount, UsdUnit) : null;
                byTurn[turnId] = cost;
            }

            if (cost is not null)
                costs[messageId] = cost;
        }

        return costs;
    }
}

/// <summary>Where the cost source learns which agent turn wrote each message (the <c>gc_message.turn_id</c> column).</summary>
public interface IGcMessageTurnSource
{
    /// <summary>The turn id of each given message that has one, keyed by message id. Messages with no turn are left out.</summary>
    ValueTask<IReadOnlyDictionary<Guid, Guid>> GetTurnsAsync(Guid gcId, IReadOnlyCollection<Guid> messageIds, CancellationToken ct);
}

/// <summary>Reads <c>gc_message.turn_id</c> by primary key.</summary>
public sealed class PgGcMessageTurnSource(NpgsqlDataSource dataSource) : IGcMessageTurnSource
{
    private const string _sql = """
        SELECT message_id, turn_id FROM gc_message
        WHERE gc_id = $1 AND message_id = ANY($2) AND turn_id IS NOT NULL
        """;

    /// <inheritdoc />
    public async ValueTask<IReadOnlyDictionary<Guid, Guid>> GetTurnsAsync(Guid gcId, IReadOnlyCollection<Guid> messageIds, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(messageIds);
        var turns = new Dictionary<Guid, Guid>();
        if (messageIds.Count == 0)
            return turns;

        await using var cmd = dataSource.CreateCommand(_sql);
        cmd.Parameters.Add(new NpgsqlParameter<Guid> { TypedValue = gcId });
        cmd.Parameters.Add(new NpgsqlParameter<Guid[]> { TypedValue = [.. messageIds] });
        await using var reader = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        while (await reader.ReadAsync(ct).ConfigureAwait(false))
            turns[reader.GetGuid(0)] = reader.GetGuid(1);
        return turns;
    }
}
