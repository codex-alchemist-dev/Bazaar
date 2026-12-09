using Bazaar.Degradation;
using Bazaar.Server.Gc.Write;
using Bazaar.Server.Modules.Health;
using Bazaar.Server.Setup.FirstRun;
using Bazaar.Server.TimeMachine;
using Bazaar.Server.Vms.Abstractions;
using Bazaar.Server.VmTransport;
using Cdax.Core;
using Cdax.Core.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Bazaar.Server.WhatIf.Host;

/// <summary>
/// Binds the What If ports that other modules can serve today: the fork source (Time Machine) and the report sink (GC log). A port whose
/// module is not installed degrades and names what is missing; nothing throws at registration. The sandbox VM host and push gate are bound over
/// the VM module's sandbox port and the guest channel directory (docs/design/26 section 3, "What If sandbox flow"); the harness and ref pusher
/// they call are ports with no production binding yet, so they degrade until one exists. The quota comes from <c>what-if-postgres</c>.
/// </summary>
public sealed class WhatIfHostComponent : ICdaxModule
{
    public static ComponentManifest ManifestDefinition { get; } = new(
        Id: "what-if-host",
        Version: "0.1.0",
        Kind: ComponentKind.Provider,
        DependsOn: ["what-if"],
        SoftDependsOn: ["time-machine", "vms", "vm-transport"],
        Provides: ["feature:what-if-host"],
        Description: "Binds the What If fork source to the Time Machine and the report sink to the GC log.",
        Tags: ["company", "provider"]);

    public ComponentManifest Manifest => ManifestDefinition;

    public void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.AddModuleHealth(Manifest);
        services.AddBazaarWhatIfHost(ReadSettings(configuration.GetSection(ConfigSection)));
    }

    public const string ConfigSection = "Bazaar:WhatIf:Host";

    internal static WhatIfHostSettings ReadSettings(IConfiguration section)
    {
        var d = new WhatIfHostSettings();
        var ci = section.GetSection("CiCommand").GetChildren().Select(c => c.Value).OfType<string>().ToArray();
        return new WhatIfHostSettings
        {
            RepoPath = section["RepoPath"] ?? d.RepoPath,
            CiCommand = ci.Length > 0 ? ci : d.CiCommand,
            CiTimeout = TimeSpan.TryParse(section["CiTimeout"], System.Globalization.CultureInfo.InvariantCulture, out var ct) ? ct : d.CiTimeout,
            GitTimeout = TimeSpan.TryParse(section["GitTimeout"], System.Globalization.CultureInfo.InvariantCulture, out var gt) ? gt : d.GitTimeout,
            GuestWait = TimeSpan.TryParse(section["GuestWait"], System.Globalization.CultureInfo.InvariantCulture, out var gw) ? gw : d.GuestWait,
            GuestPoll = TimeSpan.TryParse(section["GuestPoll"], System.Globalization.CultureInfo.InvariantCulture, out var gp) ? gp : d.GuestPoll,
            BundleMaxBytes = long.TryParse(section["BundleMaxBytes"], out var bb) ? bb : d.BundleMaxBytes,
            MaxOutputChars = int.TryParse(section["MaxOutputChars"], out var mo) ? mo : d.MaxOutputChars,
        }.Validated();
    }
}

public static class WhatIfHostRegistration
{
    /// <summary>Replaces the fail-closed fork source and report sink with ones built over their owning modules, or an unavailable stand-in when a module is missing.</summary>
    public static IServiceCollection AddBazaarWhatIfHost(this IServiceCollection services, WhatIfHostSettings? settings = null)
    {
        ArgumentNullException.ThrowIfNull(services);
        var host = (settings ?? new WhatIfHostSettings()).Validated();
        services.TryAddSingleton<SandboxSessionRegistry>();
        services.Replace(ServiceDescriptor.Singleton<IWhatIfForkSource>(sp =>
            sp.Missing("what-if", "fork-source", [typeof(IForkService), typeof(IFirstRunOwner)]) is { } degraded
                ? new UnavailableForkSource(degraded)
                : new TimeMachineForkSource(sp.GetRequiredService<IForkService>(), sp.GetRequiredService<IFirstRunOwner>())));
        services.Replace(ServiceDescriptor.Singleton<IWhatIfReportSink>(sp =>
            sp.Missing("what-if", "report-sink", [typeof(IGcLogWriter)]) is { } degraded
                ? new UnavailableReportSink(degraded)
                : new GcWhatIfReportSink(sp.GetRequiredService<IGcLogWriter>())));

        // The sandbox VM host and push gate need the VM port, the guest channels and the harness (and, for the gate, the ref pusher).
        Type[] vmNeeds = [typeof(ISandboxVmProvisioner), typeof(IGuestChannelDirectory), typeof(ISandboxHarness)];
        Type[] pushNeeds = [typeof(ISandboxRefPusher)];
        services.Replace(ServiceDescriptor.Singleton<ISandboxVmHost>(sp =>
            sp.Missing("what-if", "sandbox-vm", vmNeeds) is { } degraded
                ? new UnavailableVmHost(degraded)
                : new VmSandboxVmHost(
                    sp.GetRequiredService<ISandboxVmProvisioner>(),
                    sp.GetRequiredService<IGuestChannelDirectory>(),
                    sp.GetRequiredService<ISandboxHarness>(),
                    sp.GetRequiredService<SandboxSessionRegistry>(),
                    host,
                    sp.GetService<TimeProvider>())));
        services.Replace(ServiceDescriptor.Singleton<ISandboxPushGate>(sp =>
            sp.Missing("what-if", "push-gate", pushNeeds) is { } degraded
                ? new UnavailablePushGate(degraded)
                : new GuestBundlePushGate(sp.GetRequiredService<SandboxSessionRegistry>(), sp.GetRequiredService<ISandboxRefPusher>(), host)));
        services.AddDegradationNeed("what-if", "sandbox-vm", vmNeeds);
        services.AddDegradationNeed("what-if", "push-gate", pushNeeds);
        // The host now binds the VM host and push gate (the quota comes from what-if-postgres), so the VM runner may replace the fail-closed one.
        services.AddBazaarWhatIfVmRunner();
        services.AddDegradationNeed("what-if", "fork-source", typeof(IForkService), typeof(IFirstRunOwner));
        services.AddDegradationNeed("what-if", "report-sink", typeof(IGcLogWriter));
        return services;
    }
}

internal sealed class UnavailableVmHost(DegradedPart part) : ISandboxVmHost
{
    public Task<ISandboxSession> ProvisionAsync(SandboxVmSpec spec, CancellationToken ct = default) => throw new PartUnavailableException(part);
}

internal sealed class UnavailablePushGate(DegradedPart part) : ISandboxPushGate
{
    public Task<string> PushAsync(SandboxPushRequest request, CancellationToken ct = default) => throw new PartUnavailableException(part);
}

internal sealed class UnavailableForkSource(DegradedPart part) : IWhatIfForkSource
{
    public Task<WhatIfFork> ForkAsync(Guid sourceGcId, long sourceSeq, CancellationToken ct = default) => throw new PartUnavailableException(part);
}

internal sealed class UnavailableReportSink(DegradedPart part) : IWhatIfReportSink
{
    public Task PostSystemEntryAsync(Guid gcId, string text, CancellationToken ct = default) => throw new PartUnavailableException(part);
}
