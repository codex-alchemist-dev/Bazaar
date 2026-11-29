using Bazaar.Erasure.Abstractions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Bazaar.Erasure.Postgres;

public static class ErasurePostgresServiceCollectionExtensions
{
    /// <summary>
    /// Registers the built-in key eraser (<see cref="PostgresPersonKeyEraser"/>) for <see cref="IPersonKeyEraser"/>. The host must
    /// register an <c>NpgsqlDataSource</c> first. <c>AddBazaarErasure</c> needs this registered for the coordinator.
    /// </summary>
    public static IServiceCollection AddBazaarErasurePostgres(this IServiceCollection services)
    {
        services.AddSingleton<IPersonKeyEraser, PostgresPersonKeyEraser>();
        return services;
    }

    /// <summary>
    /// Registers the Postgres legal hold reader for <see cref="ILegalHoldReader"/> and <see cref="ILegalHoldScopeReader"/>. The host
    /// composes this; the erasure coordinator in Bazaar.Server depends only on the abstraction. The host must register an
    /// <c>NpgsqlDataSource</c> first.
    /// </summary>
    public static IServiceCollection AddBazaarLegalHoldReaderPostgres(this IServiceCollection services)
    {
        services.AddSingleton<PostgresLegalHoldReader>();
        services.AddSingleton<ILegalHoldReader>(sp => sp.GetRequiredService<PostgresLegalHoldReader>());
        services.AddSingleton<ILegalHoldScopeReader>(sp => sp.GetRequiredService<PostgresLegalHoldReader>());
        return services;
    }

    /// <summary>
    /// Registers the Postgres store for <see cref="ILegalHoldStore"/>, which <c>AddBazaarLegalHoldAdmin</c> needs. The host must also
    /// register an <c>NpgsqlDataSource</c> and an <see cref="Bazaar.Server.Security.Audit.ITransactionalAuditLog"/>.
    /// </summary>
    public static IServiceCollection AddBazaarLegalHoldAdminPostgres(this IServiceCollection services)
    {
        services.TryAddSingleton<ILegalHoldStore, PostgresLegalHoldStore>();
        return services;
    }
}
