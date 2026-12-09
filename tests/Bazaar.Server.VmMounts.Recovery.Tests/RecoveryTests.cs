using Bazaar.Server.Modules.Health;
using Bazaar.Server.Security.Audit;
using Bazaar.Server.VmMounts.Abstractions;
using Bazaar.Server.VmMounts.Recovery;
using Bazaar.Server.Vms.Abstractions;
using Cdax.Kodo.Modules;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Bazaar.Server.VmMounts.Recovery.Tests;

public sealed class RecoveryTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private sealed class Store : IScopedMountStore
    {
        public List<ScopedMountRow> Rows { get; } = [];

        public bool Fail { get; set; }

        public Task<MountInsertResult> TryInsertAsync(ScopedMountRow row, GuestOs guestOs, CancellationToken ct) => throw new NotSupportedException();

        public Task<GuestOs?> GetVmGuestOsAsync(Guid vmId, CancellationToken ct) => throw new NotSupportedException();

        public Task<IReadOnlyList<ScopedMountRow>> ListAttachedAsync(CancellationToken ct) =>
            Fail ? throw new IOException("db down") : Task.FromResult<IReadOnlyList<ScopedMountRow>>([.. Rows.Where(r => r.DetachedAt is null)]);

        public Task<ScopedMountRow?> GetAsync(Guid mountId, CancellationToken ct) => Task.FromResult(Rows.FirstOrDefault(r => r.Id == mountId));

        public Task<IReadOnlyList<ScopedMountRow>> ListAttachedForAgentAsync(Guid agentId, CancellationToken ct) => throw new NotSupportedException();

        public Task<bool> MarkDetachedAsync(Guid mountId, DateTimeOffset at, CancellationToken ct)
        {
            var i = Rows.FindIndex(r => r.Id == mountId);
            Rows[i] = Rows[i] with { DetachedAt = at };
            return Task.FromResult(true);
        }
    }

    private sealed class Directory : IAgentVmDirectory
    {
        public List<Guid> Running { get; } = [];

        public bool Fail { get; set; }

        public Task<IReadOnlyList<AgentVmInfo>> ListForAgentAsync(Guid agentId, CancellationToken ct) => throw new NotSupportedException();

        public Task<IReadOnlyList<AgentVmInfo>> ListRunningAsync(CancellationToken ct) =>
            Fail ? throw new IOException("backend down")
            : Task.FromResult<IReadOnlyList<AgentVmInfo>>([.. Running.Select(v => new AgentVmInfo(v, Guid.Empty, VmGuestOs.Linux, "b", VmRunState.Running))]);
    }

    private sealed class Manager(Store store) : IMountManager
    {
        public List<(Guid Id, DetachReason Reason)> Detaches { get; } = [];

        public HashSet<Guid> FailFor { get; } = [];

        public Task<AttachedMount> AttachAsync(MountSpec spec, CancellationToken ct) => throw new NotSupportedException();

        public async Task<DetachResult> DetachAsync(Guid mountId, DetachReason reason, CancellationToken ct)
        {
            Detaches.Add((mountId, reason));
            if (FailFor.Contains(mountId))
            {
                throw new IOException("provider down");
            }

            await store.MarkDetachedAsync(mountId, DateTimeOffset.UnixEpoch, ct);
            return new DetachResult(mountId, true, false, reason, WriteBackOutcome.NotAttempted);
        }

        public Task<IReadOnlyList<DetachResult>> DetachAllForAgentAsync(Guid agentId, DetachReason reason, CancellationToken ct) => throw new NotSupportedException();

        public Task<WriteBackResult> WriteBackProfileAsync(Guid mountId, CancellationToken ct) => throw new NotSupportedException();

        public Task<bool> ReportCanaryTokenUseAsync(string tokenValue, string source, CancellationToken ct) => throw new NotSupportedException();

        public Task<int> RearmWatchesAsync(CancellationToken ct) => throw new NotSupportedException();
    }

    private sealed class Audit : IAuditLog
    {
        public List<AuditEntry> Entries { get; } = [];

        public Task AppendAsync(AuditEntry e, CancellationToken ct = default)
        {
            Entries.Add(e);
            return Task.CompletedTask;
        }
    }

    private sealed class Rig
    {
        public Store Store { get; } = new();

        public Directory Directory { get; } = new();

        public Manager Manager { get; }

        public Audit Audit { get; } = new();

        public MountRecoveryPass Pass { get; }

        public Rig(int max = 50)
        {
            Manager = new Manager(Store);
            Pass = new MountRecoveryPass(Store, Directory, Manager, Audit, new MountRecoveryOptions { MaxDetachesPerPass = max }, TimeProvider.System);
        }

        public Guid AddMount(bool vmRunning, MountKind kind = MountKind.Workspace)
        {
            var vm = Guid.CreateVersion7();
            var id = Guid.CreateVersion7();
            Store.Rows.Add(new ScopedMountRow(id, Guid.CreateVersion7(), vm, kind, "/h", "/g" + id, kind == MountKind.Soul ? MountMode.Ro : MountMode.Rw, null));
            if (vmRunning)
            {
                Directory.Running.Add(vm);
            }

            return id;
        }
    }

    [Fact]
    public async Task A_mount_on_a_running_vm_is_kept()
    {
        var r = new Rig();
        r.AddMount(vmRunning: true);

        var report = await r.Pass.RunAsync(startup: true, Ct);

        Assert.True(report.Succeeded);
        Assert.Empty(report.Leaked);
        Assert.Empty(r.Manager.Detaches);
    }

    [Fact]
    public async Task The_startup_pass_detaches_a_mount_whose_vm_is_not_running_with_vm_gone()
    {
        var r = new Rig();
        var gone = r.AddMount(vmRunning: false, MountKind.Soul);
        var kept = r.AddMount(vmRunning: true);

        var report = await r.Pass.RunAsync(startup: true, Ct);

        Assert.Equal(1, report.Detached);
        Assert.Empty(report.Leaked);
        Assert.Equal([(gone, DetachReason.VmGone)], r.Manager.Detaches);
        Assert.Null(r.Store.Rows.Single(x => x.Id == kept).DetachedAt);
        Assert.Contains(r.Audit.Entries, e => e.Kind == MountRecoveryPass.AuditKind);
        Assert.DoesNotContain("/h", r.Audit.Entries.Single().Payload);
    }

    [Fact]
    public async Task A_timer_pass_waits_for_a_second_sighting_before_detaching()
    {
        var r = new Rig();
        var id = r.AddMount(vmRunning: false);

        var first = await r.Pass.RunAsync(startup: false, Ct);
        Assert.Equal([id], first.Leaked);
        Assert.Empty(r.Manager.Detaches);

        var second = await r.Pass.RunAsync(startup: false, Ct);
        Assert.Equal(1, second.Detached);
        Assert.Empty(second.Leaked);
    }

    [Fact]
    public async Task A_vm_that_comes_back_between_passes_is_not_detached()
    {
        var r = new Rig();
        var id = r.AddMount(vmRunning: false);
        await r.Pass.RunAsync(startup: false, Ct);
        r.Directory.Running.Add(r.Store.Rows.Single(x => x.Id == id).VmId);

        var second = await r.Pass.RunAsync(startup: false, Ct);

        Assert.Empty(second.Leaked);
        Assert.Empty(r.Manager.Detaches);
    }

    [Fact]
    public async Task A_directory_failure_detaches_nothing_and_reports_failure()
    {
        var r = new Rig();
        r.AddMount(vmRunning: false);
        r.Directory.Fail = true;

        var report = await r.Pass.RunAsync(startup: true, Ct);

        Assert.False(report.Succeeded);
        Assert.Empty(r.Manager.Detaches);
        Assert.Contains(r.Audit.Entries, e => e.Payload.Contains("IOException", StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_store_failure_detaches_nothing_and_reports_failure()
    {
        var r = new Rig();
        r.Store.Fail = true;

        var report = await r.Pass.RunAsync(startup: true, Ct);

        Assert.False(report.Succeeded);
        Assert.Empty(r.Manager.Detaches);
    }

    [Fact]
    public async Task One_failing_detach_does_not_stop_the_others_and_stays_leaked()
    {
        var r = new Rig();
        var bad = r.AddMount(vmRunning: false);
        var good = r.AddMount(vmRunning: false);
        r.Manager.FailFor.Add(bad);

        var report = await r.Pass.RunAsync(startup: true, Ct);

        Assert.Equal(1, report.Detached);
        Assert.Equal(1, report.Failed);
        Assert.Equal([bad], report.Leaked);
        Assert.NotNull(r.Store.Rows.Single(x => x.Id == good).DetachedAt);

        // The next timer pass retries the failed one.
        r.Manager.FailFor.Clear();
        var next = await r.Pass.RunAsync(startup: false, Ct);
        Assert.Equal(1, next.Detached);
        Assert.Empty(next.Leaked);
    }

    [Fact]
    public async Task A_pass_starts_at_most_the_configured_number_of_detaches()
    {
        var r = new Rig(max: 2);
        for (var i = 0; i < 5; i++)
        {
            r.AddMount(vmRunning: false);
        }

        var report = await r.Pass.RunAsync(startup: true, Ct);

        Assert.Equal(2, report.Detached);
        Assert.Equal(3, report.Leaked.Count);
    }

    [Fact]
    public async Task An_already_detached_mount_is_not_a_leak()
    {
        var r = new Rig();
        var id = r.AddMount(vmRunning: false);
        await r.Store.MarkDetachedAsync(id, DateTimeOffset.UnixEpoch, Ct);

        var report = await r.Pass.RunAsync(startup: true, Ct);

        Assert.Empty(report.Leaked);
        Assert.Empty(r.Manager.Detaches);
    }

    [Fact]
    public async Task The_leak_probe_is_not_wired_without_the_ports_and_broken_while_a_leak_stands()
    {
        var empty = new ServiceCollection();
        new VmMountsRecoveryComponent().AddServices(empty, new ConfigurationBuilder().Build());
        using var emptyProvider = empty.BuildServiceProvider();
        var notWired = await emptyProvider.GetServices<IModuleHealth>().Single(h => h.ModuleId == "vm-mounts-recovery").ReadinessAsync(Ct);
        Assert.NotEqual(HealthStatus.Fail, notWired.Status);

        var r = new Rig();
        r.AddMount(vmRunning: false);
        r.Manager.FailFor.Add(r.Store.Rows[0].Id);
        var services = new ServiceCollection();
        services.AddSingleton<IScopedMountStore>(r.Store);
        services.AddSingleton<IAgentVmDirectory>(r.Directory);
        services.AddSingleton<IMountManager>(r.Manager);
        services.AddSingleton<IAuditLog>(r.Audit);
        new VmMountsRecoveryComponent().AddServices(services, new ConfigurationBuilder().Build());
        using var provider = services.BuildServiceProvider();
        var health = provider.GetServices<IModuleHealth>().Single(h => h.ModuleId == "vm-mounts-recovery");
        var pass = provider.GetRequiredService<MountRecoveryPass>();

        Assert.Equal(HealthStatus.Pass, (await health.ReadinessAsync(Ct)).Status);
        await pass.RunAsync(startup: true, Ct);
        Assert.Equal(HealthStatus.Fail, (await health.ReadinessAsync(Ct)).Status);
    }

    [Fact]
    public void Options_keep_defaults_for_bad_values()
    {
        var cfg = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Bazaar:VmMounts:Recovery:Interval"] = "00:00:01",
            ["Bazaar:VmMounts:Recovery:MaxDetachesPerPass"] = "-3",
            ["Bazaar:VmMounts:Recovery:Enabled"] = "nope",
        }).Build();

        var o = MountRecoveryOptions.From(cfg);

        Assert.Equal(TimeSpan.FromMinutes(1), o.Interval);
        Assert.Equal(50, o.MaxDetachesPerPass);
        Assert.True(o.Enabled);
        Assert.Equal(TimeSpan.FromSeconds(30), MountRecoveryOptions.From(new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Bazaar:VmMounts:Recovery:Interval"] = "30",
        }).Build()).Interval);
    }
}
