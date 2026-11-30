using Bazaar.Server.Knowledge.CompanyMemory;
using Npgsql;

namespace Bazaar.Server.CompanyMemory.Postgres;

/// <summary>The index in Postgres (<c>decision_links</c>, migrations components/company_memory/0002 and 0003).</summary>
public sealed class PgDecisionLinkIndex(NpgsqlDataSource dataSource) : IDecisionLinkIndex
{
    public async Task ReplaceAllAsync(IReadOnlyList<DecisionLink> links, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(links);

        await using var connection = await dataSource.OpenConnectionAsync(ct).ConfigureAwait(false);
        await using var transaction = await connection.BeginTransactionAsync(ct).ConfigureAwait(false);

        await using (var clear = new NpgsqlCommand("DELETE FROM decision_links", connection, transaction))
        {
            await clear.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
        }

        foreach (var link in links)
        {
            await using var insert = new NpgsqlCommand(
                """
                INSERT INTO decision_links (from_doc, to_doc, relation, status, from_missing, to_missing)
                VALUES (@from, @to, @relation, @status, @from_missing, @to_missing)
                ON CONFLICT DO NOTHING
                """,
                connection,
                transaction);
            insert.Parameters.AddWithValue("from", link.FromDoc);
            insert.Parameters.AddWithValue("to", link.ToDoc);
            insert.Parameters.AddWithValue("relation", link.Relation);
            insert.Parameters.AddWithValue("status", (object?)link.Status ?? DBNull.Value);
            insert.Parameters.AddWithValue("from_missing", link.FromMissing);
            insert.Parameters.AddWithValue("to_missing", link.ToMissing);
            await insert.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
        }

        await transaction.CommitAsync(ct).ConfigureAwait(false);
    }

    public async Task<IReadOnlyList<DecisionLink>> LinksTouchingAsync(string path, CancellationToken ct)
    {
        await using var cmd = dataSource.CreateCommand(
            """
            SELECT from_doc, to_doc, relation, status, from_missing, to_missing
            FROM decision_links
            WHERE from_doc = @path OR to_doc = @path
            ORDER BY from_doc COLLATE "C", to_doc COLLATE "C"
            """);
        cmd.Parameters.AddWithValue("path", path);
        await using var reader = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        var links = new List<DecisionLink>();
        while (await reader.ReadAsync(ct).ConfigureAwait(false))
        {
            links.Add(new DecisionLink(
                reader.GetString(0),
                reader.GetString(1),
                reader.GetString(2),
                reader.IsDBNull(3) ? null : reader.GetString(3),
                reader.GetBoolean(4),
                reader.GetBoolean(5)));
        }

        return links;
    }
}
