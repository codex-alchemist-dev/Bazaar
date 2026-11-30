using Bazaar.Server.Modules.Health;
using Cdax.Core;
using Cdax.Core.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Bazaar.Archive.Book;

/// <summary>
/// The Archive chapter book (doc 25 "Archive", pane <c>bazaar.archive</c>, work packages 5 and 6). It holds the chapter model, the
/// generator, the validator, the renderer and the Vault writer. It is separate from the cold-storage module <c>Bazaar.Archive</c>:
/// the two share only the name. The writer needs a git provider and the Vault write path, so the host builds it where it knows the
/// Vault checkout; this component declares the module and registers no service of its own.
/// </summary>
public sealed class ArchiveBookComponent : ICdaxModule
{
    public static ComponentManifest ManifestDefinition { get; } = new(
        Id: "archive-book",
        Version: "0.1.0",
        Kind: ComponentKind.Feature,
        DependsOn: [],
        Provides: ["feature:archive-book"],
        SoftDependsOn: ["vault"],
        Description: "Writes the Archive chapter book (doc 25) as validated Vault pages.",
        Tags: ["knowledge", "archive", "optional"]);

    public ComponentManifest Manifest => ManifestDefinition;

    public void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        services.AddModuleHealth(Manifest);
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);
    }
}
