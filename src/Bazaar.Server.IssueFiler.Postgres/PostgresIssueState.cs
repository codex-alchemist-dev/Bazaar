using Cdax.Core;
using Npgsql;
using NpgsqlTypes;

namespace Bazaar.Server.IssueFiler.Postgres;

/// <summary>Postgres storage for the Issue Filer state tables (doc 70 section 6.5): groups, references, holds, consent and rate windows.</summary>
public sealed class PostgresIssueState(NpgsqlDataSource dataSource) : IIssueGroupStore, IIssueRefStore, IIssueHoldStore, IIssueConsentStore, IIssueRateStore
{
    private const string _groupColumns =
        "fingerprint, signal_kind, scope_kind, scope_id, occurrence_count, first_seen_at, last_seen_at, first_seen_version, last_seen_version, last_comment_date, status";

    private const string _refColumns = "fingerprint, sink_id, destination, external_id, url, closed, fixed_in_version, last_synced_at";

    private const string _holdColumns = "hold_id, fingerprint, reason, rendered_title, rendered_body, created_at, expires_at, decided_by, decision";

    // ---- groups ----

    /// <inheritdoc />
    public async ValueTask<IssueGroup?> GetAsync(string fingerprint, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(fingerprint);
        await using var cmd = dataSource.CreateCommand($"SELECT {_groupColumns} FROM issue_group WHERE fingerprint = $1");
        cmd.Parameters.AddWithValue(fingerprint);
        await using var r = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        return await r.ReadAsync(ct).ConfigureAwait(false) ? ReadGroup(r) : null;
    }

    /// <inheritdoc />
    public async ValueTask<IssueGroup> RecordOccurrenceAsync(IssueSignal signal, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(signal);
        var at = signal.ObservedAt.ToUniversalTime();
        await using var cmd = dataSource.CreateCommand(
            "INSERT INTO issue_group (fingerprint, signal_kind, scope_kind, scope_id, occurrence_count, first_seen_at, last_seen_at, first_seen_version, last_seen_version) " +
            "VALUES ($1, $2, $3, $4, 1, $5, $5, $6, $6) " +
            "ON CONFLICT (fingerprint) DO UPDATE SET occurrence_count = issue_group.occurrence_count + 1, " +
            "last_seen_at = GREATEST(issue_group.last_seen_at, EXCLUDED.last_seen_at), " +
            "first_seen_at = LEAST(issue_group.first_seen_at, EXCLUDED.first_seen_at), " +
            "last_seen_version = COALESCE(EXCLUDED.last_seen_version, issue_group.last_seen_version) " +
            $"RETURNING {_groupColumns}");
        cmd.Parameters.AddWithValue(signal.Fingerprint);
        cmd.Parameters.AddWithValue(signal.SignalKind);
        cmd.Parameters.AddWithValue(signal.Scope.Kind);
        cmd.Parameters.AddWithValue(signal.Scope.Id);
        cmd.Parameters.Add(new NpgsqlParameter { NpgsqlDbType = NpgsqlDbType.TimestampTz, Value = at });
        cmd.Parameters.Add(Text(signal.Version));
        await using var r = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        await r.ReadAsync(ct).ConfigureAwait(false);
        return ReadGroup(r);
    }

