using System.Text;
using Bazaar.Server.ColumnSeal;
using Bazaar.Server.Data.Migrations;
using Bazaar.Server.Mail.BuiltIn;
using Bazaar.Testing.Postgres;
using Cdax.Database;
using Microsoft.Extensions.Logging.Abstractions;
using Npgsql;

namespace Bazaar.Server.Mail.Delivery.Postgres.Tests;

internal sealed class ManualClock(DateTimeOffset start) : TimeProvider
{
    private DateTimeOffset _now = start;

    public override DateTimeOffset GetUtcNow() => _now;

    public void Advance(TimeSpan by) => _now += by;
}

internal sealed class CountingBackend(Func<int, bool>? failOn = null) : IMailBackend
{
    private int _sends;

    public int Sends => Volatile.Read(ref _sends);

    public Task<IReadOnlyList<RawMail>> ReceiveAsync(MailboxRef box, CancellationToken ct) => Task.FromResult<IReadOnlyList<RawMail>>([]);

    public Task<SendReceipt> SendAsync(OutboundMail mail, CancellationToken ct)
    {
        var n = Interlocked.Increment(ref _sends);
        return failOn?.Invoke(n) == true
            ? Task.FromException<SendReceipt>(new InvalidOperationException("smtp down"))
            : Task.FromResult(new SendReceipt(mail.Key, "backend-" + n, false));
    }

    public Task<BackendHealth> ProbeAsync(CancellationToken ct) => Task.FromResult(new BackendHealth(true, null));
}

internal sealed class StaticGate(OutboundGateOutcome outcome) : IOutboundTierGate
{
    public OutboundGateOutcome Outcome { get; set; } = outcome;

    public Task<OutboundGateOutcome> CheckAsync(OutboundMail mail, CancellationToken ct) => Task.FromResult(Outcome);
}

internal sealed class StaticResolver(IMailBackend? backend) : IOutboundBackendResolver
{
    public IMailBackend? Resolve(MailboxRef from) => backend;
}

internal sealed class NoBazaarAddresses : IMailboxStore
{
    public Task<BuiltInMailbox?> FindDeliverableAsync(string domain, string localPart, CancellationToken ct) => Task.FromResult<BuiltInMailbox?>(null);

    public Task<bool> IsBazaarAddressAsync(string domain, string localPart, CancellationToken ct) => Task.FromResult(false);
}

/// <summary>
/// The durable outbound store against PostgreSQL with the real mail migrations (mail/0021 to 0026): persist before send, retry after a crash,
/// once-only per key, the Sent copy through the IMAP read store, and sealing at rest. The server comes from <c>BAZAAR_TEST_PG</c>.
/// </summary>
public class PgOutboundMailStoreTests
{
    private static readonly string[] _allMigrations = ["0021_mail_core", "0022_mail_quarantine", "0023_mail_imap", "0024_mail_auth_sealed", "0025_mail_triage_attempts", "0026_mail_outbound_durable"];

    private static readonly DateTimeOffset _start = new(2026, 11, 30, 12, 0, 0, TimeSpan.Zero);

    private static readonly MailboxRef _ada = new("bazaar.test", "ada");

