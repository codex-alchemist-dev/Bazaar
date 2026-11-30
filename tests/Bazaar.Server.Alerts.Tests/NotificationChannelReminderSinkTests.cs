using Cdax.Notifications;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Bazaar.Server.Alerts.Tests;

/// <summary>The notification-channel reminder sink (docs/design/96 section 6, docs/design/94).</summary>
public sealed class NotificationChannelReminderSinkTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static readonly DateTimeOffset _t0 = new(2026, 11, 30, 8, 0, 0, TimeSpan.Zero);

    private sealed class TextChannel(string id, bool fail = false) : INotificationChannel
    {
        public ChannelId Id { get; } = new(id);

        public ChannelKind Kind { get; } = new("email");

        public List<NotificationRequest> Sent { get; } = [];

        public Task<DeliveryReceipt> SendAsync(NotificationRequest request, CancellationToken ct)
        {
            if (fail)
            {
                throw new DeliveryFailedException(new DeliveryFailure(request.Key, "down", true, null));
            }

            Sent.Add(request);
            return Task.FromResult(new DeliveryReceipt(request.Key, "m1", false));
        }
    }

    private sealed class WakeOnly(string id) : IWakeChannel
    {
        public ChannelId Id { get; } = new(id);

        public ChannelKind Kind { get; } = new("push");

        public List<WakeRequest> Sent { get; } = [];

        public Task<DeliveryReceipt> WakeAsync(WakeRequest request, CancellationToken ct)
        {
            Sent.Add(request);
            return Task.FromResult(new DeliveryReceipt(request.Key, "w1", false));
        }
    }

    private sealed class Policies(Dictionary<string, string[]> channels, Dictionary<string, string[]>? recipients = null) : IAlertPolicyProvider
    {
        public AlertTierPolicy PolicyFor(string tierKey) =>
            new(null, 0, null, null, null, null, null, false, channels.GetValueOrDefault(tierKey));

        public IReadOnlyList<string> RecipientsFor(string channelId) => recipients?.GetValueOrDefault(channelId) ?? [];
    }

    private static AlertRecord Alert(string tier, string kind = "council.escalation", int count = 1, AlertSourceTrust trust = AlertSourceTrust.Clean) =>
        new(Guid.NewGuid(), "council", kind, Guid.NewGuid().ToString("N"), tier, AlertState.Open, "vote:SECRET-SUBJECT",
            new Dictionary<string, string> { ["gc"] = "PRIVATE-GC" }, trust, "owner", null, _t0, null, null, null, null, null, _t0, count, _t0);

    private static AlertReminderLine Line(params AlertRecord[] a) => new("", a.Select(x => x.AlertId).ToList(), new Dictionary<string, int>(), a.Length > 1);

    [Fact]
    public async Task A_red_reminder_goes_to_each_text_and_wake_channel_of_the_policy_for_each_recipient()
    {
        var mail = new TextChannel("email");
        var push = new WakeOnly("push");
        var registry = new NotificationChannelRegistry();
        registry.Register(mail);
        registry.Register(push);
        var sink = new NotificationChannelReminderSink(registry, new Policies(
            new() { ["red"] = ["in_client", "gc", "push", "email"] },
            new() { ["email"] = ["a@example.com", "b@example.com"], ["push"] = ["tok1"] }));

        var red = Alert("red");
        await sink.DeliverAsync(Line(red), [red], Ct);

        Assert.Equal(["a@example.com", "b@example.com"], mail.Sent.Select(s => s.Recipient));
        Assert.Equal(2, mail.Sent.Select(s => s.Key).Distinct().Count());
        var wake = Assert.Single(push.Sent);
        Assert.Equal("tok1", wake.Recipient);
        Assert.Equal(NotificationChannelReminderSink.WakeKindToken, wake.Kind.Value);
    }

    [Fact]
    public async Task The_text_is_ids_tier_and_kind_only()
    {
        var mail = new TextChannel("email");
        var registry = new NotificationChannelRegistry();
        registry.Register(mail);
        var sink = new NotificationChannelReminderSink(registry, new Policies(new() { ["red"] = ["email"] }, new() { ["email"] = ["a@example.com"] }));

        var red = Alert("red");
        await sink.DeliverAsync(Line(red), [red], Ct);

        var text = Assert.Single(mail.Sent).Text;
        Assert.Contains(red.AlertId.ToString("N"), text, StringComparison.Ordinal);
        Assert.Contains("tier=red", text, StringComparison.Ordinal);
        Assert.Contains("kind=council.escalation", text, StringComparison.Ordinal);
        Assert.DoesNotContain("SECRET-SUBJECT", text, StringComparison.Ordinal);
        Assert.DoesNotContain("PRIVATE-GC", text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_folded_line_is_one_summary_with_counts_and_ids()
    {
        var mail = new TextChannel("email");
        var registry = new NotificationChannelRegistry();
        registry.Register(mail);
        var sink = new NotificationChannelReminderSink(registry, new Policies(new() { ["red"] = ["email"], ["yellow"] = ["email"] }, new() { ["email"] = ["a@example.com"] }));

        var a = Alert("red");
        var b = Alert("yellow");
        var c = Alert("yellow");
        await sink.DeliverAsync(Line(a, b, c), [a, b, c], Ct);

        var text = Assert.Single(mail.Sent).Text;
        Assert.StartsWith("alerts open 3", text, StringComparison.Ordinal);
        Assert.Contains("red=1", text, StringComparison.Ordinal);
        Assert.Contains("yellow=2", text, StringComparison.Ordinal);
        Assert.Contains(a.AlertId.ToString("N"), text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Only_the_alerts_whose_tier_names_the_channel_are_sent_there()
    {
        var mail = new TextChannel("email");
        var registry = new NotificationChannelRegistry();
        registry.Register(mail);
        var sink = new NotificationChannelReminderSink(registry, new Policies(new() { ["red"] = ["email"], ["yellow"] = ["in_client", "gc"] }, new() { ["email"] = ["a@example.com"] }));

        var red = Alert("red");
        var yellow = Alert("yellow");
        await sink.DeliverAsync(Line(red, yellow), [red, yellow], Ct);

        var text = Assert.Single(mail.Sent).Text;
        Assert.Contains(red.AlertId.ToString("N"), text, StringComparison.Ordinal);
        Assert.DoesNotContain(yellow.AlertId.ToString("N"), text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_green_policy_with_only_reserved_channels_sends_nothing()
    {
        var mail = new TextChannel("email");
        var registry = new NotificationChannelRegistry();
        registry.Register(mail);
        var sink = new NotificationChannelReminderSink(registry, new Policies(new() { ["green"] = ["in_client"] }, new() { ["email"] = ["a@example.com"] }));
        var green = Alert("green");
        await sink.DeliverAsync(Line(green), [green], Ct);
        Assert.Empty(mail.Sent);
    }

    [Fact]
    public async Task A_channel_the_registry_lacks_or_with_no_recipient_is_skipped_without_error()
    {
        var mail = new TextChannel("email");
        var registry = new NotificationChannelRegistry();
        registry.Register(mail);
        var noRecipient = new NotificationChannelReminderSink(registry, new Policies(new() { ["red"] = ["email", "ghost"] }, new() { ["ghost"] = ["x"] }));
        var red = Alert("red");
        await noRecipient.DeliverAsync(Line(red), [red], Ct);
        Assert.Empty(mail.Sent);
    }

    [Fact]
    public async Task A_hard_tainted_alert_marks_the_notice_external_and_a_clean_one_does_not()
    {
        var mail = new TextChannel("email");
        var registry = new NotificationChannelRegistry();
        registry.Register(mail);
        var sink = new NotificationChannelReminderSink(registry, new Policies(new() { ["red"] = ["email"] }, new() { ["email"] = ["a@example.com"] }));

        var clean = Alert("red");
        var hard = Alert("red", trust: AlertSourceTrust.Hard);
        await sink.DeliverAsync(Line(clean), [clean], Ct);
        await sink.DeliverAsync(Line(hard), [hard], Ct);

        Assert.False(mail.Sent[0].ExternalSource);
        Assert.True(mail.Sent[1].ExternalSource);
    }

    [Fact]
    public async Task The_same_reminder_twice_sends_once_and_a_later_reminder_sends_again()
    {
        var mail = new TextChannel("email");
        var registry = new NotificationChannelRegistry();
        registry.Register(mail);
        var sink = new NotificationChannelReminderSink(registry, new Policies(new() { ["red"] = ["email"] }, new() { ["email"] = ["a@example.com"] }));

        var red = Alert("red", count: 1);
        await sink.DeliverAsync(Line(red), [red], Ct);
        await sink.DeliverAsync(Line(red), [red], Ct);
        Assert.Single(mail.Sent);

        var later = red with { ReminderCount = 2 };
        await sink.DeliverAsync(Line(later), [later], Ct);
        Assert.Equal(2, mail.Sent.Count);
    }

    [Fact]
    public async Task One_failing_channel_does_not_stop_the_next()
    {
        var bad = new TextChannel("bad", fail: true);
        var good = new TextChannel("good");
        var registry = new NotificationChannelRegistry();
        registry.Register(bad);
        registry.Register(good);
        var sink = new NotificationChannelReminderSink(registry, new Policies(new() { ["red"] = ["bad", "good"] }, new() { ["bad"] = ["x@example.com"], ["good"] = ["y@example.com"] }));

        var red = Alert("red");
        await sink.DeliverAsync(Line(red), [red], Ct);
        Assert.Single(good.Sent);
    }

    [Fact]
    public async Task The_sweep_delivers_a_due_reminder_through_the_registry()
    {
        var mail = new TextChannel("email");
        var registry = new NotificationChannelRegistry();
        registry.Register(mail);
        var tiers = AlertTierRegistry.CreateShipped();
        var policies = new Policies(new() { ["red"] = ["email"] }, new() { ["email"] = ["a@example.com"] });
        var store = new FakeAlertStore();
        var clock = new TestClock(_t0);
        var life = new AlertLifecycle(tiers, k => AlertDefaultPolicies.For(k, tiers), TimeSpan.FromHours(24));
        var svc = new AlertService(life, store, [], clock);
        await svc.PublishAsync(new AlertPublication("p", "k", "f", "red", "s", new Dictionary<string, string>()), Ct);
        var sweep = new AlertReminderSweep(life, store, svc, null, clock, null, [new NotificationChannelReminderSink(registry, policies)], tiers);

        clock.Now = clock.Now.AddMinutes(15);
        await sweep.RunAsync(Ct);

        Assert.Single(mail.Sent);
    }

    [Fact]
    public void Without_a_channel_registry_the_component_composes_a_no_op_reminder_sink()
    {
        var services = new ServiceCollection();
        new AlertsComponent().AddServices(services, new ConfigurationBuilder().Build());
        using var sp = services.BuildServiceProvider();
        Assert.DoesNotContain(sp.GetServices<IAlertReminderSink>(), s => s is NotificationChannelReminderSink);
    }

    [Fact]
    public void With_a_channel_registry_the_component_composes_the_sink()
    {
        var services = new ServiceCollection();
        services.AddSingleton<INotificationChannelRegistry>(new NotificationChannelRegistry());
        new AlertsComponent().AddServices(services, new ConfigurationBuilder().Build());
        using var sp = services.BuildServiceProvider();
        Assert.Single(sp.GetServices<IAlertReminderSink>().OfType<NotificationChannelReminderSink>());
        Assert.NotNull(sp.GetRequiredService<IAlertPolicyProvider>());
    }
}
