using System.Text;
using Bazaar.Server.Identity.Kek;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Bazaar.Server.SealedStorage.Tests;

/// <summary>The online re-wrap store the KEK generation jobs discover (doc 61, doc 14), over a real versioned file KEK.</summary>
public sealed class SealedLiveRewrapTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "bazaar-seal-live-" + Guid.NewGuid().ToString("N"));
    private readonly Events _audit = new();
    private readonly InMemorySealAnchor _anchor = new();
    private FileKekProvider? _kek;

    public SealedLiveRewrapTests() => Directory.CreateDirectory(_dir);

    public void Dispose()
    {
        _kek?.Dispose();
        Directory.Delete(_dir, recursive: true);
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private string Root => Path.Combine(_dir, "root");

    private async Task<FileKekProvider> KekAsync() =>
        _kek ??= await FileKekProvider.OpenAsync(Path.Combine(_dir, "kek.bin"), null, KekKeyringMode.Auto, new NullCustody(), TimeProvider.System, cancellationToken: Ct);

    private SealedStore Store(IKekProvider kek) => new(new SealedStoreOptions { RootPath = Root }, kek, _anchor, _audit);

    private static async Task RotateAsync(FileKekProvider kek)
    {
        var candidate = await kek.CreateCandidateGenerationAsync(Ct);
        await kek.ActivateAsync(KekIdGrammar.TryGetGeneration(candidate.KekId, out var generation) ? generation : 0, Ct);
    }

    private async Task<(FileKekProvider Kek, SealedStore Store)> SeedAsync(params string[] scopes)
    {
        var kek = await KekAsync();
        var store = Store(kek);
        foreach (var name in scopes)
        {
            using var scope = await store.OpenScopeAsync(name, Ct);
            await scope.WriteAsync("note.md", Encoding.UTF8.GetBytes("body of " + name), cancellationToken: Ct);
        }

        return (kek, store);
    }

    private static Task<KekRewrapReport> RunAsync(FileKekProvider kek, IKekKeyedRewrapStore store) =>
        KekRewriter.RunAsync(kek.GetGeneration(1), kek, [], [store], new NullAudit(), ct: Ct);

    private async Task AssertOpensAsync(IKekProvider kek, params string[] scopes)
    {
        var fresh = Store(kek);
        foreach (var name in scopes)
        {
            using var scope = await fresh.OpenScopeAsync(name, Ct);
            Assert.Equal("body of " + name, Encoding.UTF8.GetString((await scope.ReadAsync("note.md", Ct))!.Content));
        }
    }

    [Fact]
    public async Task The_job_store_moves_every_header_off_the_retained_generation_and_the_data_still_opens()
    {
        var (kek, store) = await SeedAsync("soul:1", "memory:7");
        await RotateAsync(kek);
        var rewrap = new SealedLiveRewrapStore(() => store);

        // The live store still has its index open, so the whole walk is one run.
        var report = await RunAsync(kek, rewrap);

        Assert.True(report.Succeeded);
        Assert.Equal(3, report.Rewrapped); // two scopes and the index.
        Assert.Equal(3, _audit.Items.Count(e => e.Kind == "seal.rewrap"));
        await AssertOpensAsync(kek, "soul:1", "memory:7");
    }

    [Fact]
    public async Task Rows_already_on_the_active_generation_are_skipped_and_a_rerun_is_idempotent()
    {
        var (kek, store) = await SeedAsync("soul:1", "soul:2");
        await RotateAsync(kek);
        var rewrap = new SealedLiveRewrapStore(() => store);
        Assert.Equal(3, (await RunAsync(kek, rewrap)).Rewrapped);

        var again = await RunAsync(kek, rewrap);

        Assert.Equal(0, again.Rewrapped);
        Assert.Equal(3, again.AlreadyCurrent);
        Assert.Equal(3, _audit.Items.Count(e => e.Kind == "seal.rewrap"));
    }

    [Fact]
    public async Task A_run_that_stopped_part_way_resumes_without_touching_moved_scopes()
    {
        var (kek, store) = await SeedAsync("soul:1", "soul:2");
        await RotateAsync(kek);
        var rewrap = new SealedLiveRewrapStore(() => store);

        // Move one scope only, as if the run had stopped after it.
        var row = (await rewrap.ListLiveWrapsAsync(null, 10, Ct)).Single(r => r.Key == "soul:1");
        var plain = await kek.GetGeneration(1).UnwrapAsync(row.KekId, row.Wrapped, row.AssociatedDataFor(row.KekId), Ct);
        var wrapped = await kek.WrapAsync(plain, row.AssociatedDataFor(kek.KekId), Ct);
        Assert.True(await rewrap.ReplaceWrapAsync("soul:1", row.Wrapped, wrapped, kek.KekId, Ct));

        var report = await RunAsync(kek, rewrap);

        Assert.True(report.Succeeded);
        Assert.Equal(1, report.AlreadyCurrent);
        Assert.Equal(2, report.Rewrapped);
        await AssertOpensAsync(kek, "soul:1", "soul:2");
    }

    [Fact]
    public async Task A_busy_scope_defers_with_the_busy_exception_and_the_next_run_finishes()
    {
        var (kek, store) = await SeedAsync("soul:1", "soul:2");
        await RotateAsync(kek);
        var rewrap = new SealedLiveRewrapStore(() => store) { BusyAfter = TimeSpan.FromMilliseconds(50) };

        var gate = store.GateFor("soul:2");
        await gate.WaitAsync(Ct);
        try
        {
            await Assert.ThrowsAsync<KekRewrapBusyException>(() => RunAsync(kek, rewrap));
        }
        finally
        {
            gate.Release();
        }

        // soul:1 sorts before soul:2 and was moved before the busy scope was met; the rest finishes now.
        var report = await RunAsync(kek, rewrap);
        Assert.True(report.Succeeded);
        await AssertOpensAsync(kek, "soul:1", "soul:2");
    }

    [Fact]
    public async Task An_index_still_under_a_retained_generation_is_moved_first_and_the_scopes_on_the_next_run()
    {
        var (kek, _) = await SeedAsync("soul:1");
        await RotateAsync(kek);
        var rewrap = new SealedLiveRewrapStore(() => Store(kek)); // a fresh store: it cannot open anything under generation 1.

        var first = await RunAsync(kek, rewrap);
        Assert.Equal(1, first.Rewrapped);
        Assert.Equal(SealedStore.IndexScopeName, Assert.Single(await rewrap.ListLiveWrapsAsync(null, 10, Ct), r => r.KekId == kek.KekId).Key);

        var second = await RunAsync(kek, rewrap);
        Assert.True(second.Succeeded);
        Assert.Equal(1, second.Rewrapped);
        await AssertOpensAsync(kek, "soul:1");
    }

    [Fact]
    public async Task The_component_registers_a_store_only_the_generation_jobs_find()
    {
        var services = new ServiceCollection();
        new SealedStorageComponent().AddServices(services, new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { [KekComponent.DataRootKey] = _dir }).Build());

        Assert.Contains(services, d => d.ServiceType == typeof(IKekGenerationKeyedRewrapStore));
        Assert.DoesNotContain(services, d => d.ServiceType == typeof(IKekKeyedRewrapStore));
        await Task.CompletedTask;
    }

    private sealed class NullAudit : IKekAuditSink
    {
        public Task RecordAsync(string kind, string payloadJson, CancellationToken ct) => Task.CompletedTask;
    }

    private sealed class NullCustody : IKekCustodyAuditSink
    {
        public ValueTask RecordAsync(KekCustodyAuditEvent auditEvent, CancellationToken cancellationToken) => ValueTask.CompletedTask;
    }

    private sealed class Events : ISealAuditSink
    {
        public List<SealAuditEvent> Items { get; } = [];

        public ValueTask RecordAsync(SealAuditEvent auditEvent, CancellationToken cancellationToken)
        {
            lock (Items)
            {
                Items.Add(auditEvent);
            }

            return ValueTask.CompletedTask;
        }
    }
}