    private static async Task<PgTestDatabase> OpenAsync(CancellationToken ct)
    {
        Assert.SkipWhen(PgSource.IsUnsupportedHost, "Windows without BAZAAR_TEST_PG: no test PostgreSQL available.");
        return await PgTestDatabase.CreateAsync("mailoutbound", (data, token) => MigrateAsync(data, token), ct);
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

    private static OutboundMail Mail(string key = "k1", string subject = "Quarterly secret subject", string text = "the secret outbound body") =>
        new(key, _ada, ["friend@outside.example"], subject, text);

    private static OutboundDispatcher Dispatcher(
        NpgsqlDataSource data, IMailBackend? backend, TimeProvider clock, IOutboundTierGate? gate = null, OutboundOptions? options = null, ISendLedger? ledger = null) =>
        new(new PgOutboundMailStore(data, new TestSealer()), gate ?? new StaticGate(OutboundGateOutcome.Allow), new StaticResolver(backend),
            ledger ?? new SendLedger(), options, clock, NullLogger<OutboundDispatcher>.Instance);

    private static async Task<(string Status, int Attempts, string? LastError, string MessageState)> RowAsync(NpgsqlDataSource data, string key, CancellationToken ct)
    {
        await using var cmd = data.CreateCommand("SELECT o.status, o.attempts, o.last_error, m.state FROM mail_outbound o JOIN mail_message m ON m.id = o.message_id WHERE o.idempotency_key = $1");
        cmd.Parameters.Add(new NpgsqlParameter { Value = key });
        await using var reader = await cmd.ExecuteReaderAsync(ct);
        Assert.True(await reader.ReadAsync(ct));
        return (reader.GetString(0), reader.GetInt32(1), reader.IsDBNull(2) ? null : reader.GetString(2), reader.GetString(3));
    }

    private static async Task<long> CountAsync(NpgsqlDataSource data, string table, CancellationToken ct)
    {
        await using var cmd = data.CreateCommand($"SELECT count(*) FROM {table}");
        return (long)(await cmd.ExecuteScalarAsync(ct))!;
    }

    [Fact]
    public async Task A_message_is_persisted_sealed_and_invisible_to_imap_until_it_is_sent()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var db = await OpenAsync(ct);
        var mailbox = await AddMailboxAsync(db.DataSource, ct);
        var clock = new ManualClock(_start);
        var dispatcher = Dispatcher(db.DataSource, new CountingBackend(), clock);

        var queued = await dispatcher.EnqueueAsync(Mail(), ct);

        Assert.NotNull(queued);
        Assert.False(queued.Duplicate);
        var row = await RowAsync(db.DataSource, "k1", ct);
        Assert.Equal(("pending", 0, null, "queued"), (row.Status, row.Attempts, row.LastError, row.MessageState));
        Assert.Empty(await new PgMailboxReadStore(db.DataSource, new TestSealer()).ListAsync(mailbox, MailFolder.Sent, 10, ct));

        await using var cmd = db.DataSource.CreateCommand("SELECT m.body_ct, o.payload_ct, m.state, m.direction FROM mail_outbound o JOIN mail_message m ON m.id = o.message_id");
        await using var reader = await cmd.ExecuteReaderAsync(ct);
        Assert.True(await reader.ReadAsync(ct));
        var everything = Convert.ToHexString((byte[])reader.GetValue(0)) + Convert.ToHexString((byte[])reader.GetValue(1));
        Assert.DoesNotContain(Convert.ToHexString(Encoding.UTF8.GetBytes("secret")), everything, StringComparison.Ordinal);
        Assert.Equal("outbound", reader.GetString(3));
    }

    [Fact]
    public async Task The_sealed_body_and_payload_open_only_with_their_own_context()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var db = await OpenAsync(ct);
        await AddMailboxAsync(db.DataSource, ct);
        var sealer = new TestSealer();
        var queued = await Dispatcher(db.DataSource, new CountingBackend(), new ManualClock(_start)).EnqueueAsync(Mail(), ct);

        await using var cmd = db.DataSource.CreateCommand("SELECT body_key_id, body_ct, body_nonce FROM mail_message WHERE id = $1");
        cmd.Parameters.Add(new NpgsqlParameter { Value = queued!.MessageId });
        await using var reader = await cmd.ExecuteReaderAsync(ct);
        Assert.True(await reader.ReadAsync(ct));
        var value = new SealedColumnValue((byte[])reader.GetValue(1), (byte[])reader.GetValue(2), reader.GetGuid(0));

