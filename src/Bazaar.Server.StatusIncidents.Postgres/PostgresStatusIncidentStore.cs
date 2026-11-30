using Bazaar.Server.StatusIncidents.Abstractions;
using Cdax.Core;
using Npgsql;

namespace Bazaar.Server.StatusIncidents.Postgres;

/// <summary>
/// <see cref="IStatusIncidentStore"/> over <c>status_incident*</c> and <c>status_maintenance*</c> (migration <c>status_incidents/0001</c>,
/// doc 77 section 16). Update rows are append-only: the only statement that changes one sets its state column (publish and redact); the
/// text and hash are never rewritten and no row is deleted.
/// </summary>
public sealed class PostgresStatusIncidentStore(NpgsqlDataSource dataSource) : IStatusIncidentStore
{
    private const string _uniqueViolation = "23505";
    private const string _incidentColumns =
        "id, title, phase, impact, state, origin, kodo_incident_ref, created_by, created_at, published_at, resolved_at";
    private const string _maintenanceColumns = "id, title, starts_at, ends_at, state, created_by";

    /// <inheritdoc />
    public async ValueTask<StatusIncident?> GetIncidentAsync(Guid id, CancellationToken ct)
    {
        await using var cmd = dataSource.CreateCommand("SELECT " + _incidentColumns + " FROM status_incident WHERE id = $1");
        cmd.Parameters.AddWithValue(id);
        var rows = await ReadIncidentsAsync(cmd, ct).ConfigureAwait(false);
        return rows.Count == 0 ? null : (await WithComponentsAsync(rows, ct).ConfigureAwait(false))[0];
    }

