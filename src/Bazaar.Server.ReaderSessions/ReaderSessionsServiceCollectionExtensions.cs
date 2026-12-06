using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Bazaar.Server.ReaderSessions;

/// <summary>Registrations for the reader-session component.</summary>
public static class ReaderSessionsServiceCollectionExtensions
{
    /// <summary>
    /// Registers the runner, the validator, the schema registry and the fail-closed scratch store default (no in-memory fallback, owner 2026-12-06; the Postgres provider replaces it) (all TryAdd). The schema registry is
    /// built from every <see cref="HandoverSchema"/> registered in the container, so a feature contributes its schema with
    /// <c>services.AddSingleton(schema)</c>. The runner needs an <c>IModelGateway</c> in the container.
    /// </summary>
    public static IServiceCollection AddBazaarReaderSessions(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.TryAddSingleton(new ReaderSessionOptions());
        services.TryAddSingleton<IReaderScratchStore>(sp => new UnavailableReaderScratchStore(ReaderSessionsDegradation.Report(sp, "scratch-store")));
        services.TryAddSingleton<IHandoverSchemaRegistry>(sp =>
        {
            var builder = new HandoverSchemaRegistry.Builder();
            foreach (var schema in sp.GetServices<HandoverSchema>())
            {
                builder.Register(schema);
            }

            return builder.Build();
        });
        services.TryAddSingleton<IHandoverValidator, HandoverValidator>();
        services.TryAddSingleton<IReaderSessionRunner, ReaderSessionRunner>();
        // IHandoverStore comes from a provider (Bazaar.Server.ReaderSessions.Postgres); no in-memory default is composed (hand-overs must survive a restart).
        services.TryAddSingleton<IHandoverIntake, HandoverIntake>();
        services.TryAddSingleton<IActorHandoverDelivery, ActorHandoverDelivery>();
        services.AddSingleton<Bazaar.Server.Agents.Turns.Context.IContextSource>(sp => new HandoverContextSource(sp.GetRequiredService<IActorHandoverDelivery>()));
        return services;
    }
}
