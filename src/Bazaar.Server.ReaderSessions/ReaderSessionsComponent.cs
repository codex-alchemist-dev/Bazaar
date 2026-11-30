using Bazaar.Server.ReaderSessions;
using Cdax.Core;
using Cdax.Core.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Bazaar.Server.ReaderSessions;

/// <summary>
/// Reader sessions (docs/design/15-security-taint-and-approvals.md, "Reader and actor sessions (v1)") as a Bazaar Component. It owns the
/// reader-session runner, the hand-over schema registry and validator, and the reader scratch store. Reader sessions hold untrusted
/// input and no credentials; actor sessions receive only validated hand-over fields (decisions C18 and C06). Every registration is
/// TryAdd, so a provider (the Postgres scratch and hand-over stores) the host registers first wins, and the in-memory scratch store
/// is only the fallback.
/// </summary>
public sealed class ReaderSessionsComponent : ICdaxModule
{
    public static ComponentManifest ManifestDefinition { get; } = new(
        Id: "reader-sessions",
        Version: "0.1.0",
        Kind: ComponentKind.Feature,
        DependsOn: ["gateway"],
        Provides: ["feature:reader-sessions"]);

    public ComponentManifest Manifest => ManifestDefinition;

    public void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);
        services.AddBazaarReaderSessions();
    }
}

/// <summary>DI registration of the reader-session module.</summary>
public static class ReaderSessionsServiceCollectionExtensions
{
    /// <summary>
    /// Registers the schema registry (built from every <see cref="HandoverSchema"/> a module registered), the validator, the scratch
    /// fallback and the runner. The runner needs an <c>IModelGateway</c> from the gateway module; nothing here resolves it until a
    /// session runs.
    /// </summary>
    public static IServiceCollection AddBazaarReaderSessions(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);

        services.TryAddSingleton<ReaderSessionOptions>();
        services.TryAddSingleton<IHandoverSchemaRegistry>(sp =>
        {
            var builder = new HandoverSchemaRegistry.Builder();
            foreach (var schema in sp.GetServices<HandoverSchema>())
            {
                builder.Register(schema);
            }

            return builder.Build();
        });
        services.TryAddSingleton<IHandoverValidator>(sp => new HandoverValidator(sp.GetRequiredService<IHandoverSchemaRegistry>()));
        services.TryAddSingleton<IReaderScratchStore, InMemoryReaderScratchStore>();
        services.TryAddSingleton<IReaderSessionRunner>(sp => new ReaderSessionRunner(
            sp.GetRequiredService<Bazaar.Server.Gateway.IModelGateway>(),
            sp.GetRequiredService<IReaderScratchStore>(),
            sp.GetRequiredService<IHandoverValidator>(),
            sp.GetRequiredService<IHandoverSchemaRegistry>(),
            sp.GetRequiredService<ReaderSessionOptions>()));
        return services;
    }
}
