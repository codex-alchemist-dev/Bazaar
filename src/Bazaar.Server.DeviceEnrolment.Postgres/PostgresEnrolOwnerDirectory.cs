using Npgsql;

namespace Bazaar.Server.DeviceEnrolment.Postgres;

/// <summary>Finds the single active owner and whether an owner device already holds a live approval key (doc 32 section 5b).</summary>
public sealed class PostgresEnrolOwnerDirectory(NpgsqlDataSource dataSource) : IEnrolOwnerDirectory
{
    private const string _sql =
        "SELECT h.id, EXISTS (SELECT 1 FROM approval_key k WHERE k.human_id = h.id AND k.revoked_at IS NULL) " +
        "FROM human h WHERE h.role = 'owner' AND h.status = 'active' LIMIT 1";

    public async Task<EnrolOwner?> FindActiveOwnerAsync(CancellationToken ct = default)
    {
        await using var cmd = dataSource.CreateCommand(_sql);
        await using var reader = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        return await reader.ReadAsync(ct).ConfigureAwait(false) ? new EnrolOwner(reader.GetGuid(0), reader.GetBoolean(1)) : null;
    }
}
