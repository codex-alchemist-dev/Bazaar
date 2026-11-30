using Bazaar.Server.Alerts;
using Bazaar.Server.Kodo;
using Cdax.Kodo.Responder;

namespace Bazaar.Server.Kodo.Tests;

public sealed class KodoAlertChannelTests
{
    private sealed class Recording : IAlertPublisher
    {
        public List<AlertPublication> Published { get; } = [];

        public List<(string Fingerprint, string Producer)> Resolved { get; } = [];

        public bool Throw { get; set; }

        public ValueTask<AlertPublishResult?> PublishAsync(AlertPublication publication, CancellationToken ct = default)
        {
            if (Throw)
            {
                throw new InvalidOperationException("down");
            }

            Published.Add(publication);
            return ValueTask.FromResult<AlertPublishResult?>(null);
        }

        public ValueTask ResolveAsync(string fingerprint, string producer, CancellationToken ct = default)
        {
            Resolved.Add((fingerprint, producer));
            return ValueTask.CompletedTask;
        }
    }

    private static AlertDelivery Delivery(AlertSeverity severity, bool resolved = false)
    {
        var ids = new Dictionary<string, string>
        {
            ["alert_id"] = "a-1",
            ["severity"] = severity.ToString().ToLowerInvariant(),
            ["rule"] = "r1",
            ["category"] = "disk",
            ["fingerprint"] = "disk.db",
            ["extra"] = "must-not-travel",
        };
        if (resolved)
        {
            ids["resolved"] = "true";
        }

        return new AlertDelivery("d-1", "a-1", AlertChannelKind.InClient, "owner", severity,
            new AlertPayload("kodo.alert", "a-1", DateTimeOffset.UnixEpoch, ids), default!, 0);
    }

    [Theory]
    [InlineData(AlertSeverity.Info, "green")]
    [InlineData(AlertSeverity.Warning, "yellow")]
    [InlineData(AlertSeverity.Critical, "red")]
    public void Severity_maps_to_a_tier(AlertSeverity severity, string tier) => Assert.Equal(tier, KodoAlertChannel.TierFor(severity));

    [Fact]
    public async Task A_delivery_publishes_an_alert_with_allowed_identifiers_only()
    {
        var alerts = new Recording();
        var outcome = await new KodoAlertChannel(alerts).SendAsync(Delivery(AlertSeverity.Critical), TestContext.Current.CancellationToken);
        Assert.Equal(AlertSendOutcome.Sent, outcome);
        var p = Assert.Single(alerts.Published);
        Assert.Equal("red", p.TierKey);
        Assert.Equal("kodo", p.Producer);
        Assert.Equal("disk.db", p.Fingerprint);
        Assert.Equal("kodo.disk", p.Kind);
        Assert.False(p.PayloadIds.ContainsKey("extra"));
    }

    [Fact]
    public async Task A_resolution_resolves_the_alert()
    {
        var alerts = new Recording();
        await new KodoAlertChannel(alerts).SendAsync(Delivery(AlertSeverity.Info, resolved: true), TestContext.Current.CancellationToken);
        Assert.Empty(alerts.Published);
        Assert.Equal(("disk.db", "kodo"), Assert.Single(alerts.Resolved));
    }

    [Fact]
    public async Task A_failing_publisher_reports_failed_so_kodos_breaker_counts_it()
    {
        var outcome = await new KodoAlertChannel(new Recording { Throw = true }).SendAsync(Delivery(AlertSeverity.Warning), TestContext.Current.CancellationToken);
        Assert.Equal(AlertSendOutcome.Failed, outcome);
    }

    [Fact]
    public async Task Without_the_alert_module_the_channel_is_a_harmless_no_op()
    {
        var outcome = await new KodoAlertChannel(null).SendAsync(Delivery(AlertSeverity.Critical), TestContext.Current.CancellationToken);
        Assert.Equal(AlertSendOutcome.Sent, outcome);
    }
}
