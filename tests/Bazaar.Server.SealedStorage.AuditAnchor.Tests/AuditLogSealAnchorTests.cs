using Bazaar.Server.Identity.Kek;
using Bazaar.Server.Security.Audit;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;

namespace Bazaar.Server.SealedStorage.AuditAnchor.Tests;

public sealed class AuditLogSealAnchorTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "bazaar-audit-anchor-" + Guid.NewGuid().ToString("N"));
    private readonly FakeAudit _audit = new();
    private readonly FakeTime _time = new();
    private readonly List<IDisposable> _disposables = [];

    public AuditLogSealAnchorTests() => Directory.CreateDirectory(_dir);

    public void Dispose()
    {
        foreach (var d in _disposables)
            d.Dispose();
        Directory.Delete(_dir, recursive: true);
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private string AnchorDir => Path.Combine(_dir, "sealed-anchor");

    private ServiceProvider Services(bool withAudit = true)
    {
        var services = new ServiceCollection();
        if (withAudit)
        {
            services.AddSingleton<IAuditLog>(_audit);
            services.AddSingleton<IAuditLogLookup>(_audit);
        }

        return services.BuildServiceProvider();
    }

    private AuditLogSealAnchor Anchor(IServiceProvider? services = null) =>
        new(new FileSealAnchor(AnchorDir), services ?? Services(), NullLogger<AuditLogSealAnchor>.Instance, _time);

    private static SealAnchorPoint Point(long generation, byte fill = 7) => new(generation, Enumerable.Repeat(fill, 32).ToArray());

    [Fact]
    public async Task A_published_point_is_remembered_in_the_audit_chain_after_the_local_file_is_gone()
    {
        await Anchor().PublishAsync("soul:1", Point(3), Ct);
        Directory.Delete(AnchorDir, recursive: true);

        var point = await Anchor().GetAsync("soul:1", Ct);

        Assert.Equal(3, point!.Generation);
        Assert.Equal(Point(3).ManifestHash, point.ManifestHash);
        Assert.Equal(AuditLogSealAnchor.PublishKind, Assert.Single(_audit.Rows).Kind);
        Assert.Equal("system:sealed-storage", _audit.Rows[0].Actor);
    }

    [Fact]
    public async Task Publishing_an_older_or_equal_generation_adds_nothing_and_the_newest_wins()
    {
        var anchor = Anchor();
        await anchor.PublishAsync("soul:1", Point(2), Ct);
        await anchor.PublishAsync("soul:1", Point(2), Ct);
        await anchor.PublishAsync("soul:1", Point(1), Ct);
        await anchor.PublishAsync("soul:1", Point(5), Ct);

        Assert.Equal(2, _audit.Rows.Count);
        Assert.Equal(5, (await anchor.GetAsync("soul:1", Ct))!.Generation);
        Assert.Null(await anchor.GetAsync("soul:2", Ct));
    }

    [Fact]
    public async Task Clear_is_recorded_once_and_a_scope_can_be_anchored_again_from_generation_one()
    {
        var anchor = Anchor();
        await anchor.PublishAsync("soul:1", Point(4), Ct);
        await anchor.ClearAsync("soul:1", Ct);
        await anchor.ClearAsync("soul:1", Ct);
        await anchor.ClearAsync("never:1", Ct);

        Assert.Equal([AuditLogSealAnchor.PublishKind, AuditLogSealAnchor.ClearKind], _audit.Rows.Select(r => r.Kind));
        Assert.Null(await anchor.GetAsync("soul:1", Ct));

        await anchor.PublishAsync("soul:1", Point(1), Ct);
        Assert.Equal(1, (await anchor.GetAsync("soul:1", Ct))!.Generation);
    }

    [Fact]
    public async Task Without_an_audit_log_the_local_anchor_answers_alone()
    {
        var anchor = Anchor(Services(withAudit: false));
        await anchor.PublishAsync("soul:1", Point(2), Ct);

        Assert.Equal(2, (await anchor.GetAsync("soul:1", Ct))!.Generation);
        Assert.Empty(_audit.Rows);
        await anchor.ClearAsync("soul:1", Ct);
        Assert.Null(await anchor.GetAsync("soul:1", Ct));
    }

    [Fact]
    public async Task A_failing_audit_log_never_fails_a_write_and_is_retried_after_the_pause()
    {
        var anchor = Anchor();
        _audit.Fail = true;
        await anchor.PublishAsync("soul:1", Point(1), Ct);
        Assert.False(anchor.AuditReachable);
        var attempts = _audit.Lookups;

        await anchor.PublishAsync("soul:1", Point(2), Ct);
        await anchor.GetAsync("soul:1", Ct);
        Assert.Equal(attempts, _audit.Lookups); // paused: no per-call timeout cost while the database is down.

        _audit.Fail = false;
        _time.Advance(AuditLogSealAnchor.RetryAfter + TimeSpan.FromSeconds(1));
        await anchor.PublishAsync("soul:1", Point(3), Ct);

        Assert.True(anchor.AuditReachable);
        Assert.Equal(3, (await anchor.GetAsync("soul:1", Ct))!.Generation);
        Assert.Single(_audit.Rows); // only the retried publish reached the chain.
    }

    [Fact]
    public async Task A_resolution_that_reads_sealed_storage_again_falls_back_to_the_local_anchor()
    {
        AuditLogSealAnchor? anchor = null;
        var reentered = false;
        var services = new ReentrantServices(() =>
        {
            // The audit log's own construction reads a sealed scope (the database credential): the anchor is asked again on the same flow.
            reentered = true;
            return anchor!.GetAsync("host:bootstrap", Ct).AsTask().GetAwaiter().GetResult();
        });
        anchor = Anchor(services);

        await anchor.PublishAsync("host:bootstrap", Point(1), Ct);

        Assert.True(reentered);
        Assert.Equal(1, (await anchor.GetAsync("host:bootstrap", Ct))!.Generation);
    }

    [Fact]
    public async Task A_sealed_store_detects_a_scope_deleted_with_its_local_anchor_and_a_restored_older_copy()
    {
        var kek = FileKekProvider.Open(Path.Combine(_dir, "kek.key"));
        _disposables.Add(kek);
        var root = Path.Combine(_dir, "sealed");
        SealedStore Store() => new(new SealedStoreOptions { RootPath = root }, kek, Anchor(), new NullSink());

        using (var scope = await Store().OpenScopeAsync("soul:1", Ct))
        {
            await scope.WriteAsync("a.md", "one"u8.ToArray(), cancellationToken: Ct);
        }

        // An attacker restores an older copy of both folders together (the local anchor file goes back with the data).
        var oldRoot = Path.Combine(_dir, "old-sealed");
        var oldAnchor = Path.Combine(_dir, "old-anchor");
        CopyDirectory(root, oldRoot);
        CopyDirectory(AnchorDir, oldAnchor);
        using (var scope = await Store().OpenScopeAsync("soul:1", Ct))
        {
            await scope.WriteAsync("a.md", "two"u8.ToArray(), cancellationToken: Ct);
        }

        Directory.Delete(root, recursive: true);
        Directory.Delete(AnchorDir, recursive: true);
        CopyDirectory(oldRoot, root);
        CopyDirectory(oldAnchor, AnchorDir);

        await Assert.ThrowsAsync<SealTamperedException>(async () =>
        {
            using var scope = await Store().OpenScopeAsync("soul:1", Ct);
            await scope.ReadAsync("a.md", Ct);
        });

        // And a scope folder deleted together with its local anchor is no longer "a scope that never existed".
        Directory.Delete(root, recursive: true);
        Directory.Delete(AnchorDir, recursive: true);
        await Assert.ThrowsAsync<SealTamperedException>(async () => await Store().OpenScopeAsync("soul:1", Ct));
    }

    [Fact]
    public void The_component_wins_over_the_default_anchor_in_either_registration_order()
    {
        var configuration = new DataRoot(_dir);
        foreach (var first in new[] { true, false })
        {
            var services = new ServiceCollection();
            services.AddSingleton<IAuditLog>(_audit);
            services.AddSingleton<IAuditLogLookup>(_audit);
            services.AddSingleton<IKekProvider>(new Unused());
            services.AddSingleton<ISealAuditSink>(new NullSink());
            if (first)
            {
                new SealedStorageAuditAnchorComponent().AddServices(services, configuration);
                new SealedStorageComponent().AddServices(services, configuration);
            }
            else
            {
                new SealedStorageComponent().AddServices(services, configuration);
                new SealedStorageAuditAnchorComponent().AddServices(services, configuration);
            }

            using var provider = services.BuildServiceProvider();
            Assert.IsType<AuditLogSealAnchor>(provider.GetRequiredService<ISealAnchor>());
        }
    }

    private static void CopyDirectory(string from, string to)
    {
        Directory.CreateDirectory(to);
        foreach (var dir in Directory.GetDirectories(from))
            CopyDirectory(dir, Path.Combine(to, Path.GetFileName(dir)));
        foreach (var file in Directory.GetFiles(from))
            File.Copy(file, Path.Combine(to, Path.GetFileName(file)), overwrite: true);
    }

    private sealed class FakeAudit : IAuditLog, IAuditLogLookup
    {
        public List<AuditRecord> Rows { get; } = [];

        public bool Fail { get; set; }

        public int Lookups { get; private set; }

        public Task AppendAsync(AuditEntry e, CancellationToken ct = default)
        {
            if (Fail)
                throw new InvalidOperationException("database down");
            Rows.Add(new AuditRecord(Rows.Count + 1, e.Ts, e.Actor, e.Kind, e.Payload, new byte[32], new byte[32]));
            return Task.CompletedTask;
        }

        public Task<AuditRecord?> FindLatestAsync(IReadOnlyList<string> kinds, string payloadField, string payloadValue, CancellationToken ct = default)
        {
            Lookups++;
            if (Fail)
                throw new InvalidOperationException("database down");
            return Task.FromResult(Rows.LastOrDefault(r =>
                kinds.Contains(r.Kind) && System.Text.Json.JsonElement.Parse(r.Payload).GetProperty(payloadField).GetString() == payloadValue));
        }
    }

    private sealed class FakeTime : TimeProvider
    {
        private DateTimeOffset _now = new(2026, 12, 9, 12, 0, 0, TimeSpan.Zero);

        public override DateTimeOffset GetUtcNow() => _now;

        public void Advance(TimeSpan by) => _now += by;
    }

    private sealed class ReentrantServices(Func<object?> onResolve) : IServiceProvider
    {
        public object? GetService(Type serviceType)
        {
            onResolve();
            return null;
        }
    }

    private sealed class NullSink : ISealAuditSink
    {
        public ValueTask RecordAsync(SealAuditEvent auditEvent, CancellationToken cancellationToken) => ValueTask.CompletedTask;
    }

    private sealed class Unused : IKekProvider
    {
        public string KekId => "unused";

        public ValueTask<byte[]> WrapAsync(ReadOnlyMemory<byte> dek, ReadOnlyMemory<byte> associatedData, CancellationToken cancellationToken) => throw new NotSupportedException();

        public ValueTask<byte[]> UnwrapAsync(string keyId, ReadOnlyMemory<byte> wrappedDek, ReadOnlyMemory<byte> associatedData, CancellationToken cancellationToken) => throw new NotSupportedException();
    }

    private sealed class DataRoot(string dataRoot) : Microsoft.Extensions.Configuration.IConfiguration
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
}
