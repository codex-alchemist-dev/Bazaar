using Cdax.Core;
using Cdax.Core.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Bazaar.Server.Portability.Sandbox;

/// <summary>The Linux confinement provider of the portability parser sandbox (doc 44 section 8.3). Registers nothing: the Host calls <see cref="LinuxParserConfinementProvider"/>.</summary>
public sealed class PortabilitySandboxLinuxComponent : ICdaxModule
{
    /// <summary>The component manifest.</summary>
    public static ComponentManifest ManifestDefinition { get; } = new(
        Id: "portability-sandbox-linux",
        Version: "0.1.0",
        Kind: ComponentKind.Provider,
        DependsOn: ["portability-sandbox"],
        Provides: ["portability-sandbox:linux-confinement"]);

    /// <inheritdoc />
    public ComponentManifest Manifest => ManifestDefinition;

    /// <inheritdoc />
    public void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);
    }
}
