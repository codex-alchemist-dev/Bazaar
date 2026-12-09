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

    /// <summary>The anchor with coalescing off (one row per publish) unless a window is given, so each test states what it relies on.</summary>
    private AuditLogSealAnchor Anchor(IServiceProvider? services = null, TimeSpan? window = null) =>
        new(new FileSealAnchor(AnchorDir), services ?? Services(), NullLogger<AuditLogSealAnchor>.Instance, _time, new AuditLogSealAnchorOptions { CoalesceWindow = window ?? TimeSpan.Zero });

    private static readonly TimeSpan _window = TimeSpan.FromSeconds(5);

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

    /// <summary>Lets a timer callback that was started with a discarded task finish (the fake audit completes synchronously).</summary>
    private static async Task SettleAsync() => await Task.Delay(50, Ct);

    [Fact]
    public async Task Rapid_publishes_collapse_into_the_first_row_and_one_trailing_row_with_the_newest_point()
    {
        var anchor = Anchor(window: _window);
        for (var generation = 1; generation <= 1000; generation++)
            await anchor.PublishAsync("soul:1", Point(generation), Ct);

        Assert.Single(_audit.Rows); // The leading edge only; the rest wait for the window.
        Assert.Equal(1000, (await anchor.GetAsync("soul:1", Ct))!.Generation); // The local anchor already holds the newest point.

        _time.Advance(_window + TimeSpan.FromMilliseconds(5));
        await SettleAsync();

        Assert.Equal(2, _audit.Rows.Count);
        Assert.Contains("\"generation\":1000", _audit.Rows[1].Payload, StringComparison.Ordinal);
        Assert.Equal(0, _time.LiveTimers);
    }

    [Fact]
    public async Task The_first_publish_after_a_quiet_window_is_appended_at_once()
    {
        var anchor = Anchor(window: _window);
        await anchor.PublishAsync("soul:1", Point(1), Ct);
        _time.Advance(_window + TimeSpan.FromSeconds(1));
        await anchor.PublishAsync("soul:1", Point(2), Ct);

        Assert.Equal(2, _audit.Rows.Count);
        Assert.Equal(0, _time.LiveTimers);
    }

    [Fact]
    public async Task Windows_are_per_scope()
    {
        var anchor = Anchor(window: _window);
        await anchor.PublishAsync("soul:1", Point(1), Ct);
        await anchor.PublishAsync("soul:2", Point(1), Ct);

        Assert.Equal(2, _audit.Rows.Count);
    }

    [Fact]
    public async Task Disposing_the_anchor_appends_the_pending_newest_point()
    {
        var anchor = Anchor(window: _window);
        await anchor.PublishAsync("soul:1", Point(1), Ct);
        await anchor.PublishAsync("soul:1", Point(2), Ct);
        await anchor.PublishAsync("soul:1", Point(3), Ct);
        Assert.Single(_audit.Rows);

        await anchor.DisposeAsync();

        Assert.Equal(2, _audit.Rows.Count);
        Assert.Contains("\"generation\":3", _audit.Rows[1].Payload, StringComparison.Ordinal);
        await anchor.DisposeAsync(); // Idempotent.
        Assert.Equal(2, _audit.Rows.Count);
    }

    [Fact]
    public async Task A_pending_point_survives_an_audit_outage_and_is_appended_when_it_returns()
    {
        var anchor = Anchor(window: _window);
        await anchor.PublishAsync("soul:1", Point(1), Ct);
        await anchor.PublishAsync("soul:1", Point(2), Ct);
        _audit.Fail = true;

        _time.Advance(_window + TimeSpan.FromMilliseconds(5));
        await SettleAsync();
        Assert.Single(_audit.Rows);
        Assert.True(_time.LiveTimers > 0); // Held for a retry, not dropped.

        _audit.Fail = false;
        _time.Advance(AuditLogSealAnchor.RetryAfter + TimeSpan.FromSeconds(1));
        await SettleAsync();

        Assert.Equal(2, _audit.Rows.Count);
        Assert.Contains("\"generation\":2", _audit.Rows[1].Payload, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_failed_leading_append_is_held_and_retried_too()
    {
        var anchor = Anchor(window: _window);
        _audit.Fail = true;
        await anchor.PublishAsync("soul:1", Point(7), Ct);
        Assert.Empty(_audit.Rows);

        _audit.Fail = false;
        _time.Advance(AuditLogSealAnchor.RetryAfter + TimeSpan.FromSeconds(1));
        await SettleAsync();

        Assert.Contains("\"generation\":7", Assert.Single(_audit.Rows).Payload, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Clearing_a_scope_drops_its_pending_point_and_timer()
    {
        var anchor = Anchor(window: _window);
        await anchor.PublishAsync("soul:1", Point(1), Ct);
        await anchor.PublishAsync("soul:1", Point(2), Ct);

        await anchor.ClearAsync("soul:1", Ct);
        _time.Advance(_window + TimeSpan.FromSeconds(1));
        await SettleAsync();
        await anchor.DisposeAsync();

        Assert.Equal([AuditLogSealAnchor.PublishKind, AuditLogSealAnchor.ClearKind], _audit.Rows.Select(r => r.Kind));
        Assert.Null(await anchor.GetAsync("soul:1", Ct));
    }

    [Theory]
    [InlineData("-00:00:01")]
    [InlineData("00:05:01")]
    public void The_window_is_bounded(string window)
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new AuditLogSealAnchorOptions { CoalesceWindow = TimeSpan.Parse(window, System.Globalization.CultureInfo.InvariantCulture) }.Validate());
        new AuditLogSealAnchorOptions { CoalesceWindow = TimeSpan.Zero }.Validate();
        new AuditLogSealAnchorOptions { CoalesceWindow = AuditLogSealAnchorOptions.MaxCoalesceWindow }.Validate();
        Assert.Equal(TimeSpan.FromSeconds(5), new AuditLogSealAnchorOptions().CoalesceWindow);
    }

    [Fact]
    public void The_component_refuses_a_window_out_of_range()
    {
        var configuration = new DataRoot(_dir, "01:00:00");

        Assert.Throws<ArgumentOutOfRangeException>(() => new SealedStorageAuditAnchorComponent().AddServices(new ServiceCollection(), configuration));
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
        private readonly List<FakeTimer> _timers = [];
        private DateTimeOffset _now = new(2026, 12, 9, 12, 0, 0, TimeSpan.Zero);

        public int LiveTimers => _timers.Count(t => !t.Disposed && t.Due is not null);

        public override DateTimeOffset GetUtcNow() => _now;

        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
        {
            var timer = new FakeTimer(callback, state) { Due = _now + dueTime };
            _timers.Add(timer);
            return timer;
        }

        public void Advance(TimeSpan by)
        {
            _now += by;
            foreach (var timer in _timers.Where(t => !t.Disposed && t.Due <= _now).ToList())
            {
                timer.Due = null;
                timer.Fire();
            }
        }
    }

    private sealed class FakeTimer(TimerCallback callback, object? state) : ITimer
    {
        public DateTimeOffset? Due { get; set; }

        public bool Disposed { get; private set; }

        public void Fire() => callback(state);

        public bool Change(TimeSpan dueTime, TimeSpan period) => true;

        public void Dispose() => Disposed = true;

        public ValueTask DisposeAsync()
        {
            Disposed = true;
            return ValueTask.CompletedTask;
        }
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

    private sealed class DataRoot(string dataRoot, string? window = null) : Microsoft.Extensions.Configuration.IConfiguration
    {
        public string? this[string key]
        {
            get => key == KekComponent.DataRootKey ? dataRoot : key == AuditLogSealAnchorOptions.CoalesceWindowKey ? window : null;
            set => throw new NotSupportedException();
        }

        public IEnumerable<Microsoft.Extensions.Configuration.IConfigurationSection> GetChildren() => [];

        public Microsoft.Extensions.Primitives.IChangeToken GetReloadToken() => throw new NotSupportedException();

        public Microsoft.Extensions.Configuration.IConfigurationSection GetSection(string key) => throw new NotSupportedException();
    }
}
