using System.Globalization;
using Bazaar.Server.Gc.Body;
using Bazaar.Server.Portability.Personal;
using Npgsql;

namespace Bazaar.Server.Calendar.Postgres;

/// <summary>
/// Calendar's read side for the personal-field export (doc 14, doc 44 section 4.6): the sealed event titles, each sealed under its
/// author's <c>person_key</c> through the GC body codec. The person is the owner of the title's key. Field name:
/// <c>calendar.title.&lt;event id&gt;</c>. Read-only; it only opens, so a destroyed key gives <c>null</c> and never a new key.
/// </summary>
public sealed class CalendarPersonalFieldContributor(NpgsqlDataSource dataSource, IGcBodyCodec codec) : IPersonalFieldContributor
{
    /// <summary>The field-name prefix of a sealed event title.</summary>
    public const string TitlePrefix = "calendar.title.";

    private const string _sql = """
        SELECT e.id, e.title_key_id, e.title_nonce, e.title_ct
        FROM person_key k
        JOIN calendar_event e ON e.title_key_id = k.key_id
        WHERE k.person_id = $1
          AND k.destroyed_at IS NULL
        ORDER BY e.id
        """;

    /// <inheritdoc />
    public string Area => "calendar";

    /// <inheritdoc />
    public bool Owns(string field) => field.StartsWith(TitlePrefix, StringComparison.Ordinal);

    /// <inheritdoc />
    public async Task<IReadOnlyList<ContributedEnvelope>> ReadEnvelopesAsync(Guid personId, CancellationToken ct)
    {
        var result = new List<ContributedEnvelope>();
        await using var cmd = dataSource.CreateCommand(_sql);
        cmd.Parameters.Add(new NpgsqlParameter<Guid> { TypedValue = personId });
        await using var reader = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        while (await reader.ReadAsync(ct).ConfigureAwait(false))
        {
            result.Add(new ContributedEnvelope(
                string.Create(CultureInfo.InvariantCulture, $"{TitlePrefix}{reader.GetGuid(0):N}"),
                reader.GetGuid(1),
                await reader.IsDBNullAsync(2, ct).ConfigureAwait(false) ? [] : reader.GetFieldValue<byte[]>(2),
                reader.GetFieldValue<byte[]>(3)));
        }

        return result;
    }

    /// <inheritdoc />
    public async ValueTask<string?> DecryptAsync(Guid personId, ContributedEnvelope envelope, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(envelope);
        return await codec.OpenAsync(envelope.Ciphertext, envelope.KeyId, envelope.Nonce, ct).ConfigureAwait(false);
    }
}
