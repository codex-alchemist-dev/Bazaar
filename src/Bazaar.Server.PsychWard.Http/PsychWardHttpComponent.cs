using Bazaar.Server.Modules.Health;
using Cdax.Core;
using Cdax.Core.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Bazaar.Server.PsychWard.Http;

/// <summary>The Psych Ward HTTP provider: the owner-signed admit and discharge routes (doc 26 section 1).</summary>
public sealed class PsychWardHttpComponent : ICdaxModule
{
    /// <summary>The component manifest.</summary>
    public static ComponentManifest ManifestDefinition { get; } = new(
        Id: "psych-ward-http",
        Version: "0.1.0",
        Kind: ComponentKind.Provider,
        DependsOn: ["psych-ward", "approvals", "audit"],
        SoftDependsOn: [],
        Provides: ["psych-ward:provider:http"],
        EnabledByDefault: false,
        Description: "HTTP provider that maps the owner-signed Psych Ward admit and discharge routes.",
        Tags: ["agents", "safety", "provider"]);

    /// <inheritdoc />
    public ComponentManifest Manifest => ManifestDefinition;

    /// <inheritdoc />
    public void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);
        services.AddModuleHealth(Manifest);
        services.AddSingleton<Bazaar.Host.Endpoints.IModuleEndpoints, WardOwnerEndpoints>();
        services.AddSingleton(sp => new WardOwnerActions(
            sp.GetRequiredService<Bazaar.Server.PsychWard.Abstractions.IPsychWardService>(),
            sp.GetRequiredService<Bazaar.Approvals.IOwnerSignatureVerifier>(),
            sp.GetRequiredService<Bazaar.Server.Security.Audit.IAuditLog>(),
            sp.GetService<TimeProvider>() ?? TimeProvider.System));
    }
}
