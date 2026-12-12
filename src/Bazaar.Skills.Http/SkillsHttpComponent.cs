using Bazaar.Host.Endpoints;
using Bazaar.Server.Modules.Health;
using Cdax.Core;
using Cdax.Core.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Bazaar.Skills.Http;

/// <summary>The Skills HTTP provider (owner-only list, review, approve, revoke and grant routes, doc 99 section 3.7, PROPOSED). Registers the routes, so a switched-off component maps nothing.</summary>
public sealed class SkillsHttpComponent : ICdaxModule
{
    /// <summary>The component manifest.</summary>
    public static ComponentManifest ManifestDefinition { get; } = new(
        Id: "skills-http",
        Version: "0.1.0",
        Kind: ComponentKind.Provider,
        DependsOn: [],
        SoftDependsOn: ["skills"],
        Provides: ["skills:provider:http"],
        EnabledByDefault: false,
        Description: "HTTP provider that maps the owner-only Skills routes.",
        Tags: ["agents", "provider"]);

    /// <inheritdoc />
    public ComponentManifest Manifest => ManifestDefinition;

    /// <inheritdoc />
    public void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);
        services.AddModuleHealth(Manifest);
        services.AddSingleton<IModuleEndpoints, SkillsHttpEndpoints>();
    }
}
