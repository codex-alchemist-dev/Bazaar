using Bazaar.Server.Mail;
using Bazaar.Server.Mail.Delivery;
using Bazaar.Server.Security.Audit;
using Bazaar.Server.StatusIncidents.Abstractions;
using Bazaar.Server.StatusIncidents.Subscribers;
using Cdax.Core;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;

namespace Bazaar.Server.StatusIncidents.Subscribers.Tests;

public sealed class SubscriberTests
{
    private static readonly CancellationToken _ct = CancellationToken.None;
    private static readonly DateTimeOffset _now = new(2026, 11, 30, 12, 0, 0, TimeSpan.Zero);
    private static readonly Principal _op = Principal.User("operator");

    private sealed class MemStore : ISubscriberStore
    {
        public List<Subscriber> Items { get; } = [];

        public HashSet<string> Delivered { get; } = [];

        public ValueTask<IReadOnlyList<Subscriber>> ListAsync(CancellationToken ct) => ValueTask.FromResult<IReadOnlyList<Subscriber>>([.. Items]);

        public ValueTask<bool> AddAsync(Subscriber subscriber, CancellationToken ct)
        {
            if (Items.Any(s => s.Address == subscriber.Address))
            {
                return ValueTask.FromResult(false);
            }

            Items.Add(subscriber);
            return ValueTask.FromResult(true);
        }

        public ValueTask<bool> RemoveAsync(string address, CancellationToken ct) =>
            ValueTask.FromResult(Items.RemoveAll(s => s.Address == address) > 0);

        public ValueTask<bool> HasDeliveredAsync(string deliveryKey, CancellationToken ct) => ValueTask.FromResult(Delivered.Contains(deliveryKey));

        public ValueTask RecordDeliveredAsync(string deliveryKey, DateTimeOffset at, CancellationToken ct)
        {
            Delivered.Add(deliveryKey);
            return ValueTask.CompletedTask;
        }
    }

    private sealed class FakeAudit : IAuditLog
    {
        public List<AuditEntry> Entries { get; } = [];

        public bool Fail { get; set; }

        public Task AppendAsync(AuditEntry e, CancellationToken ct = default)
        {
            if (Fail)
            {
                throw new InvalidOperationException("audit down");
            }

            Entries.Add(e);
            return Task.CompletedTask;
        }
    }

    private sealed class Caps(bool grant) : IStatusCapabilityChecker
    {
        public ValueTask<bool> HasAsync(Principal actor, string capability, CancellationToken ct) =>
            ValueTask.FromResult(grant && capability == StatusCapabilities.Settings);
    }

    private sealed class Linter(bool pass) : IPublicTextLinter
    {
        public ValueTask<LintResult> LintAsync(string text, CancellationToken ct) =>
            ValueTask.FromResult(pass ? LintResult.Ok : new LintResult(false, [new LintViolation(LintRules.HostName)]));
    }

    private sealed class Sender(SubscriberSendOutcome outcome = SubscriberSendOutcome.Sent) : ISubscriberMailSender
    {
        public List<SubscriberMessage> Sent { get; } = [];

        public ValueTask<SubscriberSendOutcome> SendAsync(SubscriberMessage message, CancellationToken ct)
        {
            Sent.Add(message);
            return ValueTask.FromResult(outcome);
        }
    }

    private sealed class Opts(bool enabled = true) : IStatusOptionsProvider
    {
        public StatusIncidentsOptions Current { get; } = new() { Enabled = enabled };
    }

    private static SubscriberList List(MemStore store, FakeAudit audit, bool grant = true) =>
        new(store, audit, new FakeTimeProvider(_now), new Caps(grant));

    [Fact]
    public void Manifest_is_optional_and_depends_on_status_incidents_with_email_soft()
    {
        var m = SubscribersComponent.ManifestDefinition;

        Assert.Equal("status-incidents-subscribers", m.Id);
        Assert.False(m.EnabledByDefault);
        Assert.Equal(["status-incidents"], m.DependsOn);
        Assert.Equal(["email", "mail-delivery"], m.SoftDependsOn);
    }

