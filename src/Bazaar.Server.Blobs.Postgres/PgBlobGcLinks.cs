using Npgsql;

namespace Bazaar.Server.Blobs;

/// <summary><see cref="IBlobGcLinks"/> over <c>entry_ref</c> (migration 0008).</summary>
public sealed class PgBlobGcLinks(NpgsqlDataSource dataSource) : IBlobGcLinks
{
    private const string _sql = "SELECT gc_id, seq FROM entry_ref WHERE ref_kind = 'blob' AND ref_id = @hash LIMIT 100";

    /// <inheritdoc />
    public async ValueTask<IReadOnlyList<BlobGcLink>> FindAsync(string hash, CancellationToken ct)
    {
        await using var cmd = dataSource.CreateCommand(_sql);
        cmd.Parameters.AddWithValue("hash", hash);
        var links = new List<BlobGcLink>();
        await using var reader = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        while (await reader.ReadAsync(ct).ConfigureAwait(false))
        {
            links.Add(new BlobGcLink(reader.GetGuid(0), reader.GetInt64(1)));
        }

        return links;
    }
}
