using System.Globalization;
using System.Text.Json;
using Bazaar.Server.Mail.Parsing;
using Cdax.Core;
using Cdax.Kodo.Modules;
using Cdax.Settings;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging.Abstractions;

namespace Bazaar.Server.Mail.Delivery.Tests;

internal sealed class FixedClock(DateTimeOffset now) : TimeProvider
{
    public DateTimeOffset Now { get; set; } = now;

    public override DateTimeOffset GetUtcNow() => Now;
}

internal sealed class FakeParser(Func<ParsedMail>? parse = null) : IMailParser
{
    public ParsedMail Parse(ReadOnlyMemory<byte> raw) => parse is null ? Samples.Parsed() : parse();
}

/// <summary>Serves fixed values by key name and the key's default otherwise.</summary>
internal sealed class FixedSettings(Dictionary<string, object>? values = null) : ISettingStore
{
    private readonly Dictionary<string, object> _values = values ?? [];

    public Task<T> GetAsync<T>(SettingKey<T> key, string scopeId = "", CancellationToken cancellationToken = default) =>
        Task.FromResult(_values.TryGetValue(key.Name, out var value) ? (T)value : key.Default);

    public Task<SettingWriteResult> SetAsync<T>(SettingKey<T> key, T value, SettingActor actor, string scopeId = "", CancellationToken cancellationToken = default) =>
        throw new NotSupportedException();

    public Task<SettingWriteResult> SetJsonAsync(string key, JsonElement value, SettingActor actor, string scopeId = "", CancellationToken cancellationToken = default) =>
        throw new NotSupportedException();
}

/// <summary>A poster that fails until told not to, and, like the real one, answers the same event for the same mail message id.</summary>
internal sealed class FlakyPoster : IInboxMailPoster
{
    private readonly Dictionary<Guid, Guid> _events = [];

    public bool Fail { get; set; } = true;

    public int Calls { get; private set; }

    public int DistinctEvents => _events.Count;

    public Task<Guid> PostAsync(InboxMailNotice notice, CancellationToken ct)
    {
        Calls++;
        if (Fail)
        {
            throw new InvalidOperationException("gc down");
        }

        if (!_events.TryGetValue(notice.MailMessageId, out var id))
        {
            _events[notice.MailMessageId] = id = Guid.NewGuid();
        }

        return Task.FromResult(id);
    }
}

/// <summary>The held-mail sweeper (doc 22, "Mailbox-to-agent map and the held-mail sweeper"): what it retries, when it stops, and what it never does.</summary>
public class SweeperTests
{
    private static readonly MailInboxRoute _route = new(Guid.NewGuid(), Guid.NewGuid());
    private static readonly DateTimeOffset _now = DateTimeOffset.Parse("2026-11-30T11:00:00Z", CultureInfo.InvariantCulture);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private sealed class Rig
    {
        public FakeStore Store { get; } = new();

        public FakeTriage Triage { get; set; } = new(FakeTriage.Accepted);

        public FlakyPoster Poster { get; } = new() { Fail = false };

        public FixedClock Clock { get; } = new(_now);

        public HeldMailSweepState State { get; } = new();

        public MailInboxRoute? Route { get; set; } = _route;

        public Dictionary<string, object> Settings { get; } = [];

        public HeldMailSweeper Sweeper() => new(
            Store, new FakeParser(), new FakeRouter(Route), Triage, Poster, new FixedSettings(Settings), State, Clock, NullLogger<HeldMailSweeper>.Instance);

        public async Task<Guid> HoldAsync(string messageId = "<held@example.test>", DateTimeOffset? receivedAt = null) =>
            (await Store.StoreInboundAsync(
                new InboundMailToStore(Guid.NewGuid(), messageId, "carol@sender.example", ["spf=pass"], "{}", "Subject: x\r\n\r\nbody"u8.ToArray(), receivedAt ?? Samples.Raw().ReceivedAt, StoredMailState.Held),
                CancellationToken.None)).MessageId;
    }

