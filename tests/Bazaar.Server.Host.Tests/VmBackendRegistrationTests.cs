using Bazaar.Server.Vms;
using Bazaar.Server.Vms.HyperV;
using Bazaar.Server.Vms.Kvm;
using Bazaar.Server.Vms.Lifecycle;
using Bazaar.Server.Vms.Postgres;
using Bazaar.Server.Vms.WindowsSandbox;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Npgsql;

namespace Bazaar.Server.Host.Tests;

/// <summary>
/// The VM backend registration as the host builds it: each backend registers when its own section is set, the router is the one
/// <see cref="IVmBackend"/>, and no backend is chosen by order. No database or backend is contacted.
/// </summary>
public sealed class VmBackendRegistrationTests
{
    private static Dictionary<string, string?> HyperVSection() => new()
    {
        ["Bazaar:Vms:HyperV:ImageDirectory"] = Path.Combine(Path.GetTempPath(), "bazaar-hv-images"),
        ["Bazaar:Vms:HyperV:VmDirectory"] = Path.Combine(Path.GetTempPath(), "bazaar-hv-vms"),
        ["Bazaar:Vms:HyperV:ScriptDirectory"] = Path.Combine(Path.GetTempPath(), "bazaar-hv-scripts"),
    };

    private static Dictionary<string, string?> KvmSection() => new()
    {
        ["Bazaar:Vms:Kvm:ImageDirectory"] = Path.Combine(Path.GetTempPath(), "bazaar-images"),
        ["Bazaar:Vms:Kvm:VmDirectory"] = Path.Combine(Path.GetTempPath(), "bazaar-vms"),
    };

    private static Dictionary<string, string?> WindowsSandboxSection() => new()
    {
        ["Bazaar:Vms:WindowsSandbox:HostBaseImage"] = Guid.NewGuid().ToString(),
        ["Bazaar:Vms:WindowsSandbox:ConfigDirectory"] = Path.Combine(Path.GetTempPath(), "bazaar-wsb-configs"),
    };

    private static ServiceCollection Services(params Dictionary<string, string?>[] sections)
    {
        var values = new Dictionary<string, string?>();
        foreach (var section in sections)
            foreach (var pair in section)
                values[pair.Key] = pair.Value;

        var configuration = new ConfigurationBuilder().AddInMemoryCollection(values).Build();
        var services = new ServiceCollection();
        services.AddSingleton(NpgsqlDataSource.Create("Host=localhost;Database=unused"));
        services.AddLogging();
        new VmsPostgresComponent().AddServices(services, configuration);
        // The router is built when first resolved, so the vms component and the backend components may register in any order.
        new VmsComponent().AddServices(services, configuration);
        new VmsHyperVComponent().AddServices(services, configuration);
        new VmsKvmComponent().AddServices(services, configuration);
        new VmsWindowsSandboxComponent().AddServices(services, configuration);
        return services;
    }

    [Fact]
    public void With_one_section_set_the_router_registers_exactly_that_backend()
    {
        using var provider = Services(KvmSection()).BuildServiceProvider();

        var router = Assert.IsType<VmBackendRouter>(provider.GetRequiredService<IVmBackend>());
        Assert.Equal<string>([VmBackendKeys.Kvm], router.Keys.Order());
    }

    [Fact]
    public void With_two_sections_set_both_backends_register_behind_the_one_router()
    {
        using var provider = Services(HyperVSection(), KvmSection()).BuildServiceProvider();

        var router = Assert.IsType<VmBackendRouter>(provider.GetRequiredService<IVmBackend>());
        Assert.Equal<string>([VmBackendKeys.HyperV, VmBackendKeys.Kvm], router.Keys.Order());
    }

    [Fact]
    public void With_all_three_sections_set_all_three_backends_register()
    {
        using var provider = Services(HyperVSection(), KvmSection(), WindowsSandboxSection()).BuildServiceProvider();

        var router = Assert.IsType<VmBackendRouter>(provider.GetRequiredService<IVmBackend>());
        Assert.Equal<string>(
            [VmBackendKeys.HyperV, VmBackendKeys.Kvm, VmBackendKeys.WindowsSandbox],
            router.Keys.Order());
    }

