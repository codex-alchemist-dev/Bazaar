using Bazaar.Degradation;
using Bazaar.Server.Modules.Health;
using Bazaar.Server.Playtest.Abstractions;
using Bazaar.Server.Vms.Abstractions;
using Bazaar.Server.VmTransport;
using Cdax.Core;
using Cdax.Core.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Bazaar.Server.Playtest.Vms;

/// <summary>
/// Binds <see cref="IPlaytestGuestProvider"/> over the sandbox VM port (docs/design/26 section 7 "Playtest guest provider", PROPOSED). With the VM
/// module, the guest channel directory or a build source missing, the provider is not registered, so the Tier A host reports it missing and every
/// run ends <c>ProfileRejected</c>; nothing runs on the server.
/// </summary>
public sealed class PlaytestVmsComponent : ICdaxModule
{
    public const string ConfigSection = "Bazaar:Playtest:Vms";

    public static ComponentManifest ManifestDefinition { get; } = new(
        Id: "playtest-vms",
        Version: "0.1.0",
        Kind: ComponentKind.Provider,
        DependsOn: ["playtest"],
        Provides: ["feature:playtest-vms"],
        SoftDependsOn: ["vms", "vm-transport"],
        Description: "Provides Playtest sandbox guests from the VM module's sandbox VM port.",
        Tags: ["agents", "provider"]);

    public ComponentManifest Manifest => ManifestDefinition;

    public void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);
        services.AddModuleHealth(Manifest);
        var section = configuration.GetSection(ConfigSection);
        AddBazaarPlaytestVms(services, ReadSettings(section));
        // The directory build source is bound only when the operator names a build root.
        if (section["BuildRoot"] is { Length: > 0 } root)
            services.TryAddSingleton<IPlaytestBuildSource>(new DirectoryPlaytestBuildSource(root, int.TryParse(section["MaxFiles"], out var f) && f > 0 ? f : new PlaytestVmsSettings().MaxFiles));
    }

    public static IServiceCollection AddBazaarPlaytestVms(IServiceCollection services, PlaytestVmsSettings? settings = null)
    {
        ArgumentNullException.ThrowIfNull(services);
        var s = (settings ?? new PlaytestVmsSettings()).Validated();
        Type[] needs = [typeof(ISandboxVmProvisioner), typeof(IGuestChannelDirectory), typeof(IPlaytestBuildSource)];
        services.AddDegradationNeed(ManifestDefinition.Id, "guest", needs);
        // Registered only when every need is present, so an absent module leaves the port unbound and the Tier A host reports it missing.
        services.TryAddSingleton<IPlaytestGuestProvider>(sp => sp.Missing(ManifestDefinition.Id, "guest", needs) is null
            ? new VmPlaytestGuestProvider(
                sp.GetRequiredService<ISandboxVmProvisioner>(),
                sp.GetRequiredService<IGuestChannelDirectory>(),
                sp.GetRequiredService<IPlaytestBuildSource>(),
                s,
                sp.GetService<TimeProvider>())
            : new UnavailableProvider(sp.Missing(ManifestDefinition.Id, "guest", needs)!));
        return services;
    }

    internal static PlaytestVmsSettings ReadSettings(IConfiguration section)
    {
        var d = new PlaytestVmsSettings();
        return new PlaytestVmsSettings
        {
            ProjectRoot = section["ProjectRoot"] ?? d.ProjectRoot,
            GuestWait = TimeSpan.TryParse(section["GuestWait"], System.Globalization.CultureInfo.InvariantCulture, out var w) ? w : d.GuestWait,
            GuestPoll = TimeSpan.TryParse(section["GuestPoll"], System.Globalization.CultureInfo.InvariantCulture, out var p) ? p : d.GuestPoll,
            IdleTimeout = TimeSpan.TryParse(section["IdleTimeout"], System.Globalization.CultureInfo.InvariantCulture, out var i) ? i : d.IdleTimeout,
            MaxFiles = int.TryParse(section["MaxFiles"], out var f) ? f : d.MaxFiles,
            MaxReadBytes = long.TryParse(section["MaxReadBytes"], out var b) ? b : d.MaxReadBytes,
        }.Validated();
    }

    /// <summary>Stands in when a need is missing. Its profile fails the runner's check, so nothing starts.</summary>
    private sealed class UnavailableProvider(DegradedPart part) : IPlaytestGuestProvider
    {
        public HostProfile Profile { get; } = new(NoSecrets: false, EgressDenied: false);

        public Task<IPlaytestGuest> GetGuestAsync(string buildRef, CancellationToken cancellationToken) => throw new PartUnavailableException(part);
    }
}
