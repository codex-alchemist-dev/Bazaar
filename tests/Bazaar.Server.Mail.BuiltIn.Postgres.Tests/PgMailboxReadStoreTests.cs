using System.Security.Cryptography;
using System.Text;
using Bazaar.Server.ColumnSeal;
using Bazaar.Server.Data.Migrations;
using Bazaar.Testing.Postgres;
using Cdax.Database;
using Npgsql;

namespace Bazaar.Server.Mail.BuiltIn.Postgres.Tests;

/// <summary>An AES-GCM <see cref="IColumnSealer"/> that binds table, column, row key and scope into the authenticated data, like the real one.</summary>
internal sealed class TestSealer : IColumnSealer
{
    private static readonly byte[] _key = SHA256.HashData(Encoding.UTF8.GetBytes("test-key"));
    private static readonly Guid _keyId = Guid.Parse("00000000-0000-0000-0000-0000000000aa");

    public ValueTask<SealedColumnValue> SealAsync(ReadOnlyMemory<byte> plaintext, ColumnSealContext context, CancellationToken cancellationToken)
    {
        var nonce = RandomNumberGenerator.GetBytes(12);
        var cipher = new byte[plaintext.Length];
        var tag = new byte[16];
        using var gcm = new AesGcm(_key, 16);
        gcm.Encrypt(nonce, plaintext.Span, cipher, tag, Aad(context));
        return ValueTask.FromResult(new SealedColumnValue(cipher.Concat(tag).ToArray(), nonce, _keyId));
    }

    public ValueTask<byte[]> OpenAsync(SealedColumnValue sealedValue, ColumnSealContext context, CancellationToken cancellationToken)
    {
        var all = sealedValue.Ciphertext.ToArray();
        var cipher = all.AsSpan(0, all.Length - 16);
        var plain = new byte[cipher.Length];
        try
        {
            using var gcm = new AesGcm(_key, 16);
            gcm.Decrypt(sealedValue.Nonce.Span, cipher, all.AsSpan(all.Length - 16), plain, Aad(context));
        }
        catch (CryptographicException)
        {
            throw new ColumnSealException(ColumnSealFailure.CannotOpen, "The value cannot be opened.");
        }

        return ValueTask.FromResult(plain);
    }

    private static byte[] Aad(ColumnSealContext c) => Encoding.UTF8.GetBytes($"{c.Table}|{c.Column}|{c.RowKey}|{c.Scope}");
}

/// <summary>
/// The IMAP read store against PostgreSQL with the real mail migrations (mail/0021, 0022, 0023). The server comes from
/// <c>BAZAAR_TEST_PG</c>, or a Testcontainers container when it is unset: these tests need Docker or that variable.
/// </summary>
public class PgMailboxReadStoreTests
{
    private static readonly string[] _allMigrations = ["0021_mail_core", "0022_mail_quarantine", "0023_mail_imap"];

    private static async Task<PgTestDatabase> OpenAsync(CancellationToken ct)
    {
        Assert.SkipWhen(PgSource.IsUnsupportedHost, "Windows without BAZAAR_TEST_PG: no test PostgreSQL available.");
        return await PgTestDatabase.CreateAsync("mailimap", (data, token) => MigrateAsync(data, _allMigrations, token), ct);
    }

    private static async Task MigrateAsync(NpgsqlDataSource dataSource, string[] names, CancellationToken ct)
    {
        var files = new List<MigrationFile>();
        foreach (var name in names)
        {
            using var stream = typeof(MailComponent).Assembly.GetManifestResourceStream($"Bazaar.Server.Mail.Sql.components.mail.{name}.sql")
                ?? throw new InvalidOperationException($"{name} is not embedded in Bazaar.Server.Mail.");
            using var reader = new StreamReader(stream);
            files.Add(new MigrationFile("mail", int.Parse(name[..4], System.Globalization.CultureInfo.InvariantCulture), name[5..], await reader.ReadToEndAsync(ct)));
        }

        await new MigrationRunner(dataSource, new BazaarMigrationOptions(16)).MigrateAsync(new InMemoryMigrationSource(files), "linux", ct);
    }

