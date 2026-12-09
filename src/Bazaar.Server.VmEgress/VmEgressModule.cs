using Bazaar.Degradation;
using Bazaar.Server.Security.Audit;
using Bazaar.Server.VmEgress.Proxy;
using Bazaar.Server.Vms.Abstractions;
using Cdax.Settings;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Bazaar.Server.VmEgress;

/// <summary>
/// The egress module's composition (doc 16 WP9). The host calls this once. Defaults fail closed: with no enforcer registered the
/// policy throws instead of claiming default-deny, and with no durable allowlist store every destination is denied, and with no approval gate every allowlist growth is refused. The host
/// registers <see cref="IAuditLog"/>, and replaces the store, enforcer and gate with real ones.
/// </summary>
public static class VmEgressModule
{
    /// <summary>Registers the module. Register real <see cref="IEgressEnforcer"/>, <see cref="IEgressApprovalGate"/> and <see cref="IEgressAllowlistStore"/> before this call.</summary>
    public static IServiceCollection AddBazaarVmEgress(this IServiceCollection services, Action<VmEgressOptionsBuilder>? configure = null)
    {
        ArgumentNullException.ThrowIfNull(services);

        var builder = new VmEgressOptionsBuilder();
        configure?.Invoke(builder);
        var options = builder.Build();
        options.Validate();

        services.TryAddSingleton(options);
        services.TryAddSingleton(TimeProvider.System);
        // No durable store exists yet (doc 16 has no design for one), so this stand-in is the default everywhere: it denies all egress and
        // reports a degraded part (owner, 2026-12-06). A real store registered before this call replaces it.
        services.TryAddSingleton<IEgressAllowlistStore>(sp => new UnavailableEgressAllowlistStore(
            DatabaseDegradation.Report(sp, VmEgressComponent.ManifestDefinition.Id, "allowlist-store", "VM egress durable store")));
        services.TryAddSingleton<IEgressEnforcer, UnavailableEgressEnforcer>();
        services.TryAddSingleton<IEgressApprovalGate, DenyAllEgressApprovalGate>();
        services.TryAddSingleton(sp => new EgressAuditor(sp.GetRequiredService<IAuditLog>(), sp.GetRequiredService<VmEgressOptions>(), sp.GetRequiredService<TimeProvider>()));
        // The shipped decider allows what the static allowlist allowed; a real one replaces it and may only tighten. The default taint source
        // throws, so every decision is refused until Approvals.Security (or another module) registers a real one: fail closed.
        services.TryAddSingleton<IEgressDecider, AllowlistFloorEgressDecider>();
        services.TryAddSingleton<IEgressRequestTaintSource, UnavailableEgressTaintSource>();
        services.TryAddSingleton(sp => new EgressDeciderPipeline(
            sp.GetService<IEgressDecider>(),
            sp.GetService<IEgressRequestTaintSource>(),
            sp.GetService<IEgressApprovalGate>(),
            sp.GetRequiredService<VmEgressOptions>(),
            sp.GetRequiredService<TimeProvider>(),
            sp.GetService<ISettingStore>(),
            sp.GetService<IEgressApprovalTierSource>(),
            sp.GetService<IProxyCredentialSource>() as IHostScopedCredentialSource));
        services.TryAddSingleton(sp => new EgressProxyHost(sp.GetRequiredService<VmEgressOptions>(), sp.GetRequiredService<EgressAuditor>(), sp.GetServices<IProxyRequestFilter>(), sp.GetRequiredService<EgressDeciderPipeline>()));
        // Type-based on purpose (see below). With no IProxyCredentialSource registered the filter does nothing.
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IProxyRequestFilter, CredentialInjectionFilter>());
        services.TryAddSingleton<IEgressProxyHost>(sp => sp.GetRequiredService<EgressProxyHost>());
        services.TryAddSingleton<IEgressApprovalTierSource>(sp => sp.GetService<ISettingStore>() is { } settings
            ? new StoreEgressApprovalTierSource(settings, sp.GetRequiredService<VmEgressOptions>())
            : new OptionsEgressApprovalTierSource(sp.GetRequiredService<VmEgressOptions>()));
        services.TryAddSingleton<IEgressPolicy>(sp => new EgressPolicyService(
            sp.GetRequiredService<IEgressAllowlistStore>(),
            sp.GetRequiredService<IEgressEnforcer>(),
            sp.GetRequiredService<IEgressProxyHost>(),
            sp.GetRequiredService<IEgressApprovalGate>(),
            sp.GetRequiredService<EgressAuditor>(),
            sp.GetRequiredService<VmEgressOptions>(),
            sp.GetRequiredService<IEgressApprovalTierSource>()));
        // Type-based on purpose: TryAddEnumerable rejects factory descriptors, and the guard's dependencies resolve by constructor.
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IVmStartGuard, EgressStartGuard>());
        return services;
    }
}

/// <summary>Mutable builder for <see cref="VmEgressOptions"/> used by <see cref="VmEgressModule.AddBazaarVmEgress"/>.</summary>
public sealed class VmEgressOptionsBuilder
{
    /// <summary><c>security.egress.default_allowlist</c>.</summary>
    public List<string> DefaultAllowlist { get; } = [];

    /// <summary><c>vm.egress.allowlist_change_approval</c> tier. Values below 2 act as 2.</summary>
    public int AllowlistChangeApprovalTier { get; set; } = VmEgressOptions.ApprovalTierFloor;

    /// <summary><c>ProxyAddress</c> in <see cref="VmEgressOptions"/>: the proxy address the guest reaches. Null means none is configured.</summary>
    public string? ProxyAddress { get; set; }

    /// <summary><c>ProxyPort</c> in <see cref="VmEgressOptions"/>: 0 asks for a free port, otherwise 0 to 65535.</summary>
    public int ProxyPort { get; set; }

    /// <summary>Other limits start from the shipped defaults; set them with a <c>with</c> expression on the built options through <see cref="Tune"/>.</summary>
    public Func<VmEgressOptions, VmEgressOptions>? Tune { get; set; }

    internal VmEgressOptions Build()
    {
        var options = new VmEgressOptions
        {
            DefaultAllowlist = [.. DefaultAllowlist],
            AllowlistChangeApprovalTier = AllowlistChangeApprovalTier,
            ProxyAddress = ProxyAddress,
            ProxyPort = ProxyPort,
        };
        return Tune?.Invoke(options) ?? options;
    }
}
