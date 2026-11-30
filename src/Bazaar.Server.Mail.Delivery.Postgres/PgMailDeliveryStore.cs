using System.Text;
using Bazaar.Server.ColumnSeal;
using Npgsql;

namespace Bazaar.Server.Mail.Delivery.Postgres;

/// <summary>
/// Postgres <see cref="IMailDeliveryStore"/> over <c>mail_message</c> (migrations mail/0021 to mail/0024). The raw message and the
/// authentication results are sealed through <see cref="IColumnSealer"/> with table <c>mail_message</c>, the column name (<c>body</c>
/// or <c>auth</c>), the message id as row key and scope <see cref="BodyScope"/>: exactly the context the IMAP read store opens a body
/// with (doc 22, "Inbound delivery, submission and mail sealing"). Without a sealer nothing is stored, so a body never lands in clear
/// and mail waits at the sender. The IMAP UID comes from the table's trigger, so a stored message takes the next UID of its mailbox.
/// </summary>
public sealed class PgMailDeliveryStore(NpgsqlDataSource dataSource, IColumnSealer? sealer = null) : IMailDeliveryStore
{
    /// <summary>The sealing scope of stored mail. The same value the IMAP read store opens bodies with.</summary>
    public const string BodyScope = "mail";

    private const string _table = "mail_message";

    private const string _mailboxSql = """
        SELECT m.id, m.soul_id
        FROM mail_mailbox m
        JOIN mail_domain d ON d.id = m.domain_id
        WHERE d.domain = $1 AND m.local_part = $2
          AND d.backend_kind = 'builtin_server' AND d.state = 'active'
          AND m.state = 'active'
        """;

    private const string _existingSql = "SELECT id FROM mail_message WHERE mailbox_id = $1 AND direction = 'inbound' AND rfc_message_id = $2";

    // The conflict target is the partial unique index of mail/0021 (mailbox, direction, rfc_message_id).
    private const string _insertSql = """
        INSERT INTO mail_message
            (id, mailbox_id, direction, rfc_message_id, from_addr, auth_json, screen_codes, state,
             body_key_id, body_ct, body_nonce, auth_key_id, auth_ct, auth_nonce, received_at)
        VALUES ($1, $2, 'inbound', $3, $4, '{}'::jsonb, $5, $6, $7, $8, $9, $10, $11, $12, $13)
        ON CONFLICT (mailbox_id, direction, rfc_message_id) WHERE rfc_message_id IS NOT NULL DO NOTHING
        RETURNING id
        """;

    private const string _stateSql = "UPDATE mail_message SET state = $2, gc_message_id = COALESCE($3, gc_message_id) WHERE id = $1 AND direction = 'inbound' AND state IN ('held', 'received')";

    /// <inheritdoc />
    public async Task<DeliveryMailbox?> FindMailboxAsync(MailboxRef address, CancellationToken ct)
    {
        var domain = address.Domain.ToLowerInvariant();
        var local = address.LocalPart.ToLowerInvariant();
        await using var cmd = dataSource.CreateCommand(_mailboxSql);
        cmd.Parameters.Add(new NpgsqlParameter<string> { TypedValue = domain });
        cmd.Parameters.Add(new NpgsqlParameter<string> { TypedValue = local });
        await using var reader = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        if (!await reader.ReadAsync(ct).ConfigureAwait(false))
        {
            return null;
        }

        return new DeliveryMailbox(reader.GetGuid(0), reader.IsDBNull(1) ? null : reader.GetGuid(1), new MailboxRef(domain, local));
    }