    private static async Task ExecAsync(NpgsqlDataSource data, string sql, CancellationToken ct, params object[] values)
    {
        await using var cmd = data.CreateCommand(sql);
        foreach (var value in values)
        {
            cmd.Parameters.Add(new NpgsqlParameter { Value = value });
        }

        await cmd.ExecuteNonQueryAsync(ct);
    }

    private static async Task<Guid> AddMailboxAsync(NpgsqlDataSource data, string local, CancellationToken ct, string domain = "bazaar.test")
    {
        var domainId = Guid.NewGuid();
        await ExecAsync(data, "INSERT INTO mail_domain (id, domain, backend_kind, state) VALUES ($1, $2, 'builtin_server', 'active') ON CONFLICT (domain) DO NOTHING", ct, domainId, domain);
        var id = Guid.NewGuid();
        await ExecAsync(data, "INSERT INTO mail_mailbox (id, domain_id, local_part) SELECT $1, id, $2 FROM mail_domain WHERE domain = $3", ct, id, local, domain);
        return id;
    }

    private static async Task<(Guid Id, long Uid)> AddMessageAsync(
        NpgsqlDataSource data,
        Guid mailbox,
        string raw,
        CancellationToken ct,
        string direction = "inbound",
        string state = "received",
        string? rfcId = null,
        string from = "carol@example.test",
        bool seal = true,
        DateTimeOffset? received = null)
    {
        var id = Guid.NewGuid();
        byte[]? ct1 = null;
        byte[]? nonce = null;
        Guid? keyId = null;
        if (seal)
        {
            var sealedBody = await new TestSealer().SealAsync(Encoding.UTF8.GetBytes(raw), new ColumnSealContext("mail_message", "body", id.ToString("D"), PgMailboxReadStore.BodyScope), ct);
            ct1 = sealedBody.Ciphertext.ToArray();
            nonce = sealedBody.Nonce.ToArray();
            keyId = sealedBody.KeyId;
        }

        await using var cmd = data.CreateCommand(
            "INSERT INTO mail_message (id, mailbox_id, direction, rfc_message_id, from_addr, state, body_key_id, body_ct, body_nonce, received_at) "
            + "VALUES ($1, $2, $3, $4, $5, $6, $7, $8, $9, $10) RETURNING imap_uid");
        cmd.Parameters.Add(new NpgsqlParameter<Guid> { TypedValue = id });
        cmd.Parameters.Add(new NpgsqlParameter<Guid> { TypedValue = mailbox });
        cmd.Parameters.Add(new NpgsqlParameter<string> { TypedValue = direction });
        cmd.Parameters.Add(new NpgsqlParameter { Value = (object?)rfcId ?? DBNull.Value });
        cmd.Parameters.Add(new NpgsqlParameter<string> { TypedValue = from });
        cmd.Parameters.Add(new NpgsqlParameter<string> { TypedValue = state });
        cmd.Parameters.Add(new NpgsqlParameter { Value = (object?)keyId ?? DBNull.Value, NpgsqlDbType = NpgsqlTypes.NpgsqlDbType.Uuid });
        cmd.Parameters.Add(new NpgsqlParameter { Value = (object?)ct1 ?? DBNull.Value, NpgsqlDbType = NpgsqlTypes.NpgsqlDbType.Bytea });
        cmd.Parameters.Add(new NpgsqlParameter { Value = (object?)nonce ?? DBNull.Value, NpgsqlDbType = NpgsqlTypes.NpgsqlDbType.Bytea });
        cmd.Parameters.Add(new NpgsqlParameter { Value = received ?? DateTimeOffset.UtcNow, NpgsqlDbType = NpgsqlTypes.NpgsqlDbType.TimestampTz });
        var uid = (long)(await cmd.ExecuteScalarAsync(ct))!;
        return (id, uid);
    }

    private const string _sample = "From: carol@example.test\r\nSubject: Hello\r\n\r\nBody\r\n";

