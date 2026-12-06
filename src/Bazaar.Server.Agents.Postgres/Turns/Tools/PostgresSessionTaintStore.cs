using System.Text;
using Bazaar.Server.Agents.Turns.Tools;
using Bazaar.Server.Agents.Turns.Tools.Db;
using Bazaar.Server.ColumnSeal;
using Bazaar.Server.Security.Taint;
using Npgsql;

namespace Bazaar.Server.Agents.Postgres;

/// <summary>
/// Postgres <see cref="ISessionTaintStore"/> over the append-only <c>session_taint</c> table (agent_turns migration 0001,
/// doc 15). <see cref="SaveAsync"/> appends a full snapshot; <see cref="LoadAsync"/> reads the latest row. A session with no
/// rows is <see cref="SessionTaint.Clean"/>. Works under the runtime role (<c>bazaar_app</c>): INSERT and SELECT only.
/// </summary>
public sealed class PostgresSessionTaintStore(NpgsqlDataSource dataSource, IColumnSealer sealer) : ISessionTaintStore
{
    /// <summary>The seal context of a row's sources (doc 63 section 9, class A): bound to the table, column and the row's own id.</summary>
    private static ColumnSealContext ContextFor(Guid taintRowId) =>
        new("session_taint", "sources", taintRowId.ToString("D"), "session-taint");

    private const string _latest = "SELECT state, sources::text, taint_row_id, sources_ct, sources_nonce, sources_key_id FROM session_taint WHERE session_id = $1 ORDER BY seq DESC LIMIT 1";

    /// <inheritdoc />
    public async Task<SessionTaint> LoadAsync(Guid sessionId, CancellationToken cancellationToken)
    {
        await using var cmd = dataSource.CreateCommand(_latest);
        cmd.Parameters.Add(new NpgsqlParameter<Guid> { TypedValue = sessionId });
        await using var reader = await cmd.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        if (!await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            return SessionTaint.Clean;
        }

        string sourcesJson;
        if (reader.IsDBNull(3))
        {
            // A row from before the seal migration.
            sourcesJson = reader.GetString(1);
        }
        else
        {
            var value = new SealedColumnValue(reader.GetFieldValue<byte[]>(3), reader.GetFieldValue<byte[]>(4), reader.GetGuid(5));
            sourcesJson = Encoding.UTF8.GetString(await sealer.OpenAsync(value, ContextFor(reader.GetGuid(2)), cancellationToken).ConfigureAwait(false));
        }

        return SessionTaintMapping.MapRow(reader.GetString(0), sourcesJson);
    }

    /// <inheritdoc />
    /// <remarks>Appends a snapshot row. The database rejects a level below the session's latest one.</remarks>
    public async Task SaveAsync(Guid sessionId, SessionTaint taint, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(taint);

        var rowId = Guid.CreateVersion7();
        var sealedSources = await sealer.SealAsync(
            Encoding.UTF8.GetBytes(SessionTaintMapping.SerializeSources(taint.Sources)), ContextFor(rowId), cancellationToken).ConfigureAwait(false);
        await using var cmd = dataSource.CreateCommand(
            "INSERT INTO session_taint (taint_row_id, session_id, state, sources_ct, sources_nonce, sources_key_id) VALUES ($1, $2, $3, $4, $5, $6)");
        cmd.Parameters.Add(new NpgsqlParameter<Guid> { TypedValue = rowId });
        cmd.Parameters.Add(new NpgsqlParameter<Guid> { TypedValue = sessionId });
        cmd.Parameters.Add(new NpgsqlParameter<string> { TypedValue = SessionTaintMapping.ToSqlState(taint.State) });
        cmd.Parameters.Add(new NpgsqlParameter<byte[]> { TypedValue = sealedSources.Ciphertext.ToArray() });
        cmd.Parameters.Add(new NpgsqlParameter<byte[]> { TypedValue = sealedSources.Nonce.ToArray() });
        cmd.Parameters.Add(new NpgsqlParameter<Guid> { TypedValue = sealedSources.KeyId });
        await cmd.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }
}
