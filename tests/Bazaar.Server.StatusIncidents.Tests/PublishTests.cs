using System.Text;
using Bazaar.Server.StatusIncidents.Abstractions;

namespace Bazaar.Server.StatusIncidents.Tests;

/// <summary>Snapshot rendering, staleness, signing, sinks and the heartbeat (doc 77 sections 7, 14 and 18).</summary>
public sealed class PublishTests
{
    private static readonly CancellationToken _ct = CancellationToken.None;

    private static readonly string[] _documented = ["index.html", "status.css", "freshness.js", "status.json", "feed.atom"];

    private static string Text(SnapshotBundle b, string path) => Encoding.UTF8.GetString(b.Files.Single(f => f.Path == path).Bytes.Span);

    [Fact]
    public async Task The_bundle_has_every_documented_file_and_states_both_times_in_plain_text()
    {
        var rig = new Rig();
        await rig.SeedComponentsAsync();
        _ = await rig.PublishedIncidentAsync();
        var report = await rig.Publisher.PublishAsync(_ct);
        var bundle = report.Bundle!;

        var paths = bundle.Files.Select(f => f.Path).ToList();
        Assert.All(_documented, p => Assert.Contains(p, paths));
        Assert.Equal("index.html", paths[^1]);
        var html = Text(bundle, "index.html");
        Assert.Contains("Generated at 2026-12-01 12:00 UTC", html, StringComparison.Ordinal);
        Assert.Contains("Valid until 2026-12-01 12:20 UTC", html, StringComparison.Ordinal);
        Assert.Contains("the service may be down or unreachable", html, StringComparison.Ordinal);
        Assert.Contains(SnapshotRenderer.StaleText, html, StringComparison.Ordinal);
        Assert.Contains("data-valid-until=\"2026-12-01T12:20:00Z\"", html, StringComparison.Ordinal);
        Assert.Contains("freshness.js", html, StringComparison.Ordinal);
        Assert.DoesNotContain("http://", html, StringComparison.Ordinal);
        Assert.DoesNotContain("https://", html, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Status_json_is_canonical_and_follows_the_schema_with_sorted_keys()
    {
        var rig = new Rig();
        await rig.SeedComponentsAsync();
        var report = await rig.Publisher.PublishAsync(_ct);
        var json = report.Bundle!.Files.Single(f => f.Path == "status.json").Bytes.ToArray();

        Assert.Equal(json, CanonicalJson.Canonicalise(json));
        var text = Encoding.UTF8.GetString(json);
        Assert.StartsWith("{\"components\":", text, StringComparison.Ordinal);
        Assert.Contains("\"schema\":\"bazaar.status/1\"", text, StringComparison.Ordinal);
        Assert.Contains("\"validUntil\":\"2026-12-01T12:20:00Z\"", text, StringComparison.Ordinal);
        Assert.DoesNotContain(' ', text.Replace("Core service", "Core_service", StringComparison.Ordinal).Replace("Service status", "Service_status", StringComparison.Ordinal));
    }

    [Fact]
    public async Task The_snapshot_round_trips_through_the_reader_used_by_the_offline_path()
    {
        var rig = new Rig();
        await rig.SeedComponentsAsync();
        _ = await rig.PublishedIncidentAsync();
        var (snapshot, _) = await rig.Builder.BuildAsync(_ct);

        var read = SnapshotJson.Read(SnapshotJson.Write(snapshot));

        Assert.NotNull(read);
        Assert.Equal(snapshot.Components, read.Components);
        Assert.Equal(snapshot.Incidents.Single().Title, read.Incidents.Single().Title);
        Assert.Equal(snapshot.ValidUntil, read.ValidUntil);
    }

    [Fact]
    public async Task A_stale_snapshot_reads_as_unknown_never_green()
    {
        var rig = new Rig();
        await rig.SeedComponentsAsync();
        var (snapshot, _) = await rig.Builder.BuildAsync(_ct);
        Assert.All(snapshot.Components, c => Assert.Equal(ComponentState.Operational, c.State));

        var fresh = SnapshotRenderer.MarkStale(snapshot, snapshot.ValidUntil);
        var stale = SnapshotRenderer.MarkStale(snapshot, snapshot.ValidUntil.AddSeconds(1));

        Assert.Equal(snapshot, fresh);
        Assert.All(stale.Components, c =>
        {
            Assert.Equal(ComponentState.Degraded, c.State);
            Assert.Equal(ComponentAggregator.UnknownReason, c.Reason);
        });
        Assert.Contains("data-state", Text(SnapshotRenderer.Render(snapshot, [], "b"), "index.html"), StringComparison.Ordinal);
        Assert.Contains("'Unknown'", Text(SnapshotRenderer.Render(snapshot, [], "b"), "freshness.js"), StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_heartbeat_republishes_with_new_times_even_when_nothing_changed()
    {
        var rig = new Rig();
        await rig.SeedComponentsAsync();
        var first = (await rig.Publisher.PublishAsync(_ct)).Bundle!;
        rig.Clock.Advance(TimeSpan.FromSeconds(300));

        var second = (await rig.Publisher.PublishAsync(_ct)).Bundle!;

        Assert.NotEqual(first.GeneratedAt, second.GeneratedAt);
        Assert.NotEqual(Text(first, "status.json"), Text(second, "status.json"));
        Assert.Equal(2, rig.SinkA.Bundles.Count);
    }

    [Fact]
    public async Task The_heartbeat_service_drives_a_publish_and_turns_suggestions_into_template_drafts()
    {
        var rig = new Rig();
        await rig.SeedComponentsAsync();
        var suggestions = new FakeSuggestions(new IncidentSuggestion("fp", "ref-1", IncidentImpact.Major, ["Messaging"], false));
        var service = new StatusHeartbeatService(rig.Publisher, rig.Service, rig.Options, rig.Clock, suggestions);

        await service.TickAsync(_ct);
        await service.TickAsync(_ct);

        Assert.Equal(2, rig.SinkA.Bundles.Count);
        Assert.Single(await rig.Incidents.ListIncidentsAsync(_ct));
    }

    private sealed class FakeSuggestions(params IncidentSuggestion[] items) : IIncidentSuggestionSource
    {
        public ValueTask<IReadOnlyList<IncidentSuggestion>> ReadSuggestionsAsync(CancellationToken ct) =>
            ValueTask.FromResult<IReadOnlyList<IncidentSuggestion>>(items);
    }

    [Fact]
    public async Task With_signing_on_and_no_signer_nothing_is_published()
    {
        var rig = new Rig();
        rig.Options.Current = rig.Options.Current with { SignEnabled = true };
        await rig.SeedComponentsAsync();

        var report = await rig.Publisher.PublishAsync(_ct);

        Assert.Equal(PublishOutcome.SigningUnavailable, report.Outcome);
        Assert.Empty(rig.SinkA.Bundles);
        Assert.Empty(rig.SinkB.Bundles);
        Assert.Equal(PublishOutcome.SigningUnavailable, await rig.Publisher.PreflightAsync(_ct));
    }

    [Fact]
    public async Task A_signed_bundle_carries_a_detached_signature_and_a_tampered_file_fails_verification()
    {
        var rig = new Rig();
        var signer = new HmacSigner();
        rig.Signer.Inner = signer;
        rig.Options.Current = rig.Options.Current with { SignEnabled = true };
        await rig.SeedComponentsAsync();

        var bundle = (await rig.Publisher.PublishAsync(_ct)).Bundle!;

        var json = bundle.Files.Single(f => f.Path == "status.json").Bytes.ToArray();
        var sigText = Text(bundle, "status.json.sig");
        var sig = Convert.FromBase64String(sigText.Split('\n').Single(l => l.StartsWith("sig=", StringComparison.Ordinal))[4..]);
        Assert.True(signer.Verify(json, sig));
        json[10] ^= 1;
        Assert.False(signer.Verify(json, sig));
        Assert.Contains(bundle.Files, f => f.Path == SnapshotRenderer.KeyDocumentPath);
        Assert.Contains("alg=hmac-sha256-test", sigText, StringComparison.Ordinal);
    }

    [Fact]
    public async Task One_failing_sink_does_not_block_another_and_its_failure_is_recorded()
    {
        var rig = new Rig();
        await rig.SeedComponentsAsync();
        rig.SinkA.Fail = true;

        var report = await rig.Publisher.PublishAsync(_ct);

        Assert.Equal(PublishOutcome.Published, report.Outcome);
        Assert.Single(rig.SinkB.Bundles);
        Assert.Empty(rig.SinkA.Bundles);
        Assert.False(report.Sinks.Single(s => s.SinkId == "a").Succeeded);
        Assert.True(report.Sinks.Single(s => s.SinkId == "b").Succeeded);
        var state = await rig.Snapshots.GetSinkStateAsync("a", _ct);
        Assert.Equal(1, state!.ConsecutiveFailures);
        Assert.Contains(rig.Audit.Entries, e => e.Kind == StatusAuditKinds.SinkFailed && e.Actor == "system:status-snapshot");
        Assert.NotNull((await rig.Snapshots.GetSinkStateAsync("b", _ct))!.LastSuccessAt);
    }

    [Fact]
    public async Task The_breaker_opens_after_five_failures_stays_open_for_a_minute_and_half_opens()
    {
        var rig = new Rig();
        await rig.SeedComponentsAsync();
        rig.SinkA.Fail = true;
        for (var i = 0; i < 5; i++)
        {
            _ = await rig.Publisher.PublishAsync(_ct);
        }

        Assert.Equal(5, rig.SinkA.Attempts);
        var open = await rig.Publisher.PublishAsync(_ct);
        Assert.Equal(5, rig.SinkA.Attempts);
        Assert.Equal("breaker-open", open.Sinks.Single(s => s.SinkId == "a").ErrorCode);
        Assert.True(open.Sinks.Single(s => s.SinkId == "b").Succeeded);

        rig.Clock.Advance(TimeSpan.FromSeconds(61));
        rig.SinkA.Fail = false;
        var trial = await rig.Publisher.PublishAsync(_ct);

        Assert.Equal(6, rig.SinkA.Attempts);
        Assert.True(trial.Sinks.Single(s => s.SinkId == "a").Succeeded);
        var closed = await rig.Publisher.PublishAsync(_ct);
        Assert.True(closed.Sinks.Single(s => s.SinkId == "a").Succeeded);
    }

    [Fact]
    public async Task Only_enabled_sinks_receive_a_bundle()
    {
        var rig = new Rig();
        await rig.SeedComponentsAsync();
        rig.Options.Current = rig.Options.Current with { EnabledSinks = new HashSet<string>(["b"], StringComparer.Ordinal) };

        _ = await rig.Publisher.PublishAsync(_ct);

        Assert.Empty(rig.SinkA.Bundles);
        Assert.Single(rig.SinkB.Bundles);
    }

    [Fact]
    public async Task A_disabled_module_publishes_nothing()
    {
        var rig = new Rig(startEnabled: false);
        await rig.SeedComponentsAsync();

        var report = await rig.Publisher.PublishAsync(_ct);

        Assert.Equal(PublishOutcome.Disabled, report.Outcome);
        Assert.Empty(rig.SinkA.Bundles);
    }

    [Fact]
    public async Task Resolved_incidents_appear_in_the_history_file_and_old_ones_leave_the_main_page()
    {
        var rig = new Rig();
        await rig.SeedComponentsAsync();
        var incident = await rig.PublishedIncidentAsync("Delays", "We are looking into delays.");
        var resolve = await rig.Service.AddUpdateAsync(incident.Id, IncidentPhase.Resolved, "Everything is back to normal.", Rig.Staff, _ct);
        Assert.True(resolve.IsOk);
        Assert.True((await rig.Service.PublishAsync(incident.Id, Rig.Staff, _ct)).IsOk);

        var now = (await rig.Publisher.PublishAsync(_ct)).Bundle!;
        Assert.Contains(now.Files, f => f.Path == "history/2026-12.json");
        Assert.Contains("Past incidents", Text(now, "index.html"), StringComparison.Ordinal);

        rig.Clock.Advance(TimeSpan.FromDays(15));
        var later = (await rig.Publisher.PublishAsync(_ct)).Bundle!;
        Assert.DoesNotContain("Past incidents", Text(later, "index.html"), StringComparison.Ordinal);
        Assert.Contains(later.Files, f => f.Path == "history/2026-12.json");
    }

    [Fact]
    public async Task The_feed_lists_published_updates_and_html_escapes_text()
    {
        var rig = new Rig();
        await rig.SeedComponentsAsync();
        _ = await rig.PublishedIncidentAsync("Delays <b>now</b>", "Mail & chat are slow.");

        var bundle = (await rig.Publisher.PublishAsync(_ct)).Bundle!;

        var feed = Text(bundle, "feed.atom");
        Assert.Contains("<entry>", feed, StringComparison.Ordinal);
        Assert.Contains("Mail &amp; chat are slow.", feed, StringComparison.Ordinal);
        Assert.DoesNotContain("<b>now</b>", Text(bundle, "index.html"), StringComparison.Ordinal);
        Assert.Contains("Delays &lt;b&gt;now&lt;/b&gt;", Text(bundle, "index.html"), StringComparison.Ordinal);
    }
}