    [Fact]
    public async Task Uids_are_assigned_in_arrival_order_per_mailbox_and_never_reused()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var db = await OpenAsync(ct);
        var alice = await AddMailboxAsync(db.DataSource, "alice", ct);
        var bob = await AddMailboxAsync(db.DataSource, "bob", ct);
        var store = new PgMailboxReadStore(db.DataSource, new TestSealer());

        var a1 = await AddMessageAsync(db.DataSource, alice, _sample, ct);
        var a2 = await AddMessageAsync(db.DataSource, alice, _sample, ct);
        var b1 = await AddMessageAsync(db.DataSource, bob, _sample, ct);
        await ExecAsync(db.DataSource, "UPDATE mail_message SET imap_flags = 8 WHERE id = $1", ct, a2.Id);
        await store.ExpungeAsync(alice, MailFolder.Inbox, ct);
        var a3 = await AddMessageAsync(db.DataSource, alice, _sample, ct);

        Assert.Equal([1L, 2L, 1L, 3L], [a1.Uid, a2.Uid, b1.Uid, a3.Uid]);
        var status = await store.GetStatusAsync(alice, MailFolder.Inbox, ct);
        Assert.Equal(4, status.UidNext);
        Assert.Equal(2, status.Messages);
        Assert.InRange(status.UidValidity, 1, uint.MaxValue);
        Assert.Equal(status.UidValidity, (await store.GetStatusAsync(alice, MailFolder.Sent, ct)).UidValidity);
        Assert.Equal(2, (await store.GetStatusAsync(bob, MailFolder.Inbox, ct)).UidNext);
        var list = await store.ListAsync(alice, MailFolder.Inbox, 100, ct);
        Assert.Equal([1L, 3L], list.Select(m => m.Uid).ToArray());
    }

    [Fact]
    public async Task Only_accepted_states_are_visible_and_quarantined_mail_never_is()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var db = await OpenAsync(ct);
        var alice = await AddMailboxAsync(db.DataSource, "alice", ct);
        var store = new PgMailboxReadStore(db.DataSource, new TestSealer());
        var visible = new List<long>();
        foreach (var state in new[] { "received", "delivered", "released" })
        {
            visible.Add((await AddMessageAsync(db.DataSource, alice, _sample, ct, state: state)).Uid);
        }

        var hidden = new List<(string State, long Uid)>();
        foreach (var state in new[] { "held", "reported", "purged", "queued", "failed", "sent" })
        {
            hidden.Add((state, (await AddMessageAsync(db.DataSource, alice, "Subject: SECRET " + state + "\r\n\r\nx\r\n", ct, state: state)).Uid));
        }

        var outboundSent = await AddMessageAsync(db.DataSource, alice, "Subject: out\r\n\r\nx\r\n", ct, direction: "outbound", state: "sent");
        var outboundQueued = await AddMessageAsync(db.DataSource, alice, "Subject: queued\r\n\r\nx\r\n", ct, direction: "outbound", state: "queued");

        var inbox = await store.ListAsync(alice, MailFolder.Inbox, 100, ct);
        var sent = await store.ListAsync(alice, MailFolder.Sent, 100, ct);

        Assert.Equal(visible, inbox.Select(m => m.Uid).ToList());
        Assert.Equal([outboundSent.Uid], sent.Select(m => m.Uid).ToArray());
        Assert.Equal(3, (await store.GetStatusAsync(alice, MailFolder.Inbox, ct)).Messages);
        Assert.Equal(1, (await store.GetStatusAsync(alice, MailFolder.Sent, ct)).Messages);
        foreach (var (state, uid) in hidden)
        {
            Assert.Null(await store.ReadAsync(alice, MailFolder.Inbox, uid, ct));
            Assert.Null(await store.UpdateFlagsAsync(alice, MailFolder.Inbox, uid, MailMarks.Deleted, MailMarks.None, ct));
            Assert.True(state.Length > 0);
        }

        Assert.Null(await store.ReadAsync(alice, MailFolder.Sent, outboundQueued.Uid, ct));
        Assert.Null(await store.ReadAsync(alice, MailFolder.Inbox, outboundSent.Uid, ct));
        Assert.Empty(await store.ExpungeAsync(alice, MailFolder.Inbox, ct));
    }

    [Fact]
    public async Task A_held_quarantine_entry_hides_a_message_with_the_same_message_id_and_a_released_one_does_not()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var db = await OpenAsync(ct);
        var alice = await AddMailboxAsync(db.DataSource, "alice", ct);
        var bob = await AddMailboxAsync(db.DataSource, "bob", ct);
        var store = new PgMailboxReadStore(db.DataSource, new TestSealer());
        var held = await AddMessageAsync(db.DataSource, alice, _sample, ct, rfcId: "<held@x>");
        var reported = await AddMessageAsync(db.DataSource, alice, _sample, ct, rfcId: "<reported@x>");
        var released = await AddMessageAsync(db.DataSource, alice, _sample, ct, rfcId: "<released@x>");
        var otherMailbox = await AddMessageAsync(db.DataSource, bob, _sample, ct, rfcId: "<held@x>");
        foreach (var (rfc, state) in new[] { ("<held@x>", "held"), ("<reported@x>", "reported"), ("<released@x>", "released") })
        {
            await ExecAsync(db.DataSource,
                "INSERT INTO mail_quarantine (id, domain, local_part, backend_id, rfc_message_id, reason_codes, auth_result, state, received_at) "
                + "VALUES ($1, 'bazaar.test', 'alice', 'b', $2, ARRAY['ScamSuspected'], 'none', $3, now())", ct, Guid.NewGuid(), rfc, state);
        }

        var list = await store.ListAsync(alice, MailFolder.Inbox, 100, ct);

        Assert.Equal([released.Uid], list.Select(m => m.Uid).ToArray());
        Assert.Null(await store.ReadAsync(alice, MailFolder.Inbox, held.Uid, ct));
        Assert.Null(await store.ReadAsync(alice, MailFolder.Inbox, reported.Uid, ct));
        // The quarantine entry belongs to alice's address: bob's message with the same id is not affected.
        Assert.Single(await store.ListAsync(bob, MailFolder.Inbox, 100, ct));
        Assert.Equal(1, otherMailbox.Uid);
    }

    [Fact]
    public async Task A_body_is_opened_only_for_its_own_mailbox_and_never_without_the_sealer_or_the_right_row()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var db = await OpenAsync(ct);
        var alice = await AddMailboxAsync(db.DataSource, "alice", ct);
        var bob = await AddMailboxAsync(db.DataSource, "bob", ct);
        var store = new PgMailboxReadStore(db.DataSource, new TestSealer());
        var message = await AddMessageAsync(db.DataSource, alice, _sample, ct);
        var bobMessage = await AddMessageAsync(db.DataSource, bob, "Subject: BOBS\r\n\r\nx\r\n", ct);

        var own = await store.ReadAsync(alice, MailFolder.Inbox, message.Uid, ct);
        var crossMailbox = await store.ReadAsync(bob, MailFolder.Inbox, message.Uid, ct);
        var bobOwn = await store.ReadAsync(bob, MailFolder.Inbox, bobMessage.Uid, ct);
        var noSealer = await new PgMailboxReadStore(db.DataSource).ReadAsync(alice, MailFolder.Inbox, message.Uid, ct);
        // A body moved to another row cannot be opened: it is bound to its row key.
        await ExecAsync(db.DataSource, "UPDATE mail_message SET body_ct = (SELECT body_ct FROM mail_message WHERE id = $1), body_nonce = (SELECT body_nonce FROM mail_message WHERE id = $1) WHERE id = $2", ct, message.Id, bobMessage.Id);
        var moved = await store.ReadAsync(bob, MailFolder.Inbox, bobMessage.Uid, ct);

        Assert.Equal(_sample, Encoding.UTF8.GetString(own!));
        Assert.Null(crossMailbox is { } c && Encoding.UTF8.GetString(c).Contains("Hello", StringComparison.Ordinal) ? c : null);
        Assert.Contains("BOBS", Encoding.UTF8.GetString(bobOwn!), StringComparison.Ordinal);
        Assert.Null(noSealer);
        Assert.Null(moved);
    }

    [Fact]
    public async Task The_list_gives_size_without_opening_the_body_and_the_newest_when_capped()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var db = await OpenAsync(ct);
        var alice = await AddMailboxAsync(db.DataSource, "alice", ct);
        var store = new PgMailboxReadStore(db.DataSource, new TestSealer());
        var when = new DateTimeOffset(2026, 5, 6, 7, 8, 9, TimeSpan.Zero);
        for (var i = 0; i < 5; i++)
        {
            await AddMessageAsync(db.DataSource, alice, _sample + new string('x', i), ct, received: when);
        }

        var list = await store.ListAsync(alice, MailFolder.Inbox, 3, ct);

        Assert.Equal([3L, 4L, 5L], list.Select(m => m.Uid).ToArray());
        Assert.Equal(_sample.Length + 2, list[0].Size);
        Assert.Equal(when, list[0].InternalDate);
        Assert.Equal("carol@example.test", list[0].From);
    }

    [Fact]
    public async Task Flags_persist_and_only_the_owning_mailbox_can_change_them()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var db = await OpenAsync(ct);
        var alice = await AddMailboxAsync(db.DataSource, "alice", ct);
        var bob = await AddMailboxAsync(db.DataSource, "bob", ct);
        var store = new PgMailboxReadStore(db.DataSource, new TestSealer());
        var message = await AddMessageAsync(db.DataSource, alice, _sample, ct);

        var set = await store.UpdateFlagsAsync(alice, MailFolder.Inbox, message.Uid, MailMarks.Seen | MailMarks.Flagged, MailMarks.None, ct);
        var again = await store.UpdateFlagsAsync(alice, MailFolder.Inbox, message.Uid, MailMarks.Seen, MailMarks.None, ct);
        var cleared = await store.UpdateFlagsAsync(alice, MailFolder.Inbox, message.Uid, MailMarks.None, MailMarks.Flagged, ct);
        var byBob = await store.UpdateFlagsAsync(bob, MailFolder.Inbox, message.Uid, MailMarks.Deleted, MailMarks.None, ct);
        var wrongFolder = await store.UpdateFlagsAsync(alice, MailFolder.Sent, message.Uid, MailMarks.Deleted, MailMarks.None, ct);

        Assert.Equal(MailMarks.Seen | MailMarks.Flagged, set);
        Assert.Equal(MailMarks.Seen | MailMarks.Flagged, again);
        Assert.Equal(MailMarks.Seen, cleared);
        Assert.Null(byBob);
        Assert.Null(wrongFolder);
        var list = await store.ListAsync(alice, MailFolder.Inbox, 10, ct);
        Assert.Equal(MailMarks.Seen, list[0].Flags);
        var status = await store.GetStatusAsync(alice, MailFolder.Inbox, ct);
        Assert.Equal(0, status.Unseen);
    }

    [Fact]
    public async Task Expunge_hides_deleted_messages_keeps_the_row_and_only_touches_the_own_mailbox_and_folder()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var db = await OpenAsync(ct);
        var alice = await AddMailboxAsync(db.DataSource, "alice", ct);
        var bob = await AddMailboxAsync(db.DataSource, "bob", ct);
        var store = new PgMailboxReadStore(db.DataSource, new TestSealer());
        var a1 = await AddMessageAsync(db.DataSource, alice, _sample, ct);
        var a2 = await AddMessageAsync(db.DataSource, alice, _sample, ct);
        var b1 = await AddMessageAsync(db.DataSource, bob, _sample, ct);
        var sent = await AddMessageAsync(db.DataSource, alice, _sample, ct, direction: "outbound", state: "sent");
        foreach (var (mailbox, uid) in new[] { (alice, a1.Uid), (bob, b1.Uid) })
        {
            await store.UpdateFlagsAsync(mailbox, MailFolder.Inbox, uid, MailMarks.Deleted, MailMarks.None, ct);
        }

        await store.UpdateFlagsAsync(alice, MailFolder.Sent, sent.Uid, MailMarks.Deleted, MailMarks.None, ct);

        var gone = await store.ExpungeAsync(alice, MailFolder.Inbox, ct);

        Assert.Equal([a1.Uid], gone.ToArray());
        Assert.Equal([a2.Uid], (await store.ListAsync(alice, MailFolder.Inbox, 10, ct)).Select(m => m.Uid).ToArray());
        Assert.Single(await store.ListAsync(bob, MailFolder.Inbox, 10, ct));
        Assert.Single(await store.ListAsync(alice, MailFolder.Sent, 10, ct));
        await using var cmd = db.DataSource.CreateCommand("SELECT count(*) FROM mail_message WHERE id = $1 AND imap_expunged_at IS NOT NULL");
        cmd.Parameters.Add(new NpgsqlParameter<Guid> { TypedValue = a1.Id });
        Assert.Equal(1L, await cmd.ExecuteScalarAsync(ct));
        Assert.Empty(await store.ExpungeAsync(alice, MailFolder.Inbox, ct));
    }

    [Fact]
    public async Task A_message_without_a_body_or_a_uid_is_not_listed_and_an_unknown_mailbox_looks_empty()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var db = await OpenAsync(ct);
        var alice = await AddMailboxAsync(db.DataSource, "alice", ct);
        var store = new PgMailboxReadStore(db.DataSource, new TestSealer());
        await AddMessageAsync(db.DataSource, alice, _sample, ct, seal: false);

        Assert.Empty(await store.ListAsync(alice, MailFolder.Inbox, 10, ct));
        var unknown = await store.GetStatusAsync(Guid.NewGuid(), MailFolder.Inbox, ct);
        Assert.Equal(0, unknown.Messages);
        Assert.Empty(await store.ListAsync(Guid.NewGuid(), MailFolder.Inbox, 10, ct));
    }

    [Fact]
    public async Task The_migration_gives_rows_that_already_exist_uids_in_creation_order()
    {
        var ct = TestContext.Current.CancellationToken;
        Assert.SkipWhen(PgSource.IsUnsupportedHost, "Windows without BAZAAR_TEST_PG: no test PostgreSQL available.");
        await using var db = await PgTestDatabase.CreateAsync("mailimapold", (data, token) => MigrateAsync(data, ["0021_mail_core", "0022_mail_quarantine"], token), ct);
        var domain = Guid.NewGuid();
        var mailbox = Guid.NewGuid();
        await ExecAsync(db.DataSource, "INSERT INTO mail_domain (id, domain, backend_kind) VALUES ($1, 'bazaar.test', 'builtin_server')", ct, domain);
        await ExecAsync(db.DataSource, "INSERT INTO mail_mailbox (id, domain_id, local_part) VALUES ($1, $2, 'alice')", ct, mailbox, domain);
        var first = Guid.NewGuid();
        var second = Guid.NewGuid();
        await ExecAsync(db.DataSource, "INSERT INTO mail_message (id, mailbox_id, direction, state, created_at) VALUES ($1, $2, 'inbound', 'received', now() - interval '2 hours')", ct, first, mailbox);
        await ExecAsync(db.DataSource, "INSERT INTO mail_message (id, mailbox_id, direction, state, created_at) VALUES ($1, $2, 'inbound', 'received', now() - interval '1 hour')", ct, second, mailbox);

        await MigrateAsync(db.DataSource, _allMigrations, ct);

        await using var cmd = db.DataSource.CreateCommand("SELECT id, imap_uid FROM mail_message ORDER BY imap_uid");
        await using var reader = await cmd.ExecuteReaderAsync(ct);
        var rows = new List<(Guid, long)>();
        while (await reader.ReadAsync(ct))
        {
            rows.Add((reader.GetGuid(0), reader.GetInt64(1)));
        }

        Assert.Equal([(first, 1L), (second, 2L)], rows);
        var status = await new PgMailboxReadStore(db.DataSource).GetStatusAsync(mailbox, MailFolder.Inbox, ct);
        Assert.Equal(3, status.UidNext);
    }
}
