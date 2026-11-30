using System.Collections.Immutable;
using System.Text;
using Bazaar.Server.Data.Migrations;
using Bazaar.Server.Mail.BuiltIn;
using Bazaar.Server.Mail.Parsing;
using Bazaar.Server.ReaderSessions;
using Bazaar.Testing.Postgres;
using Cdax.Database;
using Microsoft.Extensions.Logging.Abstractions;
using Npgsql;

namespace Bazaar.Server.Mail.Delivery.Postgres.Tests;

/// <summary>
/// The owner re-queue store against PostgreSQL with the real mail migrations: exhausted held mail and failed outbound mail are listed with
/// metadata only, re-queue only applies in the right state, the sweeper then delivers the held row and the dispatcher sends the outbound one
/// once. The server comes from <c>BAZAAR_TEST_PG</c>.
/// </summary>
public class PgMailRequeueStoreTests
{
    private static readonly string[] _allMigrations = ["0021_mail_core", "0022_mail_quarantine", "0023_mail_imap", "0024_mail_auth_sealed", "0025_mail_triage_attempts", "0026_mail_outbound_durable"];

    private static readonly DateTimeOffset _start = new(2026, 11, 30, 12, 0, 0, TimeSpan.Zero);

    private static readonly MailboxRef _ada = new("bazaar.test", "ada");

    private const string _raw = "From: carol@sender.example\r\nSubject: Hello\r\nMessage-ID: <abc@sender.example>\r\n\r\nthe secret body\r\n";

    private static async Task<PgTestDatabase> OpenAsync(CancellationToken ct)
    {
        Assert.SkipWhen(PgSource.IsUnsupportedHost, "Windows without BAZAAR_TEST_PG: no test PostgreSQL available.");
        return await PgTestDatabase.CreateAsync("mailrequeue", (data, token) => MigrateAsync(data, token), ct);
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

    private static async Task<Guid> AddMailboxAsync(NpgsqlDataSource data, CancellationToken ct)
    {
        await using (var domain = data.CreateCommand("INSERT INTO mail_domain (id, domain, backend_kind, state) VALUES ($1, 'bazaar.test', 'builtin_server', 'active') ON CONFLICT (domain) DO NOTHING"))
        {
            domain.Parameters.Add(new NpgsqlParameter { Value = Guid.NewGuid() });
            await domain.ExecuteNonQueryAsync(ct);
        }

        var id = Guid.NewGuid();
        await using var box = data.CreateCommand("INSERT INTO mail_mailbox (id, domain_id, local_part) SELECT $1, id, 'ada' FROM mail_domain WHERE domain = 'bazaar.test'");
        box.Parameters.Add(new NpgsqlParameter { Value = id });
        await box.ExecuteNonQueryAsync(ct);
        return id;
    }

    private static InboundMailToStore HeldMail(Guid mailbox, string key, DateTimeOffset receivedAt) =>
        new(mailbox, key, "carol@sender.example", ["spf=pass"], "{}", Encoding.UTF8.GetBytes(_raw), receivedAt, StoredMailState.Held);

    private static async Task ExhaustAsync(PgMailDeliveryStore store, Guid id, int attempts, DateTimeOffset at, CancellationToken ct)
    {
        for (var i = 0; i < attempts; i++)
        {
            await store.RecordAttemptAsync(id, at, ct);
        }
    }

    private static async Task<(string State, int Attempts, DateTimeOffset? LastAttempt)> HeldRowAsync(NpgsqlDataSource data, Guid id, CancellationToken ct)
    {
        await using var cmd = data.CreateCommand("SELECT state, triage_attempts, triage_last_attempt_at FROM mail_message WHERE id = $1");
        cmd.Parameters.Add(new NpgsqlParameter<Guid> { TypedValue = id });
        await using var reader = await cmd.ExecuteReaderAsync(ct);
        Assert.True(await reader.ReadAsync(ct));
        return (reader.GetString(0), reader.GetInt32(1), reader.IsDBNull(2) ? null : reader.GetFieldValue<DateTimeOffset>(2));
    }

    [Fact]
    public async Task Only_exhausted_held_rows_are_listed_with_metadata_and_requeue_resets_them_without_changing_the_state()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var db = await OpenAsync(ct);
        var mailbox = await AddMailboxAsync(db.DataSource, ct);
        var store = new PgMailDeliveryStore(db.DataSource, new TestSealer());
        var requeue = new PgMailRequeueStore(db.DataSource);
        var received = DateTimeOffset.UtcNow - TimeSpan.FromHours(2);
        var exhausted = (await store.StoreInboundAsync(HeldMail(mailbox, "<a@x.test>", received), ct)).MessageId;
        var underCap = (await store.StoreInboundAsync(HeldMail(mailbox, "<b@x.test>", received), ct)).MessageId;
        await ExhaustAsync(store, exhausted, 5, received, ct);
        await ExhaustAsync(store, underCap, 2, received, ct);

        var listed = await requeue.ListExhaustedHeldAsync(5, 50, ct);

        var row = Assert.Single(listed);
        Assert.Equal(exhausted, row.MessageId);
        Assert.Equal(("bazaar.test", "ada", 5), (row.Mailbox.Domain, row.Mailbox.LocalPart, row.Attempts));
        Assert.NotNull(row.LastAttemptAt);

        Assert.Equal(RequeueOutcome.NotEligible, await requeue.RequeueHeldAsync(underCap, 5, ct));
        Assert.Equal(RequeueOutcome.NotFound, await requeue.RequeueHeldAsync(Guid.NewGuid(), 5, ct));
        Assert.Equal(2, (await HeldRowAsync(db.DataSource, underCap, ct)).Attempts);

        Assert.Equal(RequeueOutcome.Requeued, await requeue.RequeueHeldAsync(exhausted, 5, ct));
        var after = await HeldRowAsync(db.DataSource, exhausted, ct);
        Assert.Equal(("held", 0, null), (after.State, after.Attempts, after.LastAttempt));
        Assert.Empty(await requeue.ListExhaustedHeldAsync(5, 50, ct));
        Assert.Equal(RequeueOutcome.NotEligible, await requeue.RequeueHeldAsync(exhausted, 5, ct));
    }

