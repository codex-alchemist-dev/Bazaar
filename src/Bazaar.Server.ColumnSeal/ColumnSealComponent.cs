using Bazaar.Server.Modules.Health;
using Cdax.Core;
using Cdax.Core.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Bazaar.Server.ColumnSeal;

/// <summary>
/// The column sealing module (doc 63 section 9): the sealer and the blind indexer. It needs the KEK module and an
/// <see cref="IColumnDekStore"/>. The store is not registered here; the PostgreSQL store comes from
/// <c>AddBazaarColumnSealPostgres</c> in <c>Bazaar.Server.ColumnSeal.Postgres</c>, which the host calls next to this component.
/// </summary>
public sealed class ColumnSealComponent : ICdaxModule
{
    /// <summary>The configuration key for the number of unwrapped DEKs kept in memory.</summary>
    public const string CacheSizeKey = "Bazaar:ColumnSeal:DekCacheSize";

    public static ComponentManifest ManifestDefinition { get; } = new(
        Id: "column-seal",
        Version: "0.1.0",
        Kind: ComponentKind.Feature,
        DependsOn: ["identity-kek"],
        Provides: ["security:column-seal:sealer", "security:column-seal:blind-index"],
        Description: "Column sealing. Encrypts sensitive database columns with per-column keys and provides a blind index for lookups.",
        Tags: ["security", "data"]);

    public ComponentManifest Manifest => ManifestDefinition;

    public void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        services.AddModuleHealth(Manifest);
        // Validates the cache-size setting at startup; the Postgres module reads the same options when it registers the store.
        _ = ReadOptions(configuration);
        services.AddSingleton<IColumnSealer>(provider => new ColumnSealer(provider.GetRequiredService<IColumnDekStore>()));
        services.AddSingleton<IBlindIndexer>(provider => new BlindIndexer(provider.GetRequiredService<IColumnDekStore>()));
    }

    /// <summary>Reads the options. A cache size that is not a positive integer is an error, never a silent default.</summary>
    public static ColumnDekStoreOptions ReadOptions(IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        var raw = configuration[CacheSizeKey];
        if (string.IsNullOrWhiteSpace(raw))
            return new ColumnDekStoreOptions();
        if (!int.TryParse(raw, out var size) || size < 1)
            throw new InvalidOperationException($"{CacheSizeKey} must be a positive integer.");
        return new ColumnDekStoreOptions { CacheSize = size };
    }
}