    [Fact]
    public async Task A_held_message_is_read_back_triaged_posted_and_marked_delivered()
    {
        var rig = new Rig();
        var id = await rig.HoldAsync();

        var result = await rig.Sweeper().SweepAsync(Ct);

        Assert.Equal(1, result.Delivered);
        Assert.Equal(StoredMailState.Delivered, rig.Store.States[id].State);
        Assert.NotNull(rig.Store.States[id].Gc);
        Assert.Equal((_route.AgentId, id), Assert.Single(rig.Triage.Calls));
        Assert.Equal(1, rig.Poster.DistinctEvents);
        Assert.Equal(1, rig.Store.Attempts[id]);
    }

    [Fact]
    public async Task A_message_younger_than_the_minimum_age_is_left_alone()
    {
        var rig = new Rig();
        await rig.HoldAsync(receivedAt: _now - TimeSpan.FromMinutes(2));

        var result = await rig.Sweeper().SweepAsync(Ct);

        Assert.Equal(0, result.Examined);
        Assert.Empty(rig.Triage.Calls);
    }

    [Fact]
    public async Task The_minimum_age_is_the_operator_setting()
    {
        var rig = new Rig();
        rig.Settings[DeliverySettings.SweeperMinAgeMinutes.Name] = 1;
        await rig.HoldAsync(receivedAt: _now - TimeSpan.FromMinutes(2));

        Assert.Equal(1, (await rig.Sweeper().SweepAsync(Ct)).Delivered);
    }

    [Fact]
    public async Task A_refusing_reader_leaves_the_message_held_and_posts_nothing()
    {
        var rig = new Rig { Triage = new FakeTriage(FakeTriage.Quarantined) };
        var id = await rig.HoldAsync();

        var result = await rig.Sweeper().SweepAsync(Ct);

        Assert.Equal(1, result.StillHeld);
        Assert.Equal(StoredMailState.Held, rig.Store.States[id].State);
        Assert.Equal(0, rig.Poster.Calls);
    }

    [Fact]
    public async Task A_failing_post_leaves_it_held_and_the_retry_after_the_backoff_posts_exactly_one_event()
    {
        var rig = new Rig();
        rig.Poster.Fail = true;
        var id = await rig.HoldAsync();

        await rig.Sweeper().SweepAsync(Ct);
        Assert.Equal(StoredMailState.Held, rig.Store.States[id].State);

        // Inside the backoff (5 minutes after the first attempt) nothing is retried.
        rig.Clock.Now = _now + TimeSpan.FromMinutes(4);
        rig.Poster.Fail = false;
        Assert.Equal(0, (await rig.Sweeper().SweepAsync(Ct)).Examined);

        rig.Clock.Now = _now + TimeSpan.FromMinutes(6);
        var result = await rig.Sweeper().SweepAsync(Ct);

        Assert.Equal(1, result.Delivered);
        Assert.Equal(StoredMailState.Delivered, rig.Store.States[id].State);
        Assert.Equal(1, rig.Poster.DistinctEvents);

        // Delivered mail is not picked up again.
        rig.Clock.Now = _now + TimeSpan.FromHours(3);
        Assert.Equal(0, (await rig.Sweeper().SweepAsync(Ct)).Examined);
        Assert.Equal(2, rig.Poster.Calls);
    }

    [Fact]
    public async Task The_backoff_doubles_with_every_attempt()
    {
        var rig = new Rig { Triage = new FakeTriage(FakeTriage.Quarantined) };
        await rig.HoldAsync();

        await rig.Sweeper().SweepAsync(Ct);
        rig.Clock.Now = _now + TimeSpan.FromMinutes(6);
        Assert.Equal(1, (await rig.Sweeper().SweepAsync(Ct)).Examined);

        // Two attempts so far: the wait is 5 * 2^1 = 10 minutes from the second attempt.
        rig.Clock.Now = _now + TimeSpan.FromMinutes(6 + 9);
        Assert.Equal(0, (await rig.Sweeper().SweepAsync(Ct)).Examined);
        rig.Clock.Now = _now + TimeSpan.FromMinutes(6 + 11);
        Assert.Equal(1, (await rig.Sweeper().SweepAsync(Ct)).Examined);
    }

