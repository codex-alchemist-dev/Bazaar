using System.Text.Json;
using Bazaar.Server.WebAdmin;
using Npgsql;
using NpgsqlTypes;

namespace Bazaar.Server.CompanyBuild.Postgres;

/// <summary>
/// <see cref="IAdminModuleSelection"/> over Postgres (doc 37 section 4a, PROPOSED). The selection is one row of the settings table
/// with key <see cref="SelectionKey"/> and value <c>{"revision":N,"modules":[...]}</c>; a commit is a compare-and-set on the revision,
/// so a stale revision changes nothing and is a conflict. Before the first commit there is no row: revision 0, and every catalogue
/// module counts as selected (the shipped default). The rebuild queue is <c>module_rebuild</c>: the selection revision is the
/// idempotency key (one rebuild per revision; a repeat start returns the existing job), and at most one rebuild is queued or running.
/// The module catalogue is a snapshot the server publishes at start (<see cref="PostgresModuleCatalogue"/>).
/// </summary>
public sealed class PostgresModuleSelection(
    NpgsqlDataSource dataSource,
    TimeProvider clock,
    Bazaar.InstalledModules.IInstalledModules? installed = null,
    IEnumerable<Bazaar.InstalledModules.IInstalledModulesGate>? installedGates = null,
    IEnumerable<Bazaar.Server.Settings.ISettingWriteGate>? settingGates = null,
    RebuildLeaseOptions? lease = null) : IAdminModuleSelection, IRebuildJobs
{
    /// <summary>Names this process in the leases it takes. Shared by every store instance in the process.</summary>
    private static readonly string _processLeaseOwner = $"{Environment.MachineName}:{Environment.ProcessId}:{Guid.NewGuid():N}";

    /// <summary>The summary a job gets when its lease expired and it was not queued again.</summary>
    public const string AbandonedFailedSummary = "abandoned: the host stopped mid-rebuild and the retry limit is reached; nothing was swapped by this job";

    /// <summary>The summary a job gets when its lease expired and it was queued again.</summary>
    public const string AbandonedRequeuedSummary = "abandoned: the host stopped mid-rebuild; queued again";

    private readonly RebuildLeaseOptions _lease = ValidLease(lease ?? RebuildLeaseOptions.Default);

    private string LeaseOwner => _lease.LeaseOwner ?? _processLeaseOwner;

    private static RebuildLeaseOptions ValidLease(RebuildLeaseOptions o) =>
        o.LeaseDuration > TimeSpan.Zero && o.MaxAttempts >= 1 && o.BackoffBase > TimeSpan.Zero && o.BackoffMax >= o.BackoffBase
            ? o
            : throw new ArgumentException("The rebuild lease needs a positive lease and backoff, a backoff maximum of at least the base, and at least one attempt.", nameof(o));

    /// <summary>The reason code when a gate threw, so the change is refused (fail closed).</summary>
    public const string GateFailedCode = "gate_unavailable";

    private readonly Bazaar.InstalledModules.IInstalledModulesGate[] _installedGates = installedGates is null ? [] : [.. installedGates];
    private readonly Bazaar.Server.Settings.ISettingWriteGate[] _settingGates = settingGates is null ? [] : [.. settingGates];

    /// <summary>The settings key that holds the selection (doc 37 section 4a).</summary>
    public const string SelectionKey = "modules.selection";

    private const string _kernelTag = "kernel";

    private const string _selectSql = "SELECT value::text FROM setting WHERE key = $1 AND scope = 'install' AND scope_id = ''";

    private const string _insertSql =
        "INSERT INTO setting (key, scope, scope_id, value, updated_at, updated_by) VALUES ($1, 'install', '', $2::jsonb, $3, $4) ON CONFLICT DO NOTHING";

    private const string _updateSql =
        "UPDATE setting SET value = $2::jsonb, updated_at = $3, updated_by = $4 " +
        "WHERE key = $1 AND scope = 'install' AND scope_id = '' AND (value->>'revision')::bigint = $5";

    private const string _buildColumns = "build_id, state, queued_at, finished_at, report_summary, attempt";

    public async Task<AdminModuleCatalogue> GetCatalogueAsync(CancellationToken ct = default)
    {
        var modules = await ReadCatalogueAsync(ct).ConfigureAwait(false);
        var (revision, selected) = await ReadSelectionAsync(ct).ConfigureAwait(false);
        var infos = modules
            .Select(m => new AdminModuleInfo(m.Id, m.Name, m.Version, m.Tag, m.DependsOn, selected is null || selected.Contains(m.Id)))
            .ToList();
        return new AdminModuleCatalogue(revision, infos);
    }

    public async Task<IReadOnlyList<AdminBuildRecord>> GetBuildsAsync(CancellationToken ct = default)
    {
        var builds = new List<AdminBuildRecord>();
        await using var cmd = dataSource.CreateCommand($"SELECT {_buildColumns} FROM module_rebuild ORDER BY queued_at DESC, selection_revision DESC LIMIT 50");
        await using var reader = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        while (await reader.ReadAsync(ct).ConfigureAwait(false))
        {
            builds.Add(ReadBuild(reader));
        }

        return builds;
    }

    public async Task<AdminSelectionPreview> PreviewAsync(IReadOnlyList<string> selectedModuleIds, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(selectedModuleIds);
        var modules = await ReadCatalogueAsync(ct).ConfigureAwait(false);
        var (_, current) = await ReadSelectionAsync(ct).ConfigureAwait(false);
        var wanted = new HashSet<string>(selectedModuleIds, StringComparer.Ordinal);
        var problems = Validate(modules, wanted);

        var effectiveCurrent = current ?? [.. modules.Select(m => m.Id)];
        var added = wanted.Where(id => !effectiveCurrent.Contains(id)).Order(StringComparer.Ordinal).ToList();
        var removed = effectiveCurrent.Where(id => !wanted.Contains(id)).Order(StringComparer.Ordinal).ToList();
        return new AdminSelectionPreview(problems.Count == 0, problems, added, removed);
    }

    public async Task<AdminSelectionCommit> CommitAsync(Guid actorPrincipalId, IReadOnlyList<string> selectedModuleIds, long expectedRevision, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(selectedModuleIds);

        // Fail closed before anything is read or written (doc 46 section 16.3: module installs are blocked and config changes outside the
        // allowlist are refused during an incident): the selection row and the install-set file are one change.
        if (await RefusalAsync(actorPrincipalId, includeSettingGates: true, ct).ConfigureAwait(false) is { } refused)
        {
            return new AdminSelectionCommit(false, expectedRevision, [new AdminSelectionProblem("", refused)]);
        }

        var modules = await ReadCatalogueAsync(ct).ConfigureAwait(false);
        var wanted = new HashSet<string>(selectedModuleIds, StringComparer.Ordinal);
        var problems = Validate(modules, wanted);
        var (revision, _) = await ReadSelectionAsync(ct).ConfigureAwait(false);
        if (problems.Count > 0)
        {
            return new AdminSelectionCommit(false, revision, problems);
        }

        var next = expectedRevision + 1;
        var json = JsonSerializer.Serialize(new StoredSelection(next, [.. wanted.Order(StringComparer.Ordinal)]));
        var now = clock.GetUtcNow();
        var actor = actorPrincipalId.ToString("D");

        int rows;
        if (expectedRevision == 0)
        {
            // No row yet: whoever inserts first wins; a loser sees zero rows and the revision the winner wrote.
            await using var insert = dataSource.CreateCommand(_insertSql);
            insert.Parameters.Add(new NpgsqlParameter<string> { TypedValue = SelectionKey });
            insert.Parameters.Add(new NpgsqlParameter<string> { TypedValue = json });
            insert.Parameters.Add(new NpgsqlParameter<DateTimeOffset> { TypedValue = now });
            insert.Parameters.Add(new NpgsqlParameter<string> { TypedValue = actor });
            rows = await insert.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
        }
        else
        {
            await using var update = dataSource.CreateCommand(_updateSql);
            update.Parameters.Add(new NpgsqlParameter<string> { TypedValue = SelectionKey });
            update.Parameters.Add(new NpgsqlParameter<string> { TypedValue = json });
            update.Parameters.Add(new NpgsqlParameter<DateTimeOffset> { TypedValue = now });
            update.Parameters.Add(new NpgsqlParameter<string> { TypedValue = actor });
            update.Parameters.Add(new NpgsqlParameter<long> { TypedValue = expectedRevision });
            rows = await update.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
        }

        if (rows == 1)
        {
            // The owner's install set is a file beside the data directory (BAZAAR-COMPONENTS section 3). It follows the committed selection;
            // a failed write is reported as a problem and the committed selection stays, so a retry rewrites it.
            if (installed is not null)
            {
                try
                {
                    var applied = await installed.ApplySelectionAsync("user:" + actor, [.. wanted], ct).ConfigureAwait(false);
                    if (!applied.Committed)
                    {
                        return new AdminSelectionCommit(true, next, [.. applied.Preview.Blockers.Select(b => new AdminSelectionProblem("", "installed-modules.json not written: " + b))]);
                    }
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    return new AdminSelectionCommit(true, next, [new AdminSelectionProblem("", "installed-modules.json could not be written: " + ex.GetType().Name)]);
                }
            }

            return new AdminSelectionCommit(true, next, []);
        }

        var (current, _) = await ReadSelectionAsync(ct).ConfigureAwait(false);
        return new AdminSelectionCommit(false, current, [new AdminSelectionProblem("", "The selection changed since it was read (stale revision).")]);
    }

    public async Task<AdminRebuildStart> StartRebuildAsync(Guid actorPrincipalId, string idempotencyKey, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(idempotencyKey);

        // A rebuild applies the install set, so it is held by the same gate as a selection change, before any lock or insert.
        if (await RefusalAsync(actorPrincipalId, includeSettingGates: false, ct).ConfigureAwait(false) is { } refused)
        {
            return new AdminRebuildStart(false, null, refused);
        }

        await using var connection = await dataSource.OpenConnectionAsync(ct).ConfigureAwait(false);
        await using var tx = await connection.BeginTransactionAsync(ct).ConfigureAwait(false);

        // One lock for the whole start, so two callers cannot both see "nothing active" and both insert.
        await using (var lockCmd = new NpgsqlCommand("SELECT pg_advisory_xact_lock(hashtext('module_rebuild'))", connection, tx))
        {
            await lockCmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
        }

        // The same key returns the first result, whatever the revision has done since.
        if (await FindAsync(connection, tx, "idempotency_key = $1", new NpgsqlParameter<string> { TypedValue = idempotencyKey }, ct).ConfigureAwait(false) is { } first)
        {
            return new AdminRebuildStart(true, first.BuildId, null);
        }

        long revision;
        await using (var revCmd = new NpgsqlCommand(_selectSql, connection, tx))
        {
            revCmd.Parameters.Add(new NpgsqlParameter<string> { TypedValue = SelectionKey });
            revision = ParseSelection(await revCmd.ExecuteScalarAsync(ct).ConfigureAwait(false) as string).Revision;
        }

        if (revision == 0)
        {
            return new AdminRebuildStart(false, null, "No module selection has been committed yet.");
        }

        if (await FindAsync(connection, tx, "selection_revision = $1", new NpgsqlParameter<long> { TypedValue = revision }, ct).ConfigureAwait(false) is { } existing)
        {
            // One rebuild per revision: a repeat start returns the existing job. A failed one is not retried here; a new revision is.
            return existing.State == "failed"
                ? new AdminRebuildStart(false, existing.BuildId, "The rebuild for this selection revision failed; commit a new revision to build again.")
                : new AdminRebuildStart(true, existing.BuildId, null);
        }

        if (await FindAsync(connection, tx, "state IN ('queued', 'running')", null, ct).ConfigureAwait(false) is { } active)
        {
            return new AdminRebuildStart(false, active.BuildId, "A rebuild is already running.");
        }

        var buildId = Guid.NewGuid();
        await using (var insert = new NpgsqlCommand(
            "INSERT INTO module_rebuild (build_id, selection_revision, idempotency_key, state, requested_by, queued_at) VALUES ($1, $2, $3, 'queued', $4, $5)",
            connection, tx))
        {
            insert.Parameters.Add(new NpgsqlParameter<Guid> { TypedValue = buildId });
            insert.Parameters.Add(new NpgsqlParameter<long> { TypedValue = revision });
            insert.Parameters.Add(new NpgsqlParameter<string> { TypedValue = idempotencyKey });
            insert.Parameters.Add(new NpgsqlParameter<Guid> { TypedValue = actorPrincipalId });
            insert.Parameters.Add(new NpgsqlParameter<DateTimeOffset> { TypedValue = clock.GetUtcNow() });
            await insert.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
        }

        await tx.CommitAsync(ct).ConfigureAwait(false);
        return new AdminRebuildStart(true, buildId.ToString("D"), null);
    }

    /// <summary>The first gate's refusal reason, or null when every gate allows the change. A gate that throws refuses (fail closed) with a code that carries no content.</summary>
    private async ValueTask<string?> RefusalAsync(Guid actorPrincipalId, bool includeSettingGates, CancellationToken ct)
    {
        foreach (var gate in _installedGates)
        {
            try
            {
                if (gate.Refusal() is { } reason)
                {
                    return reason;
                }
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                return GateFailedCode;
            }
        }

        if (includeSettingGates)
        {
            var actor = actorPrincipalId.ToString("D");
            foreach (var gate in _settingGates)
            {
                try
                {
                    if (await gate.RefusalAsync(SelectionKey, actor, ct).ConfigureAwait(false) is { } reason)
                    {
                        return reason;
                    }
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    return GateFailedCode;
                }
            }
        }

        return null;
    }

    public async Task<RebuildJob?> ClaimNextAsync(CancellationToken ct = default)
    {
        var now = clock.GetUtcNow();
        await ReclaimExpiredAsync(now, ct).ConfigureAwait(false);
        await using var cmd = dataSource.CreateCommand(
            "UPDATE module_rebuild SET state = 'running', started_at = $1, attempt = attempt + 1, lease_owner = $2, lease_expires_at = $1 + $3, heartbeat_at = $1, not_before = NULL " +
            "WHERE build_id = (SELECT build_id FROM module_rebuild WHERE state = 'queued' AND (not_before IS NULL OR not_before <= $1) ORDER BY queued_at LIMIT 1 FOR UPDATE SKIP LOCKED) " +
            "RETURNING build_id, selection_revision");
        cmd.Parameters.Add(new NpgsqlParameter<DateTimeOffset> { TypedValue = now });
        cmd.Parameters.Add(new NpgsqlParameter<string> { TypedValue = LeaseOwner });
        cmd.Parameters.Add(new NpgsqlParameter<TimeSpan> { TypedValue = _lease.LeaseDuration });
        await using var reader = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        if (!await reader.ReadAsync(ct).ConfigureAwait(false))
        {
            return null;
        }

        var buildId = reader.GetGuid(0);
        var revision = reader.GetInt64(1);
        await reader.CloseAsync().ConfigureAwait(false);
        var (_, selected) = await ReadSelectionAsync(ct).ConfigureAwait(false);
        return new RebuildJob(buildId.ToString("D"), revision, [.. selected ?? []]);
    }

    /// <summary>Takes over running jobs whose lease expired (a row with no lease counts as expired): queued again below the attempt limit, failed at it.</summary>
    private async Task ReclaimExpiredAsync(DateTimeOffset now, CancellationToken ct)
    {
        await using var cmd = dataSource.CreateCommand(
            "UPDATE module_rebuild SET " +
            "state = CASE WHEN attempt < $2 THEN 'queued' ELSE 'failed' END, " +
            "started_at = CASE WHEN attempt < $2 THEN NULL ELSE started_at END, " +
            "finished_at = CASE WHEN attempt < $2 THEN NULL ELSE $1 END, " +
            "report_summary = CASE WHEN attempt < $2 THEN $3 ELSE $4 END, " +
            "lease_owner = NULL, lease_expires_at = NULL " +
            "WHERE state = 'running' AND (lease_expires_at IS NULL OR lease_expires_at < $1)");
        cmd.Parameters.Add(new NpgsqlParameter<DateTimeOffset> { TypedValue = now });
        cmd.Parameters.Add(new NpgsqlParameter<int> { TypedValue = _lease.MaxAttempts });
        cmd.Parameters.Add(new NpgsqlParameter<string> { TypedValue = AbandonedRequeuedSummary });
        cmd.Parameters.Add(new NpgsqlParameter<string> { TypedValue = AbandonedFailedSummary });
        await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
    }

    public async Task<bool> HeartbeatAsync(string buildId, CancellationToken ct = default)
    {
        if (!Guid.TryParse(buildId, out var id))
        {
            return false;
        }

        var now = clock.GetUtcNow();
        await using var cmd = dataSource.CreateCommand(
            "UPDATE module_rebuild SET heartbeat_at = $2, lease_expires_at = $2 + $3 WHERE build_id = $1 AND state = 'running' AND lease_owner = $4");
        cmd.Parameters.Add(new NpgsqlParameter<Guid> { TypedValue = id });
        cmd.Parameters.Add(new NpgsqlParameter<DateTimeOffset> { TypedValue = now });
        cmd.Parameters.Add(new NpgsqlParameter<TimeSpan> { TypedValue = _lease.LeaseDuration });
        cmd.Parameters.Add(new NpgsqlParameter<string> { TypedValue = LeaseOwner });
        return await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false) == 1;
    }

    public async Task<int> CountExpiredLeasesAsync(CancellationToken ct = default)
    {
        await using var cmd = dataSource.CreateCommand("SELECT count(*) FROM module_rebuild WHERE state = 'running' AND (lease_expires_at IS NULL OR lease_expires_at < $1)");
        cmd.Parameters.Add(new NpgsqlParameter<DateTimeOffset> { TypedValue = clock.GetUtcNow() });
        return Convert.ToInt32(await cmd.ExecuteScalarAsync(ct).ConfigureAwait(false), System.Globalization.CultureInfo.InvariantCulture);
    }

    public async Task<bool> CompleteAsync(string buildId, bool succeeded, string? reportSummary, CancellationToken ct = default)
    {
        if (!Guid.TryParse(buildId, out var id))
        {
            return false;
        }

        await using var cmd = dataSource.CreateCommand(
            "UPDATE module_rebuild SET state = $2, finished_at = $3, report_summary = $4, lease_owner = NULL, lease_expires_at = NULL " +
            "WHERE build_id = $1 AND state = 'running' AND (lease_owner IS NULL OR lease_owner = $5)");
        cmd.Parameters.Add(new NpgsqlParameter<Guid> { TypedValue = id });
        cmd.Parameters.Add(new NpgsqlParameter<string> { TypedValue = succeeded ? "succeeded" : "failed" });
        cmd.Parameters.Add(new NpgsqlParameter<DateTimeOffset> { TypedValue = clock.GetUtcNow() });
        cmd.Parameters.Add(new NpgsqlParameter { NpgsqlDbType = NpgsqlDbType.Text, Value = (object?)reportSummary ?? DBNull.Value });
        cmd.Parameters.Add(new NpgsqlParameter<string> { TypedValue = LeaseOwner });
        return await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false) == 1;
    }

    public async Task<bool> ReleaseAsync(string buildId, string? reportSummary, CancellationToken ct = default)
    {
        if (!Guid.TryParse(buildId, out var id))
        {
            return false;
        }

        // Backoff: base * 2^releases, capped, with jitter between half and all of it, so a pending owner approval is not re-asked every poll.
        await using var cmd = dataSource.CreateCommand(
            "UPDATE module_rebuild SET state = 'queued', started_at = NULL, attempt = GREATEST(attempt - 1, 0), report_summary = $2, lease_owner = NULL, lease_expires_at = NULL, " +
            "not_before = $3 + make_interval(secs => LEAST($5::float8, $4::float8 * power(2, LEAST(release_count, 20))) * (0.5 + random() * 0.5)), release_count = release_count + 1 " +
            "WHERE build_id = $1 AND state = 'running' AND (lease_owner IS NULL OR lease_owner = $6)");
        cmd.Parameters.Add(new NpgsqlParameter<Guid> { TypedValue = id });
        cmd.Parameters.Add(new NpgsqlParameter { NpgsqlDbType = NpgsqlDbType.Text, Value = (object?)reportSummary ?? DBNull.Value });
        cmd.Parameters.Add(new NpgsqlParameter<DateTimeOffset> { TypedValue = clock.GetUtcNow() });
        cmd.Parameters.Add(new NpgsqlParameter<double> { TypedValue = _lease.BackoffBase.TotalSeconds });
        cmd.Parameters.Add(new NpgsqlParameter<double> { TypedValue = _lease.BackoffMax.TotalSeconds });
        cmd.Parameters.Add(new NpgsqlParameter<string> { TypedValue = LeaseOwner });
        return await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false) == 1;
    }

    private static List<AdminSelectionProblem> Validate(IReadOnlyList<CatalogueModule> modules, HashSet<string> wanted)
    {
        var problems = new List<AdminSelectionProblem>();
        if (modules.Count == 0)
        {
            // A catalogue that was never published would otherwise accept any selection, including none, and write an install set with everything off.
            problems.Add(new AdminSelectionProblem("", "The module catalogue is empty; nothing can be selected."));
            return problems;
        }

        if (wanted.Count == 0)
        {
            problems.Add(new AdminSelectionProblem("", "The selection is empty."));
            return problems;
        }

        var known = modules.ToDictionary(m => m.Id, StringComparer.Ordinal);
        foreach (var id in wanted.Order(StringComparer.Ordinal))
        {
            if (!known.ContainsKey(id))
            {
                problems.Add(new AdminSelectionProblem(id, "Unknown module."));
            }
        }

        foreach (var module in modules.OrderBy(m => m.Id, StringComparer.Ordinal))
        {
            if (module.Tag == _kernelTag && !wanted.Contains(module.Id))
            {
                problems.Add(new AdminSelectionProblem(module.Id, "A kernel module cannot be deselected."));
            }

            if (!wanted.Contains(module.Id))
            {
                continue;
            }

            foreach (var dependency in module.DependsOn)
            {
                if (!wanted.Contains(dependency))
                {
                    problems.Add(new AdminSelectionProblem(module.Id, $"Needs '{dependency}', which is not selected."));
                }
            }
        }

        return problems;
    }

    private async Task<(long Revision, HashSet<string>? Selected)> ReadSelectionAsync(CancellationToken ct)
    {
        await using var cmd = dataSource.CreateCommand(_selectSql);
        cmd.Parameters.Add(new NpgsqlParameter<string> { TypedValue = SelectionKey });
        var stored = ParseSelection(await cmd.ExecuteScalarAsync(ct).ConfigureAwait(false) as string);
        return (stored.Revision, stored.Revision == 0 ? null : new HashSet<string>(stored.Modules, StringComparer.Ordinal));
    }

    private static StoredSelection ParseSelection(string? json) =>
        json is null ? new StoredSelection(0, []) : JsonSerializer.Deserialize<StoredSelection>(json) ?? new StoredSelection(0, []);

    private async Task<List<CatalogueModule>> ReadCatalogueAsync(CancellationToken ct)
    {
        var list = new List<CatalogueModule>();
        await using var cmd = dataSource.CreateCommand("SELECT module_id, name, version, tag, depends_on FROM module_catalogue ORDER BY module_id");
        await using var reader = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        while (await reader.ReadAsync(ct).ConfigureAwait(false))
        {
            list.Add(new CatalogueModule(reader.GetString(0), reader.GetString(1), reader.GetString(2), reader.GetString(3), reader.GetFieldValue<string[]>(4)));
        }

        return list;
    }

    private static async Task<(string BuildId, string State)?> FindAsync(NpgsqlConnection connection, NpgsqlTransaction tx, string where, NpgsqlParameter? parameter, CancellationToken ct)
    {
        await using var cmd = new NpgsqlCommand($"SELECT build_id, state FROM module_rebuild WHERE {where} LIMIT 1", connection, tx);
        if (parameter is not null)
        {
            cmd.Parameters.Add(parameter);
        }

        await using var reader = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        return await reader.ReadAsync(ct).ConfigureAwait(false) ? (reader.GetGuid(0).ToString("D"), reader.GetString(1)) : null;
    }

    private static AdminBuildRecord ReadBuild(NpgsqlDataReader reader) => new(
        reader.GetGuid(0).ToString("D"),
        reader.GetString(1),
        reader.GetFieldValue<DateTimeOffset>(2),
        reader.IsDBNull(3) ? null : reader.GetFieldValue<DateTimeOffset>(3),
        reader.IsDBNull(4) ? null : reader.GetString(4),
        reader.GetInt32(5));

    private sealed record StoredSelection(
        [property: System.Text.Json.Serialization.JsonPropertyName("revision")] long Revision,
        [property: System.Text.Json.Serialization.JsonPropertyName("modules")] string[] Modules);

    private sealed record CatalogueModule(string Id, string Name, string Version, string Tag, string[] DependsOn);
}