    [Fact]
    public void An_unbound_store_throws_and_the_default_sender_is_unavailable()
    {
        var services = new ServiceCollection();
        new SubscribersComponent().AddServices(services, new ConfigurationBuilder().Build());
        using var sp = services.BuildServiceProvider();

        Assert.Throws<InvalidOperationException>(() => sp.GetRequiredService<ISubscriberStore>());
        Assert.IsType<UnavailableSubscriberMailSender>(sp.GetRequiredService<ISubscriberMailSender>());
    }

    [Fact]
    public async Task The_operator_adds_an_address_with_a_consent_note_and_it_is_audited_by_hash()
    {
        var store = new MemStore();
        var audit = new FakeAudit();

        var outcome = await List(store, audit).AddAsync("Reader@Example.ORG", "asked by letter", _op, _ct);

        Assert.Equal(SubscriberOutcome.Ok, outcome);
        var s = Assert.Single(store.Items);
        Assert.Equal("reader@example.org", s.Address);
        Assert.Equal(_op, s.AddedBy);
        var entry = Assert.Single(audit.Entries);
        Assert.Equal("status.subscriber.add", entry.Kind);
        Assert.Equal("user:operator", entry.Actor);
        Assert.DoesNotContain("reader", entry.Payload, StringComparison.OrdinalIgnoreCase);
    }

    [Theory]
    [InlineData("user")]
    [InlineData("agent")]
    [InlineData("service")]
    [InlineData("system")]
    public async Task Only_a_human_user_with_the_capability_may_change_the_list(string kind)
    {
        var store = new MemStore();
        var actor = Principal.Create(Enum.Parse<PrincipalKind>(kind, ignoreCase: true), "x");

        var denied = await List(store, new FakeAudit(), grant: kind != "user" ? true : false).AddAsync("a@b.example", "note", actor, _ct);

        Assert.Equal(SubscriberOutcome.Denied, denied);
        Assert.Empty(store.Items);
    }

    [Fact]
    public async Task With_no_capability_binding_nobody_may_change_or_read_the_list()
    {
        var store = new MemStore();
        var list = new SubscriberList(store, new FakeAudit(), new FakeTimeProvider(_now));

        Assert.Equal(SubscriberOutcome.Denied, await list.AddAsync("a@b.example", "note", _op, _ct));
        Assert.Null(await list.ListAsync(_op, _ct));
    }

    [Theory]
    [InlineData("")]
    [InlineData("no-at-sign")]
    [InlineData("a@b")]
    [InlineData("a@@b.example")]
    [InlineData("a b@c.example")]
    [InlineData("a@b.example, c@d.example")]
    [InlineData("a@b.example\r\nBcc: x@y.example")]
    [InlineData("<a@b.example>")]
    [InlineData("a@.example")]
    [InlineData("a@b..example")]
    public async Task Addresses_that_could_inject_a_header_or_a_second_recipient_are_invalid(string address)
    {
        var store = new MemStore();

        Assert.Equal(SubscriberOutcome.Invalid, await List(store, new FakeAudit()).AddAsync(address, "note", _op, _ct));
        Assert.Empty(store.Items);
    }

    [Fact]
    public async Task A_consent_note_is_required_and_a_duplicate_is_reported()
    {
        var store = new MemStore();
        var list = List(store, new FakeAudit());

        Assert.Equal(SubscriberOutcome.Invalid, await list.AddAsync("a@b.example", "  ", _op, _ct));
        Assert.Equal(SubscriberOutcome.Ok, await list.AddAsync("a@b.example", "note", _op, _ct));
        Assert.Equal(SubscriberOutcome.Duplicate, await list.AddAsync("A@B.example", "note", _op, _ct));
    }

    [Fact]
    public async Task A_failed_audit_append_refuses_the_change()
    {
        var store = new MemStore();

        await Assert.ThrowsAsync<InvalidOperationException>(async () =>
            await List(store, new FakeAudit { Fail = true }).AddAsync("a@b.example", "note", _op, _ct));

        Assert.Empty(store.Items);
    }

    [Fact]
    public async Task Remove_audits_and_reports_unknown_addresses()
    {
        var store = new MemStore();
        var audit = new FakeAudit();
        var list = List(store, audit);
        _ = await list.AddAsync("a@b.example", "note", _op, _ct);

        Assert.Equal(SubscriberOutcome.Ok, await list.RemoveAsync("a@b.example", _op, _ct));
        Assert.Equal(SubscriberOutcome.NotFound, await list.RemoveAsync("a@b.example", _op, _ct));
        Assert.Contains(audit.Entries, e => e.Kind == "status.subscriber.remove");
    }