    [Fact]
    public async Task A_delivered_or_received_row_is_not_eligible_for_a_held_requeue()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var db = await OpenAsync(ct);
        var mailbox = await AddMailboxAsync(db.DataSource, ct);
        var store = new PgMailDeliveryStore(db.DataSource, new TestSealer());
        var id = (await store.StoreInboundAsync(HeldMail(mailbox, "<a@x.test>", DateTimeOffset.UtcNow - TimeSpan.FromHours(2)), ct)).MessageId;
        await ExhaustAsync(store, id, 5, DateTimeOffset.UtcNow, ct);
        await store.SetStateAsync(id, StoredMailState.Delivered, null, ct);

        Assert.Equal(RequeueOutcome.NotEligible, await new PgMailRequeueStore(db.DataSource).RequeueHeldAsync(id, 5, ct));
        Assert.Empty(await new PgMailRequeueStore(db.DataSource).ListExhaustedHeldAsync(5, 50, ct));
    }

    [Fact]
    public async Task The_sweeper_delivers_a_requeued_exhausted_row_on_its_next_pass()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var db = await OpenAsync(ct);
        var mailbox = await AddMailboxAsync(db.DataSource, ct);
        var store = new PgMailDeliveryStore(db.DataSource, new TestSealer());
        var id = (await store.StoreInboundAsync(HeldMail(mailbox, "<crash@x.test>", DateTimeOffset.UtcNow - TimeSpan.FromHours(2)), ct)).MessageId;
        await ExhaustAsync(store, id, 5, DateTimeOffset.UtcNow - TimeSpan.FromMinutes(30), ct);
        var posts = new List<InboxMailNotice>();
        var sweeper = new HeldMailSweeper(
            store, new SampleParser(), new FixedRouter(new MailInboxRoute(Guid.NewGuid(), Guid.NewGuid())), new AcceptTriage(), new CapturePoster(posts), null,
            new HeldMailSweepState(), TimeProvider.System, NullLogger<HeldMailSweeper>.Instance);

        var before = await sweeper.SweepAsync(ct);
        Assert.Equal(0, before.Examined);
        Assert.Empty(posts);

        Assert.Equal(RequeueOutcome.Requeued, await new PgMailRequeueStore(db.DataSource).RequeueHeldAsync(id, 5, ct));
        var after = await sweeper.SweepAsync(ct);

        Assert.Equal(1, after.Delivered);
        Assert.Equal(id, Assert.Single(posts).MailMessageId);
        var row = await HeldRowAsync(db.DataSource, id, ct);
        Assert.Equal(("delivered", 1), (row.State, row.Attempts));
    }

    [Fact]
    public async Task A_failed_outbound_row_is_listed_without_content_requeued_and_then_sent_exactly_once()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var db = await OpenAsync(ct);
        var mailbox = await AddMailboxAsync(db.DataSource, ct);
        var clock = new ManualClock(_start);
        var backend = new CountingBackend();
        var outbound = new PgOutboundMailStore(db.DataSource, new TestSealer());
        var dispatcher = new OutboundDispatcher(
            outbound, new StaticGate(OutboundGateOutcome.Allow), new StaticResolver(backend), new SendLedger(), null, clock, NullLogger<OutboundDispatcher>.Instance);
        var queued = await dispatcher.EnqueueAsync(new OutboundMail("k1", _ada, ["friend@outside.example"], "Quarterly secret subject", "the secret outbound body"), ct);
        await outbound.MarkFailedAsync("k1", "attempts_exhausted", ct);
        var requeue = new PgMailRequeueStore(db.DataSource);

        var listed = Assert.Single(await requeue.ListFailedOutboundAsync(50, ct));
        Assert.Equal(queued!.MessageId, listed.MessageId);
        Assert.Equal(("ada", "attempts_exhausted"), (listed.Mailbox.LocalPart, listed.LastError));
        Assert.Equal(OutboundAttemptOutcome.NotClaimed, await dispatcher.AttemptAsync("k1", recheckGate: false, ct));

        Assert.Equal(RequeueOutcome.Requeued, await requeue.RequeueOutboundAsync(queued.MessageId, clock.GetUtcNow(), ct));
        Assert.Empty(await requeue.ListFailedOutboundAsync(50, ct));
        Assert.Equal(OutboundAttemptOutcome.Sent, await dispatcher.AttemptAsync("k1", recheckGate: false, ct));
        Assert.Equal(OutboundAttemptOutcome.NotClaimed, await dispatcher.AttemptAsync("k1", recheckGate: false, ct));

        Assert.Equal(1, backend.Sends);
        Assert.Equal(RequeueOutcome.NotEligible, await requeue.RequeueOutboundAsync(queued.MessageId, clock.GetUtcNow(), ct));
        Assert.Equal(RequeueOutcome.NotFound, await requeue.RequeueOutboundAsync(Guid.NewGuid(), clock.GetUtcNow(), ct));
        Assert.Single(await new PgMailboxReadStore(db.DataSource, new TestSealer()).ListAsync(mailbox, MailFolder.Sent, 10, ct));
    }

    private sealed class SampleParser : IMailParser
    {
        public ParsedMail Parse(ReadOnlyMemory<byte> raw) => new(
            "<crash@x.test>", "carol@sender.example", "s", "b", null, [], false, 1, 1, new Dictionary<string, string>());
    }

    private sealed class FixedRouter(MailInboxRoute route) : IMailInboxRouter
    {
        public Task<MailInboxRoute?> ResolveAsync(DeliveryMailbox mailbox, CancellationToken ct) => Task.FromResult<MailInboxRoute?>(route);
    }

    private sealed class AcceptTriage : IMailTriage
    {
        public Task<HandoverIntakeResult> TriageAsync(Guid agentId, Guid messageRef, ParsedMail mail, CancellationToken ct) =>
            Task.FromResult<HandoverIntakeResult>(new HandoverIntakeResult.Stored(Guid.NewGuid(), HandoverStatus.Accepted, ImmutableArray<Guid>.Empty));
    }

    private sealed class CapturePoster(List<InboxMailNotice> posts) : IInboxMailPoster
    {
        public Task<Guid> PostAsync(InboxMailNotice notice, CancellationToken ct)
        {
            posts.Add(notice);
            return Task.FromResult(Guid.NewGuid());
        }
    }
}
