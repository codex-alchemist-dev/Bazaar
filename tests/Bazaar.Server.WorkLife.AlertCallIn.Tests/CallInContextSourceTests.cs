using Bazaar.Server.Agents;
using Bazaar.Server.Agents.Inbox;
using Bazaar.Server.Agents.Turns;
using Bazaar.Server.Agents.Turns.Context;
using Bazaar.Server.Alerts;

namespace Bazaar.Server.WorkLife.AlertCallIn.Tests;

/// <summary>The inbox text a call-in turn is woken with (docs/design/09, "Red-alert call-in"): which alert, what it allows, and no alert content.</summary>
public sealed class CallInContextSourceTests
{
    private static readonly DateTimeOffset _opened = new(2026, 12, 12, 9, 0, 0, TimeSpan.Zero);

    private sealed class AlertsOnly(params AlertRecord[] records) : IAlertStore
    {
        private readonly Dictionary<Guid, AlertRecord> _byId = records.ToDictionary(r => r.AlertId);

        public ValueTask<AlertRecord?> GetAsync(Guid alertId, CancellationToken ct = default) => ValueTask.FromResult(_byId.GetValueOrDefault(alertId));

        public ValueTask<AlertRecord?> FindOpenByFingerprintAsync(string fingerprint, CancellationToken ct = default) => throw new NotSupportedException();
        public ValueTask SaveAsync(AlertRecord alert, AlertEvent change, CancellationToken ct = default) => throw new NotSupportedException();
        public ValueTask<IReadOnlyList<AlertRecord>> ListLiveAsync(int limit, CancellationToken ct = default) => throw new NotSupportedException();
        public ValueTask<IReadOnlyList<AlertEvent>> ListEventsAsync(Guid alertId, CancellationToken ct = default) => throw new NotSupportedException();
        public ValueTask DeliverAsync(AlertReminderLine line, IReadOnlyList<AlertRecord> alerts, CancellationToken ct = default) => throw new NotSupportedException();
        public ValueTask<AlertRecord> AcknowledgeAsync(Guid alertId, AlertActor actor, CancellationToken ct = default) => throw new NotSupportedException();
        public ValueTask<AlertRecord> SnoozeAsync(Guid alertId, AlertActor actor, DateTimeOffset until, CancellationToken ct = default) => throw new NotSupportedException();
        public ValueTask<AlertRecord> ResolveAsync(Guid alertId, AlertActor actor, CancellationToken ct = default) => throw new NotSupportedException();
    }

    private static AlertRecord Alert(Guid id, string payloadSecret) => new(
        id, "ops-probe", "disk_full", "fp-" + id.ToString("N"), "tier-1", AlertState.Open, "volume:data",
        new Dictionary<string, string> { ["mount"] = payloadSecret }, AlertSourceTrust.Clean, "sysadmin", null,
        _opened, null, null, null, null, null, null, 0, _opened);

    private static TurnContextRequest Request(params InboxItemRef[] refs) =>
        new(Guid.NewGuid(), Guid.NewGuid(), TurnRole.Actor, "inbox", [], InboxRefs: refs);

    [Fact]
    public async Task A_turn_with_no_inbox_refs_gets_no_items()
    {
        var source = new CallInContextSource(new AlertsOnly());

        var items = await source.ReadAsync(new TurnContextRequest(Guid.NewGuid(), Guid.NewGuid(), TurnRole.Actor, "inbox", []), TestContext.Current.CancellationToken);

        Assert.Empty(items);
    }

    [Fact]
    public async Task Only_alert_call_in_refs_with_a_well_formed_alert_id_are_briefed()
    {
        var id = Guid.NewGuid();
        var source = new CallInContextSource(new AlertsOnly(Alert(id, "/srv")));

        var items = await source.ReadAsync(
            Request(
                new InboxItemRef(InboxKind.WrapUp, "alert:" + id.ToString("N"), null, null),
                new InboxItemRef(InboxKind.AlertCallIn, "alert:not-a-guid", null, null),
                new InboxItemRef(InboxKind.AlertCallIn, id.ToString("N"), null, null),
                new InboxItemRef(InboxKind.AlertCallIn, null, null, null),
                new InboxItemRef(InboxKind.AlertCallIn, "alert:" + id.ToString("N"), null, null)),
            TestContext.Current.CancellationToken);

        var item = Assert.Single(items);
        Assert.Equal(id.ToString("D"), item.ItemId);
        Assert.Equal("alert_callin", item.Version);
        Assert.Equal(ContextSection.Inbox, item.Section);
    }

    [Fact]
    public async Task The_text_names_the_alert_and_what_the_call_in_allows_but_not_its_payload()
    {
        var id = Guid.NewGuid();
        var source = new CallInContextSource(new AlertsOnly(Alert(id, "/srv/very-private-mount")));

        var item = Assert.Single(await source.ReadAsync(Request(new InboxItemRef(InboxKind.AlertCallIn, "alert:" + id.ToString("N"), null, null)), TestContext.Current.CancellationToken));

        Assert.Contains(id.ToString("D"), item.Text);
        Assert.Contains("disk_full", item.Text);
        Assert.Contains("ops-probe", item.Text);
        Assert.Contains("volume:data", item.Text);
        Assert.Contains("outside your shift for this alert only", item.Text);
        Assert.Contains("After this turn you rest again", item.Text);
        Assert.DoesNotContain("very-private-mount", item.Text);
    }

    [Fact]
    public async Task A_freehand_call_in_states_the_fact_without_the_how_to()
    {
        var id = Guid.NewGuid();
        var source = new CallInContextSource(new AlertsOnly(Alert(id, "/srv")));

        var item = Assert.Single(await source.ReadAsync(
            Request(new InboxItemRef(InboxKind.AlertCallIn, "alert:" + id.ToString("N"), null, null)) with { Profile = HarnessProfile.Freehand },
            TestContext.Current.CancellationToken));

        Assert.Contains("outside your shift for this alert only", item.Text);
        Assert.DoesNotContain("Look into it", item.Text);
        Assert.DoesNotContain("After this turn you rest again", item.Text);
    }

    [Fact]
    public async Task An_alert_no_longer_on_record_is_still_named_by_id()
    {
        var id = Guid.NewGuid();
        var source = new CallInContextSource(new AlertsOnly());

        var item = Assert.Single(await source.ReadAsync(Request(new InboxItemRef(InboxKind.AlertCallIn, "alert:" + id.ToString("N"), null, null)), TestContext.Current.CancellationToken));

        Assert.Contains($"Red alert {id:D} (no longer on record).", item.Text);
    }
}