    /// <inheritdoc />
    public async ValueTask SetStatusAsync(string fingerprint, IssueGroupStatus status, CancellationToken ct)
    {
        await using var cmd = dataSource.CreateCommand("UPDATE issue_group SET status = $2 WHERE fingerprint = $1");
        cmd.Parameters.AddWithValue(fingerprint);
        cmd.Parameters.AddWithValue(StatusText(status));
        await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async ValueTask MarkCommentedAsync(string fingerprint, DateOnly day, CancellationToken ct)
    {
        await using var cmd = dataSource.CreateCommand("UPDATE issue_group SET last_comment_date = $2 WHERE fingerprint = $1");
        cmd.Parameters.AddWithValue(fingerprint);
        cmd.Parameters.Add(new NpgsqlParameter { NpgsqlDbType = NpgsqlDbType.Date, Value = day });
        await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async ValueTask<IReadOnlyList<IssueGroup>> ListDeferredAsync(int max, CancellationToken ct)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(max);
        await using var cmd = dataSource.CreateCommand(
            $"SELECT {_groupColumns} FROM issue_group WHERE status = 'filing_deferred' ORDER BY first_seen_at, fingerprint LIMIT $1");
        cmd.Parameters.AddWithValue(max);
        await using var r = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        var list = new List<IssueGroup>();
        while (await r.ReadAsync(ct).ConfigureAwait(false))
        {
            list.Add(ReadGroup(r));
        }

        return list;
    }

    // ---- references ----

    /// <inheritdoc />
    public async ValueTask<IssueRef?> GetAsync(string fingerprint, string sinkId, string destination, CancellationToken ct)
    {
        await using var cmd = dataSource.CreateCommand($"SELECT {_refColumns} FROM issue_ref WHERE fingerprint = $1 AND sink_id = $2 AND destination = $3");
        cmd.Parameters.AddWithValue(fingerprint);
        cmd.Parameters.AddWithValue(sinkId);
        cmd.Parameters.AddWithValue(destination);
        await using var r = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        return await r.ReadAsync(ct).ConfigureAwait(false) ? ReadRef(r) : null;
    }

    /// <inheritdoc />
    public async ValueTask UpsertAsync(IssueRef reference, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(reference);
        await using var cmd = dataSource.CreateCommand(
            "INSERT INTO issue_ref (fingerprint, sink_id, destination, external_id, url, closed, fixed_in_version, last_synced_at) VALUES ($1, $2, $3, $4, $5, $6, $7, $8) " +
            "ON CONFLICT (fingerprint, sink_id, destination) DO UPDATE SET external_id = EXCLUDED.external_id, url = EXCLUDED.url, closed = EXCLUDED.closed, " +
            "fixed_in_version = EXCLUDED.fixed_in_version, last_synced_at = EXCLUDED.last_synced_at");
        cmd.Parameters.AddWithValue(reference.Fingerprint);
        cmd.Parameters.AddWithValue(reference.SinkId);
        cmd.Parameters.AddWithValue(reference.Destination);
        cmd.Parameters.AddWithValue(reference.ExternalId);
        cmd.Parameters.Add(Text(reference.Url));
        cmd.Parameters.AddWithValue(reference.Closed);
        cmd.Parameters.Add(Text(reference.FixedInVersion));
        cmd.Parameters.Add(new NpgsqlParameter { NpgsqlDbType = NpgsqlDbType.TimestampTz, Value = reference.LastSyncedAt.ToUniversalTime() });
        await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async ValueTask<IReadOnlyList<IssueRef>> ListDueForSyncAsync(DateTimeOffset syncedBefore, int max, CancellationToken ct)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(max);
        await using var cmd = dataSource.CreateCommand(
            $"SELECT {_refColumns} FROM issue_ref WHERE NOT closed AND last_synced_at < $1 ORDER BY last_synced_at, fingerprint LIMIT $2");
        cmd.Parameters.Add(new NpgsqlParameter { NpgsqlDbType = NpgsqlDbType.TimestampTz, Value = syncedBefore.ToUniversalTime() });
        cmd.Parameters.AddWithValue(max);
        await using var r = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        var list = new List<IssueRef>();
        while (await r.ReadAsync(ct).ConfigureAwait(false))
        {
            list.Add(ReadRef(r));
        }

        return list;
    }

    /// <inheritdoc />
    public async ValueTask UpdateStateAsync(string fingerprint, string sinkId, string destination, bool closed, string? fixedInVersion, DateTimeOffset syncedAt, CancellationToken ct)
    {
        await using var cmd = dataSource.CreateCommand(
            "UPDATE issue_ref SET closed = $4, fixed_in_version = $5, last_synced_at = $6 WHERE fingerprint = $1 AND sink_id = $2 AND destination = $3");
        cmd.Parameters.AddWithValue(fingerprint);
        cmd.Parameters.AddWithValue(sinkId);
        cmd.Parameters.AddWithValue(destination);
        cmd.Parameters.AddWithValue(closed);
        cmd.Parameters.Add(Text(fixedInVersion));
        cmd.Parameters.Add(new NpgsqlParameter { NpgsqlDbType = NpgsqlDbType.TimestampTz, Value = syncedAt.ToUniversalTime() });
        await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
    }

    // ---- holds ----

    /// <inheritdoc />
    public async ValueTask CreateAsync(IssueHold hold, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(hold);
        await using var cmd = dataSource.CreateCommand(
            "INSERT INTO issue_hold (hold_id, fingerprint, reason, rendered_title, rendered_body, created_at, expires_at) VALUES ($1, $2, $3, $4, $5, $6, $7)");
        cmd.Parameters.AddWithValue(hold.HoldId);
        cmd.Parameters.AddWithValue(hold.Fingerprint);
        cmd.Parameters.AddWithValue(hold.Reason);
        cmd.Parameters.AddWithValue(hold.RenderedTitle);
        cmd.Parameters.AddWithValue(hold.RenderedBody);
        cmd.Parameters.Add(new NpgsqlParameter { NpgsqlDbType = NpgsqlDbType.TimestampTz, Value = hold.CreatedAt.ToUniversalTime() });
        cmd.Parameters.Add(new NpgsqlParameter { NpgsqlDbType = NpgsqlDbType.TimestampTz, Value = hold.ExpiresAt.ToUniversalTime() });
        await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async ValueTask<IssueHold?> GetAsync(Guid holdId, CancellationToken ct)
    {
        await using var cmd = dataSource.CreateCommand($"SELECT {_holdColumns} FROM issue_hold WHERE hold_id = $1");
        cmd.Parameters.AddWithValue(holdId);
        await using var r = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        return await r.ReadAsync(ct).ConfigureAwait(false) ? ReadHold(r) : null;
    }

    /// <inheritdoc />
    public async ValueTask<IReadOnlyList<IssueHold>> ListPendingAsync(DateTimeOffset now, int max, CancellationToken ct)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(max);
        await using var cmd = dataSource.CreateCommand(
            $"SELECT {_holdColumns} FROM issue_hold WHERE decision IS NULL AND expires_at > $1 ORDER BY created_at, hold_id LIMIT $2");
        cmd.Parameters.Add(new NpgsqlParameter { NpgsqlDbType = NpgsqlDbType.TimestampTz, Value = now.ToUniversalTime() });
        cmd.Parameters.AddWithValue(max);
        await using var r = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        var list = new List<IssueHold>();
        while (await r.ReadAsync(ct).ConfigureAwait(false))
        {
            list.Add(ReadHold(r));
        }

        return list;
    }

    /// <inheritdoc />
    public async ValueTask<bool> DecideAsync(Guid holdId, Principal decidedBy, HoldDecision decision, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(decidedBy);
        if (decision == HoldDecision.Expired)
        {
            throw new ArgumentException("Expiry is decided by ExpireAsync.", nameof(decision));
        }

        await using var cmd = dataSource.CreateCommand(
            "UPDATE issue_hold SET decided_by = $2, decision = $3, rendered_body = '', rendered_title = '' WHERE hold_id = $1 AND decision IS NULL");
        cmd.Parameters.AddWithValue(holdId);
        cmd.Parameters.AddWithValue(decidedBy.ToString());
        cmd.Parameters.AddWithValue(DecisionText(decision));
        return await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false) == 1;
    }

