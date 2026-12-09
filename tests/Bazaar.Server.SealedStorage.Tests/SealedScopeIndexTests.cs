using System.Security.Cryptography;
using System.Text;
using Bazaar.Server.Identity.Kek;
using Bazaar.Server.Modules.Health;
using Cdax.Kodo.Modules;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;

namespace Bazaar.Server.SealedStorage.Tests;

public sealed class SealedScopeIndexTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "bazaar-seal-index-" + Guid.NewGuid().ToString("N"));
    private readonly List<IDisposable> _disposables = [];
    private readonly RecordingSink _audit = new();
    private readonly InMemorySealAnchor _anchor = new();

    public SealedScopeIndexTests() => Directory.CreateDirectory(_dir);

    public void Dispose()
    {
        foreach (var d in _disposables)
            d.Dispose();
        Directory.Delete(_dir, recursive: true);
    }

    private string Root => Path.Combine(_dir, "root");

    /// <summary>A key file under its own KEK id (the file provider uses one id for every file, but a real rotation moves between ids, for example file to dpapi).</summary>
    private NamedKek Kek(string name)
    {
        var inner = FileKekProvider.Open(Path.Combine(_dir, name));
        _disposables.Add(inner);
        return new NamedKek(inner, "test-" + name);
    }

    private SealedStore Store(IKekProvider? kek = null, ISealAnchor? anchor = null) =>
        new(new SealedStoreOptions { RootPath = Root }, kek ?? Kek("a.key"), anchor ?? _anchor, _audit);

    private static string FolderOf(string scope) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(scope)))[..32];

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Opening_a_scope_lists_it_and_a_second_store_sees_the_same_index()
    {
        var store = Store();
        using (await store.OpenScopeAsync("soul:1", Ct))
        {
        }

        using (await store.OpenScopeAsync("memory:7", Ct))
        {
        }

        Assert.Equal(["memory:7", "soul:1"], (await Store().ListScopesAsync(Ct)).Select(e => e.Scope));
        var entries = (await store.ListScopesAsync(Ct)).OrderBy(e => e.Sequence).ToList();
        Assert.Equal(["soul:1", "memory:7"], entries.Select(e => e.Scope));
        Assert.Equal(entries.Select(e => e.Sequence).Distinct().Count(), entries.Count);
    }

    [Fact]
    public async Task The_index_scope_name_is_reserved()
    {
        await Assert.ThrowsAsync<ArgumentException>(async () => await Store().OpenScopeAsync(SealedStore.IndexScopeName, Ct));
        await Assert.ThrowsAsync<ArgumentException>(async () => await Store().ForceShredScopeAsync(SealedStore.IndexScopeName, Ct));
    }

    [Fact]
    public async Task A_deleted_scope_folder_is_tamper_even_when_its_anchor_is_gone_too()
    {
        var store = Store();
        using (var scope = await store.OpenScopeAsync("soul:1", Ct))
        {
            await scope.WriteAsync("charter.md", "x"u8.ToArray(), cancellationToken: Ct);
        }

        Directory.Delete(Path.Combine(Root, FolderOf("soul:1")), recursive: true);
        await _anchor.ClearAsync("soul:1", Ct);

        var ex = await Assert.ThrowsAsync<SealTamperedException>(async () => await Store().OpenScopeAsync("soul:1", Ct));
        Assert.Contains("scope index", ex.Message, StringComparison.Ordinal);
        Assert.Contains(_audit.Events, e => e.Kind == "seal.tamper" && e.Scope == "soul:1");
    }

    [Fact]
    public async Task A_rolled_back_index_is_tamper()
    {
        var store = Store();
        using (await store.OpenScopeAsync("soul:1", Ct))
        {
        }

        var old = Path.Combine(_dir, "index-copy");
        CopyDirectory(Path.Combine(Root, FolderOf(SealedStore.IndexScopeName)), old);
        using (await store.OpenScopeAsync("soul:2", Ct))
        {
        }

        var indexDir = Path.Combine(Root, FolderOf(SealedStore.IndexScopeName));
        Directory.Delete(indexDir, recursive: true);
        CopyDirectory(old, indexDir);

        await Assert.ThrowsAsync<SealTamperedException>(async () => await Store().ListScopesAsync(Ct));
        Assert.Contains(_audit.Events, e => e.Kind == "seal.tamper" && e.Scope == SealedStore.IndexScopeName);
    }

    [Fact]
    public async Task A_scope_from_before_the_index_is_adopted_on_first_open()
    {
        var kek = Kek("a.key");
        using (await Store(kek).OpenScopeAsync("soul:1", Ct))
        {
        }

        // Simulate an install that never had an index: no index folder, no index anchor.
        Directory.Delete(Path.Combine(Root, FolderOf(SealedStore.IndexScopeName)), recursive: true);
        await _anchor.ClearAsync(SealedStore.IndexScopeName, Ct);

        var store = Store(kek);
        Assert.Empty(await store.ListScopesAsync(Ct));
        using (await store.OpenScopeAsync("soul:1", Ct))
        {
        }

        Assert.Equal(["soul:1"], (await store.ListScopesAsync(Ct)).Select(e => e.Scope));
        Assert.Contains(_audit.Events, e => e.Kind == "seal.index.adopted" && e.Scope == "soul:1");
    }

    [Fact]
    public async Task Shred_removes_a_scope_from_the_index_and_it_can_be_made_again()
    {
        var store = Store();
        using (var scope = await store.OpenScopeAsync("soul:1", Ct))
        {
            await scope.ShredAsync(Ct);
        }

        Assert.Empty(await store.ListScopesAsync(Ct));
        using (await store.OpenScopeAsync("soul:1", Ct))
        {
        }

        await store.ForceShredScopeAsync("soul:1", Ct);
        Assert.Empty(await store.ListScopesAsync(Ct));
    }

    [Fact]
    public async Task Verify_reports_a_missing_header_and_counts_unlisted_folders()
    {
        var store = Store();
        using (await store.OpenScopeAsync("soul:1", Ct))
        {
        }

        using (await store.OpenScopeAsync("soul:2", Ct))
        {
        }

        File.Delete(Path.Combine(Root, FolderOf("soul:2"), "scope.key"));
        var stray = Path.Combine(Root, "ffffffffffffffffffffffffffffffff");
        Directory.CreateDirectory(stray);
        File.WriteAllBytes(Path.Combine(stray, "scope.key"), [1, 2, 3]);

        var report = await store.VerifyScopeIndexAsync(Ct);
        Assert.Equal(2, report.Listed);
        Assert.Equal(["soul:2"], report.MissingScopes);
        Assert.Equal(1, report.UnlistedFolders);
        Assert.Contains(_audit.Events, e => e.Kind == "seal.index.missing" && e.Scope == "soul:2");
    }

    [Fact]
    public async Task A_rewrap_moves_every_scope_header_and_leaves_the_data_files_alone()
    {
        var a = Kek("a.key");
        var b = Kek("b.key");
        var store = Store(a);
        foreach (var name in new[] { "soul:1", "memory:7" })
        {
            using var scope = await store.OpenScopeAsync(name, Ct);
            await scope.WriteAsync("note.md", Encoding.UTF8.GetBytes("body of " + name), cancellationToken: Ct);
        }

        var dataFilesBefore = Directory.GetFiles(Root, "*.bzs", SearchOption.AllDirectories).Select(f => (f, File.ReadAllBytes(f))).ToList();

        var report = await KekRewriter.RunAsync(a, b, [], [new SealedScopeRewrapStore(Root, a, b, _anchor, _audit)], new NullKekAudit(), ct: Ct);

        Assert.True(report.Succeeded);
        Assert.Equal(3, report.Scanned); // two scopes and the index.
        Assert.Equal(3, report.Rewrapped);
        foreach (var (file, bytes) in dataFilesBefore)
        {
            Assert.Equal(bytes, File.ReadAllBytes(file));
        }

        var moved = Store(b);
        foreach (var name in new[] { "soul:1", "memory:7" })
        {
            using var scope = await moved.OpenScopeAsync(name, Ct);
            Assert.Equal("body of " + name, Encoding.UTF8.GetString((await scope.ReadAsync("note.md", Ct))!.Content));
        }

        // The old KEK no longer opens anything: a header under another KEK fails closed.
        await Assert.ThrowsAsync<SealTamperedException>(async () => await Store(a).OpenScopeAsync("soul:1", Ct));
    }

    [Fact]
    public async Task A_rewrap_can_be_rerun_after_it_stopped_part_way()
    {
        var a = Kek("a.key");
        var b = Kek("b.key");
        var store = Store(a);
        foreach (var name in new[] { "soul:1", "soul:2" })
        {
            using var scope = await store.OpenScopeAsync(name, Ct);
        }

        // Move only the index (it sorts between the memory and soul scopes), as if the run stopped after it.
        var rewrap = new SealedScopeRewrapStore(Root, a, b, _anchor, _audit);
        var rows = await rewrap.ListLiveWrapsAsync(null, 10, Ct);
        var indexRow = rows.Single(r => r.Key == SealedStore.IndexScopeName);
        var wrapped = await b.WrapAsync(await a.UnwrapAsync(a.KekId, indexRow.Wrapped, indexRow.AssociatedDataFor(a.KekId), Ct), indexRow.AssociatedDataFor(b.KekId), Ct);
        Assert.True(await rewrap.ReplaceWrapAsync(indexRow.Key, indexRow.Wrapped, wrapped, b.KekId, Ct));

        var report = await KekRewriter.RunAsync(a, b, [], [new SealedScopeRewrapStore(Root, a, b, _anchor, _audit)], new NullKekAudit(), ct: Ct);

        Assert.True(report.Succeeded);
        Assert.Equal(1, report.AlreadyCurrent);
        Assert.Equal(2, report.Rewrapped);
        using var reopened = await Store(b).OpenScopeAsync("soul:2", Ct);
    }

    [Fact]
    public async Task A_replace_loses_to_a_header_that_changed_meanwhile()
    {
        var a = Kek("a.key");
        var b = Kek("b.key");
        using (await Store(a).OpenScopeAsync("soul:1", Ct))
        {
        }

        var rewrap = new SealedScopeRewrapStore(Root, a, b, _anchor, _audit);
        var row = (await rewrap.ListLiveWrapsAsync(null, 10, Ct)).Single(r => r.Key == "soul:1");
        Assert.False(await rewrap.ReplaceWrapAsync("soul:1", new byte[row.Wrapped.Length], row.Wrapped, b.KekId, Ct));
    }

    [Fact]
    public async Task A_rewrap_over_a_missing_header_reports_the_scope_as_failed()
    {
        var a = Kek("a.key");
        var b = Kek("b.key");
        using (await Store(a).OpenScopeAsync("soul:1", Ct))
        {
        }

        File.Delete(Path.Combine(Root, FolderOf("soul:1"), "scope.key"));

        var report = await KekRewriter.RunAsync(a, b, [], [new SealedScopeRewrapStore(Root, a, b, _anchor, _audit)], new NullKekAudit(), ct: Ct);

        Assert.False(report.Succeeded);
        Assert.Equal(["soul:1"], report.FailedKeys);
    }

    [Fact]
    public async Task A_rewrap_of_a_root_with_no_index_creates_nothing()
    {
        var a = Kek("a.key");
        var b = Kek("b.key");
        var report = await KekRewriter.RunAsync(a, b, [], [new SealedScopeRewrapStore(Root, a, b, _anchor, _audit)], new NullKekAudit(), ct: Ct);

        Assert.True(report.Succeeded);
        Assert.Equal(0, report.Scanned);
        Assert.Empty(Directory.GetDirectories(Root));
    }

    [Fact]
    public async Task Tamper_sets_the_latch_and_the_health_probe_fails()
    {
        var latch = new SealTamperLatch();
        var services = new ServiceCollection()
            .AddSingleton(latch)
            .BuildServiceProvider();
        var sink = new HostSealAuditSink(services, NullLogger<HostSealAuditSink>.Instance);
        var manifest = SealedStorageComponent.ManifestDefinition;
        var collection = new ServiceCollection();
        new SealedStorageComponent().AddServices(collection, new DataRootConfig(_dir));
        collection.AddSingleton(latch);
        using var provider = collection.BuildServiceProvider();
        var health = provider.GetServices<IModuleHealth>().Last(h => h.ModuleId == manifest.Id);

        Assert.Equal(HealthStatus.Pass, (await health.ReadinessAsync(Ct)).Status);
        await sink.RecordAsync(new SealAuditEvent(DateTimeOffset.UtcNow, "seal.shred", "soul:1", null, "not tamper"), Ct);
        Assert.False(latch.Tampered);

        await sink.RecordAsync(new SealAuditEvent(DateTimeOffset.UtcNow, "seal.tamper", "soul:1", "a.md", "bit flipped"), Ct);

        Assert.True(latch.Tampered);
        Assert.Equal(1, latch.Count);
        Assert.NotNull(latch.LastAt);
        Assert.Equal(HealthStatus.Fail, (await health.ReadinessAsync(Ct)).Status);
    }

    private static void CopyDirectory(string from, string to)
    {
        Directory.CreateDirectory(to);
        foreach (var file in Directory.GetFiles(from))
        {
            File.Copy(file, Path.Combine(to, Path.GetFileName(file)));
        }
    }

    private sealed class DataRootConfig(string dataRoot) : Microsoft.Extensions.Configuration.IConfiguration
    {
        public string? this[string key]
        {
            get => key == KekComponent.DataRootKey ? dataRoot : null;
            set => throw new NotSupportedException();
        }

        public IEnumerable<Microsoft.Extensions.Configuration.IConfigurationSection> GetChildren() => [];

        public Microsoft.Extensions.Primitives.IChangeToken GetReloadToken() => throw new NotSupportedException();

        public Microsoft.Extensions.Configuration.IConfigurationSection GetSection(string key) => throw new NotSupportedException();
    }

    private sealed class NamedKek(IKekProvider inner, string id) : IKekProvider
    {
        public string KekId => id;

        public ValueTask<byte[]> WrapAsync(ReadOnlyMemory<byte> dek, ReadOnlyMemory<byte> associatedData, CancellationToken cancellationToken) =>
            inner.WrapAsync(dek, associatedData, cancellationToken);

        public ValueTask<byte[]> UnwrapAsync(string keyId, ReadOnlyMemory<byte> wrappedDek, ReadOnlyMemory<byte> associatedData, CancellationToken cancellationToken) =>
            string.Equals(keyId, id, StringComparison.Ordinal)
                ? inner.UnwrapAsync(inner.KekId, wrappedDek, associatedData, cancellationToken)
                : throw new KekUnwrapException("Not this KEK.");
    }

    private sealed class NullKekAudit : IKekAuditSink
    {
        public Task RecordAsync(string kind, string payloadJson, CancellationToken ct) => Task.CompletedTask;
    }

    private sealed class RecordingSink : ISealAuditSink
    {
        public List<SealAuditEvent> Events { get; } = [];

        public ValueTask RecordAsync(SealAuditEvent auditEvent, CancellationToken cancellationToken)
        {
            lock (Events)
            {
                Events.Add(auditEvent);
            }

            return ValueTask.CompletedTask;
        }
    }
}