        var opened = await sealer.OpenAsync(value, new ColumnSealContext("mail_message", "body", queued.MessageId.ToString("D"), "mail"), ct);
        Assert.Contains("Subject: Quarterly secret subject", Encoding.ASCII.GetString(opened), StringComparison.Ordinal);
        await Assert.ThrowsAsync<ColumnSealException>(async () =>
            await sealer.OpenAsync(value, new ColumnSealContext("mail_message", "body", Guid.NewGuid().ToString("D"), "mail"), ct));
    }

    [Fact]
    public async Task A_sent_message_is_visible_in_the_sent_folder_through_the_imap_read_store()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var db = await OpenAsync(ct);
        var mailbox = await AddMailboxAsync(db.DataSource, ct);
        var backend = new CountingBackend();
        var clock = new ManualClock(_start);
        var dispatcher = Dispatcher(db.DataSource, backend, clock);
        await dispatcher.EnqueueAsync(Mail(text: "hello world, naive cafe é"), ct);

        var outcome = await dispatcher.AttemptAsync("k1", recheckGate: false, ct);

        Assert.Equal(OutboundAttemptOutcome.Sent, outcome);
        var reads = new PgMailboxReadStore(db.DataSource, new TestSealer());
        var summary = Assert.Single(await reads.ListAsync(mailbox, MailFolder.Sent, 10, ct));
        Assert.Equal("ada@bazaar.test", summary.From);
        Assert.Empty(await reads.ListAsync(mailbox, MailFolder.Inbox, 10, ct));
        var raw = Encoding.ASCII.GetString((await reads.ReadAsync(mailbox, MailFolder.Sent, summary.Uid, ct))!);
        Assert.Contains("From: ada@bazaar.test\r\n", raw, StringComparison.Ordinal);
        Assert.Contains("To: friend@outside.example\r\n", raw, StringComparison.Ordinal);
        var body = raw[(raw.IndexOf("\r\n\r\n", StringComparison.Ordinal) + 4)..];
        Assert.Equal("hello world, naive cafe é", Encoding.UTF8.GetString(Convert.FromBase64String(body.Replace("\r\n", string.Empty, StringComparison.Ordinal))));
        var row = await RowAsync(db.DataSource, "k1", ct);
        Assert.Equal(("sent", 1, "sent"), (row.Status, row.Attempts, row.MessageState));
    }

    [Fact]
    public async Task A_duplicate_submission_sends_once_and_writes_one_sent_copy()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var db = await OpenAsync(ct);
        var mailbox = await AddMailboxAsync(db.DataSource, ct);
        var backend = new CountingBackend();
        var dispatcher = Dispatcher(db.DataSource, backend, new ManualClock(_start));
        var sink = new SubmissionDeliverySink(new NoBazaarAddresses(), new StaticGate(OutboundGateOutcome.Allow), new StaticResolver(backend), new SendLedger(),
            NullLogger<SubmissionDeliverySink>.Instance, dispatcher);

        var first = await sink.SubmitAsync(Mail(), ct);
        var again = await sink.SubmitAsync(Mail(text: "different text, same key"), ct);

        Assert.Equal(MailHandOverOutcome.Accepted, first.Outcome);
        Assert.Equal(MailHandOverOutcome.Accepted, again.Outcome);
        Assert.Equal(1, backend.Sends);
        Assert.Equal(1L, await CountAsync(db.DataSource, "mail_outbound", ct));
        Assert.Equal(1L, await CountAsync(db.DataSource, "mail_message", ct));
        Assert.Single(await new PgMailboxReadStore(db.DataSource, new TestSealer()).ListAsync(mailbox, MailFolder.Sent, 10, ct));
    }

    [Fact]
    public async Task Racing_submissions_with_one_key_store_one_row_and_send_once()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var db = await OpenAsync(ct);
        await AddMailboxAsync(db.DataSource, ct);
        var backend = new CountingBackend();
        var ledger = new SendLedger();
        var clock = new ManualClock(_start);

        await Task.WhenAll(Enumerable.Range(0, 8).Select(async _ =>
        {
            var dispatcher = Dispatcher(db.DataSource, backend, clock, ledger: ledger);
            await dispatcher.EnqueueAsync(Mail(), ct);
            await dispatcher.AttemptAsync("k1", recheckGate: false, ct);
        }));

        Assert.Equal(1, backend.Sends);
        Assert.Equal(1L, await CountAsync(db.DataSource, "mail_outbound", ct));
        Assert.Equal(("sent", "sent"), ((await RowAsync(db.DataSource, "k1", ct)).Status, (await RowAsync(db.DataSource, "k1", ct)).MessageState));
    }

    [Fact]
    public async Task A_message_persisted_before_a_crash_is_sent_by_the_worker_of_a_new_process()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var db = await OpenAsync(ct);
        var mailbox = await AddMailboxAsync(db.DataSource, ct);
        var clock = new ManualClock(_start);

        // Process one stores the message and dies before any send (no back end ran, nothing in memory survives).
        await Dispatcher(db.DataSource, new CountingBackend(), clock).EnqueueAsync(Mail(), ct);

        // Process two has a fresh ledger and a fresh dispatcher; its worker finds the row.
        var backend = new CountingBackend();
        var worker = new OutboundRetryWorker(
            new OutboundDispatcherHolder(Dispatcher(db.DataSource, backend, clock)), new OutboundOptions(), new OutboundWorkerState(), clock);
        await worker.RunOnceAsync(ct);

        Assert.Equal(1, backend.Sends);
        Assert.Equal("sent", (await RowAsync(db.DataSource, "k1", ct)).Status);
        Assert.Single(await new PgMailboxReadStore(db.DataSource, new TestSealer()).ListAsync(mailbox, MailFolder.Sent, 10, ct));
    }

    [Fact]
    public async Task A_send_in_flight_when_the_process_died_is_claimed_again_after_its_lease_runs_out()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var db = await OpenAsync(ct);
        await AddMailboxAsync(db.DataSource, ct);
        var clock = new ManualClock(_start);
        await Dispatcher(db.DataSource, new CountingBackend(), clock).EnqueueAsync(Mail(), ct);

        // Process one claims the row and dies mid-send.
        var store = new PgOutboundMailStore(db.DataSource, new TestSealer());
        Assert.NotNull(await store.ClaimAsync("k1", clock.GetUtcNow(), TimeSpan.FromMinutes(5), 8, ct));
        var backend = new CountingBackend();
        var dispatcher = Dispatcher(db.DataSource, backend, clock);

        Assert.Equal(OutboundAttemptOutcome.NotClaimed, await dispatcher.AttemptAsync("k1", recheckGate: true, ct));
        clock.Advance(TimeSpan.FromMinutes(6));
        Assert.Equal(OutboundAttemptOutcome.Sent, await dispatcher.AttemptAsync("k1", recheckGate: true, ct));

        Assert.Equal(1, backend.Sends);
        Assert.Equal(("sent", 2), ((await RowAsync(db.DataSource, "k1", ct)).Status, (await RowAsync(db.DataSource, "k1", ct)).Attempts));
    }

    [Fact]
    public async Task A_failed_send_is_retried_with_backoff_and_given_up_visibly_at_the_cap()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var db = await OpenAsync(ct);
        var mailbox = await AddMailboxAsync(db.DataSource, ct);
        var clock = new ManualClock(_start);
        var backend = new CountingBackend(failOn: _ => true);
        var options = new OutboundOptions { MaxAttempts = 3, BackoffBase = TimeSpan.FromSeconds(30), BackoffMax = TimeSpan.FromMinutes(5) };
        var dispatcher = Dispatcher(db.DataSource, backend, clock, options: options);
        await dispatcher.EnqueueAsync(Mail(), ct);

        Assert.Equal(OutboundAttemptOutcome.Retry, await dispatcher.AttemptAsync("k1", recheckGate: true, ct));
        var first = await RowAsync(db.DataSource, "k1", ct);
        Assert.Equal(("pending", 1, "send_failed", "queued"), (first.Status, first.Attempts, first.LastError, first.MessageState));

        // Not due yet: nothing happens, the backoff holds.
        Assert.Equal(OutboundAttemptOutcome.NotClaimed, await dispatcher.AttemptAsync("k1", recheckGate: true, ct));
        clock.Advance(TimeSpan.FromSeconds(31));
        Assert.Equal(OutboundAttemptOutcome.Retry, await dispatcher.AttemptAsync("k1", recheckGate: true, ct));
        clock.Advance(TimeSpan.FromSeconds(61));
        Assert.Equal(OutboundAttemptOutcome.Failed, await dispatcher.AttemptAsync("k1", recheckGate: true, ct));

        var last = await RowAsync(db.DataSource, "k1", ct);
        Assert.Equal(("failed", 3, "send_failed", "failed"), (last.Status, last.Attempts, last.LastError, last.MessageState));
        Assert.Equal(3, backend.Sends);
        Assert.Empty(await new PgMailboxReadStore(db.DataSource, new TestSealer()).ListAsync(mailbox, MailFolder.Sent, 10, ct));
        Assert.Equal(1, (await new PgOutboundMailStore(db.DataSource, new TestSealer()).CountAsync(ct)).Failed);
    }

    [Fact]
    public async Task A_row_that_used_its_attempts_in_a_crash_is_failed_by_the_sweep_not_dropped()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var db = await OpenAsync(ct);
        await AddMailboxAsync(db.DataSource, ct);
        var clock = new ManualClock(_start);
        var backend = new CountingBackend();
        var options = new OutboundOptions { MaxAttempts = 1 };
        var dispatcher = Dispatcher(db.DataSource, backend, clock, options: options);
        await dispatcher.EnqueueAsync(Mail(), ct);
        var store = new PgOutboundMailStore(db.DataSource, new TestSealer());
        Assert.NotNull(await store.ClaimAsync("k1", clock.GetUtcNow(), TimeSpan.FromMinutes(5), 1, ct));
        clock.Advance(TimeSpan.FromMinutes(6));

        var result = await dispatcher.SweepAsync(ct);

        Assert.Equal(1, result.Failed);
        Assert.Equal(0, backend.Sends);
        Assert.Equal(("failed", "attempts_exhausted"), ((await RowAsync(db.DataSource, "k1", ct)).Status, (await RowAsync(db.DataSource, "k1", ct)).LastError));
    }

    [Fact]
    public async Task The_worker_asks_the_gate_again_and_a_hold_does_not_use_an_attempt()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var db = await OpenAsync(ct);
        await AddMailboxAsync(db.DataSource, ct);
        var clock = new ManualClock(_start);
        var backend = new CountingBackend();
        var gate = new StaticGate(OutboundGateOutcome.NeedsApproval);
        var dispatcher = Dispatcher(db.DataSource, backend, clock, gate);
        await dispatcher.EnqueueAsync(Mail(), ct);

        Assert.Equal(OutboundAttemptOutcome.Held, await dispatcher.AttemptAsync("k1", recheckGate: true, ct));
        var held = await RowAsync(db.DataSource, "k1", ct);
        Assert.Equal(("pending", 0, "needs_approval"), (held.Status, held.Attempts, held.LastError));
        Assert.Equal(0, backend.Sends);

        gate.Outcome = OutboundGateOutcome.Refuse;
        clock.Advance(TimeSpan.FromMinutes(1));
        Assert.Equal(OutboundAttemptOutcome.Failed, await dispatcher.AttemptAsync("k1", recheckGate: true, ct));
        Assert.Equal(("failed", "refused"), ((await RowAsync(db.DataSource, "k1", ct)).Status, (await RowAsync(db.DataSource, "k1", ct)).LastError));
        Assert.Equal(0, backend.Sends);
    }

    [Fact]
    public async Task Marking_sent_twice_writes_the_sent_copy_once_and_keeps_its_uid()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var db = await OpenAsync(ct);
        var mailbox = await AddMailboxAsync(db.DataSource, ct);
        var clock = new ManualClock(_start);
        var store = new PgOutboundMailStore(db.DataSource, new TestSealer());
        var dispatcher = Dispatcher(db.DataSource, new CountingBackend(), clock);
        await dispatcher.EnqueueAsync(Mail(), ct);
        await dispatcher.EnqueueAsync(Mail("k2"), ct);
        Assert.NotNull(await store.ClaimAsync("k1", clock.GetUtcNow(), TimeSpan.FromMinutes(5), 8, ct));
        var reads = new PgMailboxReadStore(db.DataSource, new TestSealer());

        await store.MarkSentAsync("k1", "b1", clock.GetUtcNow(), ct);
        var uid = Assert.Single(await reads.ListAsync(mailbox, MailFolder.Sent, 10, ct)).Uid;
        await store.MarkSentAsync("k1", "b1-again", clock.GetUtcNow(), ct);

        var after = Assert.Single(await reads.ListAsync(mailbox, MailFolder.Sent, 10, ct));
        Assert.Equal(uid, after.Uid);
        var status = await reads.GetStatusAsync(mailbox, MailFolder.Sent, ct);
        Assert.Equal(1, status.Messages);
    }

    [Fact]
    public async Task Sent_uids_rise_in_the_order_mail_was_sent()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var db = await OpenAsync(ct);
        var mailbox = await AddMailboxAsync(db.DataSource, ct);
        var clock = new ManualClock(_start);
        var dispatcher = Dispatcher(db.DataSource, new CountingBackend(), clock);
        await dispatcher.EnqueueAsync(Mail("a"), ct);
        await dispatcher.EnqueueAsync(Mail("b"), ct);

        await dispatcher.AttemptAsync("b", recheckGate: false, ct);
        await dispatcher.AttemptAsync("a", recheckGate: false, ct);

        var list = await new PgMailboxReadStore(db.DataSource, new TestSealer()).ListAsync(mailbox, MailFolder.Sent, 10, ct);
        Assert.Equal(2, list.Count);
        Assert.True(list[0].Uid < list[1].Uid);
    }

    [Fact]
    public async Task Without_a_sealer_nothing_is_stored_and_the_submission_is_deferred()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var db = await OpenAsync(ct);
        await AddMailboxAsync(db.DataSource, ct);
        var backend = new CountingBackend();
        var dispatcher = new OutboundDispatcher(new PgOutboundMailStore(db.DataSource), new StaticGate(OutboundGateOutcome.Allow), new StaticResolver(backend), new SendLedger());
        var sink = new SubmissionDeliverySink(new NoBazaarAddresses(), new StaticGate(OutboundGateOutcome.Allow), new StaticResolver(backend), new SendLedger(),
            NullLogger<SubmissionDeliverySink>.Instance, dispatcher);

        var result = await sink.SubmitAsync(Mail(), ct);

        Assert.Equal(MailHandOverOutcome.TemporaryFailure, result.Outcome);
        Assert.Equal(0, backend.Sends);
        Assert.Equal(0L, await CountAsync(db.DataSource, "mail_message", ct));
    }

    [Fact]
    public async Task A_sender_without_a_mailbox_is_deferred_and_nothing_is_sent()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var db = await OpenAsync(ct);
        var backend = new CountingBackend();
        var dispatcher = Dispatcher(db.DataSource, backend, new ManualClock(_start));
        var sink = new SubmissionDeliverySink(new NoBazaarAddresses(), new StaticGate(OutboundGateOutcome.Allow), new StaticResolver(backend), new SendLedger(),
            NullLogger<SubmissionDeliverySink>.Instance, dispatcher);

        var result = await sink.SubmitAsync(Mail(), ct);

        Assert.Equal(MailHandOverOutcome.TemporaryFailure, result.Outcome);
        Assert.Equal(0, backend.Sends);
    }

    [Fact]
    public async Task The_fail_closed_gate_persists_nothing()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var db = await OpenAsync(ct);
        await AddMailboxAsync(db.DataSource, ct);
        var backend = new CountingBackend();
        var dispatcher = Dispatcher(db.DataSource, backend, new ManualClock(_start));
        var sink = new SubmissionDeliverySink(new NoBazaarAddresses(), new ApprovalRequiredTierGate(), new StaticResolver(backend), new SendLedger(),
            NullLogger<SubmissionDeliverySink>.Instance, dispatcher);

        var result = await sink.SubmitAsync(Mail(), ct);

        Assert.Equal(MailHandOverOutcome.TemporaryFailure, result.Outcome);
        Assert.Equal(0L, await CountAsync(db.DataSource, "mail_outbound", ct));
        Assert.Equal(0, backend.Sends);
    }

    [Fact]
    public async Task A_failed_first_attempt_is_still_accepted_and_the_worker_finishes_it()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var db = await OpenAsync(ct);
        var mailbox = await AddMailboxAsync(db.DataSource, ct);
        var clock = new ManualClock(_start);
        var backend = new CountingBackend(failOn: n => n == 1);
        var dispatcher = Dispatcher(db.DataSource, backend, clock);
        var sink = new SubmissionDeliverySink(new NoBazaarAddresses(), new StaticGate(OutboundGateOutcome.Allow), new StaticResolver(backend), new SendLedger(),
            NullLogger<SubmissionDeliverySink>.Instance, dispatcher);

        var result = await sink.SubmitAsync(Mail(), ct);
        Assert.Equal(MailHandOverOutcome.Accepted, result.Outcome);
        Assert.Equal("pending", (await RowAsync(db.DataSource, "k1", ct)).Status);

        clock.Advance(TimeSpan.FromMinutes(1));
        var swept = await dispatcher.SweepAsync(ct);

        Assert.Equal(1, swept.Sent);
        Assert.Equal(2, backend.Sends);
        Assert.Single(await new PgMailboxReadStore(db.DataSource, new TestSealer()).ListAsync(mailbox, MailFolder.Sent, 10, ct));
    }
}
