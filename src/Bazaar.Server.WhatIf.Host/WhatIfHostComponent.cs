using Bazaar.Degradation;
using Bazaar.Server.Gc.Write;
using Bazaar.Server.Modules.Health;
using Bazaar.Server.Setup.FirstRun;
using Bazaar.Server.TimeMachine;
using Cdax.Core;
using Cdax.Core.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Bazaar.Server.WhatIf.Host;

/// <summary>
/// Binds the What If ports that other modules can serve today: the fork source (Time Machine) and the report sink (GC log). A port whose
/// module is not installed degrades and names what is missing; nothing throws at registration. The sandbox VM host, push gate and quota
/// have no neutral port in the VM, coding-git or Work-Life modules yet and stay unbound (see docs/design/26 section 3 gap note).
/// </summary>
public sealed class WhatIfHostComponent : ICdaxModule
{
    public static ComponentManifest ManifestDefinition { get; } = new(
        Id: "what-if-host",
        Version: "0.1.0",
        Kind: ComponentKind.Provider,
        DependsOn: ["what-if"],
        SoftDependsOn: ["time-machine"],
        Provides: ["feature:what-if-host"],
        Description: "Binds the What If fork source to the Time Machine and the report sink to the GC log.",
        Tags: ["company", "provider"]);

    public ComponentManifest Manifest => ManifestDefinition;

    public void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.AddModuleHealth(Manifest);
        services.AddBazaarWhatIfHost();
    }
}

public static class WhatIfHostRegistration
{
    /// <summary>Replaces the fail-closed fork source and report sink with ones built over their owning modules, or an unavailable stand-in when a module is missing.</summary>
    public static IServiceCollection AddBazaarWhatIfHost(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.Replace(ServiceDescriptor.Singleton<IWhatIfForkSource>(sp =>
            sp.Missing("what-if", "fork-source", [typeof(IForkService), typeof(IFirstRunOwner)]) is { } degraded
                ? new UnavailableForkSource(degraded)
                : new TimeMachineForkSource(sp.GetRequiredService<IForkService>(), sp.GetRequiredService<IFirstRunOwner>())));
        services.Replace(ServiceDescriptor.Singleton<IWhatIfReportSink>(sp =>
            sp.Missing("what-if", "report-sink", [typeof(IGcLogWriter)]) is { } degraded
                ? new UnavailableReportSink(degraded)
                : new GcWhatIfReportSink(sp.GetRequiredService<IGcLogWriter>())));
        services.AddDegradationNeed("what-if", "fork-source", typeof(IForkService), typeof(IFirstRunOwner));
        services.AddDegradationNeed("what-if", "report-sink", typeof(IGcLogWriter));
        return services;
    }
}

internal sealed class UnavailableForkSource(DegradedPart part) : IWhatIfForkSource
{
    public Task<WhatIfFork> ForkAsync(Guid sourceGcId, long sourceSeq, CancellationToken ct = default) => throw new PartUnavailableException(part);
}

internal sealed class UnavailableReportSink(DegradedPart part) : IWhatIfReportSink
{
    public Task PostSystemEntryAsync(Guid gcId, string text, CancellationToken ct = default) => throw new PartUnavailableException(part);
}
