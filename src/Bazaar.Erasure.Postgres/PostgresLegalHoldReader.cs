using Bazaar.Erasure.Abstractions;
using Npgsql;

namespace Bazaar.Erasure.Postgres;

/// <summary>
/// Reads <c>active_legal_hold</c> (migration erasure/0001) for person-scoped holds. Read-only; holds are created and released
/// only through the owner's signed path, which is not on main yet.
/// </summary>
/// <remarks>
/// Scope kinds <c>gc</c>, <c>company</c> and <c>category</c> are NOT checked here. OPEN for the owner: how a company or
/// category hold covers a person. Until that is decided, a non-person hold does not block erasure of a person.
/// </remarks>
public sealed class PostgresLegalHoldReader(NpgsqlDataSource dataSource) : ILegalHoldReader, ILegalHoldScopeReader
{
    private const string _sql = "SELECT EXISTS (SELECT 1 FROM active_legal_hold WHERE scope_kind = 'person' AND scope_value = $1)";

    public async Task<bool> IsPersonHeldAsync(Guid personId, CancellationToken ct = default)
    {
        if (personId == Guid.Empty)
            throw new ArgumentException("A person id is required.", nameof(personId));

        await using var cmd = dataSource.CreateCommand(_sql);
        // uuid::text is lowercase and hyphenated; the scope value is written the same way.
        cmd.Parameters.Add(new NpgsqlParameter<string> { TypedValue = personId.ToString("D") });
        return (bool)(await cmd.ExecuteScalarAsync(ct).ConfigureAwait(false))!;
    }

    private const string _listSql = "SELECT hold_id, scope_kind, scope_value FROM active_legal_hold";

    /// <inheritdoc />
    public async Task<IReadOnlyList<ActiveLegalHold>> ListActiveAsync(CancellationToken ct = default)
    {
        await using var cmd = dataSource.CreateCommand(_listSql);
        await using var reader = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        var holds = new List<ActiveLegalHold>();
        while (await reader.ReadAsync(ct).ConfigureAwait(false))
            holds.Add(new ActiveLegalHold(reader.GetGuid(0), reader.GetString(1), reader.GetString(2)));
        return holds;
    }
}
