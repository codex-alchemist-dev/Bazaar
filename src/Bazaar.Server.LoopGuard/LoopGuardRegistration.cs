using Bazaar.LoopGuard.Abstractions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Bazaar.Server.LoopGuard;

/// <summary>Composition of the loop-guard trip handling module.</summary>
public static class LoopGuardRegistration
{
    /// <summary>
    /// Registers <see cref="LoopTripRecorder"/> as <see cref="ILoopTripHandler"/> and, unless the host already bound one,
    /// <see cref="UnavailablePsychWardGate"/> as <see cref="IPsychWardGate"/> (admission then refuses at the point of use, never at build time). The host must register an <see cref="IGuardEventStore"/>
    /// (<c>AddBazaarLoopGuardPostgres</c>), an <c>IGcLogWriter</c> and logging first.
    /// </summary>
    public static IServiceCollection AddBazaarLoopTripHandling(this IServiceCollection services)
    {
        services.TryAddSingleton<IPsychWardGate, UnavailablePsychWardGate>();
        services.TryAddSingleton<ILoopTripHandler, LoopTripRecorder>();
        return services;
    }
}
