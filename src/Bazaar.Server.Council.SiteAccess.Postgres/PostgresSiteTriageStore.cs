using Bazaar.Server.AccountApproval.Abstractions;
using Npgsql;

namespace Bazaar.Server.Council.SiteAccess.Postgres;

/// <summary>
/// Durable <see cref="ISiteTriageStore"/> over <c>council_site_triage</c> (component migration council_site_access 0001). A triage is
/// written once per vote; a second save for the same vote is refused silently and the first stays, so a replayed open cannot widen
/// what the voters saw. A stored value this code does not know throws: an unreadable triage is never read as verified.
/// </summary>
public sealed class PostgresSiteTriageStore(NpgsqlDataSource dataSource) : ISiteTriageStore
{
    private const string _insert =
        "INSERT INTO council_site_triage (vote_id, domain, terms, scope, terms_url) VALUES ($1, $2, $3, $4, $5) ON CONFLICT (vote_id) DO NOTHING";
    private const string _select = "SELECT domain, terms, scope, terms_url FROM council_site_triage WHERE vote_id = $1";

    /// <inheritdoc />
    public async Task SaveAsync(Guid voteId, SiteTriage triage, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(triage);
        await using var command = dataSource.CreateCommand(_insert);
        command.Parameters.Add(new NpgsqlParameter { Value = voteId });
        command.Parameters.Add(new NpgsqlParameter { Value = triage.Domain });
        command.Parameters.Add(new NpgsqlParameter { Value = triage.Terms.ToString() });
        command.Parameters.Add(new NpgsqlParameter { Value = triage.Scope.ToString() });
        command.Parameters.Add(new NpgsqlParameter { Value = (object?)triage.TermsUrl ?? DBNull.Value });
        await command.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async Task<SiteTriage?> FindAsync(Guid voteId, CancellationToken ct)
    {
        await using var command = dataSource.CreateCommand(_select);
        command.Parameters.Add(new NpgsqlParameter { Value = voteId });
        await using var reader = await command.ExecuteReaderAsync(ct).ConfigureAwait(false);
        if (!await reader.ReadAsync(ct).ConfigureAwait(false))
        {
            return null;
        }

        var terms = Enum.TryParse<ServiceTermsStatus>(reader.GetString(1), out var parsedTerms)
            ? parsedTerms
            : throw new InvalidOperationException($"Site triage for vote {voteId:D} has an unknown terms status.");
        var scope = Enum.TryParse<SiteScope>(reader.GetString(2), out var parsedScope)
            ? parsedScope
            : throw new InvalidOperationException($"Site triage for vote {voteId:D} has an unknown scope.");
        return new SiteTriage(reader.GetString(0), terms, scope, reader.IsDBNull(3) ? null : reader.GetString(3));
    }
}
