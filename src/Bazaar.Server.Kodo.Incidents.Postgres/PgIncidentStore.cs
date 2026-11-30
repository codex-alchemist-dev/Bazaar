using System.Globalization;
using Cdax.Kodo.Incidents;
using Npgsql;
using NpgsqlTypes;

namespace Bazaar.Server.Kodo.Incidents.Postgres;

/// <summary>
/// Kodo incident state in PostgreSQL (migration <c>kodo_incidents_postgres/0001_incident.sql</c>, doc 46 section 16.3). The record is stored
/// as the Kodo codec writes it and read back through the codec, so a row that does not parse is treated as missing, never half read. A save
/// replaces a row only when its sequence is higher, so a late or repeated save cannot move an incident backwards. Every database failure is
/// reported as <see cref="IOException"/>, the seam's contract, and carries no connection text.
/// </summary>
public sealed class PgIncidentStore(NpgsqlDataSource dataSource) : IIncidentStore, IIncidentJournal
{
    internal const string NextNumberSql = "SELECT nextval('kodo_incident_number_seq')";
    internal const string LoadSql = "SELECT body FROM kodo_incident WHERE id = $1";

    /// <summary>Upsert that only moves forward: the update applies when the stored sequence is lower.</summary>
    internal const string SaveSql =
        "INSERT INTO kodo_incident (id, number, sequence, phase, freeze_released, body, updated_at) VALUES ($1, $2, $3, $4, $5, $6, now()) " +
        "ON CONFLICT (id) DO UPDATE SET sequence = EXCLUDED.sequence, phase = EXCLUDED.phase, freeze_released = EXCLUDED.freeze_released, " +
        "body = EXCLUDED.body, updated_at = now() WHERE kodo_incident.sequence < EXCLUDED.sequence";

    internal const string ListUnsettledSql = "SELECT body FROM kodo_incident WHERE phase <> 'closed' OR NOT freeze_released ORDER BY number";

    internal const string JournalSql =
        "INSERT INTO kodo_incident_journal (incident_id, sequence, at_ticks, kind, actor, detail) VALUES ($1, $2, $3, $4, $5, $6) " +
        "ON CONFLICT (incident_id, sequence, kind) DO NOTHING";

    /// <inheritdoc />
    public async ValueTask<long> NextNumberAsync(CancellationToken cancellationToken)
    {
        try
        {
            await using NpgsqlCommand cmd = dataSource.CreateCommand(NextNumberSql);
            return Convert.ToInt64(await cmd.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false), CultureInfo.InvariantCulture);
        }
        catch (NpgsqlException)
        {
            throw new IOException("The incident number could not be taken.");
        }
    }

    /// <inheritdoc />
    public async ValueTask<IncidentRecord?> LoadAsync(string incidentId, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(incidentId);
        try
        {
            await using NpgsqlCommand cmd = dataSource.CreateCommand(LoadSql);
            cmd.Parameters.Add(new NpgsqlParameter { NpgsqlDbType = NpgsqlDbType.Text, Value = incidentId });
            return await cmd.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false) is byte[] body
                && IncidentCodec.TryParseRecord(body, out IncidentRecord? record)
                    ? record
                    : null;
        }
        catch (NpgsqlException)
        {
            throw new IOException("The incident could not be read.");
        }
    }

    /// <inheritdoc />
    public async ValueTask SaveAsync(IncidentRecord record, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(record);
        try
        {
            await using NpgsqlCommand cmd = dataSource.CreateCommand(SaveSql);
            cmd.Parameters.Add(new NpgsqlParameter { NpgsqlDbType = NpgsqlDbType.Text, Value = record.Id });
            cmd.Parameters.Add(new NpgsqlParameter { NpgsqlDbType = NpgsqlDbType.Bigint, Value = record.Number });
            cmd.Parameters.Add(new NpgsqlParameter { NpgsqlDbType = NpgsqlDbType.Bigint, Value = record.Sequence });
            cmd.Parameters.Add(new NpgsqlParameter { NpgsqlDbType = NpgsqlDbType.Text, Value = PhaseName(record.Phase) });
            cmd.Parameters.Add(new NpgsqlParameter { NpgsqlDbType = NpgsqlDbType.Boolean, Value = record.FreezeReleased });
            cmd.Parameters.Add(new NpgsqlParameter { NpgsqlDbType = NpgsqlDbType.Bytea, Value = IncidentCodec.ToUtf8Bytes(record) });
            await cmd.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (NpgsqlException)
        {
            throw new IOException("The incident could not be saved.");
        }
    }

    /// <inheritdoc />
    public async ValueTask<IReadOnlyList<IncidentRecord>> ListUnsettledAsync(CancellationToken cancellationToken)
    {
        try
        {
            List<IncidentRecord> list = [];
            await using NpgsqlCommand cmd = dataSource.CreateCommand(ListUnsettledSql);
            await using NpgsqlDataReader reader = await cmd.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
            while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            {
                if (IncidentCodec.TryParseRecord((byte[])reader.GetValue(0), out IncidentRecord? record) && record is not null)
                {
                    list.Add(record);
                }
            }

            return list;
        }
        catch (NpgsqlException)
        {
            throw new IOException("The incidents could not be listed.");
        }
    }

    /// <inheritdoc />
    public async ValueTask AppendAsync(IncidentJournalEntry entry, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(entry);
        try
        {
            await using NpgsqlCommand cmd = dataSource.CreateCommand(JournalSql);
            cmd.Parameters.Add(new NpgsqlParameter { NpgsqlDbType = NpgsqlDbType.Text, Value = entry.IncidentId });
            cmd.Parameters.Add(new NpgsqlParameter { NpgsqlDbType = NpgsqlDbType.Bigint, Value = entry.Sequence });
            cmd.Parameters.Add(new NpgsqlParameter { NpgsqlDbType = NpgsqlDbType.Bigint, Value = entry.At.UtcTicks });
            cmd.Parameters.Add(new NpgsqlParameter { NpgsqlDbType = NpgsqlDbType.Text, Value = entry.Kind });
            cmd.Parameters.Add(new NpgsqlParameter { NpgsqlDbType = NpgsqlDbType.Text, Value = entry.Actor });
            cmd.Parameters.Add(new NpgsqlParameter { NpgsqlDbType = NpgsqlDbType.Text, Value = entry.Detail });
            await cmd.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (NpgsqlException)
        {
            throw new IOException("The incident journal entry could not be written.");
        }
    }

    internal static string PhaseName(IncidentPhase phase) => phase switch
    {
        IncidentPhase.Opened => "opened",
        IncidentPhase.Frozen => "frozen",
        IncidentPhase.Investigating => "investigating",
        IncidentPhase.Recovering => "recovering",
        IncidentPhase.Resolved => "resolved",
        IncidentPhase.Closed => "closed",
        _ => throw new ArgumentOutOfRangeException(nameof(phase), phase, null),
    };
}
