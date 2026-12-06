using System.Collections.Immutable;
using System.Security.Cryptography;
using System.Text;
using Bazaar.Server.ColumnSeal;
using Bazaar.Server.Data.Migrations;
using Bazaar.Server.Mail.BuiltIn;
using Bazaar.Server.Mail.Inbound;
using Bazaar.Server.Mail.Parsing;
using Bazaar.Server.Mail.Quarantine;
using Bazaar.Server.ReaderSessions;
using Bazaar.Testing.Postgres;
using Cdax.Database;
using Microsoft.Extensions.Logging.Abstractions;
using Npgsql;
using PipelineSink = Bazaar.Server.Mail.Inbound.IInboundMailSink;

namespace Bazaar.Server.Mail.Delivery.Postgres.Tests;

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
/// The delivery store and the whole inbound sink against PostgreSQL with the real mail migrations (mail/0021 to 0026), read back
/// through the IMAP read store. The server comes from <c>BAZAAR_TEST_PG</c>, or a Testcontainers container when it is unset.
/// </summary>
public class PgMailDeliveryStoreTests
{
    private static readonly string[] _allMigrations = ["0021_mail_core", "0022_mail_quarantine", "0023_mail_imap", "0024_mail_auth_sealed", "0025_mail_triage_attempts"];

    private const string _sample = "From: carol@sender.example\r\nSubject: Hello\r\nMessage-ID: <abc@sender.example>\r\n\r\nthe secret body\r\n";

    private static async Task<PgTestDatabase> OpenAsync(CancellationToken ct)
    {
        Assert.SkipWhen(PgSource.IsUnsupportedHost, "Windows without BAZAAR_TEST_PG: no test PostgreSQL available.");
        return await PgTestDatabase.CreateAsync("maildelivery", (data, token) => MigrateAsync(data, token), ct);
    }

    private static async Task MigrateAsync(NpgsqlDataSource dataSource, CancellationToken ct)
    {
        var files = new List<MigrationFile>();
        foreach (var name in _allMigrations)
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

    private static async Task<Guid> AddMailboxAsync(
        NpgsqlDataSource data, string local, CancellationToken ct, string backend = "builtin_server", string domainState = "active", Guid? soul = null)
    {
        var domain = "bazaar.test";
        await ExecAsync(data, "INSERT INTO mail_domain (id, domain, backend_kind, state) VALUES ($1, $2, $3, $4) ON CONFLICT (domain) DO NOTHING", ct, Guid.NewGuid(), domain, backend, domainState);
        var id = Guid.NewGuid();
        await ExecAsync(data, "INSERT INTO mail_mailbox (id, domain_id, local_part, soul_id) SELECT $1, id, $2, $4 FROM mail_domain WHERE domain = $3", ct, id, local, domain, (object?)soul ?? DBNull.Value);
        return id;
    }

    private static InboundMailToStore Mail(Guid mailbox, string raw = _sample, string key = "<abc@sender.example>", StoredMailState state = StoredMailState.Received) =>
        new(mailbox, key, "carol@sender.example", ["spf=pass", "dkim=none", "dmarc=none"], "{\"spf\":\"pass\"}", Encoding.UTF8.GetBytes(raw), DateTimeOffset.UtcNow, state);

    [Fact]
    public async Task A_delivered_message_reads_back_through_the_imap_read_store_with_the_same_bytes()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var db = await OpenAsync(ct);
        var mailbox = await AddMailboxAsync(db.DataSource, "ada", ct);
        var sealer = new TestSealer();
        var store = new PgMailDeliveryStore(db.DataSource, sealer);
        var reads = new PgMailboxReadStore(db.DataSource, sealer);

        var stored = await store.StoreInboundAsync(Mail(mailbox), ct);

        Assert.False(stored.Duplicate);
        var list = await reads.ListAsync(mailbox, MailFolder.Inbox, 10, ct);
        var summary = Assert.Single(list);
        Assert.Equal(1, summary.Uid);
        Assert.Equal("carol@sender.example", summary.From);
        var body = await reads.ReadAsync(mailbox, MailFolder.Inbox, summary.Uid, ct);
        Assert.Equal(_sample, Encoding.UTF8.GetString(body!));
        Assert.Equal(PgMailDeliveryStore.BodyScope, PgMailboxReadStore.BodyScope);
    }

