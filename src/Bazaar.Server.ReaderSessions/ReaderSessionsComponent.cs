using Bazaar.Server.Modules.Health;
using Cdax.Core;
using Cdax.Core.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Bazaar.Server.ReaderSessions;

/// <summary>
/// The reader-session primitive as a Bazaar component (docs/design/15-security-taint-and-approvals.md, "Reader and actor sessions (v1)",
/// work package 5). Reader sessions hold untrusted input and no credentials; actor sessions get only validated hand-overs.
/// </summary>
/// <remarks>
/// Provides the session runner, the hand-over validator and schema registry (built from every <see cref="HandoverSchema"/> a feature
/// registers), the actor hand-over delivery path and an in-memory scratch store as the default. The Postgres provider
/// (<c>Bazaar.Server.ReaderSessions.Postgres</c>) supplies persisted hand-over rows and scratch.
/// </remarks>
public sealed class ReaderSessionsComponent : ICdaxModule
{
    /// <summary>The component manifest, available without an instance.</summary>
    public static ComponentManifest ManifestDefinition { get; } = new(
        Id: "reader-sessions",
        Version: "0.1.0",
        Kind: ComponentKind.Feature,
        DependsOn: ["gateway"],
        SoftDependsOn: ["degradation"],
        Provides: ["feature:reader-sessions"],
        Description: "Reader sessions hold untrusted input without credentials; actor sessions receive only validated hand-overs.",
        Tags: ["safety", "agents"]);

    /// <inheritdoc />
    public ComponentManifest Manifest => ManifestDefinition;

    /// <inheritdoc />
    public void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.AddModuleHealth(Manifest);
        ArgumentNullException.ThrowIfNull(configuration);
        services.TryAddSingleton(new ReaderRouteSettings(
            string.IsNullOrWhiteSpace(configuration[ReaderRouteSettings.ConfigurationKey]) ? ReaderRouteSettings.DefaultRoute : configuration[ReaderRouteSettings.ConfigurationKey]!));
        services.AddBazaarReaderSessions();
    }
}
