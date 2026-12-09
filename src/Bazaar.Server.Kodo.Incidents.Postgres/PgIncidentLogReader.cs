using Cdax.Kodo.Incidents;
using Npgsql;

namespace Bazaar.Server.Kodo.Incidents.Postgres;

/// <summary>The data source is resolved on first read, so a host without one fails the read (the report names the source as failed), not startup. Reads <c>kodo_incident.body</c> read-only, parses it through the Kodo codec and keeps only the count facts.</summary>
public sealed class PgIncidentLogReader(Func<NpgsqlDataSource> dataSource) : IIncidentLogReader
{
    internal const string ReadAllSql = "SELECT body FROM kodo_incident ORDER BY number";

    /// <inheritdoc />
    public async IAsyncEnumerable<IncidentLogEntry> ReadAllAsync([System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken ct = default)
    {
        NpgsqlConnection? connection = null;
        NpgsqlDataReader? rows = null;
        try
        {
            try
            {
                connection = await dataSource().OpenConnectionAsync(ct).ConfigureAwait(false);
                await using var cmd = new NpgsqlCommand(ReadAllSql, connection);
                rows = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
            }
            catch (NpgsqlException)
            {
                throw new IOException("The incident log could not be read.");
            }

            while (true)
            {
                byte[] body;
                try
                {
                    if (!await rows.ReadAsync(ct).ConfigureAwait(false))
                        yield break;
                    body = rows.GetFieldValue<byte[]>(0);
                }
                catch (NpgsqlException)
                {
                    throw new IOException("The incident log could not be read.");
                }

                // Fail closed: a row the codec cannot read would make the counts wrong.
                if (!IncidentCodec.TryParseRecord(body, out var record) || record is null)
                    throw new IOException("An incident record could not be parsed.");
                yield return new IncidentLogEntry(record.OpenedAt, record.Severity.ToString(), record.Phase is not (IncidentPhase.Resolved or IncidentPhase.Closed));
            }
        }
        finally
        {
            if (rows is not null)
                await rows.DisposeAsync().ConfigureAwait(false);
            if (connection is not null)
                await connection.DisposeAsync().ConfigureAwait(false);
        }
    }
}
