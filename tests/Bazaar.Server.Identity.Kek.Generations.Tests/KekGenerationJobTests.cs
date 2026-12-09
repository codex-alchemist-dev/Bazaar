using System.Security.Cryptography;
using Cdax.Jobs;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Bazaar.Server.Identity.Kek.Generations.Tests;

/// <summary>The re-wrap pass and the cleanup of retired KEK generations (doc 14, PROPOSED), over a real file keyset and fake stores.</summary>
public sealed class KekGenerationJobTests : IDisposable
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static readonly byte[] _dek = RandomNumberGenerator.GetBytes(32);

    private readonly string _root = Path.Combine(Path.GetTempPath(), "bazaar-kek-generations-" + Guid.CreateVersion7().ToString("N"));
    private readonly ManualTime _time = new();
    private readonly RecordingAudit _audit = new();

    public void Dispose()
    {
        if (Directory.Exists(_root))
        {
            Directory.Delete(_root, recursive: true);
        }
    }

    private async Task<FileKekProvider> OpenAsync() =>
        await FileKekProvider.OpenAsync(Path.Combine(_root, "kek.bin"), null, KekKeyringMode.Auto, new NullCustodyAudit(), _time, cancellationToken: Ct);

    private static async Task RotateAsync(FileKekProvider provider)
    {
        var candidate = await provider.CreateCandidateGenerationAsync(Ct);
        await provider.ActivateAsync(KekIdGrammar.TryGetGeneration(candidate.KekId, out var generation) ? generation : 0, Ct);
    }

    private KekGenerationMaintenance Maintenance(
        IVersionedKekProvider? provider,
        IReadOnlyList<IKekRewrapStore>? stores = null,
        IReadOnlyList<IKekKeyedRewrapStore>? keyed = null,
        IReadOnlyList<KekBlockedStore>? blockers = null,
        bool withAudit = true) =>
        new(provider, stores ?? [], keyed ?? [], withAudit ? _audit : null, () => blockers ?? [], _time, KekGenerationOptions.Default);

    /// <summary>Generation 1 and 2 retained, 3 active; generation 2 retired now.</summary>
    private async Task<FileKekProvider> ThreeGenerationsAsync()
    {
        var provider = await OpenAsync();
        await RotateAsync(provider);
        await RotateAsync(provider);
        return provider;
    }

    private static async Task<byte[]> WrapUnderAsync(FileKekProvider provider, int generation, Guid id) =>
        await provider.GetGeneration(generation).WrapAsync(_dek, id.ToByteArray(), Ct);

    private static async Task<bool> OpensUnderAsync(FileKekProvider provider, int generation, KekWrapRecord row)
    {
        try
        {
            CryptographicOperations.ZeroMemory(await provider.GetGeneration(generation).UnwrapAsync(KekIdFor(provider, generation), row.Wrapped, row.AssociatedData, Ct));
            return true;
        }
        catch (KekUnwrapException)
        {
            return false;
        }
    }

    private static string KekIdFor(FileKekProvider provider, int generation) => provider.Generations.Single(g => g.Generation == generation).KekId;

    [Fact]
    public async Task The_sweep_deletes_a_generation_only_past_retention_and_with_no_wrap_naming_it()
    {
        using var provider = await ThreeGenerationsAsync();
        var id = Guid.NewGuid();
        var store = new GuidStore([new KekWrapRecord(id, await WrapUnderAsync(provider, 2, id), id.ToByteArray())]);
        var job = Maintenance(provider, [store]);

        // Inside the retention period: the wrap is moved, the key is kept.
        var early = await job.CleanupAsync(Ct);
        Assert.Contains(provider.Generations, g => g.Generation == 2);
        Assert.Equal(KekGenerationJobStatus.Completed, early.Status);
        Assert.False(early.Generations.Single(g => g.Generation == 2).Deleted);
        Assert.False(await OpensUnderAsync(provider, 2, store.Rows[0]));
        Assert.True(await OpensUnderAsync(provider, 3, store.Rows[0]));

        // Past retention and no wrap names it: deleted and audited. Generation 1 (the anchor) is never deleted.
        _time.Advance(TimeSpan.FromDays(31));
        var late = await job.CleanupAsync(Ct);
        Assert.DoesNotContain(provider.Generations, g => g.Generation == 2);
        Assert.Contains(provider.Generations, g => g.Generation == 1);
        Assert.True(late.Generations.Single(g => g.Generation == 2).Deleted);
        Assert.Contains(_audit.Records, r => r.Kind == KekGenerationRetirement.DeletedAuditKind);
        Assert.Contains(_audit.Records, r => r.Kind == KekGenerationMaintenance.CleanupAuditKind);
    }

    [Fact]
    public async Task A_wrap_that_still_names_the_generation_keeps_it()
    {
        using var provider = await ThreeGenerationsAsync();
        _time.Advance(TimeSpan.FromDays(31));
        var keyed = new KeyedStore([new KekKeyedWrapRecord("scope", provider.Generations.Single(g => g.Generation == 2).KekId, [1, 2, 3], _ => [])]);

        var result = await Maintenance(provider, keyed: [keyed]).CleanupAsync(Ct);

        Assert.Contains(provider.Generations, g => g.Generation == 2);
        Assert.False(result.Generations.Single(g => g.Generation == 2).Deleted);
        Assert.Contains("re-wrap it first", result.Generations.Single(g => g.Generation == 2).Detail, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_consumer_without_a_rewrap_path_blocks_deletion_and_is_named()
    {
        using var provider = await ThreeGenerationsAsync();
        _time.Advance(TimeSpan.FromDays(31));
        var blocker = new KekBlockedStore("column-dek", "no re-wrap store: test");

        var result = await Maintenance(provider, blockers: [blocker]).CleanupAsync(Ct);

        Assert.Equal(KekGenerationJobStatus.Blocked, result.Status);
        Assert.Equal("column-dek", Assert.Single(result.BlockedStores).Name);
        Assert.Contains(provider.Generations, g => g.Generation == 2);
        Assert.DoesNotContain(_audit.Records, r => r.Kind == KekGenerationRetirement.DeletedAuditKind);
    }

    [Fact]
    public async Task An_unavailable_store_blocks_deletion_is_named_and_does_not_stop_the_other_stores()
    {
        using var provider = await ThreeGenerationsAsync();
        _time.Advance(TimeSpan.FromDays(31));
        var id = Guid.NewGuid();
        var good = new GuidStore([new KekWrapRecord(id, await WrapUnderAsync(provider, 2, id), id.ToByteArray())]);
        var down = new GuidStore([]) { Unavailable = true };

        var result = await Maintenance(provider, [down, good]).CleanupAsync(Ct);

        Assert.Equal(KekGenerationJobStatus.Blocked, result.Status);
        Assert.Contains(result.BlockedStores, b => b.Name == nameof(GuidStore) && b.Reason.StartsWith("unavailable", StringComparison.Ordinal));
        Assert.True(await OpensUnderAsync(provider, 3, good.Rows[0]));
        Assert.Contains(provider.Generations, g => g.Generation == 2);
    }

    [Fact]
    public async Task The_rewrap_moves_wraps_and_resumes_after_a_simulated_crash()
    {
        using var provider = await ThreeGenerationsAsync();
        var rows = new List<KekWrapRecord>();
        for (var i = 0; i < 5; i++)
        {
            var id = Guid.CreateVersion7();
            rows.Add(new KekWrapRecord(id, await WrapUnderAsync(provider, 2, id), id.ToByteArray()));
        }

        var store = new GuidStore(rows) { CrashAfterReplaces = 2 };
        var job = Maintenance(provider, [store]);

        var crashed = await job.RewrapAsync(Ct);
        Assert.Equal(KekGenerationJobStatus.Blocked, crashed.Status);
        Assert.Equal(2, store.Rows.Count(r => OpensUnderAsync(provider, 3, r).GetAwaiter().GetResult()));

        store.CrashAfterReplaces = null;
        var resumed = await job.RewrapAsync(Ct);
        Assert.Equal(KekGenerationJobStatus.Completed, resumed.Status);
        Assert.Equal(3, resumed.Generations.Single(g => g.Generation == 2).Rewrapped);
        foreach (var row in store.Rows)
        {
            Assert.True(await OpensUnderAsync(provider, 3, row));
        }

        var again = await job.RewrapAsync(Ct);
        Assert.Equal(0, again.Generations.Single(g => g.Generation == 2).Rewrapped);
        Assert.Contains(_audit.Records, r => r.Kind == KekRewriter.CompletedAuditKind);
        Assert.Contains(_audit.Records, r => r.Kind == "identity.kek.generation.rewrap");
    }

    [Fact]
    public async Task A_busy_store_is_a_deferral_not_a_blocker_and_keeps_the_generation_until_it_is_not_busy()
    {
        using var provider = await ThreeGenerationsAsync();
        _time.Advance(TimeSpan.FromDays(31));
        var id = Guid.NewGuid();
        var good = new GuidStore([new KekWrapRecord(id, await WrapUnderAsync(provider, 2, id), id.ToByteArray())]);
        var busy = new BusyStore { Busy = true };
        var job = Maintenance(provider, [good], keyed: [busy]);

        var rewrap = await job.RewrapAsync(Ct);
        Assert.Equal(KekGenerationJobStatus.Completed, rewrap.Status);
        Assert.Empty(rewrap.BlockedStores);
        Assert.Equal(nameof(BusyStore), Assert.Single(rewrap.Deferred).Name);
        Assert.True(await OpensUnderAsync(provider, 3, good.Rows[0])); // the other stores still ran.

        var cleanup = await job.CleanupAsync(Ct);
        Assert.Equal(KekGenerationJobStatus.Completed, cleanup.Status);
        Assert.Contains(provider.Generations, g => g.Generation == 2);
        Assert.Contains("deferred", cleanup.Generations.Single(g => g.Generation == 2).Detail, StringComparison.Ordinal);
        Assert.Contains(nameof(BusyStore), Assert.Single(cleanup.Deferred).Name, StringComparison.Ordinal);
        Assert.DoesNotContain(_audit.Records, r => r.Kind == KekGenerationRetirement.DeletedAuditKind);

        busy.Busy = false;
        var later = await job.CleanupAsync(Ct);
        Assert.Empty(later.Deferred);
        Assert.DoesNotContain(provider.Generations, g => g.Generation == 2);
    }

    [Fact]
    public async Task Without_a_retained_generation_nothing_runs_and_nothing_is_audited()
    {
        using var fresh = await OpenAsync();
        var store = new GuidStore([]);

        var rewrap = await Maintenance(fresh, [store]).RewrapAsync(Ct);
        var cleanup = await Maintenance(fresh, [store]).CleanupAsync(Ct);

        Assert.Equal(KekGenerationJobStatus.NoRetainedGenerations, rewrap.Status);
        Assert.Equal(KekGenerationJobStatus.NoRetainedGenerations, cleanup.Status);
        Assert.Empty(_audit.Records);
        Assert.Equal(0, store.ListCalls);
    }

    [Fact]
    public async Task A_provider_without_generations_is_not_applicable()
    {
        var result = await Maintenance(null).CleanupAsync(Ct);

        Assert.Equal(KekGenerationJobStatus.NotApplicable, result.Status);
        Assert.Empty(_audit.Records);
    }

    [Fact]
    public async Task Without_an_audit_sink_nothing_is_changed()
    {
        using var provider = await ThreeGenerationsAsync();
        _time.Advance(TimeSpan.FromDays(31));
        var id = Guid.NewGuid();
        var store = new GuidStore([new KekWrapRecord(id, await WrapUnderAsync(provider, 2, id), id.ToByteArray())]);

        var result = await Maintenance(provider, [store], withAudit: false).CleanupAsync(Ct);

        Assert.Equal(KekGenerationJobStatus.Unavailable, result.Status);
        Assert.Contains(provider.Generations, g => g.Generation == 2);
        Assert.True(await OpensUnderAsync(provider, 2, store.Rows[0]));
    }

    [Fact]
    public void The_two_jobs_are_registered_every_24_hours_by_default()
    {
        var services = new ServiceCollection();
        new KekGenerationsComponent().AddServices(services, new ConfigurationBuilder().Build());
        using var sp = services.BuildServiceProvider();

        var recurring = sp.GetServices<RecurringJob>().ToDictionary(j => j.Kind);
        Assert.Equal(TimeSpan.FromHours(24), recurring["kek.generation_rewrap"].Interval);
        Assert.Equal(TimeSpan.FromHours(24), recurring["kek.generation_cleanup"].Interval);
        Assert.Equal(["kek.generation_cleanup", "kek.generation_rewrap"], sp.GetServices<IJobHandler>().Select(h => h.Kind).Order().ToArray());
        Assert.Equal("identity-kek-generations", KekGenerationsComponent.ManifestDefinition.Id);
        Assert.False(string.IsNullOrWhiteSpace(KekGenerationsComponent.ManifestDefinition.Description));
        Assert.NotEmpty(KekGenerationsComponent.ManifestDefinition.Tags ?? []);
    }

    [Fact]
    public void The_interval_setting_changes_the_schedule_and_zero_registers_no_job()
    {
        var six = new ServiceCollection();
        new KekGenerationsComponent().AddServices(six, Config("6"));
        using (var sp = six.BuildServiceProvider())
        {
            Assert.All(sp.GetServices<RecurringJob>(), j => Assert.Equal(TimeSpan.FromHours(6), j.Interval));
        }

        var off = new ServiceCollection();
        new KekGenerationsComponent().AddServices(off, Config("0"));
        using var offProvider = off.BuildServiceProvider();
        Assert.Empty(offProvider.GetServices<RecurringJob>());
        Assert.Empty(offProvider.GetServices<IJobHandler>());

        Assert.Throws<InvalidOperationException>(() => new KekGenerationsComponent().AddServices(new ServiceCollection(), Config("-1")));
        Assert.Throws<InvalidOperationException>(() => new KekGenerationsComponent().AddServices(new ServiceCollection(), Config("daily")));
    }

    [Fact]
    public async Task A_handler_in_an_install_without_a_generation_provider_records_a_result_instead_of_throwing()
    {
        var services = new ServiceCollection();
        new KekGenerationsComponent().AddServices(services, new ConfigurationBuilder().Build());
        using var sp = services.BuildServiceProvider();
        var handler = sp.GetServices<IJobHandler>().Single(h => h.Kind == "kek.generation_cleanup");

        await handler.HandleAsync(new JobRecord(1, handler.Kind, null, 0, "{}"), Ct);

        var last = sp.GetRequiredService<KekGenerationJobLog>().Last("kek.generation_cleanup");
        Assert.Equal(KekGenerationJobStatus.Unavailable, last?.Status);
    }

    [Fact]
    public void The_catalog_names_an_installed_consumer_that_has_no_rewrap_store()
    {
        var services = new ServiceCollection();
        services.AddSingleton<IMarker, MarkerImpl>();
        var catalog = new KekWrapConsumerCatalog(services, [new("test-consumer", typeof(IUnwrapped).FullName!, null, "no store")]);
        using var sp = services.BuildServiceProvider();

        Assert.Empty(catalog.Installed(sp));
        services.AddSingleton<IUnwrapped>(_ => throw new InvalidOperationException("cannot open"));
        Assert.Contains(catalog.Installed(sp), c => c.Name == "test-consumer");
    }

    private static IConfiguration Config(string hours) =>
        new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { [KekGenerationJobOptions.IntervalHoursKey] = hours }).Build();

    private sealed class ManualTime : TimeProvider
    {
        private DateTimeOffset _now = new(2026, 12, 1, 0, 0, 0, TimeSpan.Zero);

        public override DateTimeOffset GetUtcNow() => _now;

        public void Advance(TimeSpan by) => _now += by;
    }

    private sealed class NullCustodyAudit : IKekCustodyAuditSink
    {
        public ValueTask RecordAsync(KekCustodyAuditEvent auditEvent, CancellationToken cancellationToken) => ValueTask.CompletedTask;
    }

    private sealed class RecordingAudit : IKekAuditSink
    {
        public List<(string Kind, string Payload)> Records { get; } = [];

        public Task RecordAsync(string kind, string payloadJson, CancellationToken ct)
        {
            Records.Add((kind, payloadJson));
            return Task.CompletedTask;
        }
    }

    private sealed class GuidStore(IEnumerable<KekWrapRecord> rows) : IKekRewrapStore
    {
        private int _replaces;

        public List<KekWrapRecord> Rows { get; } = [.. rows.OrderBy(r => r.Id)];

        public bool Unavailable { get; set; }

        public int? CrashAfterReplaces { get; set; }

        public int ListCalls { get; private set; }

        public Task<IReadOnlyList<KekWrapRecord>> ListLiveWrapsAsync(Guid? afterId, int limit, CancellationToken ct)
        {
            ListCalls++;
            if (Unavailable)
            {
                throw new InvalidOperationException("store down");
            }

            return Task.FromResult<IReadOnlyList<KekWrapRecord>>([.. Rows.Where(r => afterId is null || r.Id.CompareTo(afterId.Value) > 0).Take(limit)]);
        }

        public Task<bool> ReplaceWrapAsync(Guid id, ReadOnlyMemory<byte> expected, ReadOnlyMemory<byte> replacement, string kekId, CancellationToken ct)
        {
            if (CrashAfterReplaces is { } limit && _replaces >= limit)
            {
                throw new InvalidOperationException("simulated crash");
            }

            var index = Rows.FindIndex(r => r.Id == id);
            if (index < 0 || !Rows[index].Wrapped.AsSpan().SequenceEqual(expected.Span))
            {
                return Task.FromResult(false);
            }

            Rows[index] = Rows[index] with { Wrapped = replacement.ToArray() };
            _replaces++;
            return Task.FromResult(true);
        }
    }

    private sealed class KeyedStore(IEnumerable<KekKeyedWrapRecord> rows) : IKekKeyedRewrapStore
    {
        public List<KekKeyedWrapRecord> Rows { get; } = [.. rows];

        public Task<IReadOnlyList<KekKeyedWrapRecord>> ListLiveWrapsAsync(string? afterKey, int limit, CancellationToken ct) =>
            Task.FromResult<IReadOnlyList<KekKeyedWrapRecord>>([.. Rows.Where(r => afterKey is null || string.CompareOrdinal(r.Key, afterKey) > 0).Take(limit)]);

        public Task<bool> ReplaceWrapAsync(string key, ReadOnlyMemory<byte> expected, ReadOnlyMemory<byte> replacement, string kekId, CancellationToken ct) =>
            Task.FromResult(false);
    }

    private sealed class BusyStore : IKekGenerationKeyedRewrapStore
    {
        public bool Busy { get; set; }

        public Task<IReadOnlyList<KekKeyedWrapRecord>> ListLiveWrapsAsync(string? afterKey, int limit, CancellationToken ct) =>
            Busy ? throw new KekRewrapBusyException("in use") : Task.FromResult<IReadOnlyList<KekKeyedWrapRecord>>([]);

        public Task<bool> ReplaceWrapAsync(string key, ReadOnlyMemory<byte> expected, ReadOnlyMemory<byte> replacement, string kekId, CancellationToken ct) =>
            Task.FromResult(false);
    }

    private interface IMarker;

    private interface IUnwrapped;

    private sealed class MarkerImpl : IMarker;
}
