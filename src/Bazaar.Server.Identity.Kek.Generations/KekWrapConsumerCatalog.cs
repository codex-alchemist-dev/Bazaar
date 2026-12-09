using Microsoft.Extensions.DependencyInjection;

namespace Bazaar.Server.Identity.Kek.Generations;

/// <summary>
/// A consumer of the host KEK that keeps wraps outside <c>secret_scope_key</c> and has no <see cref="IKekRewrapStore"/> yet. While it is part of
/// the install, no retained generation may be deleted: nothing can show that no wrap of it still names the generation.
/// </summary>
/// <param name="Name">The name the job result gives.</param>
/// <param name="ServiceType">Full name of the service type whose presence in the container means the consumer is installed.</param>
/// <param name="PersistentImplementations">Full names of the implementations that keep wraps; null means any implementation does.</param>
/// <param name="Reason">Why it cannot be re-wrapped by the jobs.</param>
public sealed record KekWrapConsumer(string Name, string ServiceType, IReadOnlyList<string>? PersistentImplementations, string Reason);

/// <summary>
/// The consumers of <c>IKekProvider</c> found in <c>src</c> that hold wraps and have no re-wrap store (checked by searching every <c>IKekProvider</c> and
/// <c>KekId</c> use). They are matched by type name so this module references none of them. The consumers that do have a path are covered by
/// <see cref="IKekRewrapStore"/> (<c>person_key</c>: GC person keys, council, mirror and Constellation memory person keys; <c>soul_dek</c>) and
/// <see cref="IKekKeyedRewrapStore"/> (<c>secret_scope_key</c>).
/// </summary>
public sealed class KekWrapConsumerCatalog
{
    /// <summary>The consumers known to hold wraps without a re-wrap store.</summary>
    public static IReadOnlyList<KekWrapConsumer> Known { get; } =
    [
        new("column-dek", "Bazaar.Server.ColumnSeal.IColumnDekStore", ["Bazaar.Server.ColumnSeal.Postgres.PostgresColumnDekStore"],
            "the column DEK store keeps wraps with their own kek_id and has no IKekRewrapStore"),
        new("signing-key-wrapper", "Bazaar.Server.Identity.Signing.ISigningKeyWrapper", ["Bazaar.Server.SignIn.Tokens.SigningKeyKekWrapper"],
            "signing-key wraps outside the secret store have no IKekRewrapStore"),
        new("signing-key-sealer", "Cdax.Identity.Signing.IKeySealer", ["Bazaar.Server.Identity.Signing.KekKeySealer"],
            "sealed signing-key bytes have no IKekRewrapStore"),
    ];

    private readonly IServiceCollection _services;
    private readonly IReadOnlyList<KekWrapConsumer> _known;

    /// <summary>Reads the registrations of <paramref name="services"/> when asked, so modules composed after this one are seen.</summary>
    public KekWrapConsumerCatalog(IServiceCollection services)
        : this(services, Known)
    {
    }

    /// <summary>As above for a given list of consumers (tests, and installs that add a consumer of their own).</summary>
    public KekWrapConsumerCatalog(IServiceCollection services, IReadOnlyList<KekWrapConsumer> known)
    {
        _services = services ?? throw new ArgumentNullException(nameof(services));
        _known = known ?? throw new ArgumentNullException(nameof(known));
    }

    /// <summary>The known consumers that are installed (a consumer that cannot be resolved counts as installed).</summary>
    public IReadOnlyList<KekWrapConsumer> Installed(IServiceProvider provider)
    {
        ArgumentNullException.ThrowIfNull(provider);
        var present = new List<KekWrapConsumer>();
        foreach (var consumer in _known)
        {
            var descriptor = _services.LastOrDefault(d => string.Equals(d.ServiceType.FullName, consumer.ServiceType, StringComparison.Ordinal));
            if (descriptor is null)
            {
                continue;
            }

            if (consumer.PersistentImplementations is null)
            {
                present.Add(consumer);
                continue;
            }

            try
            {
                var implementation = provider.GetService(descriptor.ServiceType)?.GetType().FullName;
                if (implementation is not null && !consumer.PersistentImplementations.Contains(implementation, StringComparer.Ordinal))
                {
                    continue; // an in-memory or other store that keeps no wraps
                }
            }
#pragma warning disable CA1031 // a consumer that cannot be resolved is treated as present: never guess that it holds nothing
            catch (Exception)
#pragma warning restore CA1031
            {
            }

            present.Add(consumer);
        }

        return present;
    }
}
