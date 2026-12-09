using System.Globalization;
using Bazaar.Server.Portability.Personal;
using Npgsql;

namespace Bazaar.Server.Mirror.Postgres;

/// <summary>
/// Mirror's read side for the personal-field export (doc 14, doc 26 section 5): the sealed signal payloads and profile bodies. They are
/// sealed under the owner's <c>person_key</c> through <see cref="IMirrorCipher"/>, with associated data bound to the row. Field names:
/// <c>mirror.signal.&lt;signal id&gt;</c> and <c>mirror.profile.&lt;version&gt;</c>. Read-only; the open path uses the same associated data
/// the store writes, and nothing here seals.
/// </summary>
public sealed class MirrorPersonalFieldContributor(NpgsqlDataSource dataSource, IMirrorCipher cipher) : IPersonalFieldContributor
{
    /// <summary>The field-name prefix of a sealed signal payload.</summary>
    public const string SignalPrefix = "mirror.signal.";

    /// <summary>The field-name prefix of a sealed profile body.</summary>
    public const string ProfilePrefix = "mirror.profile.";

    private const string _signalsSql = """
        SELECT s.id, s.key_id, s.nonce, s.ciphertext
        FROM person_key k
        JOIN mirror_signal s ON s.key_id = k.key_id
        WHERE k.person_id = $1
          AND k.destroyed_at IS NULL
        ORDER BY s.created_at, s.id
        """;

    private const string _profilesSql = """
        SELECT p.version, p.key_id, p.nonce, p.ciphertext
        FROM person_key k
        JOIN mirror_profile p ON p.key_id = k.key_id
        WHERE k.person_id = $1
          AND k.destroyed_at IS NULL
        ORDER BY p.version
        """;

    /// <inheritdoc />
    public string Area => "mirror";

    /// <inheritdoc />
    public bool Owns(string field) =>
        field.StartsWith(SignalPrefix, StringComparison.Ordinal) || field.StartsWith(ProfilePrefix, StringComparison.Ordinal);

    /// <inheritdoc />
    public async Task<IReadOnlyList<ContributedEnvelope>> ReadEnvelopesAsync(Guid personId, CancellationToken ct)
    {
        var result = new List<ContributedEnvelope>();
        await ReadAsync(_signalsSql, personId, r => string.Create(CultureInfo.InvariantCulture, $"{SignalPrefix}{r.GetGuid(0):N}"), result, ct).ConfigureAwait(false);
        await ReadAsync(_profilesSql, personId, r => string.Create(CultureInfo.InvariantCulture, $"{ProfilePrefix}{r.GetInt32(0)}"), result, ct).ConfigureAwait(false);
        return result;
    }

    /// <inheritdoc />
    public async ValueTask<string?> DecryptAsync(Guid personId, ContributedEnvelope envelope, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(envelope);
        var field = envelope.Field;
        byte[] associated;
        if (field.StartsWith(SignalPrefix, StringComparison.Ordinal) && Guid.TryParseExact(field[SignalPrefix.Length..], "N", out var signalId))
            associated = PostgresMirrorStore.SignalAd(signalId);
        else if (field.StartsWith(ProfilePrefix, StringComparison.Ordinal)
            && int.TryParse(field[ProfilePrefix.Length..], NumberStyles.None, CultureInfo.InvariantCulture, out var version))
            associated = PostgresMirrorStore.ProfileAd(version);
        else
            return null;
        return await cipher.OpenAsync(new SealedMirrorValue(envelope.KeyId, envelope.Nonce, envelope.Ciphertext), associated, ct).ConfigureAwait(false);
    }

    private async Task ReadAsync(string sql, Guid personId, Func<NpgsqlDataReader, string> field, List<ContributedEnvelope> into, CancellationToken ct)
    {
        await using var cmd = dataSource.CreateCommand(sql);
        cmd.Parameters.Add(new NpgsqlParameter<Guid> { TypedValue = personId });
        await using var reader = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        while (await reader.ReadAsync(ct).ConfigureAwait(false))
            into.Add(new ContributedEnvelope(field(reader), reader.GetGuid(1), reader.GetFieldValue<byte[]>(2), reader.GetFieldValue<byte[]>(3)));
    }
}
