using Npgsql;

namespace Bazaar.Skills.Postgres;

/// <summary>
/// The Postgres <see cref="ISkillStore"/> (<c>skill</c>, <c>skill_version</c>, <c>skill_grant</c>, <c>skill_audit</c>). A state change and its audit row
/// are one transaction. The audit table carries no hash chain: chains live only in Tabula, and no Tabula port is wired yet (a gap named in doc 99).
/// </summary>
public sealed class PostgresSkillStore(NpgsqlDataSource dataSource, TimeProvider time) : ISkillStore
{
    private const string _columns = "name, digest, size_bytes, source_trust, state, description, approved_by, approved_signature_ref, created_at";

    /// <inheritdoc />
    public async Task<bool> AddVersionAsync(SkillVersion version, string actor, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(version);
        await using var conn = await dataSource.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var tx = await conn.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
        var now = time.GetUtcNow();

        await using (var skill = new NpgsqlCommand("INSERT INTO skill (name, created_at) VALUES ($1, $2) ON CONFLICT (name) DO NOTHING", conn, tx))
        {
            skill.Parameters.AddWithValue(version.Name);
            skill.Parameters.AddWithValue(now);
            await skill.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }

        // Lock the skill row so two registrations of one name cannot interleave their supersede and insert.
        await using (var @lock = new NpgsqlCommand("SELECT 1 FROM skill WHERE name = $1 FOR UPDATE", conn, tx))
        {
            @lock.Parameters.AddWithValue(version.Name);
            await @lock.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }

        await using (var exists = new NpgsqlCommand("SELECT 1 FROM skill_version WHERE name = $1 AND digest = $2", conn, tx))
        {
            exists.Parameters.AddWithValue(version.Name);
            exists.Parameters.AddWithValue(version.Digest);
            if (await exists.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false) is not null)
            {
                await tx.RollbackAsync(cancellationToken).ConfigureAwait(false);
                return false;
            }
        }

        // A new digest voids every earlier approval and review of this name: nothing carries over.
        await using (var supersede = new NpgsqlCommand(
            "UPDATE skill_version SET state = 'revoked' WHERE name = $1 AND state IN ('approved', 'reviewed') RETURNING digest", conn, tx))
        {
            supersede.Parameters.AddWithValue(version.Name);
            var dropped = new List<string>();
            await using (var reader = await supersede.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false))
            {
                while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
                {
                    dropped.Add(reader.GetString(0));
                }
            }

