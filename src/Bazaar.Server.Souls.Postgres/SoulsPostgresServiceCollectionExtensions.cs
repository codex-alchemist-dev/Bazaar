using Bazaar.Server.Modules.Health;
using Bazaar.Server.Souls;
using Bazaar.Souls.Abstractions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Bazaar.Server.Souls.Postgres;

/// <summary>Composition of the Souls Postgres provider. The host composes these; the feature project holds no Npgsql registration.</summary>
public static class SoulsPostgresServiceCollectionExtensions
{
    /// <summary>
    /// Registers <see cref="PostgresSoulBindings"/> as <see cref="ISoulBindings"/> and <see cref="ISoulBindingAdmin"/>, and the
    /// stamp reconciliation (<see cref="SoulStampReconciler"/> as <see cref="ISoulStampReconciler"/>, <see cref="SoulBindingsHealth"/>).
    /// GC and the agent runtime depend only on the abstractions. The host must register an <c>NpgsqlDataSource</c> first.
    /// </summary>
    public static IServiceCollection AddBazaarSoulBindingsPostgres(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.AddSingleton<PostgresSoulBindings>();
        services.AddSingleton<ISoulBindings>(sp => sp.GetRequiredService<PostgresSoulBindings>());
        services.AddSingleton<ISoulBindingAdmin>(sp => sp.GetRequiredService<PostgresSoulBindings>());
        services.AddSingleton<SoulStampReconciler>();
        services.AddSingleton<ISoulStampReconciler>(sp => sp.GetRequiredService<SoulStampReconciler>());
        services.AddSingleton<SoulBindingsHealth>();
        services.AddSingleton<IModuleHealthContract>(sp => sp.GetRequiredService<SoulBindingsHealth>());
        return services;
    }

    /// <summary>Registers <see cref="SoulVersioningService"/> as <see cref="ISoulVersioning"/> (TryAdd). Needs an <c>NpgsqlDataSource</c>.</summary>
    public static IServiceCollection AddBazaarSoulVersioningPostgres(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.TryAddSingleton<SoulVersioningService>();
        services.TryAddSingleton<ISoulVersioning>(sp => sp.GetRequiredService<SoulVersioningService>());
        return services;
    }
}
