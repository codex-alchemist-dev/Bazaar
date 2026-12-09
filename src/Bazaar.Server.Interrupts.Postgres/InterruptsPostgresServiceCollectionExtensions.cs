using Bazaar.Server.Portability.Personal;
using Bazaar.Server.Setup.FirstRun;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Npgsql;

namespace Bazaar.Server.Interrupts.Postgres;

/// <summary>Registers the Postgres interrupt stack.</summary>
public static class InterruptsPostgresServiceCollectionExtensions
{
    /// <summary>
    /// Registers <see cref="InterruptStackService"/> as <see cref="IInterruptStackService"/> and <see cref="IInterruptStackReader"/> (TryAdd).
    /// The Interrupts feature component only registers the reason cipher, so this is the store behind the stack. It needs an
    /// <c>NpgsqlDataSource</c>, an <see cref="IInterruptReasonCipher"/> and an <see cref="IFirstRunOwner"/> in the container.
    /// </summary>
    public static IServiceCollection AddBazaarInterruptsPostgres(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.TryAddSingleton(sp => new InterruptStackService(
            sp.GetRequiredService<NpgsqlDataSource>(),
            sp.GetRequiredService<IInterruptReasonCipher>(),
            sp.GetRequiredService<IFirstRunOwner>(),
            sp.GetService<TimeProvider>(),
            sp.GetServices<IInterruptStackObserver>()));
        services.TryAddSingleton<IInterruptResumeStore>(sp => new InterruptResumeStore(
            sp.GetRequiredService<NpgsqlDataSource>(),
            sp.GetRequiredService<InterruptStackService>()));
        services.TryAddSingleton<IInterruptStackService>(sp => sp.GetRequiredService<InterruptStackService>());
        services.TryAddSingleton<IInterruptStackReader>(sp => sp.GetRequiredService<InterruptStackService>());
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IPersonalFieldContributor, InterruptPersonalFieldContributor>(sp =>
            new InterruptPersonalFieldContributor(sp.GetRequiredService<NpgsqlDataSource>(), sp.GetRequiredService<IInterruptReasonCipher>())));
        return services;
    }
}
