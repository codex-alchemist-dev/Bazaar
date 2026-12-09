using Bazaar.Server.Kodo.Incidents;
using Bazaar.Server.Modules.Health;
using Cdax.Core;
using Cdax.Core.Hosting;
using Cdax.Kodo.Incidents;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Bazaar.Server.Settings.IncidentFreeze;

/// <summary>
/// Plugs configuration writes into Kodo incident mode (doc 46 section 16.3): registers <see cref="SettingIncidentFreeze"/> as a freeze
/// listener and as the settings store's write gate. The allowlist comes from <see cref="IncidentOptions"/> when the incident module is
/// composed, else it is empty. Without the incident module nothing calls the listener and the gate always allows.
/// </summary>
public sealed class SettingsIncidentFreezeComponent : ICdaxModule
{
    /// <summary>The component manifest.</summary>
    public static ComponentManifest ManifestDefinition { get; } = new(
        Id: "settings-incident-freeze",
        Version: "0.1.0",
        Kind: ComponentKind.Provider,
        DependsOn: [],
        Provides: ["kodo:freeze:settings"],
        Description: "Refuses setting writes outside the incident allowlist while a Kodo incident is open.",
        Tags: ["observability", "safety", "provider"]);

    /// <inheritdoc />
    public ComponentManifest Manifest => ManifestDefinition;

    /// <inheritdoc />
    public void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.AddModuleHealth(Manifest, ModuleProbe.Resolves<SettingIncidentFreeze>("freeze"));

        // Added once: a second call leaves the first registration.
        if (services.Any(d => d.ServiceType == typeof(SettingIncidentFreeze)))
        {
            return;
        }

        services.AddSingleton(sp => new SettingIncidentFreeze(() => sp.GetService<IncidentOptions>()?.ConfigAllowlist ?? _emptySet));
        services.AddSingleton<IKodoFreezeListener>(sp => sp.GetRequiredService<SettingIncidentFreeze>());
        services.AddSingleton<ISettingWriteGate>(sp => sp.GetRequiredService<SettingIncidentFreeze>());
    }

    private static readonly IReadOnlySet<string> _emptySet = new HashSet<string>(StringComparer.Ordinal);
}