    [Fact]
    public void The_router_is_the_only_IVmBackend_registration()
    {
        var services = Services(HyperVSection(), KvmSection(), WindowsSandboxSection());

        var registrations = services.Where(d => d.ServiceType == typeof(IVmBackend)).ToList();

        Assert.Single(registrations);
        using var provider = services.BuildServiceProvider();
        Assert.IsType<VmBackendRouter>(provider.GetRequiredService<IVmBackend>());
    }

    [Fact]
    public void With_no_section_set_no_backend_and_no_router_registers()
    {
        var services = Services();
        using var provider = services.BuildServiceProvider();

        Assert.Null(provider.GetService<IVmBackend>());
        Assert.Null(provider.GetService<VmLifecycleService>());
    }

    [Fact]
    public void The_default_backend_comes_from_configuration_and_is_unset_by_default()
    {
        using var configured = Services(KvmSection(), new Dictionary<string, string?> { [VmBackendComposition.DefaultBackendKey] = "kvm" })
            .BuildServiceProvider();
        using var unset = Services(KvmSection()).BuildServiceProvider();
        using var blank = Services(KvmSection(), new Dictionary<string, string?> { [VmBackendComposition.DefaultBackendKey] = "  " })
            .BuildServiceProvider();

        Assert.Equal("kvm", Assert.IsType<VmBackendRouter>(configured.GetRequiredService<IVmBackend>()).DefaultBackend);
        Assert.Null(Assert.IsType<VmBackendRouter>(unset.GetRequiredService<IVmBackend>()).DefaultBackend);
        Assert.Null(Assert.IsType<VmBackendRouter>(blank.GetRequiredService<IVmBackend>()).DefaultBackend);
    }

    private static VmBackendBackfillService BackfillService(IServiceProvider provider) =>
        provider.GetServices<IHostedService>().OfType<VmBackendBackfillService>().Single();

    [Fact]
    public void The_backfill_hook_registers_with_or_without_a_backend()
    {
        using var configured = Services(KvmSection()).BuildServiceProvider();
        using var none = Services().BuildServiceProvider();

        Assert.Equal(VmBackendKeys.Kvm, BackfillService(configured).LegacyBackendKey);
        Assert.Null(BackfillService(none).LegacyBackendKey);
    }

    [Fact]
    public void The_backfill_hook_takes_the_legacy_order_hyperv_then_kvm_then_windows_sandbox()
    {
        using var all = Services(HyperVSection(), KvmSection(), WindowsSandboxSection()).BuildServiceProvider();
        using var kvmAndSandbox = Services(KvmSection(), WindowsSandboxSection()).BuildServiceProvider();
        using var sandboxOnly = Services(WindowsSandboxSection()).BuildServiceProvider();

        Assert.Equal(VmBackendKeys.HyperV, BackfillService(all).LegacyBackendKey);
        Assert.Equal(VmBackendKeys.Kvm, BackfillService(kvmAndSandbox).LegacyBackendKey);
        Assert.Equal(VmBackendKeys.WindowsSandbox, BackfillService(sandboxOnly).LegacyBackendKey);
    }

    [Fact]
    public async Task A_stored_backend_that_is_not_registered_fails_closed_through_the_composed_router()
    {
        // Only KVM is configured, but the VM was stored under Hyper-V. The router refuses it and calls no other backend.
        using var provider = Services(KvmSection()).BuildServiceProvider();
        var router = provider.GetRequiredService<IVmBackend>();
        var stored = new VmHandle(Guid.NewGuid(), "ref", VmBackendKeys.HyperV);

        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => router.GetStateAsync(stored, CancellationToken.None));

        Assert.Contains("'hyperv'", error.Message, StringComparison.Ordinal);
        Assert.Contains("does not fall back", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void The_router_does_not_depend_on_which_component_registers_first()
    {
        var values = KvmSection();
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(values).Build();
        var services = new ServiceCollection();
        services.AddSingleton(NpgsqlDataSource.Create("Host=localhost;Database=unused"));
        services.AddLogging();
        new VmsKvmComponent().AddServices(services, configuration);
        new VmsComponent().AddServices(services, configuration);
        new VmsPostgresComponent().AddServices(services, configuration);
        using var provider = services.BuildServiceProvider();

        var router = Assert.IsType<VmBackendRouter>(provider.GetRequiredService<IVmBackend>());
        Assert.Equal<string>([VmBackendKeys.Kvm], router.Keys.Order());
        Assert.NotNull(provider.GetRequiredService<VmLifecycleService>());
    }
}