    [Fact]
    public async Task After_the_cap_the_message_stays_held_is_never_retried_again_and_health_says_so()
    {
        var rig = new Rig { Triage = new FakeTriage(FakeTriage.Quarantined) };
        rig.Settings[DeliverySettings.SweeperMaxAttempts.Name] = 2;
        var id = await rig.HoldAsync();

        await rig.Sweeper().SweepAsync(Ct);
        rig.Clock.Now = _now + TimeSpan.FromHours(1);
        var last = await rig.Sweeper().SweepAsync(Ct);
        rig.Clock.Now = _now + TimeSpan.FromDays(30);
        var after = await rig.Sweeper().SweepAsync(Ct);

        Assert.Equal(1, last.Exhausted);
        Assert.Equal(0, after.Examined);
        Assert.Equal(2, rig.Triage.Calls.Count);
        Assert.Equal(StoredMailState.Held, rig.Store.States[id].State);

        var ready = await new MailDeliveryHealth(new FakeInnerHealth(), rig.State, rig.Clock).ReadinessAsync(Ct);
        Assert.Equal(HealthStatus.Warn, ready.Status);
        Assert.Equal("1", ready.Facts!["held_exhausted"]);
        Assert.Equal("1", ready.Facts["held_total"]);
    }

    [Fact]
    public async Task A_pass_takes_at_most_the_batch_size_oldest_first()
    {
        var rig = new Rig();
        rig.Settings[DeliverySettings.SweeperBatchSize.Name] = 2;
        var first = await rig.HoldAsync("<a@x.test>", _now - TimeSpan.FromHours(3));
        var second = await rig.HoldAsync("<b@x.test>", _now - TimeSpan.FromHours(2));
        var third = await rig.HoldAsync("<c@x.test>", _now - TimeSpan.FromHours(1));

        var result = await rig.Sweeper().SweepAsync(Ct);

        Assert.Equal(2, result.Examined);
        Assert.Equal(StoredMailState.Delivered, rig.Store.States[first].State);
        Assert.Equal(StoredMailState.Delivered, rig.Store.States[second].State);
        Assert.Equal(StoredMailState.Held, rig.Store.States[third].State);
    }

    [Fact]
    public async Task A_message_with_no_route_stays_held_without_calling_the_reader()
    {
        var rig = new Rig { Route = null };
        var id = await rig.HoldAsync();

        var result = await rig.Sweeper().SweepAsync(Ct);

        Assert.Equal(1, result.StillHeld);
        Assert.Empty(rig.Triage.Calls);
        Assert.Equal(StoredMailState.Held, rig.Store.States[id].State);
    }

    [Fact]
    public async Task A_body_that_cannot_be_opened_stays_held_and_one_bad_message_does_not_stop_the_batch()
    {
        var rig = new Rig();
        var bad = await rig.HoldAsync("<bad@x.test>", _now - TimeSpan.FromHours(2));
        var good = await rig.HoldAsync("<good@x.test>", _now - TimeSpan.FromHours(1));
        rig.Store.Unreadable.Add(bad);

        var result = await rig.Sweeper().SweepAsync(Ct);

        Assert.Equal(1, result.Delivered);
        Assert.Equal(StoredMailState.Held, rig.Store.States[bad].State);
        Assert.Equal(StoredMailState.Delivered, rig.Store.States[good].State);
    }

    [Fact]
    public async Task A_parser_failure_is_a_failed_attempt_not_a_crash()
    {
        var rig = new Rig();
        var id = await rig.HoldAsync();
        var sweeper = new HeldMailSweeper(
            rig.Store, new FakeParser(() => throw new InvalidOperationException("too big")), new FakeRouter(_route), rig.Triage, rig.Poster, null, rig.State, rig.Clock, NullLogger<HeldMailSweeper>.Instance);

        var result = await sweeper.SweepAsync(Ct);

        Assert.Equal(1, result.StillHeld);
        Assert.Equal(StoredMailState.Held, rig.Store.States[id].State);
        Assert.Equal(1, rig.Store.Attempts[id]);
    }

