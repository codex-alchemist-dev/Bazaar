using Bazaar.Server.Identity.Kek;
using Bazaar.Server.Modules.Health;
using Bazaar.Server.Security.Audit;
using Cdax.Core;
using Cdax.Core.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Bazaar.Server.DataVolume;

/// <summary>
/// The data volume module (doc 63). It registers the start guard and the <c>dev-plain</c> provider; the OS provider
/// modules add <c>bitlocker-vhdx</c> and <c>luks2</c>. Options come from host configuration because the volume must be
/// verified before the database is reachable. <see cref="DataVolumePreflight"/> is the early check the host runs before the service graph is built.
/// </summary>
public sealed class DataVolumeComponent : ICdaxModule
{
    public static ComponentManifest ManifestDefinition { get; } = new(
        Id: "data-volume",
        Version: "0.1.0",
        Kind: ComponentKind.Provider,
        DependsOn: ["identity-kek"],
        Provides: ["storage:data-volume:guard"],
        Description: "Start guard for the encrypted data volume, so the database stays unreachable until the volume is verified as unlocked.",
        Tags: ["storage", "security", "provider"]);

    public ComponentManifest Manifest => ManifestDefinition;

    public void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        services.AddModuleHealth(Manifest);

        // Doc 63 sections 5 and 8: no boot root is a refusal (fail closed, also here so no host can skip it), unless the audited
        // development opt-out is set in a Development environment. In that mode no guard is registered.
        if (!DataVolumePreflight.HasBootRoot(configuration))
        {
            if (!DataVolumeDevOptOut.IsAllowed(configuration))
            {
                throw DataVolumeDevOptOut.Refusal(configuration);
            }

            services.AddHostedService<DataVolumeDevOptOutAudit>();
            return;
        }

        services.AddSingleton(_ => ReadOptions(configuration));
        services.AddSingleton<IDataVolumeProvider, DevPlainDataVolumeProvider>();
        services.AddSingleton<IDataVolumeGuard>(provider => new DataVolumeGuard(
            provider.GetRequiredService<DataVolumeOptions>(),
            provider.GetRequiredService<IKekProvider>(),
            provider.GetServices<IDataVolumeProvider>()));
        // Found only by the KEK generation jobs (never as IKekKeyedRewrapStore, which the secret store's rotation resolves singly). It reads the options and the KEK
        // when a job runs, so it adds nothing to the start.
        services.AddSingleton<IKekGenerationKeyedRewrapStore>(provider => new DescriptorRewrapStore(
            provider.GetRequiredService<DataVolumeOptions>(),
            provider.GetRequiredService<IKekProvider>(),
            provider.GetService<IAuditLog>,
            provider.GetService<TimeProvider>()));
    }

    /// <summary>Reads the options. An unknown instance class is an error, never a fallback to development.</summary>
    public static DataVolumeOptions ReadOptions(IConfiguration configuration)
    {
        var instanceClass = InstanceClass.Production;
        var rawClass = configuration[DataVolumeOptions.InstanceClassKey];
        if (!string.IsNullOrWhiteSpace(rawClass) && !Enum.TryParse(rawClass, ignoreCase: true, out instanceClass))
            throw new InvalidOperationException($"{DataVolumeOptions.InstanceClassKey} must be Production or Development.");

        var rawAtRest = configuration[DataVolumeOptions.ExternalAtRestKey]?.Trim();
        var attested = string.Equals(rawAtRest, "attested", StringComparison.OrdinalIgnoreCase);
        if (!string.IsNullOrEmpty(rawAtRest) && !attested && !string.Equals(rawAtRest, "refuse", StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException($"{DataVolumeOptions.ExternalAtRestKey} must be refuse or attested.");

        return new DataVolumeOptions
        {
            DatabaseIsExternal = !string.Equals(configuration[DataVolumeOptions.DatabaseModeKey]?.Trim(), "Managed", StringComparison.OrdinalIgnoreCase),
            ExternalAtRestAttested = attested,
            ExternalAtRestMethod = configuration[DataVolumeOptions.ExternalAtRestMethodKey]?.Trim() ?? string.Empty,
            BootRoot = configuration[DataVolumeOptions.BootRootKey] ?? string.Empty,
            DataRoot = configuration[DataVolumeOptions.DataRootKey] ?? string.Empty,
            InstallId = configuration[DataVolumeOptions.InstallIdKey] ?? string.Empty,
            VolumeId = configuration[DataVolumeOptions.VolumeIdKey] ?? string.Empty,
            InstanceClass = instanceClass,
            IsDevelopmentEnvironment = string.Equals(
                Environment.GetEnvironmentVariable("DOTNET_ENVIRONMENT"), "Development", StringComparison.OrdinalIgnoreCase),
        };
    }
}