    [Fact]
    public async Task The_body_and_the_auth_results_are_stored_sealed_never_in_clear()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var db = await OpenAsync(ct);
        var mailbox = await AddMailboxAsync(db.DataSource, "ada", ct);
        var sealer = new TestSealer();
        var stored = await new PgMailDeliveryStore(db.DataSource, sealer).StoreInboundAsync(Mail(mailbox), ct);

        await using var cmd = db.DataSource.CreateCommand(
            "SELECT body_ct, body_nonce, body_key_id, auth_json::text, auth_ct, auth_nonce, auth_key_id, screen_codes, state, imap_uid FROM mail_message WHERE id = $1");
        cmd.Parameters.Add(new NpgsqlParameter<Guid> { TypedValue = stored.MessageId });
        await using var reader = await cmd.ExecuteReaderAsync(ct);
        Assert.True(await reader.ReadAsync(ct));
        var bodyCipher = (byte[])reader.GetValue(0);
        Assert.DoesNotContain("secret body", Encoding.UTF8.GetString(bodyCipher), StringComparison.Ordinal);
        Assert.Equal("{}", reader.GetString(3));
        var authOpened = await sealer.OpenAsync(
            new SealedColumnValue((byte[])reader.GetValue(4), (byte[])reader.GetValue(5), reader.GetGuid(6)),
            new ColumnSealContext("mail_message", "auth", stored.MessageId.ToString("D"), "mail"), ct);
        Assert.Equal("{\"spf\":\"pass\"}", Encoding.UTF8.GetString(authOpened));
        Assert.Equal(["spf=pass", "dkim=none", "dmarc=none"], (string[])reader.GetValue(7));
        Assert.Equal("received", reader.GetString(8));
        Assert.Equal(1L, reader.GetInt64(9));
        var body = await sealer.OpenAsync(
            new SealedColumnValue(bodyCipher, (byte[])reader.GetValue(1), reader.GetGuid(2)),
            new ColumnSealContext("mail_message", "body", stored.MessageId.ToString("D"), "mail"), ct);
        Assert.Equal(_sample, Encoding.UTF8.GetString(body));
    }

    [Fact]
    public async Task Without_a_sealer_nothing_is_stored()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var db = await OpenAsync(ct);
        var mailbox = await AddMailboxAsync(db.DataSource, "ada", ct);

        await Assert.ThrowsAsync<InvalidOperationException>(() => new PgMailDeliveryStore(db.DataSource, sealer: null).StoreInboundAsync(Mail(mailbox), ct));

        await using var count = db.DataSource.CreateCommand("SELECT count(*) FROM mail_message");
        Assert.Equal(0L, (long)(await count.ExecuteScalarAsync(ct))!);
    }

    [Fact]
    public async Task A_repeat_of_the_same_message_id_in_a_mailbox_is_one_row_and_another_mailbox_may_have_it()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var db = await OpenAsync(ct);
        var ada = await AddMailboxAsync(db.DataSource, "ada", ct);
        var bob = await AddMailboxAsync(db.DataSource, "bob", ct);
        var store = new PgMailDeliveryStore(db.DataSource, new TestSealer());

        var first = await store.StoreInboundAsync(Mail(ada), ct);
        var again = await store.StoreInboundAsync(Mail(ada), ct);
        var other = await store.StoreInboundAsync(Mail(bob), ct);

        Assert.False(first.Duplicate);
        Assert.True(again.Duplicate);
        Assert.Equal(first.MessageId, again.MessageId);
        Assert.False(other.Duplicate);
        await using var count = db.DataSource.CreateCommand("SELECT count(*) FROM mail_message");
        Assert.Equal(2L, (long)(await count.ExecuteScalarAsync(ct))!);
    }

    [Fact]
    public async Task A_held_message_is_invisible_to_imap_until_it_is_delivered()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var db = await OpenAsync(ct);
        var mailbox = await AddMailboxAsync(db.DataSource, "ada", ct);
        var sealer = new TestSealer();
        var store = new PgMailDeliveryStore(db.DataSource, sealer);
        var reads = new PgMailboxReadStore(db.DataSource, sealer);

        var stored = await store.StoreInboundAsync(Mail(mailbox, state: StoredMailState.Held), ct);
        Assert.Empty(await reads.ListAsync(mailbox, MailFolder.Inbox, 10, ct));
        Assert.Null(await reads.ReadAsync(mailbox, MailFolder.Inbox, 1, ct));

        var gcEvent = Guid.NewGuid();
        await store.SetStateAsync(stored.MessageId, StoredMailState.Delivered, gcEvent, ct);

        Assert.Single(await reads.ListAsync(mailbox, MailFolder.Inbox, 10, ct));
        await using var cmd = db.DataSource.CreateCommand("SELECT state, gc_message_id FROM mail_message WHERE id = $1");
        cmd.Parameters.Add(new NpgsqlParameter<Guid> { TypedValue = stored.MessageId });
        await using var row = await cmd.ExecuteReaderAsync(ct);
        Assert.True(await row.ReadAsync(ct));
        Assert.Equal("delivered", row.GetString(0));
        Assert.Equal(gcEvent, row.GetGuid(1));
    }

    [Fact]
    public async Task Only_an_active_mailbox_on_an_active_builtin_domain_is_found_and_the_soul_is_returned()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var db = await OpenAsync(ct);
        var soul = Guid.NewGuid();
        var ada = await AddMailboxAsync(db.DataSource, "ada", ct, soul: soul);
        var store = new PgMailDeliveryStore(db.DataSource, new TestSealer());

        var found = await store.FindMailboxAsync(new MailboxRef("BAZAAR.test", "Ada"), ct);

        Assert.Equal(ada, found!.Id);
        Assert.Equal(soul, found.SoulId);
        Assert.Null(await store.FindMailboxAsync(new MailboxRef("bazaar.test", "nobody"), ct));
        await ExecAsync(db.DataSource, "UPDATE mail_mailbox SET state = 'paused' WHERE id = $1", ct, ada);
        Assert.Null(await store.FindMailboxAsync(new MailboxRef("bazaar.test", "ada"), ct));
    }

    [Fact]
    public async Task The_whole_inbound_sink_delivers_through_the_real_store_and_the_message_reads_back_over_imap()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var db = await OpenAsync(ct);
        var soul = Guid.NewGuid();
        var mailbox = await AddMailboxAsync(db.DataSource, "ada", ct, soul: soul);
        var sealer = new TestSealer();
        var store = new PgMailDeliveryStore(db.DataSource, sealer);
        var reads = new PgMailboxReadStore(db.DataSource, sealer);
        var parsed = new ParsedMail("<abc@sender.example>", "carol@sender.example", "Hello", "the secret body", null, [], false, 1, 1,
            new Dictionary<string, string> { ["Authentication-Results"] = "mx; spf=pass; dkim=pass; dmarc=pass" });
        var pipeline = new Pipeline(new InboundResult(InboundDisposition.Delivered, new QuarantineDecision(QuarantineAction.Deliver, []), null, parsed));
        var route = new MailInboxRoute(Guid.NewGuid(), Guid.NewGuid());
        var posts = new List<InboxMailNotice>();
        var accepted = true;
        var sink = new InboundDeliverySink(
            pipeline, store, new Router(route), new Triage(() => accepted), new Poster(posts), NullLogger<InboundDeliverySink>.Instance);
        var raw = new RawMail("builtin", new MailboxRef("bazaar.test", "ada"), Encoding.UTF8.GetBytes(_sample), DateTimeOffset.UtcNow);

        // Reader refuses: stored held, invisible, nothing posted.
        accepted = false;
        var held = await sink.DeliverAsync(raw with { Bytes = Encoding.UTF8.GetBytes(_sample.Replace("abc", "held", StringComparison.Ordinal)) }, ct);
        Assert.Equal(MailHandOverOutcome.Accepted, held.Outcome);
        Assert.Empty(await reads.ListAsync(mailbox, MailFolder.Inbox, 10, ct));
        Assert.Empty(posts);

        // Reader accepts: delivered, visible over the read store, announced without the body.
        accepted = true;
        parsed = parsed with { MessageId = "<second@sender.example>" };
        pipeline.Next = pipeline.Next with { Parsed = parsed };
        var result = await sink.DeliverAsync(raw, ct);

        Assert.Equal(MailHandOverOutcome.Accepted, result.Outcome);
        var summary = Assert.Single(await reads.ListAsync(mailbox, MailFolder.Inbox, 10, ct));
        Assert.Equal(_sample, Encoding.UTF8.GetString((await reads.ReadAsync(mailbox, MailFolder.Inbox, summary.Uid, ct))!));
        var notice = Assert.Single(posts);
        Assert.Equal("sender.example", notice.SenderDomain);
        Assert.Equal(["spf=pass", "dkim=pass", "dmarc=pass"], notice.ScreenCodes);
    }

    private static InboundMailToStore HeldMail(Guid mailbox, string key, DateTimeOffset receivedAt, string raw = _sample) =>
        new(mailbox, key, "carol@sender.example", ["spf=pass"], "{}", Encoding.UTF8.GetBytes(raw), receivedAt, StoredMailState.Held);

    private static HeldMailQuery Due(DateTimeOffset now, int maxAttempts = 5, int limit = 20) =>
        new(now, now - TimeSpan.FromMinutes(10), maxAttempts, TimeSpan.FromMinutes(5), TimeSpan.FromHours(24), limit);

    [Fact]
    public async Task Held_mail_is_listed_oldest_first_only_when_old_enough_and_the_raw_bytes_read_back()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var db = await OpenAsync(ct);
        var mailbox = await AddMailboxAsync(db.DataSource, "ada", ct);
        var store = new PgMailDeliveryStore(db.DataSource, new TestSealer());
        var now = DateTimeOffset.UtcNow;
        var newer = await store.StoreInboundAsync(HeldMail(mailbox, "<new@x.test>", now - TimeSpan.FromHours(1)), ct);
        var older = await store.StoreInboundAsync(HeldMail(mailbox, "<old@x.test>", now - TimeSpan.FromHours(2)), ct);
        await store.StoreInboundAsync(HeldMail(mailbox, "<fresh@x.test>", now - TimeSpan.FromMinutes(1)), ct);
        await store.StoreInboundAsync(Mail(mailbox, key: "<received@x.test>"), ct);

        var due = await store.ListHeldAsync(Due(now), ct);

        Assert.Equal([older.MessageId, newer.MessageId], due.Select(h => h.MessageId));
        Assert.Equal("ada@bazaar.test", due[0].Mailbox.Address.Address);
        Assert.Equal(mailbox, due[0].Mailbox.Id);
        Assert.Equal(["spf=pass"], due[0].ScreenCodes);
        Assert.Equal(0, due[0].Attempts);
        Assert.Equal(_sample, Encoding.UTF8.GetString((await store.ReadRawAsync(older.MessageId, ct))!));
        Assert.Single(await store.ListHeldAsync(Due(now, limit: 1), ct));
    }

    [Fact]
    public async Task An_attempt_is_counted_and_stamped_and_the_backoff_and_the_cap_hold_in_sql()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var db = await OpenAsync(ct);
        var mailbox = await AddMailboxAsync(db.DataSource, "ada", ct);
        var store = new PgMailDeliveryStore(db.DataSource, new TestSealer());
        var now = DateTimeOffset.UtcNow;
        var id = (await store.StoreInboundAsync(HeldMail(mailbox, "<a@x.test>", now - TimeSpan.FromHours(2)), ct)).MessageId;

        Assert.Equal(1, await store.RecordAttemptAsync(id, now, ct));
        Assert.Empty(await store.ListHeldAsync(Due(now + TimeSpan.FromMinutes(4)), ct));
        Assert.Single(await store.ListHeldAsync(Due(now + TimeSpan.FromMinutes(6)), ct));

        Assert.Equal(2, await store.RecordAttemptAsync(id, now + TimeSpan.FromMinutes(6), ct));
        Assert.Empty(await store.ListHeldAsync(Due(now + TimeSpan.FromMinutes(6 + 9)), ct));
        Assert.Single(await store.ListHeldAsync(Due(now + TimeSpan.FromMinutes(6 + 11)), ct));

        // At the cap the row is never listed again, however late, and it is counted as exhausted.
        Assert.Empty(await store.ListHeldAsync(Due(now + TimeSpan.FromDays(30), maxAttempts: 2), ct));
        var stats = await store.HeldStatsAsync(2, ct);
        Assert.Equal(1, stats.Total);
        Assert.Equal(1, stats.Exhausted);
        Assert.NotNull(stats.OldestReceivedAt);
        Assert.Equal(0, (await store.HeldStatsAsync(3, ct)).Exhausted);
    }

    [Fact]
    public async Task A_delivered_row_is_not_counted_listed_or_attempted_again()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var db = await OpenAsync(ct);
        var mailbox = await AddMailboxAsync(db.DataSource, "ada", ct);
        var store = new PgMailDeliveryStore(db.DataSource, new TestSealer());
        var now = DateTimeOffset.UtcNow;
        var id = (await store.StoreInboundAsync(HeldMail(mailbox, "<a@x.test>", now - TimeSpan.FromHours(2)), ct)).MessageId;

        await store.SetStateAsync(id, StoredMailState.Delivered, Guid.NewGuid(), ct);

        Assert.Empty(await store.ListHeldAsync(Due(now), ct));
        Assert.Equal(0, await store.RecordAttemptAsync(id, now, ct));
        Assert.Equal(new HeldMailStats(0, 0, null), await store.HeldStatsAsync(5, ct));
    }

    [Fact]
    public async Task Without_a_sealer_the_raw_bytes_are_not_readable()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var db = await OpenAsync(ct);
        var mailbox = await AddMailboxAsync(db.DataSource, "ada", ct);
        var id = (await new PgMailDeliveryStore(db.DataSource, new TestSealer()).StoreInboundAsync(HeldMail(mailbox, "<a@x.test>", DateTimeOffset.UtcNow), ct)).MessageId;

        Assert.Null(await new PgMailDeliveryStore(db.DataSource).ReadRawAsync(id, ct));
        Assert.Null(await new PgMailDeliveryStore(db.DataSource, new TestSealer()).ReadRawAsync(Guid.NewGuid(), ct));
    }

    [Fact]
    public async Task The_sweeper_delivers_a_row_left_held_by_a_crash_against_the_real_store_and_a_second_pass_does_nothing()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var db = await OpenAsync(ct);
        var mailbox = await AddMailboxAsync(db.DataSource, "ada", ct);
        var sealer = new TestSealer();
        var store = new PgMailDeliveryStore(db.DataSource, sealer);
        var received = DateTimeOffset.UtcNow - TimeSpan.FromHours(1);
        var id = (await store.StoreInboundAsync(HeldMail(mailbox, "<crash@x.test>", received), ct)).MessageId;
        var posts = new List<InboxMailNotice>();
        var route = new MailInboxRoute(Guid.NewGuid(), Guid.NewGuid());
        var state = new HeldMailSweepState();
        var sweeper = new HeldMailSweeper(
            store, new SampleParser(), new Router(route), new Triage(() => true), new Poster(posts), null, state, TimeProvider.System, NullLogger<HeldMailSweeper>.Instance);

        var first = await sweeper.SweepAsync(ct);
        var second = await sweeper.SweepAsync(ct);

        Assert.Equal(1, first.Delivered);
        Assert.Equal(0, second.Examined);
        Assert.Single(posts);
        Assert.Equal(id, posts[0].MailMessageId);
        await using var cmd = db.DataSource.CreateCommand("SELECT state, gc_message_id IS NOT NULL, triage_attempts FROM mail_message WHERE id = $1");
        cmd.Parameters.Add(new NpgsqlParameter<Guid> { TypedValue = id });
        await using var row = await cmd.ExecuteReaderAsync(ct);
        Assert.True(await row.ReadAsync(ct));
        Assert.Equal("delivered", row.GetString(0));
        Assert.True(row.GetBoolean(1));
        Assert.Equal(1, row.GetInt32(2));
    }

    private sealed class SampleParser : IMailParser
    {
        public ParsedMail Parse(ReadOnlyMemory<byte> raw) => new(
            "<crash@x.test>", "carol@sender.example", "s", "b", null, [], false, 1, 1, new Dictionary<string, string>());
    }

    private sealed class Pipeline(InboundResult next) : PipelineSink
    {
        public InboundResult Next { get; set; } = next;

        public Task<InboundResult> AcceptAsync(RawMail raw, CancellationToken ct) => Task.FromResult(Next);
    }

    private sealed class Router(MailInboxRoute route) : IMailInboxRouter
    {
        public Task<MailInboxRoute?> ResolveAsync(DeliveryMailbox mailbox, CancellationToken ct) => Task.FromResult<MailInboxRoute?>(route);
    }

    private sealed class Triage(Func<bool> accept) : IMailTriage
    {
        public Task<HandoverIntakeResult> TriageAsync(Guid agentId, Guid messageRef, ParsedMail mail, CancellationToken ct) =>
            Task.FromResult<HandoverIntakeResult>(new HandoverIntakeResult.Stored(Guid.NewGuid(), accept() ? HandoverStatus.Accepted : HandoverStatus.Quarantined, ImmutableArray<Guid>.Empty));
    }

    private sealed class Poster(List<InboxMailNotice> posts) : IInboxMailPoster
    {
        public Task<Guid> PostAsync(InboxMailNotice notice, CancellationToken ct)
        {
            posts.Add(notice);
            return Task.FromResult(Guid.NewGuid());
        }
    }
}