    /// <inheritdoc />
    public async ValueTask<int> ExpireAsync(DateTimeOffset now, CancellationToken ct)
    {
        await using var cmd = dataSource.CreateCommand(
            "UPDATE issue_hold SET decision = 'expired', rendered_body = '', rendered_title = '' WHERE decision IS NULL AND expires_at <= $1");
        cmd.Parameters.Add(new NpgsqlParameter { NpgsqlDbType = NpgsqlDbType.TimestampTz, Value = now.ToUniversalTime() });
        return await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
    }

    // ---- consent ----

    /// <inheritdoc />
    public async ValueTask<IssueConsent?> GetAsync(SignalScope scope, string signalKind, string sinkId, CancellationToken ct)
    {
        await using var cmd = dataSource.CreateCommand(
            "SELECT scope_kind, scope_id, signal_kind, sink_id, mode, set_by, set_at FROM issue_consent WHERE scope_kind = $1 AND scope_id = $2 AND signal_kind = $3 AND sink_id = $4");
        cmd.Parameters.AddWithValue(scope.Kind);
        cmd.Parameters.AddWithValue(scope.Id);
        cmd.Parameters.AddWithValue(signalKind);
        cmd.Parameters.AddWithValue(sinkId);
        await using var r = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        return await r.ReadAsync(ct).ConfigureAwait(false) ? ReadConsent(r) : null;
    }

