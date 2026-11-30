using Bazaar.Server.Modules.Health;
using Bazaar.Server.Wire.Connection;
using Cdax.Core;
using Cdax.Core.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Bazaar.Server.Layout;

/// <summary>
/// Server-driven layout (doc 02; DECISIONS-LOG round 5, C27). Answers <c>ui.get</c> with a layout variant for every posture,
/// built from the defaults and whatever <see cref="IUiProfileContribution"/> modules add. With no contribution installed it
/// still serves the default layouts.
/// </summary>
public sealed class LayoutComponent : ICdaxModule
{
    public static ComponentManifest ManifestDefinition { get; } = new(
        Id: "layout",
        Version: "0.1.0",
        Kind: ComponentKind.Feature,
        DependsOn: [],
        SoftDependsOn: [],
        Provides: ["feature:ui-profile"],
        Description: "Server-driven UI profile: one layout variant per posture, served over ui.get and cached by clients for offline cold start.",
        Tags: ["ui", "wire"]);

    public ComponentManifest Manifest => ManifestDefinition;

    public void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        services.AddModuleHealth(Manifest);
        services.TryAddSingleton<IUiProfileProvider>(sp =>
            new UiProfileProvider(sp.GetServices<IUiProfileContribution>(), sp.GetService<TimeProvider>()));
        services.AddSingleton<IWireRequestHandler>(sp => new UiGetWireHandler(sp.GetRequiredService<IUiProfileProvider>()));
    }
}