            foreach (var digest in dropped)
            {
                await AuditAsync(conn, tx, new SkillAuditEntry(version.Name, digest, SkillAuditActions.Supersede, actor, now), cancellationToken).ConfigureAwait(false);
            }
        }

        await using (var insert = new NpgsqlCommand(
            $"INSERT INTO skill_version ({_columns}) VALUES ($1, $2, $3, $4, 'quarantined', $5, NULL, NULL, $6)", conn, tx))
        {
            insert.Parameters.AddWithValue(version.Name);
            insert.Parameters.AddWithValue(version.Digest);
            insert.Parameters.AddWithValue(version.SizeBytes);
            insert.Parameters.AddWithValue(Trust(version.SourceTrust));
            insert.Parameters.Add(new NpgsqlParameter<string?> { TypedValue = version.Description });
            insert.Parameters.AddWithValue(version.CreatedAt);
            await insert.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }

        await AuditAsync(conn, tx, new SkillAuditEntry(version.Name, version.Digest, SkillAuditActions.Register, actor, now), cancellationToken).ConfigureAwait(false);
        await tx.CommitAsync(cancellationToken).ConfigureAwait(false);
        return true;
    }

    /// <inheritdoc />
    public async Task<SkillVersion?> FindAsync(string name, string digest, CancellationToken cancellationToken)
    {
        await using var cmd = dataSource.CreateCommand($"SELECT {_columns} FROM skill_version WHERE name = $1 AND digest = $2");
        cmd.Parameters.AddWithValue(name);
        cmd.Parameters.AddWithValue(digest);
        await using var reader = await cmd.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        return await reader.ReadAsync(cancellationToken).ConfigureAwait(false) ? Read(reader) : null;
    }

    /// <inheritdoc />
    public async Task<SkillVersion?> FindApprovedAsync(string name, CancellationToken cancellationToken)
    {
        await using var cmd = dataSource.CreateCommand($"SELECT {_columns} FROM skill_version WHERE name = $1 AND state = 'approved'");
        cmd.Parameters.AddWithValue(name);
        await using var reader = await cmd.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        return await reader.ReadAsync(cancellationToken).ConfigureAwait(false) ? Read(reader) : null;
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<SkillVersion>> ListAsync(string? name, CancellationToken cancellationToken)
    {
        await using var cmd = dataSource.CreateCommand($"SELECT {_columns} FROM skill_version WHERE ($1::text IS NULL OR name = $1) ORDER BY created_at DESC, name, digest");
        cmd.Parameters.Add(new NpgsqlParameter<string?> { TypedValue = name });
        await using var reader = await cmd.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        var list = new List<SkillVersion>();
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            list.Add(Read(reader));
        }

        return list;
    }

    /// <inheritdoc />
    public async Task<bool> TransitionAsync(
        string name, string digest, IReadOnlyCollection<SkillState> allowedFrom, SkillState target, string actor, string? approvedSignatureRef, CancellationToken cancellationToken)
    {
        await using var conn = await dataSource.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var tx = await conn.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
        if (target == SkillState.Approved)
        {
            // One approved version per skill: approving this digest withdraws any other (the unique index would refuse two).
            await using var drop = new NpgsqlCommand("UPDATE skill_version SET state = 'revoked' WHERE name = $1 AND digest <> $2 AND state = 'approved'", conn, tx);
            drop.Parameters.AddWithValue(name);
            drop.Parameters.AddWithValue(digest);
            await drop.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }

        await using (var update = new NpgsqlCommand(
            "UPDATE skill_version SET state = $4, approved_by = CASE WHEN $4 = 'approved' THEN $5 ELSE approved_by END, " +
            "approved_signature_ref = CASE WHEN $4 = 'approved' THEN $6 ELSE approved_signature_ref END " +
            "WHERE name = $1 AND digest = $2 AND state = ANY($3)", conn, tx))
        {
            update.Parameters.AddWithValue(name);
            update.Parameters.AddWithValue(digest);
            update.Parameters.AddWithValue(allowedFrom.Select(StateName).ToArray());
            update.Parameters.AddWithValue(StateName(target));
            update.Parameters.AddWithValue(actor);
            update.Parameters.Add(new NpgsqlParameter<string?> { TypedValue = approvedSignatureRef });
            if (await update.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false) != 1)
            {
                await tx.RollbackAsync(cancellationToken).ConfigureAwait(false);
                return false;
            }
        }

        var action = target switch
        {
            SkillState.Reviewed => SkillAuditActions.Review,
            SkillState.Approved => SkillAuditActions.Approve,
            _ => SkillAuditActions.Revoke,
        };
        await AuditAsync(conn, tx, new SkillAuditEntry(name, digest, action, actor, time.GetUtcNow()), cancellationToken).ConfigureAwait(false);
        await tx.CommitAsync(cancellationToken).ConfigureAwait(false);
        return true;
    }

    /// <inheritdoc />
    public async Task AppendAuditAsync(SkillAuditEntry entry, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(entry);
        await using var conn = await dataSource.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await AuditAsync(conn, null, entry, cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<SkillAuditEntry>> ListAuditAsync(string name, CancellationToken cancellationToken)
    {
        await using var cmd = dataSource.CreateCommand("SELECT name, digest, action, actor, at FROM skill_audit WHERE name = $1 ORDER BY id");
        cmd.Parameters.AddWithValue(name);
        await using var reader = await cmd.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        var list = new List<SkillAuditEntry>();
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            list.Add(new SkillAuditEntry(reader.GetString(0), reader.GetString(1), reader.GetString(2), reader.GetString(3), reader.GetFieldValue<DateTimeOffset>(4)));
        }

        return list;
    }

    /// <inheritdoc />
    public async Task GrantAsync(Guid agentId, string name, string actor, CancellationToken cancellationToken)
    {
        await using var conn = await dataSource.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var tx = await conn.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
        var now = time.GetUtcNow();
        await using (var skill = new NpgsqlCommand("INSERT INTO skill (name, created_at) VALUES ($1, $2) ON CONFLICT (name) DO NOTHING", conn, tx))
        {
            skill.Parameters.AddWithValue(name);
            skill.Parameters.AddWithValue(now);
            await skill.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }

        await using var grant = new NpgsqlCommand(
            "INSERT INTO skill_grant (agent_id, name, granted_by, granted_at) VALUES ($1, $2, $3, $4) ON CONFLICT DO NOTHING", conn, tx);
        grant.Parameters.AddWithValue(agentId);
        grant.Parameters.AddWithValue(name);
        grant.Parameters.AddWithValue(actor);
        grant.Parameters.AddWithValue(now);
        if (await grant.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false) == 1)
        {
            await AuditAsync(conn, tx, new SkillAuditEntry(name, string.Empty, SkillAuditActions.Grant, actor + " agent:" + agentId.ToString("D"), now), cancellationToken).ConfigureAwait(false);
        }

        await tx.CommitAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async Task UngrantAsync(Guid agentId, string name, string actor, CancellationToken cancellationToken)
    {
        await using var conn = await dataSource.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var tx = await conn.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
        await using (var delete = new NpgsqlCommand("DELETE FROM skill_grant WHERE agent_id = $1 AND name = $2", conn, tx))
        {
            delete.Parameters.AddWithValue(agentId);
            delete.Parameters.AddWithValue(name);
            if (await delete.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false) == 1)
            {
                await AuditAsync(conn, tx, new SkillAuditEntry(name, string.Empty, SkillAuditActions.Ungrant, actor + " agent:" + agentId.ToString("D"), time.GetUtcNow()), cancellationToken).ConfigureAwait(false);
            }
        }

        await tx.CommitAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<string>> ListGrantsAsync(Guid agentId, CancellationToken cancellationToken)
    {
        await using var cmd = dataSource.CreateCommand("SELECT name FROM skill_grant WHERE agent_id = $1 ORDER BY name");
        cmd.Parameters.AddWithValue(agentId);
        await using var reader = await cmd.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        var list = new List<string>();
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            list.Add(reader.GetString(0));
        }

        return list;
    }

    private static async Task AuditAsync(NpgsqlConnection conn, NpgsqlTransaction? tx, SkillAuditEntry entry, CancellationToken ct)
    {
        await using var cmd = new NpgsqlCommand("INSERT INTO skill_audit (name, digest, action, actor, at) VALUES ($1, $2, $3, $4, $5)", conn, tx);
        cmd.Parameters.AddWithValue(entry.Name);
        cmd.Parameters.AddWithValue(entry.Digest);
        cmd.Parameters.AddWithValue(entry.Action);
        cmd.Parameters.AddWithValue(entry.Actor);
        cmd.Parameters.AddWithValue(entry.At);
        await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
    }

    private static string Trust(SkillSourceTrust trust) => trust switch
    {
        SkillSourceTrust.Owner => "owner",
        SkillSourceTrust.External => "external",
        _ => "agent",
    };

    private static string StateName(SkillState state) => state switch
    {
        SkillState.Quarantined => "quarantined",
        SkillState.Reviewed => "reviewed",
        SkillState.Approved => "approved",
        _ => "revoked",
    };

    private static SkillVersion Read(NpgsqlDataReader r) => new(
        r.GetString(0),
        r.GetString(1),
        r.GetInt64(2),
        r.GetString(3) switch { "owner" => SkillSourceTrust.Owner, "external" => SkillSourceTrust.External, _ => SkillSourceTrust.Agent },
        r.GetString(4) switch { "quarantined" => SkillState.Quarantined, "reviewed" => SkillState.Reviewed, "approved" => SkillState.Approved, _ => SkillState.Revoked },
        r.IsDBNull(5) ? null : r.GetString(5),
        r.IsDBNull(6) ? null : r.GetString(6),
        r.IsDBNull(7) ? null : r.GetString(7),
        r.GetFieldValue<DateTimeOffset>(8));
}
