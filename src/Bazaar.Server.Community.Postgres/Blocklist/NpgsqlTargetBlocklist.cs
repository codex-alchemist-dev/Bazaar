using Npgsql;

namespace Bazaar.Server.Community.Blocklist;

/// <summary>Statements for <c>target_blocklist</c> (migration community/0004). Constants, so no statement is built from input.</summary>
public static class TargetBlocklistSqlText
{
    /// <summary>
    /// Adds one target. A target already on the list is left as it was, so the first reason and adder are kept.
    /// Parameter names match the columns.
    /// </summary>
    public const string Insert = """
        INSERT INTO target_blocklist (platform, target_ref, reason, added_by)
        VALUES (@platform, @target_ref, @reason, @added_by)
        ON CONFLICT (platform, target_ref) DO NOTHING
        """;

    /// <summary>True when the (platform, target_ref) pair is on the list. Served by the primary key.</summary>
    public const string IsBlocked = """
        SELECT EXISTS (
            SELECT 1 FROM target_blocklist
            WHERE platform = @platform AND target_ref = @target_ref
        )
        """;
}

/// <summary>Raw Npgsql over the shared <see cref="NpgsqlDataSource"/>. Every value is a bound parameter.</summary>
public sealed class NpgsqlTargetBlocklist(NpgsqlDataSource dataSource) : ITargetBlocklist
{
    /// <inheritdoc />
    public async Task<bool> IsBlockedAsync(string platform, string targetRef, CancellationToken ct = default)
    {
        ValidateKey(platform, targetRef);

        await using var conn = await dataSource.OpenConnectionAsync(ct).ConfigureAwait(false);
        await using var cmd = new NpgsqlCommand(TargetBlocklistSqlText.IsBlocked, conn);
        cmd.Parameters.AddWithValue("platform", platform);
        cmd.Parameters.AddWithValue("target_ref", targetRef);

        var result = await cmd.ExecuteScalarAsync(ct).ConfigureAwait(false);
        return result is true;
    }

    /// <inheritdoc />
    public async Task AddAsync(string platform, string targetRef, string reason, string addedBy, CancellationToken ct = default)
    {
        ValidateKey(platform, targetRef);
        ArgumentException.ThrowIfNullOrWhiteSpace(reason, nameof(reason));
        ArgumentException.ThrowIfNullOrWhiteSpace(addedBy, nameof(addedBy));

        await using var conn = await dataSource.OpenConnectionAsync(ct).ConfigureAwait(false);
        await using var cmd = new NpgsqlCommand(TargetBlocklistSqlText.Insert, conn);
        cmd.Parameters.AddWithValue("platform", platform);
        cmd.Parameters.AddWithValue("target_ref", targetRef);
        cmd.Parameters.AddWithValue("reason", reason);
        cmd.Parameters.AddWithValue("added_by", addedBy);

        await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
    }

    private static void ValidateKey(string platform, string targetRef)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(platform, nameof(platform));
        ArgumentException.ThrowIfNullOrWhiteSpace(targetRef, nameof(targetRef));
    }
}
