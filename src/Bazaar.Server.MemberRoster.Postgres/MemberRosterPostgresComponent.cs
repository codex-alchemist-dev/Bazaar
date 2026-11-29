using Cdax.Core;
using Cdax.Core.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Bazaar.Server.MemberRoster.Postgres;

/// <summary>The member-roster-postgres component (Provider). It supplies the Postgres row source for the members list.</summary>
public sealed class MemberRosterPostgresComponent : ICdaxModule
{
    /// <summary>The component manifest.</summary>
    public static ComponentManifest ManifestDefinition { get; } = new(
        Id: "member-roster-postgres",
        Version: "0.1.0",
        Kind: ComponentKind.Provider,
        DependsOn: ["member-roster"],
        Provides: ["member-roster:provider:postgres"]);

    /// <inheritdoc />
    public ComponentManifest Manifest => ManifestDefinition;

    /// <inheritdoc />
    public void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);
        services.AddBazaarMemberRosterPostgres();
    }
}