    private sealed record Rig(
        MemStore Store, InMemoryStatusIncidentStore Incidents, Sender Sender, FakeAudit Audit, SubscriberNotifier Notifier, Guid IncidentId);

    private static async Task<Rig> NotifierRigAsync(
        bool enabled = true, bool lint = true, SubscriberSendOutcome outcome = SubscriberSendOutcome.Sent, UpdateState state = UpdateState.Published,
        DateTimeOffset? publishedAt = null, bool useLinter = true)
    {
        var store = new MemStore();
        store.Items.Add(new Subscriber("a@b.example", "note", _op, _now));
        store.Items.Add(new Subscriber("c@d.example", "note", _op, _now));
        var incidents = new InMemoryStatusIncidentStore();
        var id = Guid.NewGuid();
        await incidents.SaveIncidentAsync(
            new StatusIncident(id, "Service disruption", IncidentPhase.Investigating, IncidentImpact.Minor, IncidentState.Published,
                IncidentOrigin.User, null, _op, _now, publishedAt ?? _now, null, ["core-service"]), _ct);
        await incidents.AppendUpdateAsync(
            new IncidentUpdate(id, 1, 1, IncidentPhase.Investigating, "We are investigating a problem.", state, _op, _now, "hash"), _ct);
        var sender = new Sender(outcome);
        var audit = new FakeAudit();
        var notifier = new SubscriberNotifier(store, incidents, sender, audit, new Opts(enabled), new FakeTimeProvider(_now), useLinter ? new Linter(lint) : null);
        return new Rig(store, incidents, sender, audit, notifier, id);
    }

    [Fact]
    public async Task A_published_update_is_mailed_once_to_every_subscriber_and_audited()
    {
        var rig = await NotifierRigAsync();

        Assert.Equal(2, await rig.Notifier.NotifyAsync(_ct));
        Assert.Equal(0, await rig.Notifier.NotifyAsync(_ct));

        Assert.Equal(2, rig.Sender.Sent.Count);
        Assert.Equal(["a@b.example", "c@d.example"], rig.Sender.Sent.Select(m => m.To).Order());
        Assert.All(rig.Sender.Sent, m =>
        {
            Assert.Contains("We are investigating a problem.", m.TextBody, StringComparison.Ordinal);
            Assert.DoesNotContain("@", m.TextBody, StringComparison.Ordinal);
        });
        Assert.Equal(2, rig.Audit.Entries.Count(e => e.Kind == "status.subscriber.notify" && e.Actor == "system:status-subscribers"));
    }

    [Theory]
    [InlineData(UpdateState.Draft)]
    [InlineData(UpdateState.Redacted)]
    public async Task Unpublished_and_redacted_updates_are_never_mailed(UpdateState state)
    {
        var rig = await NotifierRigAsync(state: state);

        Assert.Equal(0, await rig.Notifier.NotifyAsync(_ct));
        Assert.Empty(rig.Sender.Sent);
    }

    [Fact]
    public async Task A_disabled_module_a_missing_linter_or_a_lint_block_sends_nothing()
    {
        Assert.Empty((await Run(await NotifierRigAsync(enabled: false))).Sender.Sent);
        Assert.Empty((await Run(await NotifierRigAsync(useLinter: false))).Sender.Sent);
        Assert.Empty((await Run(await NotifierRigAsync(lint: false))).Sender.Sent);

        static async Task<Rig> Run(Rig rig)
        {
            _ = await rig.Notifier.NotifyAsync(_ct);
            return rig;
        }
    }

    [Fact]
    public async Task An_old_backlog_is_not_mailed_on_first_start()
    {
        var rig = await NotifierRigAsync(publishedAt: _now - SubscriberNotifier.Lookback - TimeSpan.FromMinutes(1));

        Assert.Equal(0, await rig.Notifier.NotifyAsync(_ct));
    }

    [Theory]
    [InlineData(SubscriberSendOutcome.Held)]
    [InlineData(SubscriberSendOutcome.Unavailable)]
    public async Task A_held_or_unavailable_path_stops_the_pass_and_records_nothing(SubscriberSendOutcome outcome)
    {
        var rig = await NotifierRigAsync(outcome: outcome);

        Assert.Equal(0, await rig.Notifier.NotifyAsync(_ct));

        Assert.Single(rig.Sender.Sent);
        Assert.Empty(rig.Store.Delivered);
    }

