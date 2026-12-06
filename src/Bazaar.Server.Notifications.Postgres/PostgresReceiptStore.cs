using Cdax.Notifications;
using Npgsql;

namespace Bazaar.Server.Notifications.Postgres;

/// <summary>
/// The durable receipt store over <c>notification_receipt</c>. Reserving a key is one insert, so at most one caller holds it; a done
/// row returns its receipt, and a live in-flight row reports <see cref="ReservationKind.InFlight"/>. An in-flight row older than
/// <see cref="StaleAfter"/> belongs to a process that died mid-send, so the next caller takes it over instead of waiting forever.
/// </summary>
public sealed class PostgresReceiptStore(NpgsqlDataSource dataSource) : IReceiptStore
{
    /// <summary>How long an in-flight reservation is honoured before another caller may take it over.</summary>
    public static readonly TimeSpan StaleAfter = TimeSpan.FromMinutes(10);

    /// <inheritdoc />
    public async Task<Reservation> ReserveAsync(ChannelId channel, string key, CancellationToken ct)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(key);
        var staleBefore = DateTimeOffset.UtcNow - StaleAfter;

        // Insert a fresh reservation, or take over a stale in-flight one. A done row is never touched.
        await using var reserve = dataSource.CreateCommand(
            "INSERT INTO notification_receipt (channel, key, state, reserved_at) VALUES ($1, $2, 'in_flight', now()) " +
            "ON CONFLICT (channel, key) DO UPDATE SET reserved_at = now() " +
            "WHERE notification_receipt.state = 'in_flight' AND notification_receipt.reserved_at < $3");
        reserve.Parameters.AddWithValue(channel.Value);
        reserve.Parameters.AddWithValue(key);
        reserve.Parameters.AddWithValue(staleBefore);
        if (await reserve.ExecuteNonQueryAsync(ct).ConfigureAwait(false) == 1)
        {
            return new Reservation(ReservationKind.Reserved, null);
        }

        await using var read = dataSource.CreateCommand(
            "SELECT state, channel_message_id, already_sent FROM notification_receipt WHERE channel = $1 AND key = $2");
        read.Parameters.AddWithValue(channel.Value);
        read.Parameters.AddWithValue(key);
        await using var reader = await read.ExecuteReaderAsync(ct).ConfigureAwait(false);
        if (await reader.ReadAsync(ct).ConfigureAwait(false) && reader.GetString(0) == "done")
        {
            return new Reservation(ReservationKind.Existing, new DeliveryReceipt(key, reader.GetString(1), reader.GetBoolean(2)));
        }

        // In flight, or released between the insert and the read: the caller treats both as "not now".
        return new Reservation(ReservationKind.InFlight, null);
    }

    /// <inheritdoc />
    public async Task CompleteAsync(ChannelId channel, DeliveryReceipt receipt, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(receipt);
        await using var cmd = dataSource.CreateCommand(
            "INSERT INTO notification_receipt (channel, key, state, channel_message_id, already_sent, reserved_at) " +
            "VALUES ($1, $2, 'done', $3, $4, now()) " +
            "ON CONFLICT (channel, key) DO UPDATE SET state = 'done', channel_message_id = EXCLUDED.channel_message_id, " +
            "already_sent = EXCLUDED.already_sent WHERE notification_receipt.state = 'in_flight'");
        cmd.Parameters.AddWithValue(channel.Value);
        cmd.Parameters.AddWithValue(receipt.Key);
        cmd.Parameters.AddWithValue(receipt.ChannelMessageId);
        cmd.Parameters.AddWithValue(receipt.AlreadySent);
        await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async Task ReleaseAsync(ChannelId channel, string key, CancellationToken ct)
    {
        await using var cmd = dataSource.CreateCommand(
            "DELETE FROM notification_receipt WHERE channel = $1 AND key = $2 AND state = 'in_flight'");
        cmd.Parameters.AddWithValue(channel.Value);
        cmd.Parameters.AddWithValue(key);
        await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
    }
}
