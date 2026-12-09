using Bazaar.Server.Modules.Health;
using Cdax.Core;
using Cdax.Core.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Bazaar.Server.ColumnSeal.Backfill;

/// <summary>
/// The component of the operator command <c>bazaar-server storage seal-backfill</c> (doc 63 section 9, "Sealing what is already written",
/// PROPOSED). It registers no runtime service: the command runs before the host starts, with the host stopped or in maintenance, and the
/// host's <c>storage</c> subcommand calls <see cref="SealBackfillCommand"/>. The component exists so the module has a manifest and can be
/// switched off.
/// </summary>
public sealed class SealBackfillComponent : ICdaxModule
{
    /// <summary>The manifest, available without constructing the component.</summary>
    public static ComponentManifest ManifestDefinition { get; } = new(
        Id: "column-seal-backfill",
        Version: "0.1.0",
        Kind: ComponentKind.Adapter,
        DependsOn: ["column-seal"],
        Provides: ["host:command:storage-seal-backfill"],
        Description: "Operator command storage seal-backfill: seals rows written before a column was sealed, dry run and verify included.",
        Tags: ["security", "operator", "adapter"]);

    /// <inheritdoc />
    public ComponentManifest Manifest => ManifestDefinition;

    /// <inheritdoc />
    public void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);
        services.AddModuleHealth(Manifest);
    }
}
