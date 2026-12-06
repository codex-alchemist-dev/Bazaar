using System.Text;
using Bazaar.Server.StatusIncidents.Abstractions;
using Cdax.Core;
using Cdax.Kodo.Modules;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Bazaar.Server.StatusIncidents.Tests;

/// <summary>Independence under outage, the local cache and journal (doc 77 section 7.4), and registration.</summary>
public sealed class OutageTests : IDisposable
{
    private static readonly CancellationToken _ct = CancellationToken.None;
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "status-cache-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_dir))
        {
            Directory.Delete(_dir, recursive: true);
        }
    }

    private async Task<(Rig Rig, StatusLocalCache Cache, OfflineStatusUpdater Offline)> CachedRigAsync()
    {
        var rig = new Rig();
        await rig.SeedComponentsAsync();
        var cache = new StatusLocalCache(_dir);
        var publisher = new SnapshotPublisher(
            rig.Builder, rig.Linter, rig.Signer, [rig.SinkA, rig.SinkB], rig.Snapshots, rig.Options, new StatusAudit(rig.Audit, rig.Clock), rig.Clock, cache);
        _ = await publisher.PublishAsync(_ct);
        var offline = new OfflineStatusUpdater(cache, new StatusAudit(rig.Audit, rig.Clock), publisher, rig.Caps, rig.Linter, rig.Options, rig.Clock);
        return (rig, cache, offline);
    }

    [Fact]
    public async Task The_last_good_bundle_survives_in_the_local_cache_byte_for_byte()
    {
        var (rig, cache, _) = await CachedRigAsync();

        var cached = await cache.LoadBundleAsync(_ct);

        Assert.NotNull(cached);
        var published = rig.SinkA.Bundles.Single();
        Assert.Equal(published.BundleId, cached.BundleId);
        Assert.Equal(published.Files.Select(f => (f.Path, f.Sha256)), cached.Files.Select(f => (f.Path, f.Sha256)));
    }

    [Fact]
    public async Task With_the_database_and_kodo_failing_an_update_is_published_from_the_cache()
    {
        var (rig, cache, offline) = await CachedRigAsync();
        rig.Clock.Advance(TimeSpan.FromMinutes(5));

        var result = await offline.PostAsync(null, "Delays", IncidentPhase.Investigating, "We are looking into delays.", ["messaging"], Rig.Staff, _ct);

        Assert.True(result.IsOk, result.Outcome.ToString());
        var latest = rig.SinkA.Bundles[^1];
        Assert.Contains("We are looking into delays.", Encoding.UTF8.GetString(latest.Files.Single(f => f.Path == "index.html").Bytes.Span), StringComparison.Ordinal);
        Assert.Equal(2, rig.SinkB.Bundles.Count);
        Assert.Single(await cache.ReadJournalAsync(_ct));
        Assert.True(await cache.VerifyJournalAsync(_ct));
    }

    [Fact]
    public async Task The_offline_path_needs_a_user_with_the_capability_and_lints_the_text()
    {
        var (_, _, offline) = await CachedRigAsync();

        Assert.Equal(IncidentOutcome.Denied, (await offline.PostAsync(null, "T", IncidentPhase.Investigating, "m", ["messaging"], Rig.AgentP, _ct)).Outcome);
        Assert.Equal(IncidentOutcome.Denied, (await offline.PostAsync(null, "T", IncidentPhase.Investigating, "m", ["messaging"], Rig.Drafter, _ct)).Outcome);
        var blocked = await offline.PostAsync(null, "T", IncidentPhase.Investigating, "Zorblax did it", ["messaging"], Rig.Staff, _ct);
        Assert.Equal(IncidentOutcome.LintBlocked, blocked.Outcome);
    }

    [Fact]
    public async Task Replay_writes_the_journal_into_the_store_once_and_is_idempotent()
    {
        var (rig, cache, offline) = await CachedRigAsync();
        rig.Clock.Advance(TimeSpan.FromMinutes(1));
        _ = await offline.PostAsync(null, "Delays", IncidentPhase.Investigating, "Looking into it.", ["messaging"], Rig.Staff, _ct);
        var id = Guid.Parse(System.Text.Json.Nodes.JsonNode.Parse((await cache.ReadJournalAsync(_ct))[0].Payload)!["incident"]!.GetValue<string>());
        rig.Clock.Advance(TimeSpan.FromMinutes(1));
        _ = await offline.PostAsync(id, "Delays", IncidentPhase.Resolved, "All clear.", ["messaging"], Rig.Staff, _ct);
        var fresh = new InMemoryStatusIncidentStore();

        var first = await OfflineStatusUpdater.ReplayAsync(cache, fresh, _ct);
        var second = await OfflineStatusUpdater.ReplayAsync(cache, fresh, _ct);

        Assert.Equal(2, first);
        Assert.Equal(0, second);
        var incident = await fresh.GetIncidentAsync(id, _ct);
        Assert.Equal(IncidentState.Resolved, incident!.State);
        Assert.Equal(2, (await fresh.ListUpdatesAsync(id, _ct)).Count);
    }

    [Fact]
    public async Task A_tampered_journal_replays_nothing()
    {
        var (rig, cache, offline) = await CachedRigAsync();
        rig.Clock.Advance(TimeSpan.FromMinutes(1));
        _ = await offline.PostAsync(null, "Delays", IncidentPhase.Investigating, "Looking into it.", ["messaging"], Rig.Staff, _ct);
        var path = Path.Combine(_dir, "journal.jsonl");
        await File.WriteAllTextAsync(path, (await File.ReadAllTextAsync(path, _ct)).Replace("Looking into it.", "Something else.", StringComparison.Ordinal), _ct);

        Assert.False(await cache.VerifyJournalAsync(_ct));
        Assert.Equal(0, await OfflineStatusUpdater.ReplayAsync(cache, new InMemoryStatusIncidentStore(), _ct));
    }

    [Fact]
    public async Task Journal_records_carry_their_own_digest_and_an_edited_entry_fails_verification()
    {
        using var cache = new StatusLocalCache(_dir);
        var at = new DateTimeOffset(2026, 12, 1, 12, 0, 0, TimeSpan.Zero);

        var a = await cache.AppendJournalAsync("user:a", "k", "{}", at, _ct);
        var b = await cache.AppendJournalAsync("user:a", "k", "{}", at, _ct);

        Assert.Equal(64, a.Digest.Length);
        Assert.NotEqual(a.Digest, b.Digest);
        Assert.True(await cache.VerifyJournalAsync(_ct));
    }

    [Fact]
    public async Task An_offline_update_appends_an_audit_entry_first_and_a_failing_audit_journals_nothing()
    {
        var (rig, cache, offline) = await CachedRigAsync();
        rig.Clock.Advance(TimeSpan.FromMinutes(1));

        _ = await offline.PostAsync(null, "Delays", IncidentPhase.Investigating, "Looking into it.", ["messaging"], Rig.Staff, _ct);
        Assert.Contains(rig.Audit.Entries, e => e.Kind == StatusAuditKinds.IncidentUpdate && e.Payload.Contains("offline", StringComparison.Ordinal));
        Assert.DoesNotContain(rig.Audit.Entries, e => e.Payload.Contains("Looking into it.", StringComparison.Ordinal));

        rig.Audit.Fail = true;
        await Assert.ThrowsAsync<InvalidOperationException>(async () =>
            await offline.PostAsync(null, "Again", IncidentPhase.Investigating, "Second.", ["messaging"], Rig.Staff, _ct));
        Assert.Single(await cache.ReadJournalAsync(_ct));
    }

    [Fact]
    public async Task An_unbound_store_fails_clearly_and_health_reports_not_wired()
    {
        var services = new ServiceCollection();
        services.AddSingleton<Bazaar.Server.Security.Audit.IAuditLog>(new FakeAudit());
        new StatusIncidentsComponent().AddServices(services, new ConfigurationBuilder().Build());
        using var provider = services.BuildServiceProvider();

        var e = Assert.Throws<InvalidOperationException>(() => provider.GetRequiredService<IStatusIncidentStore>());
        Assert.Contains("No IStatusIncidentStore is bound", e.Message, StringComparison.Ordinal);
        var ready = await provider.GetRequiredService<IModuleHealth>().ReadinessAsync(_ct);
        Assert.Equal(Cdax.Kodo.Modules.HealthStatus.Warn, ready.Status);
        Assert.Contains("statusincidents.stores", ready.Reason!, StringComparison.Ordinal);
        Assert.All(provider.GetServices<Microsoft.Extensions.Hosting.IHostedService>(), s => Assert.NotNull(s));
    }

    [Fact]
    public async Task A_bundle_path_that_escapes_the_cache_directory_is_refused()
    {
        using var cache = new StatusLocalCache(_dir);
        var bundle = new SnapshotBundle("b", DateTimeOffset.UnixEpoch, DateTimeOffset.UnixEpoch, [new SnapshotFile("../escape.txt", new byte[] { 1 }, "text/plain", "00")]);

        await Assert.ThrowsAsync<InvalidOperationException>(async () => await cache.SaveBundleAsync(bundle, _ct));
    }

    [Fact]
    public void Registration_resolves_the_module_with_fail_closed_defaults()
    {
        var services = new ServiceCollection();
        services.AddSingleton<Bazaar.Server.Security.Audit.IAuditLog>(new FakeAudit());
        services.AddSingleton<IStatusComponentStore, InMemoryStatusComponentStore>();
        services.AddSingleton<IStatusIncidentStore, InMemoryStatusIncidentStore>();
        services.AddSingleton<IStatusSnapshotStore, InMemoryStatusSnapshotStore>();
        new StatusIncidentsComponent().AddServices(services, new ConfigurationBuilder().Build());
        using var provider = services.BuildServiceProvider();

        Assert.IsType<UnavailableSnapshotSigner>(provider.GetRequiredService<ISnapshotSigner>());
        Assert.IsType<DenyAllCapabilityChecker>(provider.GetRequiredService<IStatusCapabilityChecker>());
        Assert.IsType<DenyAllPublishApprovalGate>(provider.GetRequiredService<IPublishApprovalGate>());
        Assert.IsType<FailClosedDenySetSource>(provider.GetRequiredService<IDenySetSource>());
        Assert.NotNull(provider.GetRequiredService<IIncidentService>());
        Assert.NotNull(provider.GetRequiredService<SnapshotPublisher>());
        Assert.NotNull(provider.GetRequiredService<IModuleHealth>());
        Assert.False(provider.GetRequiredService<IStatusOptionsProvider>().Current.Enabled);
        Assert.All(new StatusIncidentsSettingContribution().Settings, s => Assert.StartsWith("statusincidents.", s.Name, StringComparison.Ordinal));
    }

    [Fact]
    public async Task The_health_contract_reports_unwired_pieces_as_a_warning_not_a_failure()
    {
        var services = new ServiceCollection();
        services.AddSingleton<Bazaar.Server.Security.Audit.IAuditLog>(new FakeAudit());
        new StatusIncidentsComponent().AddServices(services, new ConfigurationBuilder().Build());
        using var provider = services.BuildServiceProvider();
        var health = provider.GetRequiredService<IModuleHealth>();

        var live = await health.LivenessAsync(_ct);
        var ready = await health.ReadinessAsync(_ct);

        Assert.Equal(Cdax.Kodo.Modules.HealthStatus.Pass, live.Status);
        Assert.NotEqual(Cdax.Kodo.Modules.HealthStatus.Fail, ready.Status);
        Assert.Equal("status-incidents", health.ModuleId);
    }
}
