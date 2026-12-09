using Npgsql;

namespace Bazaar.Server.WhatIf.Postgres;

/// <summary>Settings of the sandbox quota (<c>Bazaar:WhatIf:Host</c>, docs/design/26 section 3).</summary>
public sealed record SandboxQuotaSettings
{
    /// <summary>Windows in which a branch may start. The default is Break and Off, as the doc says.</summary>
    public IReadOnlySet<WorkLifeWindow> AllowedWindows { get; init; } = new HashSet<WorkLifeWindow> { WorkLifeWindow.Break, WorkLifeWindow.Off };

    /// <summary>Most branches granted in a rolling 24 hours. Refunded grants do not count. Zero refuses every start.</summary>
    public int MaxBranchesPerDay { get; init; } = 6;

    internal SandboxQuotaSettings Validated() =>
        MaxBranchesPerDay < 0 ? throw new ArgumentException("MaxBranchesPerDay must not be negative.") : this;
}

/// <summary>
/// <see cref="ISandboxQuota"/> over <c>what_if_quota_grant</c>. It reads no agent's Work-Life state, because a What If run has no agent (the
/// window comes in the request). Count and insert run in one transaction under an advisory lock, so two starts cannot both take the last slot.
/// </summary>
public sealed class PostgresSandboxQuota(NpgsqlDataSource dataSource, SandboxQuotaSettings settings, TimeProvider? clock = null) : ISandboxQuota
{
    private const long _lockKey = 0x57_68_61_74_49_66_51_31; // "WhatIfQ1"

    private readonly SandboxQuotaSettings _settings = settings.Validated();
    private readonly TimeProvider _clock = clock ?? TimeProvider.System;

    public async Task<SandboxQuotaDecision> TryConsumeAsync(SandboxQuotaRequest request, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (!_settings.AllowedWindows.Contains(request.Window))
            return SandboxQuotaDecision.Refuse(SandboxQuotaRefusal.OutsideWindow);

        await using var conn = await dataSource.OpenConnectionAsync(ct).ConfigureAwait(false);
        await using var tx = await conn.BeginTransactionAsync(ct).ConfigureAwait(false);
        await using (var lockCmd = new NpgsqlCommand("SELECT pg_advisory_xact_lock(@k)", conn, tx))
        {
            lockCmd.Parameters.AddWithValue("k", _lockKey);
            await lockCmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
        }

        var now = _clock.GetUtcNow();
        long used;
        await using (var count = new NpgsqlCommand("SELECT count(*) FROM what_if_quota_grant WHERE refunded_at IS NULL AND granted_at > @since", conn, tx))
        {
            count.Parameters.AddWithValue("since", now - TimeSpan.FromHours(24));
            used = (long)(await count.ExecuteScalarAsync(ct).ConfigureAwait(false) ?? 0L);
        }

        if (used >= _settings.MaxBranchesPerDay)
            return SandboxQuotaDecision.Refuse(SandboxQuotaRefusal.QuotaExhausted);

        var grantId = Guid.CreateVersion7();
        await using (var insert = new NpgsqlCommand("INSERT INTO what_if_quota_grant (grant_id, run_id, branch, granted_at) VALUES (@g, @r, @b, @t)", conn, tx))
        {
            insert.Parameters.AddWithValue("g", grantId);
            insert.Parameters.AddWithValue("r", request.RunId);
            insert.Parameters.AddWithValue("b", request.Branch);
            insert.Parameters.AddWithValue("t", now);
            await insert.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
        }

        await tx.CommitAsync(ct).ConfigureAwait(false);
        return SandboxQuotaDecision.Grant(grantId);
    }

    public async Task<bool> RefundAsync(Guid grantId, CancellationToken ct = default)
    {
        await using var cmd = dataSource.CreateCommand("UPDATE what_if_quota_grant SET refunded_at = @t WHERE grant_id = @g AND refunded_at IS NULL");
        cmd.Parameters.AddWithValue("t", _clock.GetUtcNow());
        cmd.Parameters.AddWithValue("g", grantId);
        return await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false) == 1;
    }
}
