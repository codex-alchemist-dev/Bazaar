using Npgsql;

namespace Bazaar.Server.Mail.BuiltIn;

/// <summary>
/// Postgres <see cref="IMailboxStore"/> over <c>mail_domain</c> and <c>mail_mailbox</c> (migration mail/0021). Read-only: the module
/// never writes mailboxes or domains; the mail panel owns them. Domains and local parts are stored lower-case, so the lookups
/// lower-case the input and compare exactly.
/// </summary>
public sealed class PgMailboxStore(NpgsqlDataSource dataSource) : IMailboxStore
{
    private const string _deliverableSql = """
        SELECT m.id
        FROM mail_mailbox m
        JOIN mail_domain d ON d.id = m.domain_id
        WHERE d.domain = $1 AND m.local_part = $2
          AND d.backend_kind = 'builtin_server' AND d.state = 'active'
          AND m.state = 'active'
        """;

    private const string _existsSql = """
        SELECT 1
        FROM mail_mailbox m
        JOIN mail_domain d ON d.id = m.domain_id
        WHERE d.domain = $1 AND m.local_part = $2
        """;

    /// <inheritdoc />
    public async Task<BuiltInMailbox?> FindDeliverableAsync(string domain, string localPart, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(domain);
        ArgumentNullException.ThrowIfNull(localPart);
        var d = domain.ToLowerInvariant();
        var l = localPart.ToLowerInvariant();

        await using var cmd = dataSource.CreateCommand(_deliverableSql);
        cmd.Parameters.Add(new NpgsqlParameter<string> { TypedValue = d });
        cmd.Parameters.Add(new NpgsqlParameter<string> { TypedValue = l });
        var id = await cmd.ExecuteScalarAsync(ct).ConfigureAwait(false);
        return id is Guid mailboxId ? new BuiltInMailbox(mailboxId, new MailboxRef(d, l)) : null;
    }

    /// <inheritdoc />
    public async Task<bool> IsBazaarAddressAsync(string domain, string localPart, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(domain);
        ArgumentNullException.ThrowIfNull(localPart);

        await using var cmd = dataSource.CreateCommand(_existsSql);
        cmd.Parameters.Add(new NpgsqlParameter<string> { TypedValue = domain.ToLowerInvariant() });
        cmd.Parameters.Add(new NpgsqlParameter<string> { TypedValue = localPart.ToLowerInvariant() });
        return await cmd.ExecuteScalarAsync(ct).ConfigureAwait(false) is not null;
    }
}