    [Fact]
    public async Task A_store_that_cannot_list_fails_soft_and_health_warns()
    {
        var rig = new Rig();
        rig.Store.FailOnList = true;

        var result = await rig.Sweeper().SweepAsync(Ct);

        Assert.Equal(0, result.Examined);
        var ready = await new MailDeliveryHealth(new FakeInnerHealth(), rig.State, rig.Clock).ReadinessAsync(Ct);
        Assert.Equal(HealthStatus.Warn, ready.Status);
    }

    [Fact]
    public async Task Health_is_clean_when_nothing_is_exhausted()
    {
        var rig = new Rig();
        await rig.HoldAsync();
        await rig.Sweeper().SweepAsync(Ct);

        var ready = await new MailDeliveryHealth(new FakeInnerHealth(), rig.State, rig.Clock).ReadinessAsync(Ct);

        Assert.Equal(HealthStatus.Pass, ready.Status);
        Assert.Equal("0", ready.Facts!["held_exhausted"]);
    }

    [Fact]
    public async Task The_hosted_service_runs_a_pass_and_stops_on_cancellation()
    {
        var rig = new Rig();
        var id = await rig.HoldAsync();
        var sweeper = rig.Sweeper();
        using var service = new HeldMailSweeperService(() => sweeper, TimeProvider.System, NullLogger<HeldMailSweeperService>.Instance);

        await service.StartAsync(Ct);
        var deadline = DateTime.UtcNow.AddSeconds(10);
        while (rig.Store.States[id].State != StoredMailState.Delivered && DateTime.UtcNow < deadline)
        {
            await Task.Delay(20, Ct);
        }

        await service.StopAsync(Ct);
        Assert.Equal(StoredMailState.Delivered, rig.Store.States[id].State);
    }

    [Fact]
    public async Task The_hosted_service_idles_when_the_route_is_not_composed()
    {
        using var service = new HeldMailSweeperService(() => null, TimeProvider.System, NullLogger<HeldMailSweeperService>.Instance);

        await service.StartAsync(Ct);
        await service.StopAsync(Ct);
    }

    [Fact]
    public async Task The_inbox_poster_uses_the_mail_message_id_as_its_idempotency_key_so_a_repeat_adds_no_event()
    {
        var writer = new FakeLogWriter();
        var poster = new GcInboxMailPoster(writer);
        var notice = new InboxMailNotice(_route, Guid.NewGuid(), "sender.example", _now, ["spf=pass"]);

        await poster.PostAsync(notice, Ct);
        await poster.PostAsync(notice, Ct);

        Assert.Equal(2, writer.Requests.Count);
        Assert.Equal(writer.Requests[0].ClientMsgId, writer.Requests[1].ClientMsgId);
        Assert.Equal("mail:" + notice.MailMessageId.ToString("N"), writer.Requests[0].ClientMsgId);
    }

    [Fact]
    public void The_component_registers_its_settings_and_the_composition_adds_the_hosted_sweeper()
    {
        var services = new ServiceCollection();
        new MailDeliveryComponent().AddServices(services, new ConfigurationBuilder().Build());
        services.AddBazaarMailDelivery();

        Assert.Contains(services, d => d.ServiceType == typeof(ISettingContribution) && d.ImplementationType == typeof(DeliverySettingContribution));
        Assert.Contains(services, d => d.ServiceType == typeof(IHostedService));
    }

    private sealed class FakeInnerHealth : IModuleHealth
    {
        public string ModuleId => "mail-delivery";

        public IReadOnlyList<DependencyDeclaration> Dependencies => [];

        public ValueTask<HealthResult> LivenessAsync(CancellationToken ct) => ValueTask.FromResult(HealthResult.Pass());

        public ValueTask<HealthResult> ReadinessAsync(CancellationToken ct) => ValueTask.FromResult(HealthResult.Pass());

        public ValueTask<SelfTestResult> SelfTestAsync(SelfTestScope scope, CancellationToken ct) =>
            ValueTask.FromResult(SelfTestResult.NotImplemented("test"));
    }
}
