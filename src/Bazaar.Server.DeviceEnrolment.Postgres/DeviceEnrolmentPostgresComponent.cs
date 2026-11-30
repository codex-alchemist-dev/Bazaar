using Bazaar.Server.Modules.Health;
using Cdax.Core;
using Cdax.Core.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Bazaar.Server.DeviceEnrolment.Postgres;

/// <summary>
/// The Postgres device enrolment stores (<see cref="DeviceEnrolmentPostgresRegistration"/>) as a Bazaar Component: the enrolment store, the
/// biometric credential store and the refusal audit. They need the host's <c>NpgsqlDataSource</c> and audit log.
/// </summary>
public sealed class DeviceEnrolmentPostgresComponent : ICdaxModule
{
    /// <summary>The manifest, available without constructing the component.</summary>
    public static ComponentManifest ManifestDefinition { get; } = new(
        Id: "device-enrolment-postgres",
        Version: "0.1.0",
        Kind: ComponentKind.Provider,
        DependsOn: [],
        Provides: ["provider:device-enrolment-postgres"],
        Description: "Postgres stores for device enrolment: enrolments, biometric credentials and refusal audit records.",
        Tags: ["identity", "provider", "data"]);

    /// <inheritdoc />
    public ComponentManifest Manifest => ManifestDefinition;

    /// <inheritdoc />
    public void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.AddModuleHealth(Manifest);
        ArgumentNullException.ThrowIfNull(configuration);
        services.AddBazaarDeviceEnrolmentPostgres();
    }
}
