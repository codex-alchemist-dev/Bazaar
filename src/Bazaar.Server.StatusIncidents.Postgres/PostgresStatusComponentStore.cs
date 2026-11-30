using Bazaar.Server.StatusIncidents.Abstractions;
using Cdax.Core;
using Npgsql;

namespace Bazaar.Server.StatusIncidents.Postgres;

/// <summary>
/// <see cref="IStatusComponentStore"/> over <c>status_component</c>, <c>status_component_source</c>, <c>status_component_override</c> and
/// <c>status_component_sample</c> (migration <c>status_incidents/0001</c>, doc 77 section 16). A component and its sources change in one transaction.
/// </summary>
public sealed class PostgresStatusComponentStore(NpgsqlDataSource dataSource) : IStatusComponentStore
{
    /// <inheritdoc />
    public async ValueTask<IReadOnlyList<StatusComponent>> ListComponentsAsync(CancellationToken ct)
    {
        await using var cmd = dataSource.CreateCommand("SELECT id, display_name, sort_order, enabled FROM status_component ORDER BY sort_order, id COLLATE \"C\"");
        await using var reader = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        var list = new List<StatusComponent>();
        while (await reader.ReadAsync(ct).ConfigureAwait(false))
        {
            list.Add(new StatusComponent(reader.GetString(0), reader.GetString(1), reader.GetInt32(2), reader.GetBoolean(3)));
        }

        return list;
    }

    /// <inheritdoc />
    public async ValueTask UpsertComponentAsync(StatusComponent component, IReadOnlyList<ComponentSource> sources, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(component);
        ArgumentNullException.ThrowIfNull(sources);
        await using var connection = await dataSource.OpenConnectionAsync(ct).ConfigureAwait(false);
        await using var tx = await connection.BeginTransactionAsync(ct).ConfigureAwait(false);
        await using (var upsert = new NpgsqlCommand(
            "INSERT INTO status_component (id, display_name, sort_order, enabled) VALUES ($1, $2, $3, $4) " +
            "ON CONFLICT (id) DO UPDATE SET display_name = EXCLUDED.display_name, sort_order = EXCLUDED.sort_order, enabled = EXCLUDED.enabled",
            connection, tx))
        {
            upsert.Parameters.AddWithValue(component.Id);
            upsert.Parameters.AddWithValue(component.DisplayName);
            upsert.Parameters.AddWithValue(component.SortOrder);
            upsert.Parameters.AddWithValue(component.Enabled);
            await upsert.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
        }

        await using (var clear = new NpgsqlCommand("DELETE FROM status_component_source WHERE component_id = $1", connection, tx))
        {
            clear.Parameters.AddWithValue(component.Id);
            await clear.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
        }

        foreach (var source in sources.Where(s => s.ComponentId == component.Id))
        {
            await using var insert = new NpgsqlCommand(
                "INSERT INTO status_component_source (component_id, source_kind, source_ref) VALUES ($1, $2, $3) ON CONFLICT DO NOTHING", connection, tx);
            insert.Parameters.AddWithValue(source.ComponentId);
            insert.Parameters.AddWithValue(source.SourceKind);
            insert.Parameters.AddWithValue(source.SourceRef);
            await insert.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
        }

        await tx.CommitAsync(ct).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async ValueTask<IReadOnlyList<ComponentSource>> ListSourcesAsync(CancellationToken ct)
    {
        await using var cmd = dataSource.CreateCommand(
            "SELECT component_id, source_kind, source_ref FROM status_component_source ORDER BY component_id COLLATE \"C\", source_kind, source_ref COLLATE \"C\"");
        await using var reader = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        var list = new List<ComponentSource>();
        while (await reader.ReadAsync(ct).ConfigureAwait(false))
        {
            list.Add(new ComponentSource(reader.GetString(0), reader.GetString(1), reader.GetString(2)));
        }

        return list;
    }

    /// <inheritdoc />
    public async ValueTask<IReadOnlyList<ComponentOverride>> ListOverridesAsync(CancellationToken ct)
    {
        await using var cmd = dataSource.CreateCommand(
            "SELECT id, component_id, state, reason, actor, expires_at, created_at FROM status_component_override ORDER BY id");
        await using var reader = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        var list = new List<ComponentOverride>();
        while (await reader.ReadAsync(ct).ConfigureAwait(false))
        {
            list.Add(new ComponentOverride(
                reader.GetInt64(0), reader.GetString(1), StatusText.ComponentStateOf(reader.GetString(2)), reader.GetString(3),
                Principal.Parse(reader.GetString(4)), reader.GetFieldValue<DateTimeOffset>(5), reader.GetFieldValue<DateTimeOffset>(6)));
        }

        return list;
    }

    /// <inheritdoc />
    public async ValueTask<ComponentOverride> AddOverrideAsync(ComponentOverride value, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(value);
        await using var cmd = dataSource.CreateCommand(
            "INSERT INTO status_component_override (component_id, state, reason, actor, expires_at, created_at) " +
            "VALUES ($1, $2, $3, $4, $5, $6) RETURNING id");
        cmd.Parameters.AddWithValue(value.ComponentId);
        cmd.Parameters.AddWithValue(StatusText.Of(value.State));
        cmd.Parameters.AddWithValue(value.Reason);
        cmd.Parameters.AddWithValue(value.Actor.ToString());
        cmd.Parameters.AddWithValue(StatusText.Utc(value.ExpiresAt));
        cmd.Parameters.AddWithValue(StatusText.Utc(value.CreatedAt));
        var id = (long)(await cmd.ExecuteScalarAsync(ct).ConfigureAwait(false))!;
        return value with { Id = id };
    }

    /// <inheritdoc />
    public async ValueTask AppendSampleAsync(ComponentSample sample, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(sample);
        await using var cmd = dataSource.CreateCommand(
            "INSERT INTO status_component_sample (component_id, bucket, state) VALUES ($1, $2, $3) ON CONFLICT (component_id, bucket) DO NOTHING");
        cmd.Parameters.AddWithValue(sample.ComponentId);
        cmd.Parameters.AddWithValue(StatusText.Utc(sample.Bucket));
        cmd.Parameters.AddWithValue(StatusText.Of(sample.State));
        await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async ValueTask<IReadOnlyList<ComponentSample>> ListSamplesAsync(DateTimeOffset since, CancellationToken ct)
    {
        await using var cmd = dataSource.CreateCommand(
            "SELECT component_id, bucket, state FROM status_component_sample WHERE bucket >= $1 ORDER BY bucket, component_id COLLATE \"C\"");
        cmd.Parameters.AddWithValue(StatusText.Utc(since));
        await using var reader = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        var list = new List<ComponentSample>();
        while (await reader.ReadAsync(ct).ConfigureAwait(false))
        {
            list.Add(new ComponentSample(reader.GetString(0), reader.GetFieldValue<DateTimeOffset>(1), StatusText.ComponentStateOf(reader.GetString(2))));
        }

        return list;
    }

    /// <inheritdoc />
    public async ValueTask PruneSamplesAsync(DateTimeOffset before, CancellationToken ct)
    {
        await using var cmd = dataSource.CreateCommand("DELETE FROM status_component_sample WHERE bucket < $1");
        cmd.Parameters.AddWithValue(StatusText.Utc(before));
        await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
    }
}
