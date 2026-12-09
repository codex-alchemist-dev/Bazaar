using System.Globalization;
using Bazaar.Server.Portability.Personal;
using Npgsql;

namespace Bazaar.Server.Interrupts.Postgres;

/// <summary>
/// Interrupts' read side for the personal-field export (doc 14, doc 44 section 4.6): the sealed frame reasons. A reason is sealed under
/// its author's <c>person_key</c> (or the company owner's for a system interrupt) through the GC body codec; the person is the owner of
/// the reason's key, not the agent the frame belongs to. Field name: <c>interrupt.reason.&lt;frame id&gt;</c>. Read-only; it only opens.
/// </summary>
public sealed class InterruptPersonalFieldContributor(NpgsqlDataSource dataSource, IInterruptReasonCipher cipher) : IPersonalFieldContributor
{
    /// <summary>The field-name prefix of a sealed frame reason.</summary>
    public const string ReasonPrefix = "interrupt.reason.";

    private const string _sql = """
        SELECT f.id, f.reason_key_id, f.reason_nonce, f.reason_sealed
        FROM person_key k
        JOIN interrupt_frame f ON f.reason_key_id = k.key_id
        WHERE k.person_id = $1
          AND k.destroyed_at IS NULL
        ORDER BY f.id
        """;

    /// <inheritdoc />
    public string Area => "interrupt";

    /// <inheritdoc />
    public bool Owns(string field) => field.StartsWith(ReasonPrefix, StringComparison.Ordinal);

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
                string.Create(CultureInfo.InvariantCulture, $"{ReasonPrefix}{reader.GetGuid(0):N}"),
                reader.GetGuid(1),
                reader.GetFieldValue<byte[]>(2),
                reader.GetFieldValue<byte[]>(3)));
        }

        return result;
    }

    /// <inheritdoc />
    public async ValueTask<string?> DecryptAsync(Guid personId, ContributedEnvelope envelope, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(envelope);
        return await cipher.OpenAsync(new SealedReason(envelope.KeyId, envelope.Nonce, envelope.Ciphertext), ct).ConfigureAwait(false);
    }
}