    /// <inheritdoc />
    public async ValueTask SetAsync(IssueConsent consent, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(consent);
        await using var cmd = dataSource.CreateCommand(
            "INSERT INTO issue_consent (scope_kind, scope_id, signal_kind, sink_id, mode, set_by, set_at) VALUES ($1, $2, $3, $4, $5, $6, $7) " +
            "ON CONFLICT (scope_kind, scope_id, signal_kind, sink_id) DO UPDATE SET mode = EXCLUDED.mode, set_by = EXCLUDED.set_by, set_at = EXCLUDED.set_at");
        cmd.Parameters.AddWithValue(consent.Scope.Kind);
        cmd.Parameters.AddWithValue(consent.Scope.Id);
        cmd.Parameters.AddWithValue(consent.SignalKind);
        cmd.Parameters.AddWithValue(consent.SinkId);
        cmd.Parameters.AddWithValue(ModeText(consent.Mode));
        cmd.Parameters.AddWithValue(consent.SetBy.ToString());
        cmd.Parameters.Add(new NpgsqlParameter { NpgsqlDbType = NpgsqlDbType.TimestampTz, Value = consent.SetAt.ToUniversalTime() });
        await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async ValueTask<IReadOnlyList<IssueConsent>> ListAsync(CancellationToken ct)
    {
        await using var cmd = dataSource.CreateCommand(
            "SELECT scope_kind, scope_id, signal_kind, sink_id, mode, set_by, set_at FROM issue_consent ORDER BY scope_kind, scope_id, signal_kind, sink_id");
        await using var r = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        var list = new List<IssueConsent>();
        while (await r.ReadAsync(ct).ConfigureAwait(false))
        {
            list.Add(ReadConsent(r));
        }

        return list;
    }

    // ---- rate windows ----

    /// <inheritdoc />
    public async ValueTask<bool> TryTakeAsync(string bucket, DateTimeOffset windowStart, int limit, CancellationToken ct)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(bucket);
        if (limit < 1)
        {
            return false;
        }

        // One statement: the row is created at 1 or incremented only while below the limit, so concurrent takers never exceed it.
        await using var cmd = dataSource.CreateCommand(
            "INSERT INTO issue_rate_window (bucket, window_start, count) VALUES ($1, $2, 1) " +
            "ON CONFLICT (bucket, window_start) DO UPDATE SET count = issue_rate_window.count + 1 WHERE issue_rate_window.count < $3 " +
            "RETURNING count");
        cmd.Parameters.AddWithValue(bucket);
        cmd.Parameters.Add(new NpgsqlParameter { NpgsqlDbType = NpgsqlDbType.TimestampTz, Value = windowStart.ToUniversalTime() });
        cmd.Parameters.AddWithValue(limit);
        return await cmd.ExecuteScalarAsync(ct).ConfigureAwait(false) is not null;
    }

    /// <inheritdoc />
    public async ValueTask<int> CountAsync(string bucket, DateTimeOffset windowStart, CancellationToken ct)
    {
        await using var cmd = dataSource.CreateCommand("SELECT count FROM issue_rate_window WHERE bucket = $1 AND window_start = $2");
        cmd.Parameters.AddWithValue(bucket);
        cmd.Parameters.Add(new NpgsqlParameter { NpgsqlDbType = NpgsqlDbType.TimestampTz, Value = windowStart.ToUniversalTime() });
        return await cmd.ExecuteScalarAsync(ct).ConfigureAwait(false) is int n ? n : 0;
    }