    /// <inheritdoc />
    public async ValueTask<IReadOnlyList<StatusIncident>> ListIncidentsAsync(CancellationToken ct)
    {
        await using var cmd = dataSource.CreateCommand("SELECT " + _incidentColumns + " FROM status_incident ORDER BY created_at, id");
        var rows = await ReadIncidentsAsync(cmd, ct).ConfigureAwait(false);
        return await WithComponentsAsync(rows, ct).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async ValueTask SaveIncidentAsync(StatusIncident incident, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(incident);
        await using var connection = await dataSource.OpenConnectionAsync(ct).ConfigureAwait(false);
        await using var tx = await connection.BeginTransactionAsync(ct).ConfigureAwait(false);
        await using (var upsert = new NpgsqlCommand(
            "INSERT INTO status_incident (" + _incidentColumns + ") VALUES ($1, $2, $3, $4, $5, $6, $7, $8, $9, $10, $11) " +
            "ON CONFLICT (id) DO UPDATE SET title = EXCLUDED.title, phase = EXCLUDED.phase, impact = EXCLUDED.impact, state = EXCLUDED.state, " +
            "origin = EXCLUDED.origin, kodo_incident_ref = EXCLUDED.kodo_incident_ref, created_by = EXCLUDED.created_by, " +
            "created_at = EXCLUDED.created_at, published_at = EXCLUDED.published_at, resolved_at = EXCLUDED.resolved_at",
            connection, tx))
        {
            upsert.Parameters.AddWithValue(incident.Id);
            upsert.Parameters.AddWithValue(incident.Title);
            upsert.Parameters.AddWithValue(StatusText.Of(incident.Phase));
            upsert.Parameters.AddWithValue(StatusText.Of(incident.Impact));
            upsert.Parameters.AddWithValue(StatusText.Of(incident.State));
            upsert.Parameters.AddWithValue(StatusText.Of(incident.Origin));
            upsert.Parameters.Add(new NpgsqlParameter<string?> { TypedValue = incident.KodoIncidentRef });
            upsert.Parameters.AddWithValue(incident.CreatedBy.ToString());
            upsert.Parameters.AddWithValue(StatusText.Utc(incident.CreatedAt));
            upsert.Parameters.Add(new NpgsqlParameter<DateTimeOffset?> { TypedValue = incident.PublishedAt is { } p ? StatusText.Utc(p) : null });
            upsert.Parameters.Add(new NpgsqlParameter<DateTimeOffset?> { TypedValue = incident.ResolvedAt is { } r ? StatusText.Utc(r) : null });
            await upsert.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
        }

        await ReplaceMembersAsync(connection, tx, "status_incident_component", "incident_id", incident.Id, incident.ComponentIds, ct).ConfigureAwait(false);
        await tx.CommitAsync(ct).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async ValueTask AppendUpdateAsync(IncidentUpdate update, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(update);
        await using var cmd = dataSource.CreateCommand(
            "INSERT INTO status_incident_update (incident_id, seq, revision, phase, message, state, author, created_at, content_hash) " +
            "VALUES ($1, $2, $3, $4, $5, $6, $7, $8, $9)");
        cmd.Parameters.AddWithValue(update.IncidentId);
        cmd.Parameters.AddWithValue(update.Seq);
        cmd.Parameters.AddWithValue(update.Revision);
        cmd.Parameters.AddWithValue(StatusText.Of(update.Phase));
        cmd.Parameters.AddWithValue(update.Message);
        cmd.Parameters.AddWithValue(StatusText.Of(update.State));
        cmd.Parameters.AddWithValue(update.Author.ToString());
        cmd.Parameters.AddWithValue(StatusText.Utc(update.CreatedAt));
        cmd.Parameters.AddWithValue(StatusText.HashBytes(update.ContentHash));
        try
        {
            await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
        }
        catch (PostgresException ex) when (ex.SqlState == _uniqueViolation)
        {
            throw new InvalidOperationException("An update revision is append-only and already exists.", ex);
        }
    }

    /// <inheritdoc />
    public async ValueTask<IReadOnlyList<IncidentUpdate>> ListUpdatesAsync(Guid incidentId, CancellationToken ct)
    {
        await using var cmd = dataSource.CreateCommand(
            "SELECT incident_id, seq, revision, phase, message, state, author, created_at, content_hash FROM status_incident_update " +
            "WHERE incident_id = $1 ORDER BY seq, revision");
        cmd.Parameters.AddWithValue(incidentId);
        await using var reader = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        var list = new List<IncidentUpdate>();
        while (await reader.ReadAsync(ct).ConfigureAwait(false))
        {
            list.Add(new IncidentUpdate(
                reader.GetGuid(0), reader.GetInt32(1), reader.GetInt32(2), StatusText.PhaseOf(reader.GetString(3)), reader.GetString(4),
                StatusText.UpdateStateOf(reader.GetString(5)), Principal.Parse(reader.GetString(6)), reader.GetFieldValue<DateTimeOffset>(7),
                StatusText.HashHex(reader.GetFieldValue<byte[]>(8))));
        }

        return list;
    }

    /// <inheritdoc />
    public async ValueTask SetUpdateStateAsync(Guid incidentId, int seq, int revision, UpdateState state, CancellationToken ct)
    {
        await using var cmd = dataSource.CreateCommand(
            "UPDATE status_incident_update SET state = $4 WHERE incident_id = $1 AND seq = $2 AND revision = $3");
        cmd.Parameters.AddWithValue(incidentId);
        cmd.Parameters.AddWithValue(seq);
        cmd.Parameters.AddWithValue(revision);
        cmd.Parameters.AddWithValue(StatusText.Of(state));
        if (await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false) == 0)
        {
            throw new KeyNotFoundException("No such update revision.");
        }
    }

    /// <inheritdoc />
    public async ValueTask<StatusMaintenance?> GetMaintenanceAsync(Guid id, CancellationToken ct)
    {
        await using var cmd = dataSource.CreateCommand("SELECT " + _maintenanceColumns + " FROM status_maintenance WHERE id = $1");
        cmd.Parameters.AddWithValue(id);
        var rows = await ReadMaintenanceAsync(cmd, ct).ConfigureAwait(false);
        return rows.Count == 0 ? null : (await WithMaintenanceComponentsAsync(rows, ct).ConfigureAwait(false))[0];
    }

    /// <inheritdoc />
    public async ValueTask<IReadOnlyList<StatusMaintenance>> ListMaintenanceAsync(CancellationToken ct)
    {
        await using var cmd = dataSource.CreateCommand("SELECT " + _maintenanceColumns + " FROM status_maintenance ORDER BY starts_at, id");
        var rows = await ReadMaintenanceAsync(cmd, ct).ConfigureAwait(false);
        return await WithMaintenanceComponentsAsync(rows, ct).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async ValueTask SaveMaintenanceAsync(StatusMaintenance maintenance, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(maintenance);
        await using var connection = await dataSource.OpenConnectionAsync(ct).ConfigureAwait(false);
        await using var tx = await connection.BeginTransactionAsync(ct).ConfigureAwait(false);
        await using (var upsert = new NpgsqlCommand(
            "INSERT INTO status_maintenance (" + _maintenanceColumns + ") VALUES ($1, $2, $3, $4, $5, $6) " +
            "ON CONFLICT (id) DO UPDATE SET title = EXCLUDED.title, starts_at = EXCLUDED.starts_at, ends_at = EXCLUDED.ends_at, " +
            "state = EXCLUDED.state, created_by = EXCLUDED.created_by",
            connection, tx))
        {
            upsert.Parameters.AddWithValue(maintenance.Id);
            upsert.Parameters.AddWithValue(maintenance.Title);
            upsert.Parameters.AddWithValue(StatusText.Utc(maintenance.StartsAt));
            upsert.Parameters.AddWithValue(StatusText.Utc(maintenance.EndsAt));
            upsert.Parameters.AddWithValue(StatusText.Of(maintenance.State));
            upsert.Parameters.AddWithValue(maintenance.CreatedBy.ToString());
            await upsert.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
        }

        await ReplaceMembersAsync(connection, tx, "status_maintenance_component", "maintenance_id", maintenance.Id, maintenance.ComponentIds, ct).ConfigureAwait(false);
        await tx.CommitAsync(ct).ConfigureAwait(false);
    }

    private static async Task ReplaceMembersAsync(
        NpgsqlConnection connection, NpgsqlTransaction tx, string table, string ownerColumn, Guid owner, IReadOnlyList<string> componentIds, CancellationToken ct)
    {
        // The table and column names are constants of this class, never caller input.
        await using (var clear = new NpgsqlCommand("DELETE FROM " + table + " WHERE " + ownerColumn + " = $1", connection, tx))
        {
            clear.Parameters.AddWithValue(owner);
            await clear.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
        }

        foreach (var componentId in componentIds.Distinct(StringComparer.Ordinal))
        {
            await using var insert = new NpgsqlCommand(
                "INSERT INTO " + table + " (" + ownerColumn + ", component_id) VALUES ($1, $2) ON CONFLICT DO NOTHING", connection, tx);
            insert.Parameters.AddWithValue(owner);
            insert.Parameters.AddWithValue(componentId);
            await insert.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
        }
    }

    private static async Task<List<StatusIncident>> ReadIncidentsAsync(NpgsqlCommand cmd, CancellationToken ct)
    {
        await using var reader = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        var list = new List<StatusIncident>();
        while (await reader.ReadAsync(ct).ConfigureAwait(false))
        {
            list.Add(new StatusIncident(
                reader.GetGuid(0), reader.GetString(1), StatusText.PhaseOf(reader.GetString(2)), StatusText.ImpactOf(reader.GetString(3)),
                StatusText.IncidentStateOf(reader.GetString(4)), StatusText.OriginOf(reader.GetString(5)),
                reader.IsDBNull(6) ? null : reader.GetString(6), Principal.Parse(reader.GetString(7)), reader.GetFieldValue<DateTimeOffset>(8),
                reader.IsDBNull(9) ? null : reader.GetFieldValue<DateTimeOffset>(9),
                reader.IsDBNull(10) ? null : reader.GetFieldValue<DateTimeOffset>(10), []));
        }

        return list;
    }

    private static async Task<List<StatusMaintenance>> ReadMaintenanceAsync(NpgsqlCommand cmd, CancellationToken ct)
    {
        await using var reader = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        var list = new List<StatusMaintenance>();
        while (await reader.ReadAsync(ct).ConfigureAwait(false))
        {
            list.Add(new StatusMaintenance(
                reader.GetGuid(0), reader.GetString(1), reader.GetFieldValue<DateTimeOffset>(2), reader.GetFieldValue<DateTimeOffset>(3), [],
                StatusText.MaintenanceStateOf(reader.GetString(4)), Principal.Parse(reader.GetString(5))));
        }

        return list;
    }

    private async Task<IReadOnlyList<StatusIncident>> WithComponentsAsync(List<StatusIncident> rows, CancellationToken ct)
    {
        var members = await ReadMembersAsync("status_incident_component", "incident_id", rows.Select(r => r.Id), ct).ConfigureAwait(false);
        return [.. rows.Select(r => r with { ComponentIds = members.GetValueOrDefault(r.Id) ?? [] })];
    }

    private async Task<IReadOnlyList<StatusMaintenance>> WithMaintenanceComponentsAsync(List<StatusMaintenance> rows, CancellationToken ct)
    {
        var members = await ReadMembersAsync("status_maintenance_component", "maintenance_id", rows.Select(r => r.Id), ct).ConfigureAwait(false);
        return [.. rows.Select(r => r with { ComponentIds = members.GetValueOrDefault(r.Id) ?? [] })];
    }

    private async Task<Dictionary<Guid, IReadOnlyList<string>>> ReadMembersAsync(string table, string ownerColumn, IEnumerable<Guid> owners, CancellationToken ct)
    {
        var ids = owners.ToArray();
        var result = new Dictionary<Guid, IReadOnlyList<string>>();
        if (ids.Length == 0)
        {
            return result;
        }

        await using var cmd = dataSource.CreateCommand(
            "SELECT " + ownerColumn + ", component_id FROM " + table + " WHERE " + ownerColumn + " = ANY($1) ORDER BY component_id COLLATE \"C\"");
        cmd.Parameters.Add(new NpgsqlParameter<Guid[]> { TypedValue = ids });
        await using var reader = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        var grouped = new Dictionary<Guid, List<string>>();
        while (await reader.ReadAsync(ct).ConfigureAwait(false))
        {
            var owner = reader.GetGuid(0);
            if (!grouped.TryGetValue(owner, out var list))
            {
                grouped[owner] = list = [];
            }

            list.Add(reader.GetString(1));
        }

        foreach (var (owner, list) in grouped)
        {
            result[owner] = list;
        }

        return result;
    }
}
