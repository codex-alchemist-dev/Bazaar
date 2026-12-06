using Bazaar.Server.Modules.Health;
using Bazaar.Server.Wire.Connection;
using Cdax.Core;
using Cdax.Core.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Bazaar.Server.Athanor.Wire;

/// <summary>
/// The wire provider of the Athanor editor (doc 57 section 6): the three <c>editor.*</c> request handlers and the settings-backed limits
/// (<c>athanor.max_open_bytes</c>, <c>athanor.max_save_bytes</c>, <c>athanor.save_rate_per_min</c>). The settings component is a hard dependency:
/// the limits read it on every request.
/// </summary>
public sealed class AthanorWireComponent : ICdaxModule
{
    /// <summary>The component manifest.</summary>
    public static ComponentManifest ManifestDefinition { get; } = new(
        Id: "athanor-wire",
        Version: "0.1.0",
        Kind: ComponentKind.Provider,
        DependsOn: ["athanor", "settings"],
        SoftDependsOn: ["wire"],
        Provides: ["athanor:provider:wire"],
        EnabledByDefault: false,
        Description: "Wire handlers (editor.open, editor.save, editor.create) and settings-backed limits for the Athanor editor.",
        Tags: ["editor", "provider"]);

    /// <inheritdoc />
    public ComponentManifest Manifest => ManifestDefinition;

    /// <inheritdoc />
    public void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.AddModuleHealth(Manifest);
        ArgumentNullException.ThrowIfNull(configuration);
        services.TryAddSingleton<SettingsAthanorLimits>();
        services.RemoveAll<IAthanorLimits>();
        services.AddSingleton<IAthanorLimits>(sp => sp.GetRequiredService<SettingsAthanorLimits>());
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IWireRequestHandler, EditorOpenWireHandler>());
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IWireRequestHandler, EditorSaveWireHandler>());
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IWireRequestHandler, EditorCreateWireHandler>());
    }
}