    /// <inheritdoc />
    public async ValueTask<int> PruneAsync(DateTimeOffset before, CancellationToken ct)
    {
        await using var cmd = dataSource.CreateCommand("DELETE FROM issue_rate_window WHERE window_start < $1");
        cmd.Parameters.Add(new NpgsqlParameter { NpgsqlDbType = NpgsqlDbType.TimestampTz, Value = before.ToUniversalTime() });
        return await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
    }

    // ---- mapping ----

    private static NpgsqlParameter Text(string? value) => new() { NpgsqlDbType = NpgsqlDbType.Text, Value = (object?)value ?? DBNull.Value };

    private static string? Str(NpgsqlDataReader r, int i) => r.IsDBNull(i) ? null : r.GetString(i);

    private static string StatusText(IssueGroupStatus s) => s switch
    {
        IssueGroupStatus.Open => "open",
        IssueGroupStatus.FilingDeferred => "filing_deferred",
        IssueGroupStatus.ResolvedIn => "resolved_in",
        _ => "ignored",
    };

    private static IssueGroupStatus ParseStatus(string s) => s switch
    {
        "filing_deferred" => IssueGroupStatus.FilingDeferred,
        "resolved_in" => IssueGroupStatus.ResolvedIn,
        "ignored" => IssueGroupStatus.Ignored,
        _ => IssueGroupStatus.Open,
    };

    private static string ModeText(ConsentMode m) => m switch
    {
        ConsentMode.Ask => "ask",
        ConsentMode.Auto => "auto",
        _ => "off",
    };

    private static ConsentMode ParseMode(string s) => s switch
    {
        "ask" => ConsentMode.Ask,
        "auto" => ConsentMode.Auto,
        _ => ConsentMode.Off,
    };

    private static string DecisionText(HoldDecision d) => d switch
    {
        HoldDecision.Approved => "approved",
        HoldDecision.Rejected => "rejected",
        _ => "expired",
    };

    private static HoldDecision ParseDecision(string s) => s switch
    {
        "approved" => HoldDecision.Approved,
        "rejected" => HoldDecision.Rejected,
        _ => HoldDecision.Expired,
    };

    private static IssueGroup ReadGroup(NpgsqlDataReader r) => new(
        r.GetString(0),
        r.GetString(1),
        new SignalScope(r.GetString(2), r.GetString(3)),
        r.GetInt64(4),
        r.GetFieldValue<DateTimeOffset>(5),
        r.GetFieldValue<DateTimeOffset>(6),
        Str(r, 7),
        Str(r, 8),
        r.IsDBNull(9) ? null : r.GetFieldValue<DateOnly>(9),
        ParseStatus(r.GetString(10)));

    private static IssueRef ReadRef(NpgsqlDataReader r) =>
        new(r.GetString(0), r.GetString(1), r.GetString(2), r.GetString(3), Str(r, 4), r.GetBoolean(5), Str(r, 6), r.GetFieldValue<DateTimeOffset>(7));

    private static IssueHold ReadHold(NpgsqlDataReader r) => new(
        r.GetGuid(0),
        r.GetString(1),
        r.GetString(2),
        r.GetString(3),
        r.GetString(4),
        r.GetFieldValue<DateTimeOffset>(5),
        r.GetFieldValue<DateTimeOffset>(6),
        r.IsDBNull(7) ? null : Principal.Parse(r.GetString(7)),
        r.IsDBNull(8) ? null : ParseDecision(r.GetString(8)));

    private static IssueConsent ReadConsent(NpgsqlDataReader r) =>
        new(new SignalScope(r.GetString(0), r.GetString(1)), r.GetString(2), r.GetString(3), ParseMode(r.GetString(4)), Principal.Parse(r.GetString(5)), r.GetFieldValue<DateTimeOffset>(6));
}
