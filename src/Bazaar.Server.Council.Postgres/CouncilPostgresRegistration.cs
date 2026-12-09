using Bazaar.Server.Portability.Personal;
using Bazaar.Degradation;
using Bazaar.Server.Council.Data;
using Bazaar.Server.Council.Health;
using Bazaar.Server.Council.Service;
using Bazaar.Server.Gc.Postgres;
using Bazaar.Server.Health;
using Bazaar.Server.Identity.Kek;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Npgsql;

namespace Bazaar.Server.Council.Postgres;

/// <summary>
/// Registers the Council's Npgsql adapters: <see cref="ICouncilStore"/> over the shared <see cref="NpgsqlDataSource"/>, the GC membership
/// read (<see cref="IGcMembership"/>), the per-person reasoning cipher (<see cref="ICouncilReasoningCipher"/>, whose key store is
/// Postgres-backed), and the Council health fact and project sources (doc 25). The host calls this next to <c>CouncilComponent</c>. It
/// needs a <see cref="NpgsqlDataSource"/> and an <see cref="IKekProvider"/> in the container; both resolve when first requested.
/// </summary>
public static class CouncilPostgresRegistration
{
    /// <summary>Registers the Council store, membership, cipher and health sources. <c>TryAdd</c>, so a host or test can replace any of them.</summary>
    public static IServiceCollection AddBazaarCouncilPostgres(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.TryAddSingleton<ICouncilStore>(sp => new CouncilStore(
            sp.GetRequiredService<NpgsqlDataSource>(),
            sp.GetRequiredService<ICouncilReasoningCipher>()));
        services.TryAddSingleton<IGcMembership>(sp => new PgGcMembershipAdapter(sp.GetRequiredService<NpgsqlDataSource>()));
        // The cipher needs the KEK provider (identity-kek, a soft dependency). Without it every seal and open fails closed.
        services.TryAddSingletonOrUnavailable<ICouncilReasoningCipher>(
            "council-postgres",
            "reasoning-cipher",
            [typeof(IKekProvider)],
            sp => new PersonKeyCouncilReasoningCipher(
                new PersonKeyStore(sp.GetRequiredService<NpgsqlDataSource>(), sp.GetRequiredService<IKekProvider>())),
            part => new UnavailableCouncilReasoningCipher(part));
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IPersonalFieldContributor, CouncilPersonalFieldContributor>(sp =>
            new CouncilPersonalFieldContributor(sp.GetRequiredService<NpgsqlDataSource>(), sp.GetRequiredService<ICouncilReasoningCipher>())));
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IHealthFactSource, CouncilHealthFactSource>(sp =>
            new CouncilHealthFactSource(sp.GetRequiredService<NpgsqlDataSource>())));
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IHealthProjectSource, CouncilHealthProjectSource>(sp =>
            new CouncilHealthProjectSource(sp.GetRequiredService<NpgsqlDataSource>())));
        return services;
    }
}

/// <summary>The reasoning cipher while the KEK provider is missing. Sealing and opening fail with <see cref="PartUnavailableException"/>, so nothing is stored in clear.</summary>
internal sealed class UnavailableCouncilReasoningCipher(DegradedPart part) : ICouncilReasoningCipher
{
    public ValueTask<ReasoningCiphertext> SealAsync(string voterId, string plaintext, CancellationToken ct) =>
        new(Task.FromException<ReasoningCiphertext>(new PartUnavailableException(part)));

    public ValueTask<string> OpenAsync(string voterId, ReasoningCiphertext sealedText, CancellationToken ct) =>
        new(Task.FromException<string>(new PartUnavailableException(part)));
}
