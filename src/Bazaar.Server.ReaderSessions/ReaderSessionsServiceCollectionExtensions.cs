using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Bazaar.Server.ReaderSessions;

/// <summary>Registrations for the reader-session component.</summary>
public static class ReaderSessionsServiceCollectionExtensions
{
    /// <summary>
    /// Registers the runner, the validator, the schema registry and the in-memory scratch store (all TryAdd). The schema registry is
    /// built from every <see cref="HandoverSchema"/> registered in the container, so a feature contributes its schema with
    /// <see cref="AddHandoverSchema"/>. The runner needs an <c>IModelGateway</c> in the container.
    /// </summary>
    public static IServiceCollection AddBazaarReaderSessions(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.TryAddSingleton(new ReaderSessionOptions());
        services.TryAddSingleton<IReaderScratchStore, InMemoryReaderScratchStore>();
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
        return services;
    }

    /// <summary>Registers a hand-over schema a feature owns (for example <c>mail_triage</c>). Registering one id twice fails at first use.</summary>
    public static IServiceCollection AddHandoverSchema(this IServiceCollection services, HandoverSchema schema)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(schema);
        services.AddSingleton(schema);
        return services;
    }
}