    [Fact]
    public async Task A_refused_message_is_not_recorded_as_delivered()
    {
        var rig = await NotifierRigAsync(outcome: SubscriberSendOutcome.Refused);

        _ = await rig.Notifier.NotifyAsync(_ct);

        Assert.Empty(rig.Store.Delivered);
    }

    private sealed class FakeGate(OutboundGateOutcome outcome) : IOutboundTierGate
    {
        public Task<OutboundGateOutcome> CheckAsync(OutboundMail mail, CancellationToken ct) => Task.FromResult(outcome);
    }

    private sealed class FakeBackend : IMailBackend
    {
        public List<OutboundMail> Sent { get; } = [];

        public Task<IReadOnlyList<RawMail>> ReceiveAsync(MailboxRef box, CancellationToken ct) => throw new NotSupportedException();

        public Task<SendReceipt> SendAsync(OutboundMail mail, CancellationToken ct)
        {
            Sent.Add(mail);
            return Task.FromResult(new SendReceipt(mail.Key, "id", false));
        }

        public Task<BackendHealth> ProbeAsync(CancellationToken ct) => throw new NotSupportedException();
    }

    private sealed class FakeResolver(IMailBackend? backend) : IOutboundBackendResolver
    {
        public IMailBackend? Resolve(MailboxRef from) => backend;
    }

    private static readonly SubscriberMessage _msg = new("k1", "a@b.example", "Status update: x", "body");

    [Fact]
    public async Task The_mail_path_sends_only_when_the_tier_gate_allows()
    {
        var backend = new FakeBackend();
        var from = MailPathSubscriberSender.ParseFrom("status@operator-domain.example");

        Assert.Equal(SubscriberSendOutcome.Held, await new MailPathSubscriberSender(from, new FakeGate(OutboundGateOutcome.NeedsApproval), new FakeResolver(backend)).SendAsync(_msg, _ct));
        Assert.Equal(SubscriberSendOutcome.Refused, await new MailPathSubscriberSender(from, new FakeGate(OutboundGateOutcome.Refuse), new FakeResolver(backend)).SendAsync(_msg, _ct));
        Assert.Empty(backend.Sent);

        Assert.Equal(SubscriberSendOutcome.Sent, await new MailPathSubscriberSender(from, new FakeGate(OutboundGateOutcome.Allow), new FakeResolver(backend)).SendAsync(_msg, _ct));
        var mail = Assert.Single(backend.Sent);
        Assert.Equal("k1", mail.Key);
        Assert.Equal("status@operator-domain.example", mail.From.Address);
        Assert.Equal(["a@b.example"], mail.To);
    }

    [Fact]
    public async Task The_mail_path_is_unavailable_without_a_sender_mailbox_or_a_back_end()
    {
        var gate = new FakeGate(OutboundGateOutcome.Allow);

        Assert.Equal(SubscriberSendOutcome.Unavailable, await new MailPathSubscriberSender(null, gate, new FakeResolver(new FakeBackend())).SendAsync(_msg, _ct));
        Assert.Equal(SubscriberSendOutcome.Unavailable,
            await new MailPathSubscriberSender(MailPathSubscriberSender.ParseFrom("s@x.example"), gate, new FakeResolver(null)).SendAsync(_msg, _ct));
        Assert.Null(MailPathSubscriberSender.ParseFrom("not an address"));
    }

    [Fact]
    public void Registration_uses_the_mail_path_only_when_bound_and_a_mailbox_is_configured()
    {
        var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            [MailPathSubscriberSender.FromAddressKey] = "status@operator-domain.example",
        }).Build();
        var services = new ServiceCollection();
        services.AddSingleton<IOutboundTierGate>(new FakeGate(OutboundGateOutcome.Allow));
        services.AddSingleton<IOutboundBackendResolver>(new FakeResolver(new FakeBackend()));
        new SubscribersComponent().AddServices(services, config);
        using var sp = services.BuildServiceProvider();

        Assert.IsType<MailPathSubscriberSender>(sp.GetRequiredService<ISubscriberMailSender>());
    }
}
