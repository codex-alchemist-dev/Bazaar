using System.Globalization;
using Bazaar.Server.Portability.Personal;
using Npgsql;

namespace Bazaar.Server.Diagnostics.Postgres;

/// <summary>
/// Crash intake's read side for the personal-field export (doc 14, doc 43 section 11.3): the sealed report bodies and screenshots. They
/// are sealed under the owning person's <c>person_key</c> by <see cref="ICrashPayloadSealer"/>, with associated data bound to the payload
/// kind and record id. Field names: <c>crash.body.&lt;report id&gt;</c> and <c>crash.data.&lt;attachment id&gt;</c> (ids only, never text).
/// The tag is a separate column in the tables; the envelope carries it appended to the ciphertext (AES-GCM, 16 byte tag) and
/// <see cref="DecryptAsync"/> splits it again. A body opens to its JSON text; a screenshot opens to its bytes as base64. Rows sealed
/// under the company key (shared devices, reserved owner id) belong to no person and are never returned. Read-only; it opens through
/// the sealer's existing path and never creates a key.
/// </summary>
public sealed class CrashIntakePersonalFieldContributor(NpgsqlDataSource dataSource, ICrashPayloadSealer sealer) : IPersonalFieldContributor
{
    /// <summary>The field-name prefix of a sealed report body.</summary>
    public const string BodyPrefix = "crash.body.";

    /// <summary>The field-name prefix of a sealed screenshot.</summary>
    public const string DataPrefix = "crash.data.";

    private const int _tagSize = 16;

    // key_id is text in the crash tables (the sealer writes the "D" form of the person key id), so the join compares text.
    private const string _reportsSql = """
        SELECT r.report_id, k.key_id, r.nonce, r.ciphertext, r.tag
        FROM person_key k
        JOIN crash_report r ON r.key_id = k.key_id::text
        WHERE k.person_id = $1
          AND k.destroyed_at IS NULL
        ORDER BY r.received_at, r.report_id
        """;

    private const string _attachmentsSql = """
        SELECT a.attachment_id, k.key_id, a.nonce, a.ciphertext, a.tag
        FROM person_key k
        JOIN crash_attachment a ON a.key_id = k.key_id::text
        WHERE k.person_id = $1
          AND k.destroyed_at IS NULL
        ORDER BY a.attachment_id
        """;

    private const string _liveKeySql = """
        SELECT 1 FROM person_key WHERE key_id = $1 AND person_id = $2 AND destroyed_at IS NULL
        """;

    private const string _reportInstallSql = "SELECT install_id FROM crash_report WHERE report_id = $1";

    private const string _attachmentInstallSql = """
        SELECT r.install_id FROM crash_attachment a JOIN crash_report r ON r.report_id = a.report_id WHERE a.attachment_id = $1
        """;

    /// <inheritdoc />
    public string Area => "crash";

    /// <inheritdoc />
    public bool Owns(string field) =>
        field.StartsWith(BodyPrefix, StringComparison.Ordinal) || field.StartsWith(DataPrefix, StringComparison.Ordinal);

    /// <inheritdoc />
    public async Task<IReadOnlyList<ContributedEnvelope>> ReadEnvelopesAsync(Guid personId, CancellationToken ct)
    {
        var result = new List<ContributedEnvelope>();
        await ReadAsync(_reportsSql, BodyPrefix, personId, result, ct).ConfigureAwait(false);
        await ReadAsync(_attachmentsSql, DataPrefix, personId, result, ct).ConfigureAwait(false);
        return result;
    }

    /// <inheritdoc />
    public async ValueTask<string?> DecryptAsync(Guid personId, ContributedEnvelope envelope, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(envelope);
        var field = envelope.Field;
        SealedPayloadKind kind;
        string installSql;
        string idText;
        if (field.StartsWith(BodyPrefix, StringComparison.Ordinal))
        {
            (kind, installSql, idText) = (SealedPayloadKind.Report, _reportInstallSql, field[BodyPrefix.Length..]);
        }
        else if (field.StartsWith(DataPrefix, StringComparison.Ordinal))
        {
            (kind, installSql, idText) = (SealedPayloadKind.Attachment, _attachmentInstallSql, field[DataPrefix.Length..]);
        }
        else
        {
            return null;
        }

        if (!Guid.TryParseExact(idText, "N", out var recordId) || envelope.Ciphertext.Length < _tagSize)
            return null;

        // The key must be one of this person's live keys; a destroyed or foreign key gives nothing (the sealer would throw).
        if (!await IsLiveKeyOfAsync(envelope.KeyId, personId, ct).ConfigureAwait(false))
            return null;
        var installId = await ReadInstallAsync(installSql, recordId, ct).ConfigureAwait(false);
        if (installId is null)
            return null;

        var split = envelope.Ciphertext.Length - _tagSize;
        var payload = new SealedPayload(envelope.KeyId.ToString("D"), envelope.Nonce, envelope.Ciphertext[..split], envelope.Ciphertext[split..]);
        var plain = await sealer.OpenAsync(installId.Value, kind, recordId, payload, ct).ConfigureAwait(false);
        return kind == SealedPayloadKind.Report ? System.Text.Encoding.UTF8.GetString(plain) : Convert.ToBase64String(plain);
    }

    private async Task<bool> IsLiveKeyOfAsync(Guid keyId, Guid personId, CancellationToken ct)
    {
        await using var cmd = dataSource.CreateCommand(_liveKeySql);
        cmd.Parameters.Add(new NpgsqlParameter<Guid> { TypedValue = keyId });
        cmd.Parameters.Add(new NpgsqlParameter<Guid> { TypedValue = personId });
        return await cmd.ExecuteScalarAsync(ct).ConfigureAwait(false) is not null;
    }

    private async Task<Guid?> ReadInstallAsync(string sql, Guid recordId, CancellationToken ct)
    {
        await using var cmd = dataSource.CreateCommand(sql);
        cmd.Parameters.Add(new NpgsqlParameter<Guid> { TypedValue = recordId });
        return await cmd.ExecuteScalarAsync(ct).ConfigureAwait(false) is Guid id ? id : null;
    }

    private async Task ReadAsync(string sql, string prefix, Guid personId, List<ContributedEnvelope> into, CancellationToken ct)
    {
        await using var cmd = dataSource.CreateCommand(sql);
        cmd.Parameters.Add(new NpgsqlParameter<Guid> { TypedValue = personId });
        await using var reader = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        while (await reader.ReadAsync(ct).ConfigureAwait(false))
        {
            var cipher = reader.GetFieldValue<byte[]>(3);
            var tag = reader.GetFieldValue<byte[]>(4);
            var joined = new byte[cipher.Length + tag.Length];
            cipher.CopyTo(joined, 0);
            tag.CopyTo(joined, cipher.Length);
            into.Add(new ContributedEnvelope(
                string.Create(CultureInfo.InvariantCulture, $"{prefix}{reader.GetGuid(0):N}"), reader.GetGuid(1), reader.GetFieldValue<byte[]>(2), joined));
        }
    }
}
