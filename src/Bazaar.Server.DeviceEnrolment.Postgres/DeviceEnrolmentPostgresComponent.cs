using Cdax.Core;
using Cdax.Core.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Bazaar.Server.DeviceEnrolment.Postgres;

/// <summary>
/// The Postgres device enrolment stores (<see cref="DeviceEnrolmentPostgresRegistration"/>) as a Bazaar Component. It is a provider with
/// no caller in the host composition yet, so this component declares the manifest and registers nothing itself.
/// </summary>
public sealed class DeviceEnrolmentPostgresComponent : ICdaxModule
{
    /// <summary>The manifest, available without constructing the component.</summary>
    public static ComponentManifest ManifestDefinition { get; } = new(
        Id: "device-enrolment-postgres",
        Version: "0.1.0",
        Kind: ComponentKind.Provider,
        DependsOn: [],
        Provides: ["provider:device-enrolment-postgres"]);

    /// <inheritdoc />
    public ComponentManifest Manifest => ManifestDefinition;

    /// <inheritdoc />
    public void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);
    }
}