    /// <inheritdoc />
    public async Task<StoredMail> StoreInboundAsync(InboundMailToStore mail, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(mail);
        if (sealer is null)
        {
            throw new InvalidOperationException("No column sealer is registered, so a message body cannot be sealed and is not stored.");
        }

        if (await FindExistingAsync(mail, ct).ConfigureAwait(false) is { } existing)
        {
            return new StoredMail(existing, Duplicate: true);
        }

        var id = Guid.CreateVersion7();
        var row = id.ToString("D");
        var body = await sealer.SealAsync(mail.Raw, new ColumnSealContext(_table, "body", row, BodyScope), ct).ConfigureAwait(false);
        var auth = await sealer.SealAsync(Encoding.UTF8.GetBytes(mail.AuthenticationJson), new ColumnSealContext(_table, "auth", row, BodyScope), ct).ConfigureAwait(false);

        await using var cmd = dataSource.CreateCommand(_insertSql);
        cmd.Parameters.Add(new NpgsqlParameter<Guid> { TypedValue = id });
        cmd.Parameters.Add(new NpgsqlParameter<Guid> { TypedValue = mail.Mailbox });
        cmd.Parameters.Add(new NpgsqlParameter<string> { TypedValue = mail.RfcMessageId });
        cmd.Parameters.Add(new NpgsqlParameter<string?> { TypedValue = mail.FromAddress });
        cmd.Parameters.Add(new NpgsqlParameter<string[]> { TypedValue = [.. mail.ScreenCodes] });
        cmd.Parameters.Add(new NpgsqlParameter<string> { TypedValue = StateText(mail.State) });
        cmd.Parameters.Add(new NpgsqlParameter<Guid> { TypedValue = body.KeyId });
        cmd.Parameters.Add(new NpgsqlParameter<byte[]> { TypedValue = body.Ciphertext.ToArray() });
        cmd.Parameters.Add(new NpgsqlParameter<byte[]> { TypedValue = body.Nonce.ToArray() });
        cmd.Parameters.Add(new NpgsqlParameter<Guid> { TypedValue = auth.KeyId });
        cmd.Parameters.Add(new NpgsqlParameter<byte[]> { TypedValue = auth.Ciphertext.ToArray() });
        cmd.Parameters.Add(new NpgsqlParameter<byte[]> { TypedValue = auth.Nonce.ToArray() });
        cmd.Parameters.Add(new NpgsqlParameter<DateTimeOffset> { TypedValue = mail.ReceivedAt });
        if (await cmd.ExecuteScalarAsync(ct).ConfigureAwait(false) is Guid)
        {
            return new StoredMail(id, Duplicate: false);
        }

        // A concurrent delivery of the same message won the insert.
        var winner = await FindExistingAsync(mail, ct).ConfigureAwait(false);
        return winner is { } won
            ? new StoredMail(won, Duplicate: true)
            : throw new InvalidOperationException("The message was neither stored nor found.");
    }

    /// <inheritdoc />
    public async Task SetStateAsync(Guid messageId, StoredMailState state, Guid? gcMessageId, CancellationToken ct)
    {
        await using var cmd = dataSource.CreateCommand(_stateSql);
        cmd.Parameters.Add(new NpgsqlParameter<Guid> { TypedValue = messageId });
        cmd.Parameters.Add(new NpgsqlParameter<string> { TypedValue = StateText(state) });
        cmd.Parameters.Add(new NpgsqlParameter<Guid?> { TypedValue = gcMessageId });
        await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
    }

    private async Task<Guid?> FindExistingAsync(InboundMailToStore mail, CancellationToken ct)
    {
        await using var cmd = dataSource.CreateCommand(_existingSql);
        cmd.Parameters.Add(new NpgsqlParameter<Guid> { TypedValue = mail.Mailbox });
        cmd.Parameters.Add(new NpgsqlParameter<string> { TypedValue = mail.RfcMessageId });
        return await cmd.ExecuteScalarAsync(ct).ConfigureAwait(false) is Guid id ? id : null;
    }

    private static string StateText(StoredMailState state) => state switch
    {
        StoredMailState.Held => "held",
        StoredMailState.Received => "received",
        StoredMailState.Delivered => "delivered",
        _ => throw new ArgumentOutOfRangeException(nameof(state), state, "Unknown stored mail state."),
    };
}
